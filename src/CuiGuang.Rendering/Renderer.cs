using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CuiGuang.Core;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace CuiGuang.Rendering;

/// <summary>
/// D3D11 offscreen forward renderer. All calls must come from the rendering thread.
/// GPU objects are retained until their owner, mesh or viewport is replaced.
/// </summary>
public sealed partial class Renderer : IDisposable
{
    private const uint ShadowSize = 2048;
    private const uint FarShadowSize = 1024;
    private const Format ColorFormat = Format.B8G8R8A8_UNorm;
    private const Format DepthFormat = Format.D32_Float;
    private const int LightCount = 6;

    [InlineArray(LightCount)]
    private struct LampArray
    {
        private Vector4 _first;
    }

    // Sequential fields are mirrored by the two row-major constant buffers in Scene.hlsl.
    [StructLayout(LayoutKind.Sequential)]
    private struct FrameData
    {
        public Matrix4x4 ViewProjection, InverseViewProjection, LightViewProjection;
        public Vector4 CameraTime, SunIntensity, Flags;
        public LampArray Lights;
        public Matrix4x4 FarLightViewProjection;
        public Vector4 EyeAxis, SceneFlags, Sky, Fog, Effects, Grade, Lens;
        public LocalLightArray LocalLights;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectData
    {
        public Matrix4x4 World, NormalMatrix;
        public Vector4 Tint, Material, ObjectFlags, Uv;
    }

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly ID3D11VertexShader _mainVS, _shadowVS, _farShadowVS, _skyVS, _batchVS;
    private readonly ID3D11PixelShader _mainPS, _skyPS, _postPS;
    private readonly ID3D11InputLayout _layout;
    private readonly ID3D11Buffer _frameBuffer, _objectBuffer;
    private readonly ID3D11DepthStencilState _normalDepth, _skyDepth;
    private readonly ID3D11RasterizerState _solid, _wireframe, _shadowRasterizer;
    private readonly ShadowCascade _near, _far;
    private readonly ID3D11SamplerState _shadowSampler;
    private readonly ID3D11ShaderResourceView _white;

    private readonly Stack<IDisposable> _resources = new();
    private readonly Stack<IDisposable> _sizeResources = new();
    private ID3D11Texture2D _color = null!;
    private ID3D11Texture2D? _resolved;
    private ID3D11ShaderResourceView _colorView = null!, _depthView = null!;
    private ID3D11Texture2D _postColor = null!;
    private ID3D11RenderTargetView _postTarget = null!;
    private ID3D11RenderTargetView _target = null!;
    private ID3D11DepthStencilView _depth = null!;
    private int _width, _height;
    private bool _disposed;

    private readonly record struct DrawCommand(GpuMesh Mesh, IndexSet Geometry, ObjectData Data,
        ID3D11ShaderResourceView? Albedo, ID3D11ShaderResourceView? Normal, ID3D11ShaderResourceView? Orm);
    private readonly List<DrawCommand> _draws = new(), _water = new();
    private readonly Dictionary<Mesh, GpuMesh> _uploaded = new();
    private readonly List<Mesh> _unused = new();
    private int _frameNumber;

    public string DeviceName { get; }
    public int TriangleCount { get; private set; }
    public int VisibleTriangleCount { get; private set; }
    public uint Samples { get; }
    public bool IsSoftware { get; }

    public Renderer() : this(false) { }

