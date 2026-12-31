using System.Numerics;

namespace CuiGuang.Core;

public sealed partial class PlaySession : IDisposable
{
    public event Action? SceneChanged;
    public static PlaySession? Current { get; private set; }
    readonly Physics physics = new();
    readonly HashSet<GameObject> removedActors = [];
    internal readonly HashSet<VideoPlayerComponent.VideoPlayback> VideoStreams = [];
    public ScriptRuntime Scripts { get; } = new();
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
    public Action<Vector3>? Burst;
    public GameObject? Find(string name) => Scene.Objects.FirstOrDefault(o => o.Name == name);

    public PlaySession(Scene scene)
    {
        Scene = scene;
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
        Current = this;
        Scenes = new(this,projectRoot);
        Time.time = Time.deltaTime = 0;
        Time.unscaledTime = Time.unscaledDeltaTime = 0;
        Time.timeScale = 1;
        Time.frameCount = 0;
        Input.Sample([],default,[]); Input.Sample([],default,[]);
        global::FrameWork.FrameworkLauncher.Start(Scene, projectRoot);
        Scene.Start();
        Scripts.Bind(Scene, library);
        Scenes.Initial();
        Network.Configure();
        foreach (var obj in Scene.Objects)
        {
            foreach (var component in obj.Components)
                if (component is VideoPlayerComponent video) video.Playback?.TrackStream(this);
            if (obj.ActiveInHierarchy && obj.Get<AudioSourceComponent>() is {PlayOnStart:true} audio)
                PlayAudio?.Invoke(audio);
        }
    }

    /// <summary>Use the exact HUD component, even if a GameObject has multiple button actions.</summary>
    public bool ClickHud(GameObject owner, HudComponent spec)
    {
        if (spec.Kind != HudKind.Button || !owner.ActiveInHierarchy || !spec.Enabled || (spec.OnlyOnWin && !Won)
            || !owner.Components.Contains(spec) || !Scene.Objects.Contains(owner)
            || UnityEngine.GameObject.Wrap(owner).View(spec) is not UnityEngine.UI.Button button
            || !button.IsInteractable()) return false;
        Act(spec.Click, spec.Target, owner);
        try { button.onClick?.Invoke(); }
        catch (Exception error) { Debug.Log($"{owner.Name}.onClick · {error.GetBaseException().Message}"); }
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
            case GameAction.ToggleObject when target != null && target.Source != World.Camera: target.Enabled = !target.Enabled; break;
            case GameAction.Jump when target?.Get<RigidBodyComponent>() is { } body:
                body.AddImpulse(new Vector3(0, 6 * body.Mass, 0)); break;
            case GameAction.PlaySound when target?.Get<AudioSourceComponent>() is { } audio: PlayAudio?.Invoke(audio); break;
            case GameAction.PlayVideo: target?.Get<VideoPlayerComponent>()?.Play(); break;
            case GameAction.PauseVideo: target?.Get<VideoPlayerComponent>()?.Pause(); break;
            case GameAction.ResumeVideo: target?.Get<VideoPlayerComponent>()?.Resume(); break;
            case GameAction.StopVideo: target?.Get<VideoPlayerComponent>()?.Stop(); break;
        }
    }

    internal void Contact(GameObject a, GameObject b, bool trigger)
    {
        Scripts.Event(trigger ? "OnTriggerEnter" : "OnCollisionEnter", a, b);
        global::FrameWork.FrameworkLauncher.Contact(Scene, a, trigger);
        var kind = trigger ? EventKind.Trigger : EventKind.Collision;
        foreach (var rule in a.Components.OfType<VisualLogicComponent>())
            if (rule.Enabled && rule.Event == kind) Act(rule.Action, rule.Target, a);
        if (a.Get<PickupComponent>() is { } pickup && a.Enabled &&
            (string.IsNullOrEmpty(pickup.Collector) || pickup.Collector == b.Name))
        {
            a.Enabled = false; Score += pickup.Points;
            Burst?.Invoke(a.WorldPosition);
            if (a.Get<AudioSourceComponent>() is { } audio) PlayAudio?.Invoke(audio);
        }
    }

    public void Step(float dt)
    {
        if (!float.IsFinite(dt)) throw new ArgumentOutOfRangeException(nameof(dt));
        dt=Math.Max(dt,0);
        global::FrameWork.ABMrg.AdvanceScene();
        Scenes?.Tick();
        // A hidden object can disappear before any view has opened its stream.
        foreach (var request in VideoStreams) request.StopStream(stopping:false);
        Network.Poll();
        UiInput.EditFocused(this);
        if (Input.GetKeyDown("R") && Goal > 0) RestartRequested = true;
        if (Paused)
        {
            global::FrameWork.FrameworkLauncher.Tick(Scene, dt, true);
            foreach (var owner in Scene.Objects.Where(o => o.ActiveInHierarchy))
                foreach (var logic in owner.Components.OfType<VisualLogicComponent>())
                    if (logic is {Enabled:true, Event:EventKind.KeyPress, Action:GameAction.Pause} && Input.GetKeyDown(logic.Key)) Paused = false;
            return;
        }
        if (RestartRequested) return;
        Time.frameCount++;
        Time.unscaledDeltaTime = dt;
        Time.unscaledTime += dt;
        dt = Math.Clamp(dt * Time.timeScale, 0, .1f);
        Elapsed += dt; Time.time = Elapsed; Time.deltaTime = dt;
        global::FrameWork.FrameworkLauncher.Tick(Scene, Time.unscaledDeltaTime);
        Scripts.Event("Update");
        Scene.Update(dt);
        while(AnimationEvents.TryDequeue(out var marker)) Scripts.Event(marker.Method,marker.Owner);
        physics.Step(this, dt);
        // A collision callback can despawn an actor while Physics is iterating its body arrays.
        if (removedActors.Count != 0)
        {
            physics.Forget(removedActors);
            removedActors.Clear();
        }
        Scripts.Jobs("Frame");
        Scripts.Event("LateUpdate");
        global::FrameWork.FrameworkLauncher.LateUpdate(Scene);
        UiInput.Navigation(this);
        Scripts.EndFrame();
        Network.Flush(Time.unscaledDeltaTime);
        TimelineComponent.ResolveCamera(Scene);
        if (Won) CompletionTime ??= Elapsed;
    }

    public void Dispose()
    {
        try
        {
            Scenes?.Stop();
            Scenes = null;
            Scripts.Event("OnApplicationQuit");
            Network.Reset();
            Scripts.Stop();
            global::FrameWork.FrameworkLauncher.Stop(Scene);
        }
        finally
        {
            foreach (var request in VideoStreams) request.StopStream(stopping:true);
            if (Current == this) Current = null;
        }
    }
}
