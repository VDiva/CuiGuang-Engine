using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CuiGuang.Core;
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
    private readonly uint ShadowSize = 2048;
    private readonly RenderProfile profile;
    public TextureMap? PlanarReflection { get; set; }
    private readonly uint FarShadowSize = 1024;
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
    private readonly ID3D11VertexShader _shadowBatchVS, _farShadowBatchVS;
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
        ID3D11ShaderResourceView? Albedo, ID3D11ShaderResourceView? Normal, ID3D11ShaderResourceView? Orm,
        int Revision = 0);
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
    public Renderer(bool forceSoftware) : this(forceSoftware, RenderProfile.Standard) { }

    public Renderer(bool forceSoftware, RenderProfile profile)
    {
        this.profile = profile;
        if (profile is RenderProfile.GoldenHour or RenderProfile.Moonlight) { ShadowSize = 4096; FarShadowSize = 2048; }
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

            ReadOnlyMemory<byte> Code(string entry) => ShaderLibrary.Get("Scene",entry,profile,Samples);
            var vertexCode = Code("VSMain");
            _mainVS = Own(_device.CreateVertexShader(vertexCode.Span));
            _batchVS = Own(_device.CreateVertexShader(Code("VSBatch").Span));
            _mainPS = Own(_device.CreatePixelShader(Code("PSMain").Span));
            _shadowVS = Own(_device.CreateVertexShader(Code("VSShadow").Span));
            _farShadowVS = Own(_device.CreateVertexShader(Code("VSFarShadow").Span));
            _shadowBatchVS = Own(_device.CreateVertexShader(Code("VSShadowBatch").Span));
            _farShadowBatchVS = Own(_device.CreateVertexShader(Code("VSFarShadowBatch").Span));
            _skyVS = Own(_device.CreateVertexShader(Code("VSSky").Span));
            _skyPS = Own(_device.CreatePixelShader(Code("PSSky").Span));
            _postPS = Own(_device.CreatePixelShader(Code("PSPost").Span));
            if (Samples > 1) _depthPS = Own(_device.CreatePixelShader(Code("PSDepth").Span));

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
        ResizePostDepth(w, h);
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
        public Vector3 Center, Extents;
        public float LampRadius;
        public readonly uint IndexCount;
        public int LastUsed;

        public GpuMesh(ID3D11Device device, ID3D11DeviceContext context, Mesh mesh, bool animated = false)
        {
            Vertices = animated
                ? device.CreateBuffer(checked((uint)mesh.VertexCount * (uint)Unsafe.SizeOf<Vertex>()),
                    BindFlags.VertexBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write)
                : device.CreateBuffer(mesh.Vertices, BindFlags.VertexBuffer, ResourceUsage.Immutable);
            try
            {
                Indices = device.CreateBuffer(mesh.Indices, BindFlags.IndexBuffer, ResourceUsage.Immutable);
                if (mesh.BaseColorBgra is { } color)
                    BaseColor = UploadTexture(device, context, color, mesh.TextureWidth, mesh.TextureHeight);
                if (animated) StreamPose(context, mesh);
                else UpdateBounds(mesh);
            }
            catch { Vertices.Dispose(); Indices?.Dispose(); BaseColor?.Dispose(); throw; }
            IndexCount = (uint)mesh.Indices.Length;
        }

        private void UpdateBounds(Mesh mesh)
        {
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            foreach (var vertex in mesh.FrameVertices)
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
        _near.Begin();
        _far.Begin();
        BeginLighting(scene, input, ref frame);
        int previousCount = _itemCount;
        _itemCount = 0;
        VisibleTriangleCount = 0;
        uint passes = frame.Flags.Y == 0 ? 1u : frame.SceneFlags.W > 0 ? 7u : 3u;
        TriangleCount = 0;
        foreach (var obj in scene.Objects)
        {
            if (!obj.ActiveInHierarchy) continue;
            LodGroupComponent? lod = null;
            bool animated = false;
            foreach (var component in obj.Components)
            {
                if (!component.Enabled) continue;
                if (component is LocalLightComponent light) AddLight(obj.World, light, ref frame);
                if (component is LodGroupComponent group) lod = group;
                if (component is AnimatorComponent { Data.Length: > 0 }) animated = true;
            }
            if (obj.Meshes.Count == 0) continue;
            var world = obj.World;
            Matrix4x4 normal;
            // Reuse only for an exactly matching transform, regardless of scene/mesh ordering.
            if (_itemCount < previousCount && _bounds[_itemCount].World == world)
                normal = _items[_itemCount].Normal;
            else if (Matrix4x4.Invert(world, out var inverse)) normal = Matrix4x4.Transpose(inverse);
            else continue;
            var selected = IsSelected(obj);
            for (int index = 0; index < obj.Meshes.Count; ++index)
            {
                var mesh = obj.Meshes[index];
                if (mesh.VertexCount == 0 || mesh.Indices.Length < 3) continue;
                GpuMesh? gpu;
                if (animated) gpu = StreamMesh(obj, index, mesh);
                else if (!_uploaded.TryGetValue(mesh, out gpu))
                {
                    gpu = new GpuMesh(_device, _context, mesh);
                    _uploaded.Add(mesh, gpu);
                }
                gpu.LastUsed = _frameNumber;
                TriangleCount += mesh.Indices.Length / 3;
                QueueMesh(obj, index, gpu, selected, world, normal, lod, mesh.Material.Kind is 1 or 7 ? 1u : passes);
            }
        }
        if (_itemCount < previousCount) Array.Clear(_items, _itemCount, previousCount - _itemCount);
        CollectDraws(input, ref frame);
        foreach (var (mesh, gpu) in _uploaded)
        {
            if (gpu.LastUsed == _frameNumber) continue;
            gpu.Dispose();
            _unused.Add(mesh);
        }
        foreach (var mesh in _unused) _uploaded.Remove(mesh);
        _unused.Clear();
        EvictStreams();
        EvictMaps();
    }

    private Matrix4x4 SunViewProjection(Vector3 dir, RenderFrame frame, bool far = false)
    {
        // Track a region just ahead of the camera, in coarse cells to reuse the shadow
        // map while orbiting. Snap the light projection to whole texels between cells.
        float width = far ? 162 : 38, height = far ? 146 : 32;
        if (!far && profile == RenderProfile.Studio) { width = 19; height = 19; }
        float cell = far ? 24 : 8, pixels = far ? FarShadowSize : ShadowSize;
        var backward = new Vector3(frame.View.M13, frame.View.M23, frame.View.M33);
        var aim = frame.CameraPosition - backward * (far ? 42 : 7);
        float Cell(float value) => MathF.Round(value / cell) * cell;
        var center = new Vector3(Cell(aim.X), Cell(aim.Y) + 4.5f, Cell(aim.Z));
        if (!far && profile == RenderProfile.Studio) center = new Vector3(Cell(aim.X), Cell(aim.Y)+1, Cell(aim.Z));
        var up = Math.Abs(dir.Y) > 0.99f ? Vector3.UnitZ : Vector3.UnitY;
        var light = Matrix4x4.CreateLookAt(center + dir * (far ? 125 : 30), center, up);
        light.M41 = MathF.Round(light.M41 * pixels / width) * width / pixels;
        light.M42 = MathF.Round(light.M42 * pixels / height) * height / pixels;
        return light * Matrix4x4.CreateOrthographic(width, height, 0.1f, far ? 250 : 64);
    }

    private ID3D11Buffer? _boundVertices, _boundIndices;
    private void Draw(in DrawCommand draw, int instances = 1)
    {
        _context.UpdateSubresource(draw.Data, _objectBuffer);
        if (_boundVertices != draw.Mesh.Vertices)
            _context.IASetVertexBuffer(0, _boundVertices = draw.Mesh.Vertices, (uint)Unsafe.SizeOf<Vertex>());
        if (_boundIndices != draw.Geometry.Buffer)
            _context.IASetIndexBuffer(_boundIndices = draw.Geometry.Buffer, Format.R32_UInt, 0);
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
        DrawShadowBatches(cascade.Draws, shader, cascade == _near ? _shadowBatchVS : _farShadowBatchVS);
    }

    private ID3D11Texture2D DrawScene(Scene scene, RenderFrame frame, bool uiDepth = false)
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
        ShadowDrawCalls = 0;
        _boundVertices = _boundIndices = null;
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
        if (profile != RenderProfile.Standard) _context.PSSetShaderResource(8, MapTexture(PlanarReflection)!);
        DrawBatches();
        if (profile != RenderProfile.Standard) _context.PSSetShaderResource(8, null!);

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
        // Projected UI also samples the resolved depth on wireframe frames that skip PSPost.
        if (uiDepth || frame.Time >= -5 && !frame.Wireframe) PreparePostDepth();
        if (frame.Wireframe && constants.SceneFlags.Z == 0)
        {
            if (uiDepth && _depthPS != null) _context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>());
            return _resolved ?? _color;
        }
        _context.OMSetRenderTargets(_postTarget);
        _context.PSSetShaderResource(2, _colorView);
        _context.PSSetShaderResource(3, _postDepthView);
        if (profile != RenderProfile.Standard) _context.PSSetShaderResource(0, _near.Resource);
        _context.PSSetShader(_postPS);
        _context.Draw(3, 0);
        if (profile != RenderProfile.Standard) _context.PSSetShaderResource(0, null!);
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
        foreach (var mesh in _streams.Values) mesh.Dispose();
        _streams.Clear();
        foreach (var map in _maps.Values) map.View.Dispose();
        _maps.Clear();
        while (_sizeResources.TryPop(out var item)) item.Dispose();
        while (_resources.TryPop(out var item)) item.Dispose();
    }
}
