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
/// D3D11 scene renderer. All calls must come from the rendering thread.
/// GPU objects are retained until their owner, mesh or viewport is replaced.
/// </summary>
public sealed partial class Renderer : IDisposable
{
    private readonly uint ShadowSize = 2048;
    private readonly RenderProfile profile;
    public TextureMap? PlanarReflection { get; set; }
    private readonly uint FarShadowSize = 1024;
    private const Format ColorFormat = Format.B8G8R8A8_UNorm;
    private const Format SceneColorFormat = Format.R16G16B16A16_Float;
    private const Format ToonMaskFormat = Format.R8G8B8A8_UNorm;
    private Format _maskFormat = Format.R8G8_UNorm;
    private const Format DepthFormat = Format.D32_Float;
    private const int LightCount = 6;
    private const int ResourceEvictionFrames = 90;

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
        public Vector4 EyeAxis, SceneFlags, Sky, Fog, Effects, Grade, Lens, SunColor;
        public LocalLightArray LocalLights;
        public LocalShadowMatrices LocalShadows;
        public Vector4 Background, WaterMirror, Weather, Atmosphere;
        public Vector4 TileScale;
        public TileMasks TileLights;
        public Vector4 PipelineStyle, ViewMode, MaterialOptions, Shot;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectData
    {
        public Matrix4x4 World, NormalMatrix;
        public Vector4 Tint, Material, ObjectFlags, Uv, RenderFlags, Grain, Transmission, Swell, Contact, OuterContact;
        public Vector4 BakeOrigin, BakeScale, ProbeAmbient;
        public Vector4 Toon, Shade, DeepShade;
        public Vector4 Motion, Glow;
        public LayerData Layer;
        public Vector4 UvFlags;
        public uint InstanceOffset;
        public Vector3 Padding;
    }

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly SdfFontCache _textFonts;
    private readonly ID3D11VertexShader _mainVS, _shadowVS, _farShadowVS, _skyVS, _batchVS;
    private readonly ID3D11VertexShader _shadowBatchVS, _farShadowBatchVS;
    private readonly ID3D11VertexShader _skinVS, _skinShadowVS, _skinFarShadowVS;
    private readonly ID3D11PixelShader _mainPS, _shadowMaskPS, _reflectorPS, _skyPS, _postPS;
    private ID3D11PixelShader? _singlePostPS, _litPostPS;
    private readonly ID3D11VertexShader _weatherVS, _sprayVS;
    private readonly ID3D11PixelShader _weatherPS, _sprayPS;
    private readonly ID3D11InputLayout _layout;
    private readonly ID3D11Buffer _frameBuffer, _objectBuffer;
    private readonly ID3D11DepthStencilState _normalDepth, _skyDepth, _transparentDepth;
    private readonly ID3D11BlendState _alphaBlend;
    private readonly ID3D11RasterizerState _solid, _doubleSided, _wireframe, _shadowRasterizer;
    private ShadowCascade _near, _farDepth, _far;
    private ShadowCascade? _farReflective;
    private readonly ID3D11SamplerState _shadowSampler, _wrapSampler, _clampSampler;
    private readonly ID3D11ShaderResourceView _white;

    private readonly Stack<IDisposable> _resources = new();
    private readonly Stack<IDisposable> _sizeResources = new();
    private readonly ID3D11RenderTargetView[] _sceneTargets = new ID3D11RenderTargetView[2];
    private ID3D11Texture2D _color = null!, _mask = null!;
    private ID3D11Texture2D? _resolved, _resolvedMask;
    private ID3D11ShaderResourceView _colorView = null!, _maskView = null!, _depthView = null!;
    private ID3D11Texture2D _postColor = null!;
    private ID3D11RenderTargetView _postTarget = null!;
    private ID3D11RenderTargetView _target = null!, _maskTarget = null!;
    private ID3D11Texture2D _depthBuffer = null!;
    private ID3D11DepthStencilView _depth = null!;
    private ID3D11Texture2D? _cachedTarget;
    private ID3D11RenderTargetView? _cachedTargetRtv;
    private int _width, _height;
    private bool _disposed;

    private readonly record struct DrawCommand(GpuMesh Mesh, IndexSet Geometry, ObjectData Data,
        ID3D11ShaderResourceView? Albedo, ID3D11ShaderResourceView? Normal, ID3D11ShaderResourceView? Orm,
        int Revision = 0, float Depth = 0, bool DoubleSided = false, int SortingOrder = 0,
        ID3D11ShaderResourceView? Disturbance = null, ID3D11ShaderResourceView? NearShore = null,
        ID3D11ShaderResourceView? Lightmap = null,
        ID3D11ShaderResourceView? EmissionMap = null, Vector2[]? SecondaryUV = null,
        ID3D11ShaderResourceView? HeightMap = null, ID3D11ShaderResourceView? DetailMap = null,
        SurfaceShaderProgram? Graph = null, ID3D11ShaderResourceView? CoatNormal = null,
        ID3D11ShaderResourceView? CoatMask = null, SeaSettings Sea = default);
    private readonly List<DrawCommand> _draws = new(), _transparent = new();
    private readonly Dictionary<Mesh, GpuMesh> _uploaded = new();
    private readonly List<Mesh> _unused = new();
    private int _frameNumber;

    public string DeviceName { get; }
    public int TriangleCount { get; private set; }
    public int VisibleTriangleCount { get; private set; }
    /// <summary>Sample count of the current view. Performance settings take effect on the next draw.</summary>
    public uint Samples { get; private set; }
    public uint MaxSamples { get; }
    private RenderPerformance _performanceMode;
    public bool IsSoftware { get; }
    public bool DeviceLost { get; private set; }
    public int DeviceRemovedReason { get; private set; }
    /// <summary>Optional linear RGB override for directional sunlight.</summary>
    public Vector3? SunColor { get; set; }
    /// <summary>Use the dynamic vertex stream for an interactively edited mesh.</summary>
    public GameObject? StreamedModel { get; set; }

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
            // Drivers without video support should still render the scene in hardware.
            if (!forceSoftware && D3D11.D3D11CreateDevice(null, DriverType.Hardware,
                    flags | DeviceCreationFlags.VideoSupport, levels, out _device!, out _context!).Success)
                _videoSupport = true;
            else if (forceSoftware || D3D11.D3D11CreateDevice(null, DriverType.Hardware, flags, levels,
                         out _device!, out _context!).Failure)
            {
                D3D11.D3D11CreateDevice(null, DriverType.Warp, flags, levels,
                    out _device!, out _context!).CheckError();
                IsSoftware = true;
            }
            _resources.Push(_device);
            _resources.Push(_context);
            // Register canvas measurement before the first view (including WPF previews).
            _textFonts = Own(new SdfFontCache());
            using var dxgi = _device.QueryInterface<IDXGIDevice>();
            using var adapter = dxgi.GetAdapter();
            DeviceName = IsSoftware ? "Microsoft WARP" : adapter.Description.Description.TrimEnd('\0', ' ');
            MaxSamples = Samples = !IsSoftware && _device.CheckMultisampleQualityLevels(SceneColorFormat, 4) > 0
                && _device.CheckMultisampleQualityLevels(_maskFormat, 4) > 0
                && _device.CheckMultisampleQualityLevels(ToonMaskFormat, 4) > 0
                && _device.CheckMultisampleQualityLevels(DepthFormat, 4) > 0 ? 4u : 1u;