    /// <param name="forceSoftware">Use the Windows WARP rasterizer, for testing or driver troubleshooting.</param>
    public Renderer(bool forceSoftware)
    {
        try
        {
            FeatureLevel[] levels = [FeatureLevel.Level_11_0];
            var flags = DeviceCreationFlags.BgraSupport;
            if (forceSoftware || D3D11.D3D11CreateDevice(null, DriverType.Hardware, flags, levels,
                    out _device!, out _context!).Failure)
            {
                D3D11.D3D11CreateDevice(null, DriverType.Warp, flags, levels,
                    out _device!, out _context!).CheckError();
                IsSoftware = true;
            }
            _resources.Push(_device);
            _resources.Push(_context);
            using var dxgi = _device.QueryInterface<IDXGIDevice>();
            using var adapter = dxgi.GetAdapter();
            DeviceName = IsSoftware ? "Microsoft WARP" : adapter.Description.Description.TrimEnd('\0', ' ');
            Samples = !IsSoftware && _device.CheckMultisampleQualityLevels(ColorFormat, 4) > 0
                && _device.CheckMultisampleQualityLevels(DepthFormat, 4) > 0 ? 4u : 1u;

            var assembly = typeof(Renderer).Assembly;
            string name = assembly.GetManifestResourceNames().Single(s => s.EndsWith(".Scene.hlsl", StringComparison.Ordinal));
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            string source = $"#define SAMPLES {Samples}\n" + reader.ReadToEnd();
            ReadOnlyMemory<byte> Compile(string entry, string profile) =>
                Compiler.Compile(source, entry, name, profile, ShaderFlags.OptimizationLevel3);
            var vertexCode = Compile("VSMain", "vs_5_0");
            _mainVS = Own(_device.CreateVertexShader(vertexCode.Span));
            _batchVS = Own(_device.CreateVertexShader(Compile("VSBatch", "vs_5_0").Span));
            _mainPS = Own(_device.CreatePixelShader(Compile("PSMain", "ps_5_0").Span));
            _shadowVS = Own(_device.CreateVertexShader(Compile("VSShadow", "vs_5_0").Span));
            _farShadowVS = Own(_device.CreateVertexShader(Compile("VSFarShadow", "vs_5_0").Span));
            _skyVS = Own(_device.CreateVertexShader(Compile("VSSky", "vs_5_0").Span));
            _skyPS = Own(_device.CreatePixelShader(Compile("PSSky", "ps_5_0").Span));
            _postPS = Own(_device.CreatePixelShader(Compile("PSPost", "ps_5_0").Span));

            _layout = Own(_device.CreateInputLayout([
                new("POSITION", 0, Format.R32G32B32_Float, 0, 0),
                new("NORMAL",   0, Format.R32G32B32_Float, 12, 0),
                new("COLOR",    0, Format.R32G32B32A32_Float, 24, 0),
                new("TEXCOORD", 0, Format.R32G32_Float, 40, 0)
            ], vertexCode.Span));
            _frameBuffer = Own(_device.CreateBuffer((uint)Unsafe.SizeOf<FrameData>(), BindFlags.ConstantBuffer));
            _objectBuffer = Own(_device.CreateBuffer((uint)Unsafe.SizeOf<ObjectData>(), BindFlags.ConstantBuffer));
            _instanceBuffer = Own(_device.CreateBuffer((uint)Unsafe.SizeOf<Pose>() * BatchSize,
                BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write));
            _context.VSSetConstantBuffer(2, _instanceBuffer);
            _context.VSSetConstantBuffer(0, _frameBuffer);
            _context.PSSetConstantBuffer(0, _frameBuffer);
            _context.VSSetConstantBuffer(1, _objectBuffer);
            _context.PSSetConstantBuffer(1, _objectBuffer);
            _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            _normalDepth = Own(_device.CreateDepthStencilState(new DepthStencilDescription(true, DepthWriteMask.All, ComparisonFunction.Less)));
            _skyDepth = Own(_device.CreateDepthStencilState(new DepthStencilDescription(true, DepthWriteMask.Zero, ComparisonFunction.LessEqual)));
            _solid = Own(_device.CreateRasterizerState(new RasterizerDescription(CullMode.None, FillMode.Solid) { MultisampleEnable = Samples > 1 }));
            _wireframe = Own(_device.CreateRasterizerState(new RasterizerDescription(CullMode.None, FillMode.Wireframe) { MultisampleEnable = Samples > 1 }));
            _shadowRasterizer = Own(_device.CreateRasterizerState(new RasterizerDescription(CullMode.None, FillMode.Solid)
            {
                SlopeScaledDepthBias = 1.25f,
                DepthBias = 96,
                DepthBiasClamp = 0.00065f
            }));

            _near = new(this, ShadowSize);
            _far = new(this, FarShadowSize);
            _shadowSampler = Own(_device.CreateSamplerState(new SamplerDescription(Filter.ComparisonMinMagLinearMipPoint,
                TextureAddressMode.Border, comparisonFunc: ComparisonFunction.LessEqual)
            {
                BorderColor = new Color4(1f, 1f, 1f, 1f)
            }));
            _context.PSSetSampler(0, _shadowSampler);
            _white = Own(UploadTexture(_device, _context, [255, 255, 255, 255], 1, 1));
            _context.PSSetSampler(1, Own(_device.CreateSamplerState(
                new SamplerDescription(Filter.MinMagMipLinear, TextureAddressMode.Wrap))));
            _context.PSSetSampler(2, Own(_device.CreateSamplerState(
                new SamplerDescription(Filter.MinMagMipLinear, TextureAddressMode.Clamp))));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private T Own<T>(T resource, bool sizeDependent = false) where T : IDisposable
    {
        (sizeDependent ? _sizeResources : _resources).Push(resource);
        return resource;
    }

    private void Resize(int width, int height)
    {
        if (width <= 0 || width > 16384 || height <= 0 || height > 16384)
            throw new ArgumentOutOfRangeException(nameof(width), "Invalid D3D11 viewport dimensions.");
        DiscardPending();
        _width = _height = 0;
        _context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>());
        while (_sizeResources.TryPop(out var previous)) previous.Dispose();
        uint w = (uint)width, h = (uint)height;
        _color = Own(_device.CreateTexture2D(new Texture2DDescription(ColorFormat, w, h, mipLevels: 1,
            bindFlags: BindFlags.RenderTarget | BindFlags.ShaderResource, sampleCount: Samples)), true);
        _target = Own(_device.CreateRenderTargetView(_color), true);
        using var depthBuffer = _device.CreateTexture2D(new Texture2DDescription(Format.R32_Typeless, w, h, mipLevels: 1,
            bindFlags: BindFlags.DepthStencil | BindFlags.ShaderResource, sampleCount: Samples));
        var dsvType = Samples == 1 ? DepthStencilViewDimension.Texture2D : DepthStencilViewDimension.Texture2DMultisampled;
        var srvType = Samples == 1 ? ShaderResourceViewDimension.Texture2D : ShaderResourceViewDimension.Texture2DMultisampled;
        _depth = Own(_device.CreateDepthStencilView(depthBuffer,
            new DepthStencilViewDescription(dsvType, DepthFormat)), true);
        _depthView = Own(_device.CreateShaderResourceView(depthBuffer,
            new ShaderResourceViewDescription(srvType, Format.R32_Float, mipLevels: 1)), true);
        _resolved = Samples == 1 ? null : Own(_device.CreateTexture2D(new Texture2DDescription(ColorFormat,
            w, h, mipLevels: 1, bindFlags: BindFlags.ShaderResource)), true);
        _colorView = Own(_device.CreateShaderResourceView(_resolved ?? _color), true);
        _postColor = Own(_device.CreateTexture2D(new Texture2DDescription(ColorFormat,
            w, h, mipLevels: 1, bindFlags: BindFlags.RenderTarget)), true);
        _postTarget = Own(_device.CreateRenderTargetView(_postColor), true);
        Array.Clear(_staging);
        _pixels = [];
        _width = width;
        _height = height;
    }

    private static ID3D11ShaderResourceView UploadTexture(ID3D11Device device, ID3D11DeviceContext context,
        byte[] pixels, int width, int height)
    {
        if (width < 1 || height < 1 || width > 16384 || height > 16384 || pixels.Length != width * height * 4)
            throw new InvalidDataException("Base color data must be packed BGRA8 pixels.");
        using var texture = device.CreateTexture2D(new Texture2DDescription(ColorFormat, (uint)width, (uint)height,
            bindFlags: BindFlags.ShaderResource | BindFlags.RenderTarget, miscFlags: ResourceOptionFlags.GenerateMips));
        context.UpdateSubresource(pixels, texture, rowPitch: (uint)width * 4);
        var view = device.CreateShaderResourceView(texture);
        context.GenerateMips(view);
        return view;
    }

    private sealed partial class GpuMesh : IDisposable
    {
        public readonly ID3D11Buffer Vertices, Indices;
        public readonly ID3D11ShaderResourceView? BaseColor;
        public readonly Vector3 Center, Extents;
        public readonly float LampRadius;
        public readonly uint IndexCount;
        public int LastUsed;

        public GpuMesh(ID3D11Device device, ID3D11DeviceContext context, Mesh mesh)
        {
            Vertices = device.CreateBuffer(mesh.Vertices, BindFlags.VertexBuffer, ResourceUsage.Immutable);
            try
            {
                Indices = device.CreateBuffer(mesh.Indices, BindFlags.IndexBuffer, ResourceUsage.Immutable);
                if (mesh.BaseColorBgra is { } color)
                    BaseColor = UploadTexture(device, context, color, mesh.TextureWidth, mesh.TextureHeight);
            }
            catch { Vertices.Dispose(); Indices?.Dispose(); throw; }
            IndexCount = (uint)mesh.Indices.Length;
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            foreach (var vertex in mesh.Vertices)
            {
                min = Vector3.Min(min, vertex.Position);
                max = Vector3.Max(max, vertex.Position);
            }
            Center = (min + max) * .5f;
            Extents = (max - min) * .5f;
            if (mesh.Material.Kind == 6)
                LampRadius = Math.Clamp(max.Y - min.Y + 1.4f, .1f, 3);
        }

        public void Dispose()
        {
            Vertices.Dispose(); Indices.Dispose(); BaseColor?.Dispose();
            ReleaseReduced();
        }
    }

    private void PrepareDraws(Scene scene, RenderFrame input, ref FrameData frame)
    {
        _frameNumber++;
        _draws.Clear();
        _water.Clear();
        _near.Draws.Clear();
        _far.Draws.Clear();
        BeginLighting(scene, input, ref frame);
        var camera = new Frustum(frame.ViewProjection);
        var sun = new Frustum(frame.LightViewProjection);
        var farSun = new Frustum(frame.FarLightViewProjection);
        VisibleTriangleCount = 0;
        int lamps = 0;
        TriangleCount = 0;
        foreach (var obj in scene.Objects)
        {
            if (!obj.ActiveInHierarchy) continue;
            LodGroupComponent? lod = null;
            foreach (var component in obj.Components)
            {
                if (!component.Enabled) continue;
                if (component is LocalLightComponent light) AddLight(obj.World, light, ref frame);
                if (component is LodGroupComponent group) lod = group;
            }
            if (obj.Meshes.Count == 0) continue;
            var world = obj.World;
            if (!Matrix4x4.Invert(world, out var inverse)) continue;
            var selected = IsSelected(obj);
            var data = new ObjectData
            {
                World = world,
                NormalMatrix = Matrix4x4.Transpose(inverse),
                ObjectFlags = new Vector4(selected ? 1 : 0, 0, 0, 0)
            };
            for (int index = 0; index < obj.Meshes.Count; ++index)
            {
                var mesh = obj.Meshes[index];
                if (mesh.Vertices.Length == 0 || mesh.Indices.Length < 3) continue;
                if (!_uploaded.TryGetValue(mesh, out var gpu))
                {
                    gpu = new GpuMesh(_device, _context, mesh);
                    _uploaded.Add(mesh, gpu);
                }
                gpu.LastUsed = _frameNumber;
                TriangleCount += mesh.Indices.Length / 3;
                var level = lod == null ? 0 : DetailLevel(lod, Vector3.Distance(input.CameraPosition,
                    Vector3.Transform(gpu.Center, world)));
                if (level < 0) continue;
                if (gpu.LampRadius > 0 && lamps < LightCount)
                    frame.Lights[lamps++] = new Vector4(Vector3.Transform(gpu.Center, world), gpu.LampRadius);
                // A mesh outside the view can still cast a shadow or illuminate visible surfaces.
                bool visible = camera.Intersects(gpu.Center, gpu.Extents, world);
                bool cast = frame.Flags.Y > 0 && mesh.Material.Kind is not (1 or 7);
                bool near = cast && sun.Intersects(gpu.Center, gpu.Extents, world);
                bool far = cast && frame.SceneFlags.W > 0 && farSun.Intersects(gpu.Center, gpu.Extents, world);
                if (!visible && !near && !far) continue;
                var geometry = gpu.Geometry(_device, mesh, level);
                var draw = MakeDraw(obj, index, gpu, geometry, data);
                if (near) _near.Draws.Add(draw);
                if (far) _far.Draws.Add(draw);
                if (!visible) continue;
                if (selected) frame.SceneFlags.Z = 1;
                VisibleTriangleCount += (int)(geometry.Count / 3);
                // Let depth reject costly water shading behind the opaque courtyard.
                (mesh.Material.Kind == 1 ? _water : _draws).Add(draw);
            }
        }
        _draws.AddRange(_water);
        foreach (var (mesh, gpu) in _uploaded)
        {
            if (gpu.LastUsed == _frameNumber) continue;
            gpu.Dispose();
            _unused.Add(mesh);
        }
        foreach (var mesh in _unused) _uploaded.Remove(mesh);
        _unused.Clear();
        EvictMaps();
    }

    private static Matrix4x4 SunViewProjection(Vector3 dir, RenderFrame frame, bool far = false)
    {
        // Track a region just ahead of the camera, in coarse cells to reuse the shadow
        // map while orbiting. Snap the light projection to whole texels between cells.
        float width = far ? 162 : 38, height = far ? 146 : 32;
        float cell = far ? 24 : 8, pixels = far ? FarShadowSize : ShadowSize;
        var backward = new Vector3(frame.View.M13, frame.View.M23, frame.View.M33);
        var aim = frame.CameraPosition - backward * (far ? 42 : 7);
        float Cell(float value) => MathF.Round(value / cell) * cell;
        var center = new Vector3(Cell(aim.X), Cell(aim.Y) + 4.5f, Cell(aim.Z));
        var up = Math.Abs(dir.Y) > 0.99f ? Vector3.UnitZ : Vector3.UnitY;
        var light = Matrix4x4.CreateLookAt(center + dir * (far ? 125 : 30), center, up);
        light.M41 = MathF.Round(light.M41 * pixels / width) * width / pixels;
        light.M42 = MathF.Round(light.M42 * pixels / height) * height / pixels;
        return light * Matrix4x4.CreateOrthographic(width, height, 0.1f, far ? 250 : 64);
    }

    private void Draw(in DrawCommand draw, int instances = 1)
    {
        _context.UpdateSubresource(draw.Data, _objectBuffer);
        _context.IASetVertexBuffer(0, draw.Mesh.Vertices, (uint)Unsafe.SizeOf<Vertex>());
        _context.IASetIndexBuffer(draw.Geometry.Buffer, Format.R32_UInt, 0);
        if (instances > 1) _context.DrawIndexedInstanced(draw.Geometry.Count, (uint)instances, 0, 0, 0);
        else _context.DrawIndexed(draw.Geometry.Count, 0, 0);
    }

    private void DrawShadowMap(ShadowCascade cascade, Matrix4x4 light, ID3D11VertexShader shader)
    {
        if (!cascade.Changed(light)) return;
        ShadowMapUpdates++;
        _context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>(), cascade.Depth);
        _context.ClearDepthStencilView(cascade.Depth, DepthStencilClearFlags.Depth, 1, 0);
        _context.RSSetViewport(0, 0, cascade.Size, cascade.Size);
        _context.RSSetState(_shadowRasterizer);
        _context.VSSetShader(shader);
        _context.PSSetShader(null);
        foreach (var draw in cascade.Draws) Draw(draw);
    }

