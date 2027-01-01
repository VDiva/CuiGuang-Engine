using CuiGuang.Runtime;
using System.Numerics;

namespace CuiGuang.Core;

public sealed partial class PlaySession : IDisposable
{
    public event Action? SceneChanged;
    public event Action<GameObject, GameObject, bool>? ContactEntered;
    public event Action<GameObject, GameObject, bool>? ContactStayed;
    public event Action<GameObject, GameObject, bool>? ContactExited;
    public static PlaySession? Current { get; private set; }
    readonly Physics physics = new();
    public Physics Physics => physics;
    public static int UiVersion { get; private set; }
    public static void NotifyUIChanged() => UiVersion++;
    internal UiSession? Windows;
    internal void ResetWindows()
    {
        Windows?.Clear();
        Windows = null;
        UiInput.ResetFocus(this);
    }
    readonly HashSet<GameObject> removedActors = [];
    internal readonly HashSet<VideoPlayerComponent.VideoPlayback> VideoStreams = [];
    public ScriptRuntime Scripts { get; } = new();
    internal TweenRunner Tweens { get; }
    public Networking.NetworkManager Network { get; }
    internal readonly Queue<(GameObject Owner,string Method)> AnimationEvents=new();
    public Scene Scene { get; }
    public ProjectSettings Settings { get; private set; } = new();
    public float Elapsed { get; private set; }
    public int Score { get; private set; }
    public int Goal { get; private set; }
    public bool Won => Goal > 0 && Score >= Goal;
    public float? CompletionTime { get; private set; }
    public bool Paused { get; set; }
    public bool RestartRequested { get; private set; }
    public Action<AudioSourceComponent>? PlayAudio;
    /// <summary>Delayed weather cue with linear SFX gain, emitted on the game thread.</summary>
    public Action<float>? PlayThunder;
    public Action<Vector3>? Burst;
    internal void RemoveListeners(ScriptLibrary library)
    {
        SceneChanged = library.Detach(SceneChanged);
        ContactEntered = library.Detach(ContactEntered);
        ContactStayed = library.Detach(ContactStayed);
        ContactExited = library.Detach(ContactExited);
        ContactEntered2D = library.Detach(ContactEntered2D);
        ContactStayed2D = library.Detach(ContactStayed2D);
        ContactExited2D = library.Detach(ContactExited2D);
        PlayAudio = library.Detach(PlayAudio);
        PlayThunder = library.Detach(PlayThunder);
        Burst = library.Detach(Burst);
        Scenes?.RemoveListeners(library);
    }
    public GameObject? Find(string name)
    {
        foreach (var obj in Scene.Objects)
            if (obj.Name == name) return obj;
        return null;
    }

    // Editors may suspend the action of a rule at a breakpoint. No debugger or
    // transport is installed in exported players.
    internal Func<GameObject, VisualLogicComponent, bool>? BeforeBlueprint;
    internal void RunBlueprint(GameObject owner, VisualLogicComponent rule)
    {
        if (rule.FlowRoot is int index)
        {
            LaunchFlow(owner, rule, index);
            return;
        }
        if (BeforeBlueprint?.Invoke(owner,rule) == true) return;
        long started = ProfileStep ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        Act(rule.Action,rule.Target,owner);
        if (started != 0) RecordBlueprintNode(started, owner.Name, -1, rule.Action);
    }

