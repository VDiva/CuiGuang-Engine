using CuiGuang.Core;
using System.Numerics;
using Vortice.Direct3D11;

namespace CuiGuang.Rendering;

/// <summary>Insertion points are stable across both paths, including when weather is disabled.</summary>
public enum RenderStage { Shadows, Opaque, Sky, Transparent, Weather, Resolve, PostProcess }

/// <summary>Runs once when compiling a graph, not once per frame.</summary>
public delegate void RenderFeature(RenderGraph graph);
public delegate void RenderPass(RenderContext context);

/// <summary>Read-only RGBA16F view borrowed for one render pass. XY is velocity in
/// metres per second, Z is dye, W is foam or a negative solid marker. UV=(0,0)
/// corresponds to the minimum corner of the XZ or XY square.</summary>
public readonly record struct FluidTexture(ID3D11ShaderResourceView State, Vector3 Center,
    float Size, int Resolution, bool Vertical);

/// <summary>Borrowed views, valid only within one pass. Before resolve the target is HDR and may
/// be multisampled. After resolve the inputs are single-sample and the output target is BGRA.</summary>
public readonly record struct RenderResources(
    ID3D11RenderTargetView? Target,
    ID3D11DepthStencilView? DepthTarget,
    ID3D11ShaderResourceView? Color,
    ID3D11ShaderResourceView? Depth,
    ID3D11ShaderResourceView? Mask,
    ID3D11ShaderResourceView? SunShadow);

/// <summary>Record GPU work on Commands. It has independent D3D11 state and an initial viewport.
/// Treat all inputs as borrowed and the scene as read-only.</summary>
public readonly ref struct RenderContext
{
    readonly Renderer renderer;
    /// <summary>Gets the first active field on this channel, including hidden fields.
    /// Do not dispose the view or keep it after the pass.</summary>
    public bool TryGetFluid(int channel, out FluidTexture texture) => renderer.TryGetFluid(channel, out texture);

    public RenderFrame Frame { get; }
    public Scene Scene { get; }
    public RenderPipelineAsset Asset { get; }
    public ID3D11Device Device { get; }
    public ID3D11DeviceContext Commands { get; }
    public RenderResources Resources { get; }
    /// <summary>Transient texture dependencies in declaration order. Valid only for this call.</summary>
    public ReadOnlySpan<ID3D11ShaderResourceView> Inputs { get; }

    internal RenderContext(Renderer renderer, Scene scene, RenderFrame frame, RenderPipelineAsset asset,
        ID3D11Device device, ID3D11DeviceContext commands, RenderResources resources,
        ReadOnlySpan<ID3D11ShaderResourceView> inputs = default)
    {
        this.renderer = renderer;
        Scene = scene;
        Frame = frame;
        Asset = asset;
        Device = device;
        Commands = commands;
        Resources = resources;
        Inputs = inputs;
    }
}

/// <summary>Assign a new pipeline to Renderer.Pipeline to change features. A camera can
/// override the asset without losing the features registered by the host.</summary>
public sealed class RenderPipeline
{
    public static RenderPipeline Default { get; } = new(new RenderPipelineAsset());
    public RenderPipelineAsset Asset { get; }
    readonly RenderFeature[] features;

    public RenderPipeline(RenderPipelineAsset asset, params RenderFeature[] features)
    {
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentNullException.ThrowIfNull(features);
        asset.Validate();
        if (features.Any(feature => feature == null)) throw new ArgumentException(nameof(features));
        Asset = asset;
        this.features = [.. features];
    }

    internal RenderGraph Compile(RenderPipelineAsset asset)
    {
        asset.Validate();
        var graph = new RenderGraph(asset);
        foreach (var feature in features) feature(graph);
        graph.Compile();
        return graph;
    }
}

/// <summary>Dependency graph compiled on a pipeline or project setting change. Built-in stage
/// boundaries enforce the lifetime of scene color, depth and resolved inputs.</summary>
public sealed class RenderGraph
{
    internal enum Operation
    {
        Prepare, Shadows, BeginScene, WaterReflection, ForwardOpaque, GBuffer, DeferredLighting,
        Sky, Transparent, Weather, Resolve, PostProcess, Custom
    }

    internal readonly record struct Step(string Name, Operation Op, RenderStage Stage = default,
        RenderPass? Execute = null, int? OutputSlot = null, int[]? InputSlots = null);
    readonly Dictionary<string, (Step Step, string[] Dependencies)> passes = new(StringComparer.Ordinal);
    readonly HashSet<string> transient = new(StringComparer.Ordinal);
    internal int TextureSlots { get; private set; }
    internal int CulledPasses { get; private set; }
    RenderPass? replacement;
    public RenderPipelineAsset Asset { get; }
    internal Step[] Steps { get; private set; } = [];
    internal IReadOnlyList<string> Names { get; private set; } = [];
    internal bool NeedsDepth { get; private set; }

    internal RenderGraph(RenderPipelineAsset asset) => Asset = asset;

