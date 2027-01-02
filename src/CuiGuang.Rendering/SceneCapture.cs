using CuiGuang.Core;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    // Capture views are submitted serially on the owning render thread before
    // the main view starts. Borrow its immutable objects and write-discard
    // streams. Only resources created by this child go on its disposal stacks.
    private Renderer(Renderer owner)
    {
        _captureOnly = true;
        _atlasCache = owner._atlasCache;
        _device = owner._device;
        _context = owner._context;
        DeviceName = owner.DeviceName;
        IsSoftware = owner.IsSoftware;
        MaxSamples = Samples = owner.MaxSamples;
        profile = owner.profile;
        _textFonts = owner._textFonts;
        (_mainVS, _batchVS, _skyVS) = (owner._mainVS, owner._batchVS, owner._skyVS);
        (_shadowVS, _farShadowVS) = (owner._shadowVS, owner._farShadowVS);
        (_shadowBatchVS, _farShadowBatchVS) = (owner._shadowBatchVS, owner._farShadowBatchVS);
        (_skinVS, _skinShadowVS, _skinFarShadowVS) = (owner._skinVS, owner._skinShadowVS, owner._skinFarShadowVS);
        (_mainPS, _skyPS, _postPS, _depthPS) = (owner._mainPS, owner._skyPS, owner._postPS, owner._depthPS);
        (_shadowMaskPS, _reflectorPS) = (owner._shadowMaskPS, owner._reflectorPS);
        (_weatherVS, _weatherPS) = (owner._weatherVS, owner._weatherPS);
        (_sprayVS, _sprayPS) = (owner._sprayVS, owner._sprayPS);
        (_impactVS, _impactPS) = (owner._impactVS, owner._impactPS);
        baseStats = owner.baseStats;
        (_layout, _frameBuffer, _objectBuffer) = (owner._layout, owner._frameBuffer, owner._objectBuffer);
        (_instanceBuffer, _instanceView) = (owner._instanceBuffer, owner._instanceView);
        (_normalDepth, _skyDepth, _transparentDepth) = (owner._normalDepth, owner._skyDepth, owner._transparentDepth);
        (_solid, _doubleSided, _wireframe) = (owner._solid, owner._doubleSided, owner._wireframe);
        (_alphaBlend, _shadowRasterizer) = (owner._alphaBlend, owner._shadowRasterizer);
        (_shadowSampler, _wrapSampler, _clampSampler) = (owner._shadowSampler, owner._wrapSampler, owner._clampSampler);
        _white = owner._white;
        ShadowSize = owner.ShadowSize;
        FarShadowSize = owner.FarShadowSize;
        // An unshadowed capture still binds both depth SRVs. Give it its
        // own empty caster lists, but borrow the unused views until first use.
        _near = new(ShadowSize, owner._near.Depth, owner._near.Resource);
        _far = _farDepth = new(FarShadowSize, owner._farDepth.Depth, owner._farDepth.Resource);
    }

    bool _ownsCaptureShadows;
    void EnsureCaptureShadows()
    {
        if (_ownsCaptureShadows) return;
        var near = new ShadowCascade(this, ShadowSize);
        var far = new ShadowCascade(this, FarShadowSize);
        _near = near;
        _far = _farDepth = far;
        _ownsCaptureShadows = true;
    }

    // The post shader already emits display-encoded RGB. Write it through an
    // ordinary UNorm RTV, then decode it exactly once through the sRGB SRV.
    // Both views address the same pixels, on hardware and on WARP.
    ID3D11ShaderResourceView? _captureOutput;
    void CreateCaptureOutput(uint width, uint height)
    {
        _captureOutput = null;
        _postColor = Own(_device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_Typeless,
            width, height, mipLevels: 1, bindFlags: BindFlags.RenderTarget | BindFlags.ShaderResource)), true);
        _postTarget = Own(_device.CreateRenderTargetView(_postColor,
            new RenderTargetViewDescription(RenderTargetViewDimension.Texture2D, ColorFormat)), true);
        _captureOutput = Own(_device.CreateShaderResourceView(_postColor,
            new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, Format.B8G8R8A8_UNorm_SRgb, mipLevels: 1)), true);
    }

    // A capture needs independent depth, shadows, viewport size and temporal history.
    // Bound the number of secondary views, refresh only channels that have a receiver.
    sealed class CaptureTarget : IDisposable
    {
        public readonly string Channel;
        readonly object _historyKey;
        readonly string? _assetRoot;
        // The player alternates snapshot buffers. Each buffer has a different
        // copy of the same owner, but all share the original scene's history key.
        readonly ConditionalWeakTable<Scene, GameObject> _owners = new();
        public CaptureTarget(string channel, Scene scene, GameObject owner, string? root)
        {
            Channel = channel;
            _historyKey = scene.ViewHistoryKey;
            _assetRoot = root;
            _owners.Add(scene, owner);
        }
        public bool Matches(Scene scene, GameObject owner, string? root)
        {
            if (!ReferenceEquals(scene.ViewHistoryKey, _historyKey) || root != _assetRoot) return false;
            if (_owners.TryGetValue(scene, out var previous)) return ReferenceEquals(owner, previous);
            _owners.Add(scene, owner);
            return true;
        }

        public readonly FlyCamera Lens = new();
        public int Last;
        public float LastTime;
        public Matrix4x4 LastView, LastProjection;
        public int LastMask;
        public bool LastShadows;
        public RenderPipelineAsset? LastPipeline;
        public Renderer? Camera;
        public ID3D11ShaderResourceView? View => Camera?._captureOutput;
        public void Dispose()
        {
            Camera?.Dispose();
            Camera=null;
        }
    }

    readonly bool _captureOnly;
    readonly List<CaptureTarget> _captureTargets = [];
    // Per-draw table for CaptureDisplay. Window videos and capture cameras own the views.
    readonly List<(string Channel, ID3D11ShaderResourceView View, bool Video)> _displayViews = [];
    int DisplayIndex(string? channel)
    {
        for (int i=0; i<_displayViews.Count; i++)
            if (_displayViews[i].Channel == channel) return i;
        return -1;
    }
    readonly List<(GameObject Owner, SceneCaptureComponent Settings)> _captureRequests = new(2);
    readonly HashSet<string> _captureReceivers = new(StringComparer.Ordinal);
    public int LastCaptureUpdates { get; private set; }
    /// <summary>Borrowed sRGB view. Reacquire after rendering, resizing or changing channels. Do not dispose.</summary>
    public ID3D11ShaderResourceView? CaptureView(string channel)
    {
        foreach (var target in _captureTargets)
            if (target.Channel == channel) return target.View;
        return null;
    }

    void CollectCaptureReceivers(Scene scene, RenderFrame frame)
    {
        int mask = frame.CullingMask & (_frameCamera?.Get<CameraComponent>()?.CullingMask ?? -1);
        if (mask == 0) return;
        foreach (var obj in _activeWorld.DisplayOwners)
        {
            if (obj.Meshes.Count == 0 || (mask & (1 << obj.Layer)) == 0 ||
                obj.Get<CaptureDisplayComponent>() is not { } display || !obj.ActiveInHierarchy ||
                (uint)display.Slot >= (uint)obj.Meshes.Count || string.IsNullOrWhiteSpace(display.Channel) ||
                obj.GetComponent<MeshRendererComponent>() is { Enabled:false }) continue;
            var mesh = obj.Meshes[display.Slot];
            if (mesh.VertexCount == 0 || mesh.Indices.Length < 3 ||
                ResolveSurface(mesh.Material, obj.MaterialSlots.GetValueOrDefault(display.Slot)) == SurfaceModel.Water) continue;
            // An active video already supplies this screen. Leave the camera budget for other channels.
            if (DisplayIndex(display.Channel.Trim()) < 0) _captureReceivers.Add(display.Channel);
        }
    }

    void UpdateCaptures(Scene scene,RenderFrame frame,RenderPipelineAsset asset,SceneParticles? particles)
    {
        LastCaptureUpdates=0;
        bool checkedReceivers=false;
        foreach (var obj in _activeWorld.CaptureOwners)
        {
            if (obj.Get<SceneCaptureComponent>() is not {} settings || !obj.ActiveInHierarchy ||
                string.IsNullOrWhiteSpace(settings.Channel)) continue;
            if (!checkedReceivers)
            {
                CollectCaptureReceivers(scene,frame);
                checkedReceivers=true;
            }
            if (_captureReceivers.Remove(settings.Channel)) _captureRequests.Add((obj,settings));
            if (_captureRequests.Count==2 || _captureReceivers.Count==0) break;
        }
        _captureReceivers.Clear();

        // Retire stale channels before allocating replacements, including when
        // both slots were occupied and the viewport only draws once after an edit.
        for (int i=_captureTargets.Count-1; i>=0; i--)
        {
            var target=_captureTargets[i];
            bool keep=false;
            foreach (var (owner,settings) in _captureRequests)
                if (target.Channel==settings.Channel && target.Matches(scene,owner,frame.AssetRoot))
                { keep=true; break; }
            if (keep) continue;
            target.Dispose();
            _captureTargets.RemoveAt(i);
        }
        bool switched=false;
        try
        {
            foreach (var (obj,settings) in _captureRequests)
                RefreshCapture(scene,frame,asset,obj,settings,particles,ref switched);
        }
        finally
        {
            _captureRequests.Clear();
            if (switched)
            {
                _context.ClearState();
                BindViewState();
                if (_recording is { } q)
                {
                    _context.End(q.CaptureEnd);
                    q.Captured = true;
                }
            }
        }
    }

    void RefreshCapture(Scene scene, RenderFrame frame, RenderPipelineAsset asset, GameObject obj, SceneCaptureComponent settings,
        SceneParticles? particles, ref bool switched)
    {
        CaptureTarget? t=null;
        foreach (var candidate in _captureTargets)
            if (candidate.Channel==settings.Channel) { t=candidate; break; }
        if (t==null)
        {
            t=new CaptureTarget(settings.Channel,scene,obj,frame.AssetRoot);
            _captureTargets.Add(t);
        }
        int w=Math.Clamp(settings.Width,16,2048),h=Math.Clamp(settings.Height,16,2048);
        bool resized=t.View==null || t.Camera?._width!=w || t.Camera._height!=h;
        var camera=t.Lens;
        camera.Match(obj);
        camera.FieldOfView=Math.Clamp(settings.FieldOfView,1,175)*MathF.PI/180;
        camera.Orthographic=settings.Orthographic;
        camera.OrthoHeight=Math.Clamp(settings.OrthoHeight,.001f,10000);
        obj.Get<PixelPerfectCameraComponent>()?.Apply(camera,w,h);
        var projection=camera.Projection((float)w/h);
        var viewMatrix=camera.View;
        int mask=settings.CullingMask & (obj.Get<CameraComponent>()?.CullingMask ?? -1);
        bool shadows=frame.Shadows && settings.Shadows;
        // Honor the interval while the simulation runs, including moving
        // cameras. A static editor view must reflect camera edits immediately.
        if (!resized && _frameNumber-t.Last<Math.Clamp(settings.UpdateInterval,1,600) &&
            frame.Time!=0 && (frame.Time>t.LastTime || frame.Time==t.LastTime && t.LastView==viewMatrix) &&
            t.LastMask==mask && t.LastShadows==shadows && t.LastProjection==projection && t.LastPipeline==asset) return;
        if (!switched && _recording is { } q) _context.End(q.CaptureStart);
        switched=true;
        _context.ClearState();
        var renderer=t.Camera ??= new Renderer(this);
        if (shadows) renderer.EnsureCaptureShadows();
        renderer.BindViewState();
        renderer.SunColor=SunColor;
        renderer.ParticleQuality=ParticleQuality;
        renderer.EnableGpuParticleMotion=EnableGpuParticleMotion;
        var view=new RenderFrame(w,h,viewMatrix,projection,camera.Position,
            frame.SunDirection,frame.SunIntensity,frame.Time,shadows,false,false,null)
            { AssetRoot=frame.AssetRoot, CullingMask=mask, CameraOverride=obj,
              Pipeline=asset with { WaterReflections=false } };
        // DrawWithParticles includes both HDR particles and post-tone-map
        // overlays. The main pass samples this camera's output later in order.
        renderer.DrawWithParticles(scene,view,particles);
        t.Last=_frameNumber;
        t.LastTime=frame.Time;
        t.LastView=viewMatrix;
        t.LastProjection=projection;
        t.LastMask=mask;
        t.LastShadows=shadows;
        t.LastPipeline=asset;
        LastCaptureUpdates++;
    }
}
