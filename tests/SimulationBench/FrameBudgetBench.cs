using System.Diagnostics;
using System.Numerics;
using CuiGuang.Core;

static class FrameBudgetBench
{
    const float Step = 1f / 60;
    const int Frames = 600, Warm = 160;

    static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    public static void Check()
    {
        CheckCameraOrder();
        var (scene, scroll, labels) = ListScene(40);
        var owner = new GameObject("switch");
        var graph = new BlueprintAsset
        {
            Nodes = [new(true, 0, 0, new() { Key = "F" }), new(false, 0, 0, new()) { Flow = new(FlowOp.Set, "ok", 1) }],
            Edges = [new(0, 1, true)]
        };
        owner.Components.AddRange(graph.Compile());
        scene.AddObject(owner);
        var row = scene.Objects[2];
        row.Add(new ScriptComponent { ClassName = nameof(LateLayoutProbe) });
        using var scripts = new ScriptLibrary(File.ReadAllBytes(typeof(LateLayoutProbe).Assembly.Location));
        using var play = new PlaySession(scene) { ProfileStep = true };
        play.Start(scripts);
        var old = UiLayout.MeasureText;
        int calls = 0;
        UiLayout.MeasureText = (text, width) =>
        {
            calls++;
            float w = text.DisplayText(play).Length * text.FontSize * (text.TextStyle().FontFamily == "Wide" ? 2 : 1);
            return new(w, MathF.Max(1, MathF.Ceiling(w / width)) * text.FontSize);
        };
        try
        {
            CuiGuang.Input.Sample(["F"]);
            play.Step(Step);
            CuiGuang.Input.Sample([]);
            Require(play.LastStepTimes.blueprintNodes == 2 && play.LastStepTimes.blueprintHotNode?.Contains("switch") == true &&
                play.BlueprintVariables(owner)["ok"] == 1, "Blueprint node timings");
            Require(play.LastStepTimes.layoutPasses == 1 && calls == 2*labels.Length, "Initial layout");
            UiBox Box()
            {
                Require(UiLayout.TryResolve(row, 800, 600, out var result), "Unresolvable row");
                return result;
            }
            var before = Box();
            scroll.ScrollOffset = new(0, 30);
            play.Step(Step);
            var view = UiView.Game(scene, 800, 600);
            var after = Box();
            Require(play.LastStepTimes is { layoutPasses: 0, blueprintNodes: 0 } && calls == 2*labels.Length &&
                Math.Abs(before.Y - after.Y - 30) < .01f, "Scroll modified the layout or failed to reset counters");
            var visible = scene.Objects[6];
            Require(view.TryProject(visible, out var quad) && quad.TryHit((quad.A+quad.C)/2, out _), "Scroll hit box");
            play.Step(Step);
            Require(labels[0].Text.Length == 100 && play.LastStepTimes.layoutPasses == 0, "LateUpdate did not run after layout");
            _ = UiView.Game(scene, 800, 600);
            Require(play.LastStepTimes.layoutPasses == 1 && calls == 2*labels.Length + 2 && Box().Height > before.Height,
                "A late text edit must invalidate only the edited label's measurements");
            void Compare()
            {
                _ = UiView.Game(scene, 800, 600);
                var actual = Box();
                UiLayout.Rebuild(scene, 800, 600);
                Require(actual == Box(), "Cached and forced layout differ");
            }
            labels[0].FontSize++;
            Compare();
            float oldHeight = Box().Height;
            labels[0].Typography = new UiTextStyle { FontFamily = "Wide" };
            Compare();
            Require(Box().Height > oldHeight, "Font family did not invalidate text metrics");
            float visibleHeight = scroll.FittedContent!.Value.Y;
            row.Enabled = false;
            _ = UiView.Game(scene, 800, 600);
            Require(scroll.FittedContent.Value.Y < visibleHeight, "Hidden row retained its layout slot");
            labels[0].Typography = null;
            labels[0].Text = "restored";
            row.Enabled = true;
            Compare();
            Require(Box().Height < oldHeight, "Edits to a hidden row were not applied on reactivation");
            var group = scene.Objects[1].Components.OfType<UiControllerComponent>().Single(c=>c.Kind==UiControllerKind.VerticalLayoutGroup);
            group.ReverseArrangement = true;
            Compare();
            row.Get<RectTransformComponent>()!.Pivot = new(.3f,.4f);
            Compare();
            group.Padding = new(12);
            Compare();
            row.Components.Add(new UiControllerComponent { Kind=UiControllerKind.LayoutElement, PreferredHeight=60 });
            Compare();
            row.Components.RemoveAt(row.Components.Count-1);
            Compare();
            labels[0].Text = "{score}";
            Compare();
            int previous = calls;
            _ = UiView.Game(scene, 460, 360);
            Require(calls > previous, "Resizing must update text wrapping");

            // An ordinary row has no script or controller. Replacing an entry
            // in-place is legal and does not bump the scene's structure version.
            row = scene.Objects[3];
            Compare();
            var replacement = new HudComponent { Text = new string('a', 180), Kind = HudKind.Label };
            row.Components[1] = replacement;
            Compare();
            play.Step(Step);
            Require(replacement.Started, "New HUD on a running row did not start");
            replacement.Enabled = false;
            Compare();
            replacement.Enabled = true;
            replacement.Widget = new UiWidget { Kind = UiKind.Image };
            Compare();
            replacement.Widget = null;
            Compare();
            row.Get<RectTransformComponent>()!.Pivot = new(.2f,.6f);
            Compare();
            replacement.Text = "{score}";
            Compare();
            previous = calls;
            play.Act(GameAction.AddScore, "", row);
            _ = UiView.Game(scene, 800, 600);
            Require(calls == previous + 4, "Both token labels must follow the live score");
            UiLayout.MeasureText = (_, _) => new(65,47);
            Compare();
            Require(Box().Height == 47, "Changed text measurer was ignored");
            row.Components[1] = new RotateComponent();
            var rotation = row.Rotation;
            play.Step(Step);
            Require(row.Rotation != rotation, "Replacing the label with an active behaviour must resume updates");
            Compare();
        }
        finally
        {
            CuiGuang.Input.Sample([]);
            UiLayout.MeasureText = old;
        }
        Console.WriteLine("PASS  UI cache invalidation, scroll projection, blueprint and layout counters");
    }