            ReadOnlyMemory<byte> Code(string entry) => ShaderLibrary.Get("Scene",entry,profile,Samples);
            var vertexCode = Code("VSMain");
            _mainVS = Own(_device.CreateVertexShader(vertexCode.Span));
            _batchVS = Own(_device.CreateVertexShader(Code("VSBatch").Span));
            _mainPS = Own(_device.CreatePixelShader(Code("PSMain").Span));
            baseStats = ShaderStats(Code("PSMain").Span);
            _shadowMaskPS = Own(_device.CreatePixelShader(Code("PSShadowMask").Span));
            _reflectorPS = Own(_device.CreatePixelShader(Code("PSReflector").Span));
            _shadowVS = Own(_device.CreateVertexShader(Code("VSShadow").Span));
            _farShadowVS = Own(_device.CreateVertexShader(Code("VSFarShadow").Span));
            _shadowBatchVS = Own(_device.CreateVertexShader(Code("VSShadowBatch").Span));
            _farShadowBatchVS = Own(_device.CreateVertexShader(Code("VSFarShadowBatch").Span));
            _skinVS = Own(_device.CreateVertexShader(Code("VSSkin").Span));
            _skinShadowVS = Own(_device.CreateVertexShader(Code("VSSkinShadow").Span));
            _skinFarShadowVS = Own(_device.CreateVertexShader(Code("VSSkinFarShadow").Span));
            _skyVS = Own(_device.CreateVertexShader(Code("VSSky").Span));
            _skyPS = Own(_device.CreatePixelShader(Code("PSSky").Span));
            _postPS = Own(_device.CreatePixelShader(Code("PSPost").Span));
            _weatherVS = Own(_device.CreateVertexShader(Code("VSWeather").Span));
            _weatherPS = Own(_device.CreatePixelShader(Code("PSWeather").Span));
            _sprayVS = Own(_device.CreateVertexShader(Code("VSSpray").Span));
            _sprayPS = Own(_device.CreatePixelShader(Code("PSSpray").Span));
            _impactVS = Own(_device.CreateVertexShader(Code("VSImpact").Span));
            _impactPS = Own(_device.CreatePixelShader(Code("PSImpact").Span));
            if (Samples > 1) _depthPS = Own(_device.CreatePixelShader(Code("PSDepth").Span));

            _layout = Own(_device.CreateInputLayout([
                new("POSITION", 0, Format.R32G32B32_Float, 0, 0),
                new("NORMAL",   0, Format.R32G32B32_Float, 12, 0),
                new("COLOR",    0, Format.R32G32B32A32_Float, 24, 0),
                new("TEXCOORD", 0, Format.R32G32_Float, 40, 0)
            ], vertexCode.Span));
            _frameBuffer = Own(_device.CreateBuffer((uint)Unsafe.SizeOf<FrameData>(), BindFlags.ConstantBuffer));
            _objectBuffer = Own(_device.CreateBuffer((uint)Unsafe.SizeOf<ObjectData>(), BindFlags.ConstantBuffer));
            _instanceBuffer = Own(_device.CreateBuffer(new BufferDescription(
                (uint)(Unsafe.SizeOf<Pose>() * BatchSize), BindFlags.ShaderResource,
                ResourceUsage.Dynamic, CpuAccessFlags.Write, ResourceOptionFlags.BufferStructured,
                (uint)Unsafe.SizeOf<Pose>())));
            _instanceView = Own(_device.CreateShaderResourceView(_instanceBuffer, new ShaderResourceViewDescription
            {
                Format = Format.Unknown,
                ViewDimension = ShaderResourceViewDimension.Buffer,
                Buffer = new BufferShaderResourceView { FirstElement = 0, NumElements = BatchSize }
            }));
            _normalDepth = Own(_device.CreateDepthStencilState(new DepthStencilDescription(true, DepthWriteMask.All, ComparisonFunction.Less)));
            _skyDepth = Own(_device.CreateDepthStencilState(new DepthStencilDescription(true, DepthWriteMask.Zero, ComparisonFunction.LessEqual)));
            _transparentDepth = Own(_device.CreateDepthStencilState(new DepthStencilDescription(true, DepthWriteMask.Zero, ComparisonFunction.Less)));
            var blendDesc = new BlendDescription(Blend.SourceAlpha, Blend.InverseSourceAlpha, Blend.One, Blend.InverseSourceAlpha)
            {
                IndependentBlendEnable = true
            };
            blendDesc.RenderTarget[1] = new RenderTargetBlendDescription
            {
                BlendEnable = true,
                SourceBlend = Blend.One,
                DestinationBlend = Blend.One,
                BlendOperation = BlendOperation.Max,
                SourceBlendAlpha = Blend.One,
                DestinationBlendAlpha = Blend.One,
                BlendOperationAlpha = BlendOperation.Max,
                RenderTargetWriteMask = ColorWriteEnable.All
            };
            _alphaBlend = Own(_device.CreateBlendState(blendDesc));
            _solid = Own(_device.CreateRasterizerState(new RasterizerDescription(CullMode.Back, FillMode.Solid)
            {
                FrontCounterClockwise = true,
                MultisampleEnable = Samples > 1
            }));
            _doubleSided = Own(_device.CreateRasterizerState(new RasterizerDescription(CullMode.None, FillMode.Solid)
            {
                FrontCounterClockwise = true,
                MultisampleEnable = Samples > 1
            }));
            _wireframe = Own(_device.CreateRasterizerState(new RasterizerDescription(CullMode.None, FillMode.Wireframe)
            {
                FrontCounterClockwise = true,
                MultisampleEnable = Samples > 1
            }));
            _shadowRasterizer = Own(_device.CreateRasterizerState(new RasterizerDescription(CullMode.None, FillMode.Solid)
            {
                FrontCounterClockwise = true,
                SlopeScaledDepthBias = 1.25f,
                DepthBias = 96,
                DepthBiasClamp = 0.00065f
            }));