    private ID3D11Texture2D DrawScene(Scene scene, RenderFrame frame)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_width == 0 || _width != frame.Width || _height != frame.Height) Resize(frame.Width, frame.Height);
        var vp = frame.View * frame.Projection;
        if (!Matrix4x4.Invert(vp, out var inverse)) throw new ArgumentException("Singular view-projection matrix.");
        var sun = frame.SunDirection.LengthSquared() > 1e-8f ? Vector3.Normalize(frame.SunDirection) : Vector3.UnitY;
        var constants = new FrameData
        {
            ViewProjection = vp,
            InverseViewProjection = inverse,
            LightViewProjection = SunViewProjection(sun, frame),
            CameraTime = new Vector4(frame.CameraPosition, frame.Time),
            SunIntensity = new Vector4(sun, frame.SunIntensity),
            Flags = new Vector4(1f / ShadowSize, frame.Shadows ? 1 : 0, frame.Grid ? 1 : 0, (float)_width / _height)
        };
        PrepareDraws(scene, frame, ref constants);
        _context.UpdateSubresource(constants, _frameBuffer);
        _context.IASetInputLayout(_layout);
        _context.OMSetDepthStencilState(_normalDepth);
        if (frame.Shadows)
        {
            DrawShadowMap(_near, constants.LightViewProjection, _shadowVS);
            if (constants.SceneFlags.W > 0) DrawShadowMap(_far, constants.FarLightViewProjection, _farShadowVS);
        }

