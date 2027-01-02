using CuiGuang.Core;
using Vortice.Direct3D11;
using Op = CuiGuang.Rendering.RenderGraph.Operation;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    private RenderGraph? _graph;
    private ID3D11DeviceContext? _passCommands;
    private bool _drawing;
    private GameObject? _frameCamera;

    public RenderPipeline Pipeline
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (_drawing) throw new InvalidOperationException("不能在绘制过程中切换管线。");
            field = value;
            _graph = null;
        }
    } = RenderPipeline.Default;

    /// <summary>Compiled execution order for the current camera, including custom passes.</summary>
    public IReadOnlyList<string> PassNames => _graph?.Names ?? [];
    public int TransientTextureSlots => _graph?.TextureSlots ?? 0;
    public int CulledPasses => _graph?.CulledPasses ?? 0;
    readonly List<PostTarget> _passTargets=[];
    ID3D11ShaderResourceView[] _passInputs=[];

    private ID3D11Texture2D DrawScene(Scene scene, RenderFrame frame, bool uiDepth = false, bool overlay = false,
        SceneParticles? particles = null, bool gameView = false, bool backgroundReload = false,
        (ID3D11Texture2D Texture, ID3D11RenderTargetView View)? window = null, WindowOutput? videoSource = null,
        PlaySession? session = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_drawing) throw new InvalidOperationException("渲染阶段不能递归提交帧。");
        _drawing = true;
        var previousDebug=TemporalDebug;
        try
        {
            _showReflection=frame.ViewMode==SceneViewMode.ReflectionHits;
            if(frame.ViewMode>=SceneViewMode.ReflectionHits)
            {
                TemporalDebug=frame.ViewMode switch
                {
                    SceneViewMode.MotionVectors=>TemporalDebugView.Motion,
                    SceneViewMode.TemporalHistory=>TemporalDebugView.History,
                    SceneViewMode.ReactiveMask=>TemporalDebugView.Reactive,
                    _=>TemporalDebugView.None
                };
                frame=frame with { ViewMode=SceneViewMode.Lit };
            }
            var asset = frame.Pipeline ?? Pipeline.Asset;
            if (!_captureOnly) _atlasCache.Begin(frame.AssetRoot, backgroundReload);
            var sync = StartMeasure();
            visibilityTicks = sortTicks = candidateTicks = instanceTicks = 0;
            shadowCandidates = staticInstanceReuses = instanceUploadBytes = shadowInstanceUploadBytes = 0;
            opaqueSortReused = false;
            _frameCamera = frame.CameraOverride ?? World.FindMainCamera(scene);
            if (_frameCamera?.Get<CameraComponent>() is { CullingMask: not -1 } cam)
                frame = frame with { CullingMask = frame.CullingMask & cam.CullingMask };
            _activeWorld = renderWorlds.GetValue(scene, static _ => new RenderWorld());
            _activeWorld.Sync(scene, _atlasCache, frame.CullingMask, out transformUpdates, out normalUpdates);
            syncTicks = Elapsed(sync);
            var scaled = PrepareScale(frame,asset,gameView);
            BeginGpuFrame();
            // One frozen simulation instant, including any secondary cameras.
            videoSource?.PrepareVideos(scene,session);
            videoInputs?.Collect(this);
            if (_activeWorld.DisplayOwners.Count != 0) videoSource?.CollectVideoDisplays();
            if (!_captureOnly && _stillSample <= 1) UpdateCaptures(scene, frame, asset, particles);
            foreach (var target in _captureTargets)
                if (target.View is { } view) _displayViews.Add((target.Channel,view,false));
            frame = scaled;
            _particleLayerMask = frame.CullingMask;
            if (_graph == null || _graph.Asset != asset)
            {
                _graph = Pipeline.Compile(asset);
                if (asset.Path == RenderPath.Forward) ReleaseDeferred();
            }
            // Scaled views need a private post buffer, but can write the last
            // upscale directly to the native swap chain before the UI pass.
            if (window.HasValue && (_captureOnly || Array.Exists(_graph.Steps, static step => step.Op == Op.Custom)))
                window=null;
            var scaleWindow=(frame.Width!=_outputWidth || frame.Height!=_outputHeight) ? window : null;
            if (scaleWindow.HasValue) window=null;
            FrameData constants = default;
            ID3D11DepthStencilView? waves = null;
            bool capturedDepth = false;
            foreach (var step in _graph.Steps)
            {
                switch (step.Op)
                {
                    case Op.Prepare:
                        _particleLights=particles;
                        try { PrepareFrame(scene, frame, asset, out constants); }
                        finally { _particleLights=null; }
                        break;
                    case Op.Shadows: DrawShadows(ref constants); break;
                    case Op.BeginScene: BeginScene(frame); break;
                    case Op.WaterReflection:
                        if (constants.WaterMirror.Y > 0) DrawWaterReflection(constants);
                        break;
                    case Op.GBuffer:
                        MarkGpu(2);
                        BeginDeferred(frame.ViewMode == SceneViewMode.Lit);
                        DrawOpaque(frame, constants);
                        MarkGpu(3);
                        break;
                    case Op.DeferredLighting:
                        ShadeDeferred(asset.AdaptiveShading, in constants);
                        MarkGpu(4);
                        break;
                    case Op.ForwardOpaque:
                        MarkGpu(2);
                        DrawOpaque(frame, constants);
                        MarkGpu(3);
                        MarkGpu(4);
                        break;
                    case Op.Sky: DrawSky(); break;
                    case Op.Transparent:
                        MarkGpu(5);
                        DrawFluids(frame, constants);
                        DrawTransparent(frame, out waves, out capturedDepth);
                        break;
                    case Op.Weather: DrawWeather(constants); break;
                    case Op.Resolve:
                        BeginDetail(GpuSection.Resolve);
                        bool needDepth = uiDepth || _graph.NeedsDepth ||
                            (asset.PostProcessing && frame.ViewMode == SceneViewMode.Lit && frame.Time >= -5 && !frame.Wireframe);
                        ResolveScene(constants, needDepth, waves, capturedDepth);
                        if (!ParticleOverdraw && particles is { Items.Count: > 0 } && asset.HdrParticles && frame.ViewMode == SceneViewMode.Lit)
                        {
                            DrawParticleLayer(_resolved ?? _color, frame, particles, true, constants.ViewProjection);
                            _context.VSSetShader(_skyVS);
                            _context.IASetInputLayout(null);
                        }
                        EndDetail(GpuSection.Resolve);
                        break;
                    case Op.PostProcess:
                        BeginDetail(GpuSection.Effects);
                        PostProcess(ref constants, asset.PostProcessing, window?.View ?? _postTarget);
                        EndDetail(GpuSection.Effects);
                        break;
                    case Op.Custom:
                        ExecutePass(step, scene, frame, asset, constants.Flags.Y != 0, waves);
                        // Refraction can cache the original opaque depth before these passes.
                        // A custom draw may update it, so resolve again for post and UI.
                        if (step.Stage is RenderStage.Transparent or RenderStage.Weather) capturedDepth = false;
                        break;
                    default: throw new InvalidOperationException(step.Name);
                }
            }
            var image = window?.Texture ?? _postColor;
            if (IsScaled)
            {
                if (!asset.HdrParticles && particles is { Items.Count: > 0 })
                    DrawParticleLayer(image,frame,particles);
                BeginDetail(GpuSection.Scale);
                image = ScaleScene(scaleWindow);
                EndDetail(GpuSection.Scale);
            }
            MarkGpu(7);
            if (_meshOverlays.Count != 0 && !ParticleOverdraw)
            {
                if (!IsScaled && particles is { Items.Count: > 0 } &&
                    (!asset.HdrParticles || frame.ViewMode != SceneViewMode.Lit))
                    DrawParticleLayer(image, frame, particles);
                DrawMeshOverlays(IsScaled ? scaleWindow?.View ?? _scaleTarget! : window?.View ?? _postTarget);
            }
            if (!overlay) EndGpuFrame();
            return image;
        }
        catch
        {
            // A partially prepared view or shadow list must never be replayed.
            staticViewCount = 0;
            throw;
        }
        finally
        {
            _displayViews.Clear();
            // Local mist samples cloud transmittance during the post pass.
            if (_cloudSunEnabled) _context.PSSetShaderResource(76, null!);
            if (!_captureOnly) TrimAtlases();
            _frameCamera = null;
            TemporalDebug=previousDebug;
            _activeWorld = null!;
            _drawing = false;
        }
    }

    private void ExecutePass(RenderGraph.Step step, Scene scene, RenderFrame frame,
        RenderPipelineAsset asset, bool shadows, ID3D11DepthStencilView? waves)
    {
        var shadow = shadows ? _near.Resource : null;
        RenderResources resources = step.Stage switch
        {
            RenderStage.Shadows => new(null, null, null, null, null, shadow),
            < RenderStage.Resolve => new(_target, waves ?? _depth, null, null, null, shadow),
            _ => new(_postTarget, null, _colorView, _postDepthView, _maskView, shadow)
        };
        int inputCount=step.InputSlots?.Length??0;
        if(inputCount>_passInputs.Length)_passInputs=new ID3D11ShaderResourceView[inputCount];
        for(int i=0;i<inputCount;i++) _passInputs[i]=_passTargets[step.InputSlots![i]].Input;
        if(step.OutputSlot is int slot)
        {
            while(_passTargets.Count<=slot)_passTargets.Add(NewPostTarget(_width,_height));
            resources=resources with {Target=_passTargets[slot].Target,DepthTarget=null};
        }
        // Recording on a separate context prevents a pass from leaking shader, sampler,
        // IA or blend state into built-in draws. No command lists for the stock pipeline.
        var commands = _passCommands ??= _device.CreateDeferredContext();
        try
        {
            commands.RSSetViewport(0, 0, _width, _height);
            step.Execute!(new(this, scene, frame, asset, _device, commands, resources, _passInputs.AsSpan(0,inputCount)));
            commands.FinishCommandList(false, out var list).CheckError();
            using (list) _context.ExecuteCommandList(list, true);
        }
        catch
        {
            // Drop unfinished commands, including references to size-dependent textures.
            _passCommands = null;
            commands.Dispose();
            throw;
        }
    }
}