            _near = new(this, ShadowSize);
            _far = _farDepth = new(this, FarShadowSize);
            _shadowSampler = Own(_device.CreateSamplerState(new SamplerDescription(Filter.ComparisonMinMagLinearMipPoint,
                TextureAddressMode.Border, comparisonFunc: ComparisonFunction.LessEqual)
            {
                BorderColor = new Color4(1f, 1f, 1f, 1f)
            }));
            _white = Own(UploadTexture(_device, _context, [255, 255, 255, 255], 1, 1));
            _wrapSampler = Own(_device.CreateSamplerState(
                new SamplerDescription(Filter.MinMagMipLinear, TextureAddressMode.Wrap)));
            _clampSampler = Own(_device.CreateSamplerState(
                new SamplerDescription(Filter.MinMagMipLinear, TextureAddressMode.Clamp)));
            BindViewState();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    // Bindings which persist across frames on a dedicated context. Captures
    // also restore these when returning the immediate context to the main view.
    private void BindViewState()
    {
        _context.VSSetShaderResource(11, _instanceView);
        _context.VSSetConstantBuffer(0, _frameBuffer);
        _context.PSSetConstantBuffer(0, _frameBuffer);
        _context.VSSetConstantBuffer(1, _objectBuffer);
        _context.PSSetConstantBuffer(1, _objectBuffer);
        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.PSSetSampler(0, _shadowSampler);
        _context.PSSetSampler(1, _wrapSampler);
        _context.VSSetSampler(1, _wrapSampler);
        _context.PSSetSampler(2, _clampSampler);
        _context.VSSetSampler(2, _clampSampler);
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
        ReleaseDeferred();
        while (_sizeResources.TryPop(out var previous)) previous.Dispose();
        _cloudTarget = null;
        _cloudLayer = null;
        _cloudSunTarget = null;
        _cloudSunView = null;
        ResetPostTargets();
        ResetScale();
        ResetClusterDepth();
        _mirrorTarget = null;
        uint w = (uint)width, h = (uint)height;
        _color = Own(_device.CreateTexture2D(new Texture2DDescription(SceneColorFormat, w, h, mipLevels: 1,
            bindFlags: BindFlags.RenderTarget | BindFlags.ShaderResource, sampleCount: Samples)), true);
        _target = Own(_device.CreateRenderTargetView(_color), true);
        _mask = Own(_device.CreateTexture2D(new Texture2DDescription(_maskFormat, w, h, mipLevels: 1,
            bindFlags: BindFlags.RenderTarget | BindFlags.ShaderResource, sampleCount: Samples)), true);
        _maskTarget = Own(_device.CreateRenderTargetView(_mask), true);
        _sceneTargets[0] = _target;
        _sceneTargets[1] = _maskTarget;
        _depthBuffer = Own(_device.CreateTexture2D(new Texture2DDescription(Format.R32_Typeless, w, h, mipLevels: 1,
            bindFlags: BindFlags.DepthStencil | BindFlags.ShaderResource, sampleCount: Samples)), true);
        var dsvType = Samples == 1 ? DepthStencilViewDimension.Texture2D : DepthStencilViewDimension.Texture2DMultisampled;
        var srvType = Samples == 1 ? ShaderResourceViewDimension.Texture2D : ShaderResourceViewDimension.Texture2DMultisampled;
        _depth = Own(_device.CreateDepthStencilView(_depthBuffer,
            new DepthStencilViewDescription(dsvType, DepthFormat)), true);
        _waterDepth = Samples == 1 ? Own(_device.CreateDepthStencilView(_depthBuffer,
            new DepthStencilViewDescription(dsvType, DepthFormat) { Flags = DepthStencilViewFlags.ReadOnlyDepth }), true) : _depth;
        _waterCopy = null;
        _waterCopyView = null;
        _waveDepth = null;
        _waveDepthBuffer = null;
        _waveDepthView = null;
        _depthView = Own(_device.CreateShaderResourceView(_depthBuffer,
            new ShaderResourceViewDescription(srvType, Format.R32_Float, mipLevels: 1)), true);
        _resolved = Samples == 1 ? null : Own(_device.CreateTexture2D(new Texture2DDescription(SceneColorFormat,
            w, h, mipLevels: 1, bindFlags: BindFlags.ShaderResource | BindFlags.RenderTarget)), true);
        _colorView = Own(_device.CreateShaderResourceView(_resolved ?? _color), true);
        _resolvedMask = Samples == 1 ? null : Own(_device.CreateTexture2D(new Texture2DDescription(_maskFormat,
            w, h, mipLevels: 1, bindFlags: BindFlags.ShaderResource)), true);
        _maskView = Own(_device.CreateShaderResourceView(_resolvedMask ?? _mask), true);
        if (_captureOnly) CreateCaptureOutput(w, h);
        else
        {
            _postColor = Own(_device.CreateTexture2D(new Texture2DDescription(ColorFormat,
                w, h, mipLevels: 1, bindFlags: BindFlags.RenderTarget | BindFlags.ShaderResource)), true);
            _postTarget = Own(_device.CreateRenderTargetView(_postColor), true);
        }
        ResizePostDepth(w, h);
        Array.Clear(_staging);
        _pixels = [];
        _width = width;
        _height = height;
    }

    internal bool CheckDeviceLost(SharpGen.Runtime.Result result)
    {
        if (result != Vortice.DXGI.ResultCode.DeviceRemoved &&
            result != Vortice.DXGI.ResultCode.DeviceReset &&
            result != Vortice.DXGI.ResultCode.DeviceHung &&
            result != Vortice.DXGI.ResultCode.DriverInternalError)
            return false;
        DeviceLost = true;
        try { DeviceRemovedReason = _device.DeviceRemovedReason.Code; }
        catch { DeviceRemovedReason = result.Code; }
        if (DeviceRemovedReason == 0) DeviceRemovedReason = result.Code;
        return true;
    }

    internal ID3D11RenderTargetView AcquireRenderTargetView(ID3D11Texture2D image, out bool ownsView)
    {
        if (ReferenceEquals(image, _postColor))
        {
            ownsView = false;
            return _postTarget;
        }
        if (ReferenceEquals(image, _cachedTarget) && _cachedTargetRtv != null)
        {
            ownsView = false;
            return _cachedTargetRtv;
        }
        ownsView = true;
        return _device.CreateRenderTargetView(image);
    }

    internal static ulong HashBytes(ReadOnlySpan<byte> data)
    {
        ulong hash = 14695981039346656037UL;
        var words = MemoryMarshal.Cast<byte, ulong>(data);
        for (int i = 0; i < words.Length; i++)
        {
            hash ^= words[i];
            hash *= 1099511628211UL;
        }
        for (int i = words.Length * 8; i < data.Length; i++)
        {
            hash ^= data[i];
            hash *= 1099511628211UL;
        }
        return hash;
    }

    private sealed class CachedBaseColor(byte[] source, int width, int height, ulong hash, ID3D11ShaderResourceView view)
    {
        public readonly byte[] Source = source;
        public readonly int Width = width;
        public readonly int Height = height;
        public readonly ulong Hash = hash;
        public readonly ID3D11ShaderResourceView View = view;
        public int RefCount;
        public int LastUsed;
    }

    // Only retain the canonical array. A reimport may supply the same texels in a
    // new array every time or use one buffer for different texture dimensions.
    private readonly Dictionary<(byte[] Pixels, int Width, int Height), CachedBaseColor> _baseColorByRef = new();
    public int CachedBaseColorCount => _allBaseColors.Count;
    private readonly Dictionary<(int Width, int Height, int Length, ulong Hash), List<CachedBaseColor>> _baseColorByHash = new();
    private readonly List<CachedBaseColor> _allBaseColors = new();

    private CachedBaseColor AcquireBaseColor(byte[] pixels, int width, int height)
    {
        if (_baseColorByRef.TryGetValue((pixels, width, height), out var existing))
        {
            existing.RefCount++;
            existing.LastUsed = _frameNumber;
            return existing;
        }
        ulong hash = HashBytes(pixels);
        var key = (width, height, pixels.Length, hash);
        if (_baseColorByHash.TryGetValue(key, out var bucket))
        {
            foreach (var candidate in bucket)
            {
                if (candidate.Source.AsSpan().SequenceEqual(pixels))
                {
                    candidate.RefCount++;
                    candidate.LastUsed = _frameNumber;
                    return candidate;
                }
            }
        }
        var view = UploadTexture(_device, _context, pixels, width, height, srgb: true);
        var created = new CachedBaseColor(pixels, width, height, hash, view) { RefCount = 1, LastUsed = _frameNumber };
        _baseColorByRef[(pixels, width, height)] = created;
        if (bucket == null) _baseColorByHash[key] = bucket = new List<CachedBaseColor>(1);
        bucket.Add(created);
        _allBaseColors.Add(created);
        return created;
    }

    private void ReleaseBaseColor(CachedBaseColor? entry)
    {
        if (entry == null) return;
        if (entry.RefCount > 0) entry.RefCount--;
    }

    private void EvictBaseColors()
    {
        for (int i = _allBaseColors.Count - 1; i >= 0; i--)
        {
            var entry = _allBaseColors[i];
            if (entry.RefCount > 0 || _frameNumber - entry.LastUsed <= ResourceEvictionFrames) continue;
            entry.View.Dispose();
            _allBaseColors.RemoveAt(i);
            var key = (entry.Width, entry.Height, entry.Source.Length, entry.Hash);
            if (_baseColorByHash.TryGetValue(key, out var bucket))
            {
                bucket.Remove(entry);
                if (bucket.Count == 0) _baseColorByHash.Remove(key);
            }
            _baseColorByRef.Remove((entry.Source, entry.Width, entry.Height));
        }
    }