        _context.OMSetRenderTargets(_target, _depth);
        _context.ClearDepthStencilView(_depth, DepthStencilClearFlags.Depth, 1, 0);
        _context.RSSetViewport(0, 0, _width, _height);
        _context.RSSetState(frame.Wireframe ? _wireframe : _solid);
        _context.VSSetShader(_mainVS);
        _context.PSSetShader(_mainPS);
        _context.PSSetShaderResource(0, _near.Resource);
        _context.PSSetShaderResource(6, _panorama ?? _white);
        _context.PSSetShaderResource(7, _far.Resource);
        DrawBatches();

        // Draw the background last with depth=1, so opaque geometry occludes the expensive sky shader.
        _context.RSSetState(_solid);
        _context.OMSetDepthStencilState(_skyDepth);
        _context.IASetInputLayout(null);
        _context.VSSetShader(_skyVS);
        _context.PSSetShader(_skyPS);
        _context.Draw(3, 0);
        for (uint i = 0; i <= 7; i++) _context.PSSetShaderResource(i, null!);
        _context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>());
        if (_resolved != null) _context.ResolveSubresource(_resolved, 0, _color, 0, ColorFormat);
        if (frame.Wireframe && constants.SceneFlags.Z == 0) return _resolved ?? _color;

        // Reuse the fullscreen vertex shader. Depth is now read-only, sampled by the post effect.
        _context.OMSetRenderTargets(_postTarget);
        _context.PSSetShaderResource(2, _colorView);
        _context.PSSetShaderResource(3, _depthView);
        _context.PSSetShader(_postPS);
        _context.Draw(3, 0);
        _context.PSSetShaderResource(2, null!);
        _context.PSSetShaderResource(3, null!);
        _context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>());
        return _postColor;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DiscardPending();
        _context?.ClearState();
        foreach (var mesh in _uploaded.Values) mesh.Dispose();
        _uploaded.Clear();
        foreach (var map in _maps.Values) map.View.Dispose();
        _maps.Clear();
        while (_sizeResources.TryPop(out var item)) item.Dispose();
        while (_resources.TryPop(out var item)) item.Dispose();
    }
}