    internal static (Scene, UiControllerComponent, HudComponent[]) ListScene(int count)
    {
        var scene = new Scene();
        var canvas = new GameObject("canvas");
        canvas.Add(new RectTransformComponent());
        canvas.Add(new CanvasComponent());
        scene.AddObject(canvas);
        var panel = new GameObject("list") { Parent = canvas };
        panel.Add(new RectTransformComponent { AnchorMin = Vector2.Zero, AnchorMax = Vector2.One, SizeDelta = Vector2.Zero });
        var scroll = panel.Add(new UiControllerComponent { Kind = UiControllerKind.ScrollView });
        panel.Add(new UiControllerComponent { Kind = UiControllerKind.VerticalLayoutGroup, ChildForceExpandHeight = false });
        panel.Add(new UiControllerComponent { Kind = UiControllerKind.ContentSizeFitter, HorizontalFit = UiFitMode.Unconstrained });
        scene.AddObject(panel);
        var labels = new HudComponent[count];
        for (int i=0; i<count; i++)
        {
            var item = new GameObject("item") { Parent=panel };
            item.Add(new RectTransformComponent());
            labels[i] = item.Add(new HudComponent { Kind=HudKind.Label, Text=$"背包 · 道具 {i}" });
            scene.AddObject(item);
        }
        return (scene, scroll, labels);
    }

    public static void LongList()
    {
        var (scene, scroll, labels) = ListScene(1000);
        using var play = new PlaySession(scene) { ProfileStep = true };
        play.Start();
        foreach (string mode in new[] { "idle", "scroll", "edit" })
            Measure($"UI 1000 rows {mode}", i =>
            {
                if (mode == "scroll") scroll.ScrollOffset = new(0, i * 8);
                if (mode == "edit") labels[500].Text = i%2 == 0 ? "A" : "B";
                play.Step(Step);
                _ = UiView.Game(scene,800,600);
                var info = play.LastStepTimes;
                Require(info.layoutPasses == (mode == "edit" ? 1 : 0) || i == 0, "Repeated layout");
                return (info.layoutPasses, info.layoutMs, 0);
            });
    }