    private static ID3D11ShaderResourceView UploadTexture(ID3D11Device device, ID3D11DeviceContext context,
        byte[] pixels, int width, int height, bool srgb = false)
    {
        if (width < 1 || height < 1 || width > 16384 || height > 16384 || pixels.Length != width * height * 4)
            throw new InvalidDataException("Base color data must be packed BGRA8 pixels.");
        var format = srgb ? Format.B8G8R8A8_UNorm_SRgb : ColorFormat;
        using var texture = device.CreateTexture2D(new Texture2DDescription(format, (uint)width, (uint)height,
            bindFlags: BindFlags.ShaderResource | BindFlags.RenderTarget, miscFlags: ResourceOptionFlags.GenerateMips));
        context.UpdateSubresource(pixels, texture, rowPitch: (uint)width * 4);
        var view = device.CreateShaderResourceView(texture);
        context.GenerateMips(view);
        return view;
    }

    private sealed partial class GpuMesh : IDisposable
    {
        private readonly Renderer _owner;
        public ID3D11Buffer Vertices { get; private set; } = null!;
        public ID3D11Buffer Indices { get; private set; } = null!;
        public int LastConventionalUse;
        private CachedBaseColor? _baseColor;
        public ID3D11ShaderResourceView? BaseColor
        {
            get
            {
                if (_baseColor == null && Source.BaseColorBgra is { } pixels)
                    _baseColor = _owner.AcquireBaseColor(pixels, Source.TextureWidth, Source.TextureHeight);
                if (_baseColor != null) _baseColor.LastUsed = _owner._frameNumber;
                return _baseColor?.View;
            }
        }
        public Vector3 Center, Extents;
        public bool HasVertexAlpha;
        // A separate one-byte stream preserves the native vertex layout, UVs
        // and vertex alpha. Allocate it only on a shared face/body skin draw.
        public ID3D11ShaderResourceView? HeadWeights;
        public int HeadWeightBytes;
        Vector2[]? uvSource;
        ID3D11ShaderResourceView? uvView;
        public ID3D11ShaderResourceView SecondaryView(Vector2[] stream)
        {
            if (uvView!=null && ReferenceEquals(uvSource,stream)) return uvView;
            using var buffer=_owner._device.CreateBuffer(stream,BindFlags.ShaderResource,ResourceUsage.Immutable);
            var desc=View(stream.Length);
            desc.Format=Format.R32G32_Float;
            var next=_owner._device.CreateShaderResourceView(buffer,desc);
            uvView?.Dispose();
            uvSource=stream;
            return uvView=next;
        }
        public void PrepareHeadWeights(byte[] weights)
        {
            if (HeadWeights != null) return;
            using var buffer = _owner._device.CreateBuffer(weights, BindFlags.ShaderResource, ResourceUsage.Immutable);
            var desc = View(weights.Length);
            desc.Format = Format.R8_UNorm;
            HeadWeights = _owner._device.CreateShaderResourceView(buffer, desc);
            HeadWeightBytes = weights.Length;
        }
        public readonly uint IndexCount;
        public int LastUsed;

        public GpuMesh(Renderer owner, Mesh mesh, bool animated = false)
        {
            _owner = owner;
            Source = mesh;
            IndexCount = (uint)mesh.Indices.Length;
            if (animated) StagePose(mesh);
            else
            {
                HasVertexAlpha = Array.Exists(mesh.FrameVertices, v => v.Color.W < 1f);
                UpdateBounds(mesh);
            }
        }

        [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(Vertices), nameof(Indices))]
        private void UploadStatic(ID3D11Device device, Mesh mesh)
        {
            var vertices = device.CreateBuffer(mesh.Vertices, BindFlags.VertexBuffer, ResourceUsage.Immutable);
            try { Indices = device.CreateBuffer(mesh.Indices, BindFlags.IndexBuffer, ResourceUsage.Immutable); }
            catch { vertices.Dispose(); throw; }
            Vertices = vertices;
        }

        // A shared mesh may still be used conventionally by a different object.
        public void ReleaseGeometry()
        {
            uvView?.Dispose(); uvView=null; uvSource=null;
            HeadWeights?.Dispose();
            HeadWeights = null;
            HeadWeightBytes = 0;
            if (Skin != null)
            {
                Skin.Dispose();
                _owner.ReleaseBinding(Skin.Binding);
                Skin = null;
            }
            else
            {
                ReleaseReduced();
                Vertices?.Dispose();
                Indices?.Dispose();
            }
            Vertices = Indices = null!;
            if (Revision != 0) _pendingPose = true;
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
        }

        // Bounds stay cached for objects in the scene even when all views cull them.
        public void RetireInactive()
        {
            if (Indices != null && _owner._frameNumber - LastConventionalUse > ResourceEvictionFrames)
                ReleaseGeometry();
            if (_baseColor != null && _owner._frameNumber - _baseColor.LastUsed > ResourceEvictionFrames)
            {
                _owner.ReleaseBaseColor(_baseColor);
                _baseColor = null;
            }
        }