    public PlaySession(Scene scene)
    {
        Scene = scene;
        Tweens = new(scene);
        Network = new(this);
        Scripts.Network = Network;
        Goal = scene.Objects.Where(o => o.ActiveInHierarchy).Sum(o => o.Get<PickupComponent>()?.Points ?? 0);
    }
    internal void RemoveNetworkTree(GameObject root)
    {
        removedActors.UnionWith(Scene.DescendantsOf(root));
        removedActors.Add(root);
        Scene.RemoveTree(root);
        // ScriptRuntime reconciles removed objects before its next update. Removing
        // entries from the active iteration here could skip another script's Update.
    }
    public void Start(ScriptLibrary? library = null, string? projectRoot = null)
    {
        Settings = ProjectSettings.Load(projectRoot);
        foreach (var pair in Settings.PhysicsLayers.DisabledCollisions)
            physics.SetLayerCollision(pair.First, pair.Second, false);
        physics.UseBepu3D = Settings.UseBepu3D;
        Current = this;
        try
        {
            Scenes = new(this, projectRoot);
            Time.time = Time.deltaTime = 0;
            Time.unscaledTime = Time.unscaledDeltaTime = 0;
            Time.timeScale = 1;
            Time.frameCount = 0;
            LoadPlayerOptions(projectRoot);
            Input.ResetPointerState();
            UiInput.TextInput = null;
            Input.Sample([], default, []); Input.Sample([], default, []);
            Resources.Bind(new AssetIndex(projectRoot));
            NotifyUIChanged();
            Scene.Start();
            Scripts.Bind(Scene, library, configureNetwork: false);
            Scenes.Initial();
            Network.Configure();
            foreach (var obj in Scene.Objects)
            {
                foreach (var component in obj.Components)
                    if (component is VideoPlayerComponent video) video.Playback?.TrackStream(this);
                if (obj.ActiveInHierarchy && obj.Get<AudioSourceComponent>() is { PlayOnStart: true } audio)
                    PlayAudio?.Invoke(audio);
            }
        }
        catch
        {
            try
            {
                Scenes?.Stop();
                Scenes = null;
                Network.Reset();
                Scripts.Stop();
            }
            catch { }
            finally
            {
                ReleaseVirtualLists();
                ResetWindows();
                Tweens.Clear();
                foreach (var request in VideoStreams) request.StopStream(stopping: true);
                if (Current == this) { Resources.Bind(null); Current = null; }
                physics.Dispose();
            }
            throw;
        }
    }

    /// <summary>Use the exact HUD component, even if a GameObject has multiple button actions.</summary>
    public bool ClickHud(GameObject owner, HudComponent spec)
    {
        if (spec.Kind != HudKind.Button || !owner.ActiveInHierarchy || !spec.Enabled || (spec.OnlyOnWin && !Won)
            || !owner.Components.Contains(spec) || !Scene.Objects.Contains(owner)
            || !spec.Interactable || !UiInput.Allows(owner,false)) return false;
        Act(spec.Click, spec.Target, owner);
        try { spec.RaiseClicked(); }
        catch (Exception error) { Debug.Log($"{owner.Name}.onClick · {ScriptRuntime.FormatError(error)}"); }
        return true;
    }

    public void Act(GameAction action, string name, GameObject owner)
    {
        var target = string.IsNullOrWhiteSpace(name) ? owner : Find(name);
        switch (action)
        {
            case GameAction.Restart: RestartRequested = true; break;
            case GameAction.Pause: Paused = !Paused; break;
            case GameAction.AddScore: Score++; break;
            case GameAction.ToggleObject when target != null && !World.IsCamera(target): target.Enabled = !target.Enabled; break;
            case GameAction.Jump when target?.Get<RigidBodyComponent>() is { } body:
                body.AddImpulse(new Vector3(0, 6 * body.Mass, 0)); break;
            case GameAction.PlaySound when target?.Get<AudioSourceComponent>() is { } audio:
                try { PlayAudio?.Invoke(audio); }
                finally { Scene.InvalidateCrowd(); }
                break;
            case GameAction.PlayVideo: target?.Get<VideoPlayerComponent>()?.Play(); break;
            case GameAction.PauseVideo: target?.Get<VideoPlayerComponent>()?.Pause(); break;
            case GameAction.ResumeVideo: target?.Get<VideoPlayerComponent>()?.Resume(); break;
            case GameAction.StopVideo: target?.Get<VideoPlayerComponent>()?.Stop(); break;
        }
    }