    /// <summary>Dependencies name other custom passes. A pass may depend on a later registration,
    /// but never on a later stage. Independent passes use registration order.</summary>
    public void AddPass(string name, RenderStage after, RenderPass execute, params string[] dependsOn)
    {
        if (Steps.Length != 0) throw new InvalidOperationException("渲染图已经编译。");
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(execute);
        ArgumentNullException.ThrowIfNull(dependsOn);
        if (!Enum.IsDefined(after)) throw new ArgumentOutOfRangeException(nameof(after));
        if (Enum.IsDefined(typeof(Operation), name) ||
            !passes.TryAdd(name, (new(name, Operation.Custom, after, execute), [.. dependsOn])))
            throw new ArgumentException($"渲染阶段名称重复或已保留：{name}", nameof(name));
        if (after >= RenderStage.Resolve) NeedsDepth = true;
    }

    /// <summary>Define a pure pass writing an internal-resolution RGBA16F texture.
    /// Its output is available to dependants through RenderContext.Inputs.
    /// No side effects are allowed. Clear or overwrite the entire borrowed target.
    /// A pass with no path to a normal AddPass consumer will be removed.</summary>
    public void AddTexturePass(string name,RenderStage after,RenderPass execute,params string[] dependsOn)
    {
        AddPass(name,after,execute,dependsOn);
        transient.Add(name);
    }

    /// <summary>Replace the built-in HDR-to-BGRA conversion. Write the entire output target.</summary>
    public void SetPostProcess(RenderPass execute)
    {
        if (Steps.Length != 0 || replacement != null)
            throw new InvalidOperationException("已编译或已经指定了自定义后处理。");
        ArgumentNullException.ThrowIfNull(execute);
        replacement = execute;
        NeedsDepth = true;
    }

    internal void Compile()
    {
        var steps = new List<Step>();
        var scheduled = new HashSet<string>(StringComparer.Ordinal);
        void BuiltIn(Operation operation) => steps.Add(new(operation.ToString(), operation));
        void Insert(RenderStage stage)
        {
            var pending = passes.Values.Where(p => p.Step.Stage == stage).ToList();
            while (pending.Count != 0)
            {
                int i = pending.FindIndex(p => p.Dependencies.All(scheduled.Contains));
                if (i < 0)
                {
                    var blocked = pending[0];
                    string dependency = blocked.Dependencies.First(d => !scheduled.Contains(d));
                    throw new InvalidOperationException(
                        $"渲染阶段 {blocked.Step.Name} 的依赖 {dependency} 不存在、位于后续阶段或形成循环。");
                }
                var next = pending[i].Step;
                steps.Add(next);
                scheduled.Add(next.Name);
                pending.RemoveAt(i);
            }
        }

        BuiltIn(Operation.Prepare);
        BuiltIn(Operation.Shadows);
        Insert(RenderStage.Shadows);
        BuiltIn(Operation.BeginScene);
        if (Asset.WaterReflections && Asset.PerformanceMode != RenderPerformance.Performance) BuiltIn(Operation.WaterReflection);
        if (Asset.Path == RenderPath.Deferred)
        {
            BuiltIn(Operation.GBuffer);
            BuiltIn(Operation.DeferredLighting);
        }
        else BuiltIn(Operation.ForwardOpaque);
        Insert(RenderStage.Opaque);
        BuiltIn(Operation.Sky);
        Insert(RenderStage.Sky);
        BuiltIn(Operation.Transparent);
        Insert(RenderStage.Transparent);
        if (Asset.Weather) BuiltIn(Operation.Weather);
        Insert(RenderStage.Weather);
        BuiltIn(Operation.Resolve);
        Insert(RenderStage.Resolve);
        if (replacement == null) BuiltIn(Operation.PostProcess);
        else steps.Add(new("PostProcess", Operation.Custom, RenderStage.PostProcess, replacement));
        Insert(RenderStage.PostProcess);
        if(transient.Count!=0)
        {
            // Validate all dependencies first. Then walk the topological order
            // backwards from side-effecting consumers to find last uses.
            var end=new Dictionary<string,int>(StringComparer.Ordinal);
            for(int i=steps.Count-1;i>=0;i--)
            {
                string name=steps[i].Name;
                if(!passes.TryGetValue(name,out var pass))continue;
                if(transient.Contains(name) && !end.ContainsKey(name))continue;
                foreach(string input in pass.Dependencies)
                    if(transient.Contains(input))end.TryAdd(input,i);
            }
            var slots=new Dictionary<string,int>(StringComparer.Ordinal);
            var occupied=new List<int>();
            int write=0;
            for(int i=0;i<steps.Count;i++)
            {
                var step=steps[i];
                if(passes.TryGetValue(step.Name,out var pass))
                {
                    if(transient.Contains(step.Name))
                    {
                        if(!end.TryGetValue(step.Name,out int last)){CulledPasses++;continue;}
                        int slot=occupied.FindIndex(until=>until<i);
                        if(slot<0){slot=occupied.Count;occupied.Add(last);}
                        else occupied[slot]=last;
                        slots.Add(step.Name,slot);
                        step=step with{OutputSlot=slot};
                    }
                    step=step with{InputSlots=pass.Dependencies.Where(transient.Contains).Select(x=>slots[x]).ToArray()};
                }
                steps[write++]=step;
            }
            steps.RemoveRange(write,steps.Count-write);
            TextureSlots=occupied.Count;
            NeedsDepth=steps.Any(s=>s.Op==Operation.Custom && s.Stage>=RenderStage.Resolve);
        }
        Steps = [.. steps];
        Names = Array.AsReadOnly(Steps.Select(s => s.Name).ToArray());
    }
}