        public void Dispose()
        {
            ReleaseGeometry();
            _owner.ReleaseBaseColor(_baseColor);
            _baseColor = null;
            // A disabled auxiliary view may still reference its old draw list.
            Source = null!;
        }
    }

    private GpuMesh PrepareMesh(GameObject obj, int index, Mesh mesh, bool stream, bool paged = false)
    {
        GpuMesh? gpu;
        if (stream) gpu = StreamMesh(obj, index, mesh);
        else if (!_uploaded.TryGetValue(mesh, out gpu))
            _uploaded.Add(mesh, gpu = new GpuMesh(this, mesh));
        if (paged && gpu.Indices != null && _frameNumber - gpu.LastConventionalUse > 1) gpu.ReleaseGeometry();
        gpu.LastUsed = _frameNumber;
        return gpu;
    }

    /// <summary>Upload a batch of meshes and their materials on the render thread.
    /// Call after sampling the first pose, then pass the returned index to the next
    /// batch until it equals actor.Meshes.Count. Normal cache eviction still applies.</summary>
    public int Prewarm(GameObject actor, int firstMesh = 0, int maxMeshes = 4)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(actor);
        if ((uint)firstMesh > (uint)actor.Meshes.Count) throw new ArgumentOutOfRangeException(nameof(firstMesh));
        if (maxMeshes <= 0) throw new ArgumentOutOfRangeException(nameof(maxMeshes));
        bool animated = actor.Get<AnimatorComponent>() is { Data.Length: > 0 } || ReferenceEquals(actor, StreamedModel);
        int end = firstMesh + Math.Min(actor.Meshes.Count - firstMesh, maxMeshes);
        for (int i = firstMesh; i < end; i++)
        {
            var mesh = actor.Meshes[i];
            if (mesh.VertexCount == 0 || mesh.Indices.Length < 3) continue;
            var lod = actor.Get<LodGroupComponent>();
            var material = actor.MaterialSlots.GetValueOrDefault(i);
            bool paged = CanCluster(actor, mesh, lod, animated || mesh.IsDeformed, material, ResolveSurface(mesh.Material, material));
            if (paged) _ = VirtualGeometry.PrepareAsync(mesh);
            var gpu = PrepareMesh(actor, i, mesh, animated || mesh.Skin != null || mesh.IsDeformed, paged);
            _ = gpu.BaseColor;
            if (!paged) gpu.Geometry(0);
            if (!paged && lod != null)
            {
                gpu.Geometry(1);
                gpu.Geometry(2);
            }
            if (!actor.MaterialSlots.TryGetValue(i, out var slot)) continue;
            MapTexture(slot.Albedo, srgb: true);
            MapTexture(slot.Normal);
            MapTexture(slot.Orm);
            MapTexture(slot.EmissionMap);
        }
        return end;
    }

    private void PrepareDraws(Scene scene, RenderFrame input, RenderPipelineAsset asset, ref FrameData frame)
    {
        _frameNumber++;
        BeginTextureFrame(asset);
        _poseUploads = _instanceUploads = _localShadowTests = 0;
        _poseUploadBytes = 0;
        _radiantOwners.Clear();
        ActiveBounceLights = ActiveEmissionLights = 0;
        _surfaceTime = MathF.Max(0, input.Time);
        BeginClusterFrame();
        _meshOverlays.Clear();
        _transparent.Clear();
        // Empty scenes and disabled shadows must release the previous frame's
        // batch keys too, or a retired GPU mesh keeps the entire source rig alive.
        _heads.Clear();
        _shadowHeads.Clear();
        BeginLighting(scene, input, asset.Preset, ref frame);
        BeginLocalShadowQuality(asset.AdaptiveLocalShadows);
        SetShot(scene,input,asset,ref frame);
        if (BypassEffects.HasFlag(PostEffectBypass.ScreenReflections)) frame.Grade.W=0;
        if (BypassEffects.HasFlag(PostEffectBypass.DepthOfField)) frame.Lens.Y=0;
        if (BypassEffects.HasFlag(PostEffectBypass.Bloom)) frame.Effects.Y=0;
        PrepareAir(scene,input);
        PrepareFluids(scene,input);
        PrepareQuality(scene, input, asset, ref frame);
        bool lit = input.ViewMode == SceneViewMode.Lit;
        if (lit && asset.Weather) PrepareWeather(scene, input, ref frame);
        // Cel lighting uses the shadow depth, but never gathers diffuse bounce.
        // Retain the cascade resolution and filtering without writing unused reflectors.
        bool reflectors = frame.SunColor.W > 0 && asset.Preset != RenderPipelinePreset.Toon;
        uint passes = frame.Flags.Y == 0 ? 1u : frame.SceneFlags.W > 0 ? 7u : 3u;
        _pointSprites = input.Projection.M44 == 1 &&
            _frameCamera?.Get<PixelPerfectCameraComponent>() is { PointFiltering:true };
        var visibilityStart = StartMeasure();
        if (ReuseStaticItems(input, passes, reflectors, ref frame))
        {
            bool recollect = !staticViewReused && !TryPatchStaticView(asset, ref frame);
            if (recollect) BeginDrawCollection(asset, reflectors, frame);
            PrepareVisuals(scene, input, frame.ViewProjection, passes);
            QueueParticleLights(input);
            FinalizeLights(ref frame, lit && input.Shadows);
            if (recollect)
            {
                // Poses changed in an otherwise identical opaque queue. Cull
                // again and rebuild shadows, material groups and depth order.
                CollectDraws(scene, input, false, ref frame);
                staticSelection = frame.SceneFlags.Z;
                staticCandidateCount = shadowCandidates;
                if (_opaqueOrder.Count < 128 || _transparent.Count != 0) staticViewCount = 0;
            }
        }
        else
        {
            CollectScene(scene, input, asset, lit, passes, reflectors, ref frame);
            RememberStaticView(input, passes, reflectors, frame);
        }
        visibilityTicks = Math.Max(0, Elapsed(visibilityStart) - sortTicks - candidateTicks);
        RetireDrawResources();
    }

    private void BeginDrawCollection(RenderPipelineAsset asset, bool reflectors, in FrameData frame)
    {
        VisibleTriangleCount = 0;
        _draws.Clear();
        bool trackMotion = asset.PerformanceMode == RenderPerformance.High60 && profile == RenderProfile.Standard && !_captureOnly;
        _near.Begin(frame.Flags.Y != 0, reflectors, trackMotion);
        _far.Begin(frame.Flags.Y != 0 && frame.SceneFlags.W > 0, reflectors && frame.SceneFlags.W > 0, trackMotion);
    }

    private void CollectScene(Scene scene, RenderFrame input, RenderPipelineAsset asset,
        bool lit, uint passes, bool reflectors, ref FrameData frame)
    {
        BeginDrawCollection(asset, reflectors, frame);
        int previousCount = _itemCount;
        _itemCount = 0;
        TriangleCount = 0;
        int activeAnimated = 0;
        _ropeCount = 0;
        _visuals.Clear();
        graphicRequests.Clear();
        GpuSkinnedMeshCount = 0;
        var renderWorld = _activeWorld;
        var entities = renderWorld.Entities;
        GpuMesh? spriteQuad = null;
        entityCount = entities.Length;
        for (int row = 0; row < entities.Length; row++)
        {
            ref readonly var entity = ref entities[row];
            var obj = entity.Owner;
            if ((input.CullingMask & (1 << obj.Layer)) == 0) continue;
            var lod = entity.Lod;
            int graphicIndex = 0;
            foreach (var component in renderWorld.Extras(in entity))
            {
                if (component is RadianceComponent radiance)
                    QueueRadiance(obj,radiance,input.CameraPosition);
                else if (component is LocalLightComponent light)
                {
                    var spot = light as SpotLightComponent;
                    AddLight(obj, input.CameraPosition, light.Color*Photometry.Tint(light.TemperatureKelvin), Photometry.Candela(light), light.Range,
                        spot?.InnerAngle ?? 0, spot?.OuterAngle ?? 0, light.CastShadows, light as RectLightComponent,
                        spot == null ? null : Atlas(input.AssetRoot,spot.CookiePath) ?? spot.Cookie, light);
                }
                else if (component is LightComponent { Kind: LightKind.Point or LightKind.Spot } local)
                    AddLight(obj, input.CameraPosition, local.Color, local.Intensity, local.Range,
                        local.InnerAngle, local.Kind == LightKind.Spot ? local.OuterAngle : 0, local.CastShadows, null,
                        local.Kind == LightKind.Spot ? Atlas(input.AssetRoot,local.CookiePath) ?? local.Cookie : null,legacy:local);
                else if (component is LightVolumeComponent region && region.ValidSize && region.Strength > 0)
                    _lightRegions.Add((obj.WorldPosition,region,_lightRegions.Count,obj));
                if (component is RopeComponent rope)
                    QueueRope(scene, obj, rope);
                if (component is Graphic2DComponent graphic)
                    QueueGraphic2D(obj, graphic, ref graphicIndex, ref spriteQuad);
                if (component is VisualComponent visual)
                    _visuals.Add((obj, visual, graphicIndex++));
            }
            ref readonly var transform = ref renderWorld.Transform(row);
            if (!entity.DrawMesh || !transform.Invertible) continue;
            ref readonly var world = ref transform.World;
            var selected = IsSelected(obj);
            for (int index = 0; index < obj.Meshes.Count; ++index)
            {
                var mesh = obj.Meshes[index];
                if (mesh.VertexCount == 0 || mesh.Indices.Length < 3) continue;
                bool stream = entity.Animated || mesh.Skin != null || mesh.IsDeformed || ReferenceEquals(obj, StreamedModel);
                var slot = obj.MaterialSlots.GetValueOrDefault(index);
                if (slot?.AlphaMode == MaterialAlphaMode.Overlay)
                {
                    if (!_captureOnly)
                    {
                        var display = PrepareMesh(obj, index, mesh, stream);
                        _meshOverlays.Add((display, new ObjectData { World = world, Tint = slot.Tint ?? obj.Tint,
                            Material = new(slot.Tiling.X, slot.Tiling.Y, slot.Offset.X, slot.Offset.Y) },
                            MapTexture(slot.Albedo) ?? display.BaseColor ?? _white));
                    }
                    continue;
                }
                float alpha = (slot?.Tint ?? obj.Tint).W;
                var model = ResolveSurface(mesh.Material, slot);
                float swell = 0;
                if (!stream && model == SurfaceModel.Water && obj.Source == "水流" && index == 0 &&
                    mesh.VertexCount == 4 && world.M22 > 0 &&
                    Math.Abs(world.M12)+Math.Abs(world.M32)+Math.Abs(world.M21)+Math.Abs(world.M23) <= .0001f &&
                    obj.Get<WaterFlowComponent>() is { WaveHeight: > 0, FollowRiver: false } ocean)
                {
                    swell = WaterFlow.WaveAmplitude(ocean);
                    mesh = OceanGrid(world, ocean.WaveLength);
                }
                // A cluster page remaps vertex IDs. Keep the original indices
                // when a separate head-weight stream is read by the Toon VS.
                var clusters = slot?.Shader == null && slot?.SecondaryUV == null && (_maskFormat != ToonMaskFormat || mesh.ToonHeadWeights == null) &&
                    CanCluster(obj, mesh, lod, stream, slot, model) ? ReadyClusters(mesh) : null;
                var gpu = PrepareMesh(obj, index, mesh, stream, clusters != null);
                if (stream) activeAnimated++;
                if (mesh.Skin != null) GpuSkinnedMeshCount++;
                TriangleCount += mesh.Indices.Length / 3;
                uint meshPasses = !entity.CastShadows || model == SurfaceModel.Distant ||
                    (Blended(slot, alpha, model) && !WovenShadow(slot))
                    ? 1u : passes | LocalCaster;
                QueueMesh(obj, index, gpu, selected, world, transform.Normal, lod, meshPasses, slot, model, swell: swell, clusters: clusters);
                if (swell > 0) _bounds[_itemCount-1].Extents.Y = swell / world.M22;
            }
        }
        AnimatedMeshCount = activeAnimated;
        PrepareVisuals(scene, input, frame.ViewProjection, passes);
        if (lit) CollectIndirectLights(input.CameraPosition);
        QueueParticleLights(input);
        FinalizeLights(ref frame, lit && input.Shadows);
        if (_itemCount < previousCount) Array.Clear(_items, _itemCount, previousCount - _itemCount);
        CollectDraws(scene, input, lit && asset.WaterReflections && asset.PerformanceMode != RenderPerformance.Performance, ref frame);
    }

    private void RetireDrawResources()
    {
        _opaquePage.Trim(_frameNumber, false);
        _nearPage.Trim(_frameNumber, _instancing && _near.Draws.Count >= 128);
        _farPage.Trim(_frameNumber, _instancing && _far.Draws.Count >= 128);
        RetireWaterPatches();
        foreach (var (mesh, gpu) in _uploaded)
        {
            if (_frameNumber - gpu.LastUsed <= ResourceEvictionFrames)
            {
                gpu.RetireInactive();
                continue;
            }
            gpu.Dispose();
            _unused.Add(mesh);
        }
        foreach (var mesh in _unused) _uploaded.Remove(mesh);
        _unused.Clear();
        EvictStreams();
        EvictMaps();
        EvictBaseColors();
    }

    private Matrix4x4 SunViewProjection(Vector3 dir, RenderFrame frame, bool far = false)
    {
        // Track a region just ahead of the camera, in coarse cells to reuse the shadow
        // map while orbiting. Snap the light projection to whole texels between cells.
        float width = far ? 162 : 38, height = far ? 146 : 32;
        if (!far && profile == RenderProfile.Studio) { width = 19; height = 19; }
        float cell = far ? 24 : 8, pixels = far ? _far.Size : ShadowSize;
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
    private void Draw(in DrawCommand draw, int instances = 1, ID3D11VertexShader? shadow = null,
        ID3D11Buffer? indirect = null, uint firstInstance = 0)
    {
        if (draw.Disturbance != null)
        {
            _context.VSSetShaderResource(16, draw.Disturbance);
            _context.PSSetShaderResource(16, draw.Disturbance);
        }
        if (draw.NearShore != null || draw.Data.Swell.W > 0)
        {
            // An adjacent wave grid can have no shoreline map of its own.
            _context.VSSetShaderResource(18, draw.NearShore!);
            _context.PSSetShaderResource(18, draw.NearShore!);
        }
        if (draw.Lightmap != null) _context.PSSetShaderResource(25, draw.Lightmap);
        if (draw.EmissionMap != null) _context.PSSetShaderResource(28, draw.EmissionMap);
        if (draw.HeightMap != null) _context.PSSetShaderResource(72, draw.HeightMap);
        if (draw.DetailMap != null) _context.PSSetShaderResource(73, draw.DetailMap);
        if (draw.CoatNormal != null) _context.PSSetShaderResource(88, draw.CoatNormal);
        if (draw.CoatMask != null) _context.PSSetShaderResource(89, draw.CoatMask);
        if (shadow == null && draw.SecondaryUV != null)
            _context.VSSetShaderResource(71,draw.Mesh.SecondaryView(draw.SecondaryUV));
        if (draw.Data.Layer.Display.X > 0 && shadow == null)
            _context.PSSetShaderResource(70, _displayViews[(int)draw.Data.Layer.Display.X - 1].View);
        if (shadow == null && draw.Data.Toon.X == (float)ToonMaterialKind.Skin)
            _context.VSSetShaderResource(27, draw.Mesh.HeadWeights!);
        var constants = draw.Data;
        constants.InstanceOffset = firstInstance;
        _context.UpdateSubresource(constants, _objectBuffer);
        var vertices = draw.Geometry.PageVertices ?? draw.Mesh.Vertices;
        if (_boundVertices != vertices)
            _context.IASetVertexBuffer(0, _boundVertices = vertices, (uint)Unsafe.SizeOf<Vertex>());
        if (_boundIndices != draw.Geometry.Buffer)
            _context.IASetIndexBuffer(_boundIndices = draw.Geometry.Buffer, Format.R32_UInt, 0);
        var graph = shadow == null && draw.Graph != null && !DisplacedWater(draw) ? draw.Graph : null;
        if (writingGBuffer && shadow == null) BindGeometryShader(draw);
        var live = graph == null ? null : BindGraph(graph, draw.Mesh.Skin != null, instances > 1);
        if (draw.Mesh.Skin is { } skin)
        {
            // Pose streams are keyed by (owner, mesh index), so a skin is never instanced.
            _context.VSSetShader(shadow == null ? live?.Vertex ?? _skinVS :
                ReferenceEquals(shadow, _shadowVS) ? _skinShadowVS : _skinFarShadowVS);
            _context.VSSetShaderResource(12, skin.Influences);
            _context.VSSetShaderResource(13, skin.Palette);
            _context.DrawIndexed(draw.Geometry.Count, 0, 0);
            _context.VSSetShaderResource(12, null!);
            _context.VSSetShaderResource(13, null!);
            _context.VSSetShader(shadow ?? _mainVS);
        }
        else if (indirect != null) _context.DrawIndexedInstancedIndirect(indirect, 0);
        else if (instances > 1) _context.DrawIndexedInstanced(draw.Geometry.Count, (uint)instances, draw.Geometry.Start, 0, 0);
        else _context.DrawIndexed(draw.Geometry.Count, draw.Geometry.Start, 0);
        if (live != null)
        {
            _context.PSSetShader(writingGBuffer ? _geometryPS! : _mainPS);
            if (live.Vertex != null) _context.VSSetShader(instances > 1 ? _batchVS : _mainVS);
        }
    }

    private void DrawShadowMap(ShadowCascade cascade, Matrix4x4 light, ID3D11VertexShader shader)
    {
        if (!cascade.Changed(light)) return;
        RenderShadowDepth(cascade, shader);
    }

    private void RenderShadowDepth(ShadowCascade cascade, ID3D11VertexShader shader)
    {
        ShadowMapUpdates++;
        if (cascade.Region.Valid) ClearShadowRegion(cascade);
        else _context.ClearDepthStencilView(cascade.Depth, DepthStencilClearFlags.Depth, 1, 0);
        if (cascade.Reflective)
        {
            cascade.PrepareReflectors(this);
            _context.OMSetRenderTargets(cascade.ReflectorTarget!, cascade.Depth);
            // Depth clears to 1. Empty texels are rejected before decoding the reflector.
        }
        else _context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>(), cascade.Depth);
        float inset=cascade.Reduced ? cascade.Size*.25f : 0;
        _context.RSSetViewport(inset,inset,cascade.Size-2*inset,cascade.Size-2*inset);
        _context.RSSetState(cascade.Region.Valid ? _shadowClip! : _shadowRasterizer);
        _context.VSSetShader(shader);
        _context.PSSetShader(cascade.Reflective ? _reflectorPS : null);
        DrawShadowBatches(cascade, shader, cascade == _far ? _farShadowBatchVS : _shadowBatchVS);
    }

    private void PrepareFrame(Scene scene, RenderFrame frame, RenderPipelineAsset asset, out FrameData constants)
    {
        // Only Toon needs the extra channels for the hair and face masks.
        var maskFormat = asset.Preset == RenderPipelinePreset.Toon ? ToonMaskFormat : Format.R8G8_UNorm;
        uint samples = asset.PerformanceMode == RenderPerformance.Quality ? MaxSamples : 1u;
        if (asset.PerformanceMode != _performanceMode) _viewKey = null;
        _performanceMode = asset.PerformanceMode;
        if (_resizeOutput || _width == 0 || _width != frame.Width || _height != frame.Height || _maskFormat != maskFormat || Samples != samples)
        {
            Samples = samples;
            _maskFormat = maskFormat;
            Resize(frame.Width, frame.Height);
        }
        var vp = PreparePostVolumes(scene, frame, asset, frame.View * frame.Projection);
        if (!Matrix4x4.Invert(vp, out var inverse)) throw new ArgumentException("Singular view-projection matrix.");
        var sun = frame.SunDirection.LengthSquared() > 1e-8f ? Vector3.Normalize(frame.SunDirection) : Vector3.UnitY;
        constants = new FrameData
        {
            ViewProjection = vp,
            InverseViewProjection = inverse,
            LightViewProjection = SunViewProjection(sun, frame),
            CameraTime = new Vector4(frame.CameraPosition, frame.Time),
            SunIntensity = new Vector4(sun, frame.SunIntensity),
            WaterMirror = new(0, 0, 1f / _width, 1f / _height),
            ViewMode = new((float)frame.ViewMode, frame.TransparentBackground ? 1 : 0, Math.Clamp(frame.ToonOutlineWidth,1,4), 0),
            Flags = new Vector4(1f / ShadowSize, frame.Shadows && frame.ViewMode is SceneViewMode.Lit or SceneViewMode.ShadowCascades ? 1 : 0,
                frame.Grid ? 1 : 0, (float)_width / _height)
        };
        _bakedSun = sun;
        _probes = World.FindPrimaryLight(scene)?.Get<BakedProbesComponent>();
        _needsTransmission = false;
        PrepareDraws(scene, frame, asset, ref constants);
        if (asset.Path == RenderPath.Deferred) PrepareDeferredTargets(ref constants);
        PrepareLightTiles(ref constants, asset.LightTiles);
        MarkGpu(0);
        ShadowDrawCalls = 0;
        _boundVertices = _boundIndices = null;
        _context.UpdateSubresource(constants, _frameBuffer);
        _context.IASetInputLayout(_layout);
        _context.OMSetDepthStencilState(_normalDepth);
    }

    private void DrawShadows(ref FrameData constants)
    {
        int before = instanceUploadBytes;
        if (constants.Flags.Y != 0)
        {
            DrawShadowMap(_near, constants.LightViewProjection, _shadowVS);
            if (constants.SceneFlags.W > 0) DrawShadowMap(_far, constants.FarLightViewProjection, _farShadowVS);
        }
        if (LocalShadowFaces != 0) DrawLocalShadows(ref constants);
        shadowInstanceUploadBytes += instanceUploadBytes - before;
        MarkGpu(1);
    }

    private void BeginScene(RenderFrame frame)
    {
        GraphCompileError = null;
        CompilingSurface = false;
        (SurfacePixelInstructions,SurfaceTextureInstructions) = baseStats;
        writingGBuffer = false;
        PrepareSeaFocus(frame);
        if (_cloudsEnabled) DrawCloudLayer();
        _context.OMSetRenderTargets(_sceneTargets, _depth);
        if (_mistMask != 0) DrawMistFields();
        if (_cloudsEnabled) _context.PSSetShaderResource(75, _cloudLayer!);
        _context.ClearRenderTargetView(_target, new Color4(0f, 0f, 0f, 1f));
        _context.ClearRenderTargetView(_maskTarget, new Color4(0f, 0f, 0f, 0f));
        _context.ClearDepthStencilView(_depth, DepthStencilClearFlags.Depth, 1, 0);
        _context.RSSetViewport(0, 0, _width, _height);
        _context.RSSetState(frame.Wireframe ? _wireframe : _solid);
        _context.VSSetShader(_mainVS);
        _context.PSSetShader(_mainPS);
        _context.PSSetShaderResource(0, _near.Resource);
        _context.PSSetShaderResource(6, _panorama ?? _white);
        _context.PSSetShaderResource(7, _far.Resource);
        if (_near.Reflective) _context.PSSetShaderResource(19, _near.Reflectors!);
        if (_far.Reflective) _context.PSSetShaderResource(20, _far.Reflectors!);
        if (LocalShadowFaces != 0) _context.PSSetShaderResource(14, _localShadowView!);
        if (profile != RenderProfile.Standard) _context.PSSetShaderResource(8, MapTexture(PlanarReflection, srgb: true)!);
    }

    private void DrawOpaque(RenderFrame frame, in FrameData constants)
    {
        DrawCalls = InstancedObjects = 0;
        DrawOpaqueBatches(_draws, frame.Wireframe, _solid, CollectionsMarshal.AsSpan(_opaqueOrder));
        DrawClusters(constants.ViewProjection, frame.Wireframe);
        RetireClusterPages();
    }

    private void DrawSky()
    {
        // Draw the background after opaque geometry (depth=1) and before transparent draws.
        _context.RSSetState(_doubleSided);
        _context.OMSetDepthStencilState(_skyDepth);
        _context.IASetInputLayout(null);
        _context.VSSetShader(_skyVS);
        _context.PSSetShader(_skyPS);
        _context.Draw(3, 0);
    }

    private void DrawTransparent(RenderFrame frame, out ID3D11DepthStencilView? waves, out bool capturedDepth)
    {
        // Transparent 3D geometry blends over opaque + sky with read-only depth testing.
        waves = null;
        capturedDepth = frame.ViewMode == SceneViewMode.Lit && !frame.Wireframe && frame.Time >= -5 &&
            PrepareWaterBackground(out waves);
        if (_transparent.Count > 0)
        {
            OrderTextiles(frame);
            _context.IASetInputLayout(_layout);
            if (frame.Wireframe) _context.RSSetState(_wireframe);
            _context.OMSetDepthStencilState(_transparentDepth);
            _context.OMSetBlendState(_alphaBlend);
            _context.VSSetShader(_mainVS);
            _context.PSSetShader(_mainPS);
            DrawTransparentBatches(frame.Wireframe, waves, plainGlass: capturedDepth && !_captureOnly &&
                profile == RenderProfile.Standard && _performanceMode == RenderPerformance.High60);
            // Spray behind the front crest is occluded. All other transparent
            // geometry and weather continue to test the opaque scene depth.
            if (waves != null)
            {
                _context.OMSetRenderTargets(_sceneTargets, waves);
                _context.OMSetDepthStencilState(_transparentDepth);
            }
            if (capturedDepth) DrawSpray();
            if (waves != null) _context.OMSetRenderTargets(_sceneTargets, _waterDepth);
            _context.OMSetBlendState(null!);
        }
        if (_waterPatches.Count != 0)
        {
            _context.VSSetShaderResource(16, null!);
            _context.PSSetShaderResource(16, null!);
        }
        _context.VSSetShaderResource(18, null!);
        _context.PSSetShaderResource(18, null!);
    }

    private void ResolveScene(in FrameData constants, bool needDepth, ID3D11DepthStencilView? waves, bool capturedDepth)
    {
        UnbindVisualMaps();
        MarkGpu(6);
        if (constants.WaterMirror.Y > 0) _context.PSSetShaderResource(15, null!);
        if (profile != RenderProfile.Standard) _context.PSSetShaderResource(8, null!);
        if (LocalShadowFaces != 0) _context.PSSetShaderResource(14, null!);
        if (_near.Reflective) _context.PSSetShaderResource(19, null!);
        if (_far.Reflective) _context.PSSetShaderResource(20, null!);
        for (uint i = 0; i <= 7; i++) _context.PSSetShaderResource(i, null!);
        _context.PSSetShaderResource(25, null!);
        _context.PSSetShaderResource(28, null!);
        _context.PSSetShaderResource(70, null!);
        _context.PSSetShaderResource(72, null!);
        _context.PSSetShaderResource(73, null!);
        _context.PSSetShaderResource(88, null!);
        _context.PSSetShaderResource(89, null!);
        if (_cloudsEnabled)
        {
            _context.PSSetShaderResource(74, null!);
            _context.PSSetShaderResource(75, null!);
        }
        _context.VSSetShaderResource(27, null!);
        _context.VSSetShaderResource(71, null!);
        _context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>());
        if (_resolved != null) _context.ResolveSubresource(_resolved, 0, _color, 0, SceneColorFormat);
        if (_resolvedMask != null) _context.ResolveSubresource(_resolvedMask, 0, _mask, 0, _maskFormat);

        // Restore fullscreen triangle pipeline state before depth resolve and post-processing.
        _context.RSSetState(_doubleSided);
        _context.IASetInputLayout(null);
        _context.VSSetShader(_skyVS);
        // AO and focus must follow the nearest crest, or the outline of a
        // submerged rock remains stamped on the moving surface.
        if (waves != null) PreparePostDepth(_waveDepthView);
        else if (needDepth)
        {
            if (!capturedDepth || Samples == 1) PreparePostDepth();
        }
    }

    private void PostProcess(ref FrameData constants, bool effects, ID3D11RenderTargetView output)
    {
        // Keep exposure, display encoding and the editor selection outline. Set the
        // fast path only now, since water refraction also checks the wireframe flag.
        if (!effects && constants.Lens.Z == 0)
        {
            constants.Lens.Z = 1;
            _context.UpdateSubresource(constants, _frameBuffer);
        }
        var postSource = PreparePostEffects(in constants, effects);
        BindReflectionPost(_finishPost ? _finishSource!.Target : output);
        _context.PSSetShaderResource(2, postSource);
        _context.PSSetShaderResource(3, _postDepthView);
        // Cel ink resolves coverage per opaque sample. With a single sample
        // PostDepth already holds that depth unless it includes displaced water.
        bool inkDepth = effects && constants.PipelineStyle.Z > 0 && (Samples > 1 || constants.PipelineStyle.W > 0);
        if (inkDepth) _context.PSSetShaderResource(9, _depthView);
        _context.PSSetShaderResource(10, _maskView);
        // Reflections on the deferred path can use the actual mapped normal
        // and roughness. Zero roughness still marks a forward fallback.
        bool deferredOcclusion = constants.MaterialOptions.Z == DeferredOcclusion;
        bool mixed = deferredOcclusion && _hasForwardSurfaces;
        bool reflectMaterials = deferredOcclusion && constants.Grade.W > .08f;
        if (mixed || reflectMaterials) _context.PSSetShaderResource(21, _gBuffer!.Inputs[0]);
        if (reflectMaterials) _context.PSSetShaderResource(22, _gBuffer!.Inputs[1]);
        bool postShadow = profile != RenderProfile.Standard || (ActiveFogVolumes > 0 && constants.Flags.Y > 0);
        bool fogFarShadow = ActiveFogVolumes > 0 && constants.Flags.Y > 0 && constants.SceneFlags.W > 0;
        if (postShadow) _context.PSSetShaderResource(0, _near.Resource);
        if (fogFarShadow) _context.PSSetShaderResource(7, _far.Resource);
        var post = deferredOcclusion && !mixed ? _litPostPS ??= PostShader("PSPostLit","Scene") :
            Samples == MaxSamples ? _postPS :
            _singlePostPS ??= Own(_device.CreatePixelShader(ShaderLibrary.Get("Scene","PSPost",profile,1).Span));
        _context.PSSetShader(post);
        _context.Draw(3, 0);
        if (_mistMask != 0) _context.PSSetShaderResource(77, null!);
        if (postShadow) _context.PSSetShaderResource(0, null!);
        if (fogFarShadow) _context.PSSetShaderResource(7, null!);
        _context.PSSetShaderResource(2, null!);
        _context.PSSetShaderResource(3, null!);
        if (inkDepth) _context.PSSetShaderResource(9, null!);
        _context.PSSetShaderResource(10, null!);
        if (mixed || reflectMaterials) _context.PSSetShaderResource(21, null!);
        if (reflectMaterials) _context.PSSetShaderResource(22, null!);
        EndReflectionPost();
        FinishPostEffects(output);
        _context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>());
    }

    public void Dispose()
    {
        if (_disposed) return;
        if (_drawing) throw new InvalidOperationException("不能在绘制过程中释放渲染器。");
        _disposed = true;
        _airSolver?.Detach();
        foreach (var field in _fluidDomains) field.Dispose();
        _fluidDomains.Clear();
        videoInputs?.Release();
        foreach (var target in _captureTargets) target.Dispose();
        foreach (var shader in graphCache.Values) shader.Dispose();
        graphCache.Clear();
        _captureTargets.Clear();
        if (!_captureOnly) _atlasCache.Clear();
        DiscardPending();
        _cachedTarget = null;
        _cachedTargetRtv = null;
        if (!_captureOnly) _context?.ClearState();
        _passCommands?.Dispose();
        _graph = null;
        ReleaseDeferred();
        DisposeClusters();
        _heads.Clear();
        _shadowHeads.Clear();
        _draws.Clear();
        _transparent.Clear();
        _near?.Begin(false);
        _far?.Begin(false);
        foreach (var face in _localFaces) face?.Begin(false);
        Array.Clear(_items, 0, _itemCount);
        foreach (var patch in _waterPatches.Values) patch.Dispose();
        _waterPatches.Clear();
        foreach (var mesh in _uploaded.Values) mesh.Dispose();
        _uploaded.Clear();
        foreach (var mesh in _streams.Values) mesh.Dispose();
        _streams.Clear();
        foreach (var map in _maps.Values) map.View.Dispose();
        _maps.Clear();
        _opaquePage.Dispose();
        _nearPage.Dispose();
        _farPage.Dispose();
        foreach (var entry in _allBaseColors) entry.View.Dispose();
        _allBaseColors.Clear();
        _baseColorByRef.Clear();
        _baseColorByHash.Clear();
        ReleaseHistory();
        while (_sizeResources.TryPop(out var item)) item.Dispose();
        while (_resources.TryPop(out var item)) item.Dispose();
    }
}
