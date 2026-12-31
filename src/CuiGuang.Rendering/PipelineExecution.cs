using CuiGuang.Core;
using Vortice.Direct3D11;
using Op = CuiGuang.Rendering.RenderGraph.Operation;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    private RenderGraph? _graph;
    private ID3D11DeviceContext? _passCommands;
    private bool _drawing;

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

    private ID3D11Texture2D DrawScene(Scene scene, RenderFrame frame, bool uiDepth = false, bool overlay = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_drawing) throw new InvalidOperationException("渲染阶段不能递归提交帧。");
        _drawing = true;
        try
        {
            var asset = frame.Pipeline ?? Pipeline.Asset;
            if (_graph == null || _graph.Asset != asset)
            {
                _graph = Pipeline.Compile(asset);
                if (asset.Path == RenderPath.Forward) ReleaseDeferred();
            }
            FrameData constants = default;
            ID3D11DepthStencilView? waves = null;
            bool capturedDepth = false;
            foreach (var step in _graph.Steps)
            {
                switch (step.Op)
                {
                    case Op.Prepare: PrepareFrame(scene, frame, asset, out constants); break;
                    case Op.Shadows: DrawShadows(ref constants); break;
                    case Op.BeginScene: BeginScene(frame); break;
                    case Op.WaterReflection:
                        if (constants.WaterMirror.Y > 0) DrawWaterReflection(constants);
                        break;
                    case Op.GBuffer:
                        BeginDeferred();
                        DrawOpaque(frame, constants);
                        break;
                    case Op.DeferredLighting: ShadeDeferred(); break;
                    case Op.ForwardOpaque: DrawOpaque(frame, constants); break;
                    case Op.Sky: DrawSky(); break;
                    case Op.Transparent: DrawTransparent(frame, out waves, out capturedDepth); break;
                    case Op.Weather: DrawWeather(constants); break;
                    case Op.Resolve:
                        bool needDepth = uiDepth || _graph.NeedsDepth ||
                            (asset.PostProcessing && frame.ViewMode == SceneViewMode.Lit && frame.Time >= -5 && !frame.Wireframe);
                        ResolveScene(constants, needDepth, waves, capturedDepth);
                        break;
                    case Op.PostProcess: PostProcess(ref constants, asset.PostProcessing); break;
                    case Op.Custom:
                        ExecutePass(step, scene, frame, asset, constants.Flags.Y != 0, waves);
                        // Refraction can cache the original opaque depth before these passes.
                        // A custom draw may update it, so resolve again for post and UI.
                        if (step.Stage is RenderStage.Transparent or RenderStage.Weather) capturedDepth = false;
                        break;
                    default: throw new InvalidOperationException(step.Name);
                }
            }
            MarkGpu(4);
            if (!overlay) EndGpuFrame();
            return _postColor;
        }
        finally { _drawing = false; }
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
        // Recording on a separate context prevents a pass from leaking shader, sampler,
        // IA or blend state into built-in draws. No command lists for the stock pipeline.
        var commands = _passCommands ??= _device.CreateDeferredContext();
        try
        {
            commands.RSSetViewport(0, 0, _width, _height);
            step.Execute!(new(scene, frame, asset, _device, commands, resources));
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