    internal void Contact(GameObject a, GameObject b, bool trigger)
    {
        Scripts.Event(trigger ? "OnTriggerEnter" : "OnCollisionEnter", a, b);
        ContactEntered?.Invoke(a, b, trigger);
        var kind = trigger ? EventKind.Trigger : EventKind.Collision;
        foreach (var component in a.Components)
            if (component is VisualLogicComponent { Enabled: true } rule && rule.Event == kind)
                RunBlueprint(a, rule);
        if (a.Get<PickupComponent>() is { } pickup && a.Enabled &&
            (string.IsNullOrEmpty(pickup.Collector) || pickup.Collector == b.Name))
        {
            a.Enabled = false; Score += pickup.Points;
            Burst?.Invoke(a.WorldPosition);
            if (a.Get<AudioSourceComponent>() is { } audio) PlayAudio?.Invoke(audio);
        }
    }

    internal bool ObservesStay => ContactStayed != null || Scripts.HasScripts;
    internal bool ObservesExit => ContactExited != null || Scripts.HasScripts;

    internal void ContactStay(GameObject a, GameObject b, bool trigger)
    {
        Scripts.Event(trigger ? "OnTriggerStay" : "OnCollisionStay", a, b);
        ContactStayed?.Invoke(a, b, trigger);
    }

    internal void ContactExit(GameObject a, GameObject b, bool trigger)
    {
        Scripts.Event(trigger ? "OnTriggerExit" : "OnCollisionExit", a, b);
        ContactExited?.Invoke(a, b, trigger);
    }

    public void DispatchCollisionStay(GameObject a, GameObject b) => ContactStay(a, b, trigger: false);
    public void DispatchCollisionExit(GameObject a, GameObject b) => ContactExit(a, b, trigger: false);
    public void DispatchTriggerStay(GameObject a, GameObject b) => ContactStay(a, b, trigger: true);
    public void DispatchTriggerExit(GameObject a, GameObject b) => ContactExit(a, b, trigger: true);

