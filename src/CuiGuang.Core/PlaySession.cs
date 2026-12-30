using System.Numerics;

namespace CuiGuang.Core;

public sealed class PlaySession : IDisposable
{
    public static PlaySession? Current { get; private set; }
    readonly Physics physics = new();
    public ScriptRuntime Scripts { get; } = new();
    public Scene Scene { get; }
    public float Elapsed { get; private set; }
    public int Score { get; private set; }
    public int Goal { get; }
    public bool Won => Goal > 0 && Score >= Goal;
    public bool Paused { get; set; }
    public bool RestartRequested { get; private set; }
    public Action<AudioSourceComponent>? PlayAudio;
    public Action<Vector3>? Burst;
    public GameObject? Find(string name) => Scene.Objects.FirstOrDefault(o => o.Name == name);

    public PlaySession(Scene scene)
    {
        Scene = scene;
        Goal = scene.Objects.Where(o => o.ActiveInHierarchy).Sum(o => o.Get<PickupComponent>()?.Points ?? 0);
    }
    public void Start(ScriptLibrary? library = null)
    {
        Current = this;
        Time.time = Time.deltaTime = 0;
        Input.Sample([]); Input.Sample([]);
        Scene.Start();
        Scripts.Bind(Scene, library);
        foreach (var obj in Scene.Objects)
            if (obj.ActiveInHierarchy && obj.Get<AudioSourceComponent>() is {PlayOnStart:true} audio)
                PlayAudio?.Invoke(audio);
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
        }
    }

    internal void Contact(GameObject a, GameObject b, bool trigger)
    {
        Scripts.Event(trigger ? "OnTriggerEnter" : "OnCollisionEnter", a, b);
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
        if (Input.GetKeyDown("R") && Goal > 0) RestartRequested = true;
        if (Paused || RestartRequested) return;
        dt = Math.Clamp(dt, 0, .1f);
        Elapsed += dt; Time.time = Elapsed; Time.deltaTime = dt;
        Scripts.Event("Update");
        Scene.Update(dt);
        physics.Step(this, dt);
        Scripts.Event("LateUpdate");
    }

    public void Dispose()
    {
        Scripts.Stop();
        if (Current == this) Current = null;
    }
}