    static void CheckCameraOrder()
    {
        var scene = new Scene();
        using var play = new PlaySession(scene);
        play.Start();
        Require(World.FindMainCamera(scene) == null, "Unexpected empty camera");
        var rig = new GameObject("rig") { Persistent = true };
        var child = new GameObject("persistent") { Parent = rig };
        var lens = child.Add(new CameraComponent { Depth = 100 });
        var level = new GameObject("level");
        var secondary = level.Add(new CameraComponent { IsMain = false });
        var legacy = new GameObject("legacy") { Source = World.Camera };
        scene.AddObject(rig);
        scene.AddObject(child);
        scene.AddObject(level);
        Require(World.FindMainCamera(scene) == level, "Persistent rig overrode level");
        scene.AddObject(legacy);
        Require(World.FindMainCamera(scene) == legacy, "Legacy camera lost priority over secondary");
        secondary.IsMain = true;
        Require(World.FindMainCamera(scene) == level, "Main camera lost priority over legacy");
        var equal = new GameObject("equal");
        equal.Add(new CameraComponent { Depth = secondary.Depth });
        scene.AddObject(equal);
        Require(World.FindMainCamera(scene) == equal, "Camera depth tie order changed");
        equal.Enabled = legacy.Enabled = secondary.Enabled = false;
        Require(World.FindMainCamera(scene) == child, "Persistent camera not selected");
        lens.Enabled = false;
        Require(World.FindMainCamera(scene) == level, "Expected first disabled level camera");
        level.Components.Clear();
        Require(World.FindMainCamera(scene) == legacy, "Camera removal not visible");
    }