    // Detail counters overlap the stages above them (e.g. path searches run inside Update).
    internal readonly record struct StepTimes(double loading, double fixedPhysics, double scripts, double animation, double components,
        int navPlans = 0, double navMs = 0, int navExpanded = 0, int layoutPasses = 0, double layoutMs = 0,
        int blueprintNodes = 0, double blueprintMs = 0, string? blueprintHotNode = null, double blueprintHotMs = 0);
    internal StepTimes LastStepTimes;
    internal bool ProfileStep;
    internal void RecordPlan(long start, int expanded) => LastStepTimes = LastStepTimes with
    {
        navPlans = LastStepTimes.navPlans + 1,
        navMs = LastStepTimes.navMs + System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds,
        navExpanded = LastStepTimes.navExpanded + expanded
    };
    internal void RecordLayout(long start) => LastStepTimes = LastStepTimes with
    {
        layoutPasses = LastStepTimes.layoutPasses + 1,
        layoutMs = LastStepTimes.layoutMs + System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds
    };
    internal void RecordBlueprintNode(long start, string owner, int index, GameAction? action = null)
    {
        double elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        bool hottest = LastStepTimes.blueprintNodes == 0 || elapsed > LastStepTimes.blueprintHotMs;
        LastStepTimes = LastStepTimes with
        {
            blueprintNodes = LastStepTimes.blueprintNodes + 1,
            blueprintMs = LastStepTimes.blueprintMs + elapsed,
            blueprintHotMs = hottest ? elapsed : LastStepTimes.blueprintHotMs,
            blueprintHotNode = hottest ? $"{(owner is { Length: > 64 } ? owner[..64] : owner)} · {action?.ToString() ?? $"#{index+1}"}"
                : LastStepTimes.blueprintHotNode
        };
    }
    public void Step(float dt)
    {
        if (!float.IsFinite(dt)) throw new ArgumentOutOfRangeException(nameof(dt));
        bool trace=ProfileStep;
        long Stamp() => trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        const double ms=1000;
        double scaleMs=trace ? ms/System.Diagnostics.Stopwatch.Frequency : 0;
        if (trace) LastStepTimes = default;
        long begin=Stamp();
        Scripts.BeginFrame();
        Resources.Pump(this);
        float unscaledDt = Math.Max(dt, 0f);
        Scenes?.Tick();
        Windows?.Tick(unscaledDt);
        long loaded=Stamp();
        if (trace) LastStepTimes=LastStepTimes with { loading=(loaded-begin)*scaleMs };
        // A hidden object can disappear before any view has opened its stream.
        foreach (var request in VideoStreams) request.StopStream(stopping: false);
        Network.Poll();
        UiInput.ScrollViews(this);
        UiInput.EditFocused(this);
        if (Paused)
        {
            Tweens.Tick(0, unscaledDt);
            if (!Input.anyKeyDown) return;
            foreach (var owner in Scene.Objects)
            {
                if (!owner.ActiveInHierarchy) continue;
                foreach (var component in owner.Components)
                    if (component is VisualLogicComponent { Enabled: true, Event: EventKind.KeyPress } logic &&
                        Input.GetKeyDown(logic.Key) && PauseControl(logic))
                        RunBlueprint(owner, logic);
            }
            return;
        }
        if (RestartRequested) return;
        Time.frameCount++;
        Time.unscaledDeltaTime = unscaledDt;
        Time.unscaledTime += unscaledDt;
        float scale = float.IsFinite(Time.timeScale) ? Math.Clamp(Time.timeScale, 0f, 100f) : 1f;
        dt = Math.Clamp(unscaledDt, 0f, .1f) * scale;
        Elapsed += dt; Time.time = Elapsed; Time.deltaTime = dt;
        AdvanceFlows(dt);
        // 1. FixedUpdate + Physics first
        long fixedBegin=Stamp();
        physics.Step(this, dt);
        // A collision callback can despawn an actor while Physics is iterating its body arrays.
        if (removedActors.Count != 0)
        {
            physics.Forget(removedActors);
            removedActors.Clear();
        }
        // 2. Variable-rate Update + Scene components + Animation events
        long update=Stamp();
        Scripts.Event("Update");
        long components=Stamp();
        var measured=Scene;
        if(trace) { measured.MeasureAnimation=true; measured.AnimationTicks=0; }
        try { measured.Update(dt); }
        finally { if(trace) measured.MeasureAnimation=false; }
        long late=Stamp();
        while (AnimationEvents.TryDequeue(out var marker)) Scripts.Event(marker.Method, marker.Owner);
        Tweens.Tick(dt, unscaledDt);
        // 3. Coroutines + LateUpdate + UI Navigation + EndOfFrame
        Scripts.Jobs("Frame");
        Scripts.Event("LateUpdate");
        UiInput.Navigation(this);
        Scripts.EndFrame();
        Tweens.EndFrame();
        if (trace)
            LastStepTimes=LastStepTimes with
            {
                fixedPhysics=(update-fixedBegin)*scaleMs,
                scripts=(components-update+Stamp()-late)*scaleMs,
                animation=measured.AnimationTicks*scaleMs,
                components=Math.Max(0,late-components-measured.AnimationTicks)*scaleMs
            };
        Network.Flush(Time.unscaledDeltaTime);
        TimelineComponent.ResolveCamera(this, dt);
        if (Won) CompletionTime ??= Elapsed;
    }

    public void Dispose()
    {
        BeforeBlueprint = null;
        ClearFlows();
        try
        {
            Scenes?.Stop();
            Scenes = null;
            Scripts.Event("OnApplicationQuit");
            Network.Reset();
            Scripts.Stop();
        }
        finally
        {
            ReleaseVirtualLists();
            ResetWindows();
            Tweens.Clear();
            Input.ResetPointerState();
            foreach (var request in VideoStreams) request.StopStream(stopping: true);
            if (Current == this) { Resources.Bind(null); Current = null; }
            physics.Dispose();
        }
    }
}