    public static void ColdCrowd(bool prewarm, bool dynamics)
    {
        long start = Stopwatch.GetTimestamp();
        var scene = new Scene();
        for (int i = 0; i < 1024; i++)
        {
            var agent = new GameObject("agent") { Position = new((i%32-16)*2,0,i/32*2) };
            agent.Add(new NavAgentComponent { Target="goal" });
            scene.AddObject(agent);
        }
        scene.AddObject(new GameObject("goal") { Position = new(0,0,200) });
        using var play = new PlaySession(scene) { ProfileStep = true };
        play.Start();
        double setup = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        double prepare = 0;
        if (prewarm || dynamics)
        {
            start = Stopwatch.GetTimestamp();
            Require(play.Physics.PrewarmBepu3D(dynamics), "Bepu disabled");
            prepare = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        var results = new (double ms, double physics, double update, double jit)[63];
        for (int i = 0; i < results.Length; i++)
        {
            if (i == 61)
                scene.AddObject(new GameObject("late") { Position = new(500,0,0),
                    Components = { new ColliderComponent { Static = true } } });
            if (i == 62)
                scene.AddObject(new GameObject("dynamic") { Position = new(500,.99f,0),
                    Components = { new ColliderComponent(), new RigidBodyComponent() } });
            var jit = System.Runtime.JitInfo.GetCompilationTime(currentThread:true);
            start = Stopwatch.GetTimestamp();
            play.Step(Step);
            var t = play.LastStepTimes;
            results[i] = (Stopwatch.GetElapsedTime(start).TotalMilliseconds,t.fixedPhysics,t.components,
                (System.Runtime.JitInfo.GetCompilationTime(currentThread:true)-jit).TotalMilliseconds);
            if (i == 0) Require(t.navPlans == 1024, "Missing initial plans");
            if (i == 61) Require(play.Physics.BepuBackend?.BodyCount == 1, "Missing late collider");
        }
        Require(play.Physics.BepuBackend is { BodyCount: 2, LastStepContacts.Count: > 0 }, "Missing dynamic contact");
        var early = results[1..61].Select(r => r.ms).Order().ToArray();
        Console.WriteLine(FormattableString.Invariant(
            $"CrowdCold 1024 setup={setup:F3}ms first={results[0].ms:F3}ms fixed={results[0].physics:F3}ms components={results[0].update:F3}ms mainJit={results[0].jit:F3}ms next60p95={early[56]:F3}ms firstCollider={results[61].ms:F3}ms firstContact={results[62].ms:F3}ms prewarm={prepare:F3}ms"));
    }

    public static void Crowd(bool stages = false)
    {
        // Keep the original short avoidance test separate. Here each case
        // crosses several expiry intervals and includes a target-last variant.
        foreach (var (n, props, wall, last) in new[]
            { (512,0,false,false), (1024,0,false,true), (512,4096,false,true), (64,0,true,false) })
        {
            var scene = new Scene();
            var target = new GameObject("goal") { Position = new(0,0,wall ? 42 : 200) };
            if (!last) scene.AddObject(target);
            var agents = new NavAgentComponent[n];
            for (int i=0; i<n; i++)
            {
                var actor = new GameObject("agent") { Position = wall ?
                    new((i%8-3.5f)*1.2f,0,-i/8*1.2f) : new((i%32-16)*2,0,i/32*2) };
                agents[i] = actor.Add(new NavAgentComponent { Target="goal" });
                scene.AddObject(actor);
            }
            for (int i=0; i<props; i++)
                scene.AddObject(new GameObject("prop") { Components = { new MeshRendererComponent() } });
            if (wall)
                scene.AddObject(new GameObject("wall") { Position = new(0,.5f,30),
                    Components = { new ColliderComponent { Static = true, Size = new(6,1,1) } } });
            if (last) scene.AddObject(target);
            using var play = new PlaySession(scene) { ProfileStep = true };
            play.Start();
            int replans = 0;
            Measure($"Crowd {n} props={props} wall={wall} last={last}", i =>
            {
                play.Step(Step);
                var info = play.LastStepTimes;
                if (i >= Warm) replans += info.navPlans;
                return (info.navPlans, info.navMs, info.navExpanded);
            }, stages ? play : null);
            Require(replans >= n*6 && agents.All(a => a.CurrentPath.Count != 0), "Missing periodic plans");
        }
    }

    internal static void Measure(string name, Func<int,(int count,double work,int expanded)> tick,
        PlaySession? profile = null)
    {
        var samples = new double[Frames];
        var stages = profile == null ? null : new PlaySession.StepTimes[Frames];
        var active = new List<double>(Frames);
        int calls = 0, visited = 0;
        long bytes = 0;
        double total = 0;
        for (int i=0; i<Warm+Frames; i++)
        {
            long allocated = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
            var result = tick(i);
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (i < Warm) continue;
            bytes += GC.GetAllocatedBytesForCurrentThread() - allocated;
            samples[i-Warm] = ms;
            if (stages != null) stages[i-Warm] = profile!.LastStepTimes;
            if (result.count > 0) active.Add(ms);
            calls += result.count;
            total += result.work;
            visited += result.expanded;
        }
        if (stages != null)
        {
            // Select the same slow frames for all stages before sorting the timings.
            var slow = Enumerable.Range(0, Frames).OrderByDescending(i => samples[i]).Take((Frames+99)/100).ToArray();
            Console.WriteLine($"Slowest 1% {name} n={slow.Length} mean={slow.Average(i=>samples[i]):F3}ms " +
                $"fixed={slow.Average(i=>stages[i].fixedPhysics):F3}ms components={slow.Average(i=>stages[i].components):F3}ms " +
                $"animation={slow.Average(i=>stages[i].animation):F3}ms scripts={slow.Average(i=>stages[i].scripts):F3}ms " +
                $"nav={slow.Average(i=>stages[i].navMs):F3}ms plans={slow.Sum(i=>stages[i].navPlans)}");
        }
        Array.Sort(samples);
        active.Sort();
        Console.WriteLine($"{name} n={Frames} p50={samples[Frames/2]:F3}ms p95={samples[Frames*95/100-1]:F3}ms " +
            $"p99={samples[Frames*99/100-1]:F3}ms max={samples[^1]:F3}ms >16.67ms={samples.Count(t=>t>1000d/60)} " +
            $"alloc={bytes/Frames}B/step activeFrames={active.Count} activeMedian={(active.Count == 0 ? 0 : active[active.Count/2]):F3}ms " +
            $"calls={calls} workTotal={total:F3}ms expanded={visited}");
    }
}

public sealed class LateLayoutProbe : CuiGuang.Behaviour
{
    int frame;
    void LateUpdate()
    {
        if (++frame == 3) gameObject.Get<HudComponent>()!.Text = new string('X',100);
    }
}
