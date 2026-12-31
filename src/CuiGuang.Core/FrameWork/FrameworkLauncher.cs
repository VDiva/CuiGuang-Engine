using CuiGuang.Core;

namespace FrameWork;

public static class FrameworkLauncher
{
    static readonly Queue<Actor> pending = new();
    static readonly List<Actor> active = [];
    static readonly Dictionary<GameObject,Actor> owners = [];
    static Scene? current;
    static GameContext? tasks;
    public static void RunOnGameThread(Func<Task> work) =>
        (tasks ?? throw new InvalidOperationException("需要已启动的游戏会话。")).Run(work);
    static bool stopping;
    public static bool IsRunning => current != null && !stopping;
    internal static Scene Scene => current ?? throw new InvalidOperationException("请先启动 PlaySession。");
    public static int UiVersion { get; internal set; }
    public static void NotifyUIChanged() => UiVersion++;
    public static bool HotUpdateStarted { get; private set; }
    public static event Action<float,string>? ProgressChanged;
    public static void ReportStartupProgress(float progress, string stage)
    {
        if (!IsRunning) return;
        var value = float.IsFinite(progress) ? Math.Clamp(progress,0f,1f) : 0f;
        ProgressChanged?.Invoke(value,stage);
    }
    public static void MarkHotUpdateStarted()
    {
        if (IsRunning) HotUpdateStarted = true;
    }

    public static IReadOnlyList<AssetAddress> InspectAssets(string projectRoot) => new AssetIndex(projectRoot).Addresses();
    public static void ExportAssets(string? projectRoot, string destination) => new AssetIndex(projectRoot).CopyTo(destination);

    public static void Start(Scene scene, string? projectRoot = null)
    {
        ArgumentNullException.ThrowIfNull(scene);
        if (stopping) throw new InvalidOperationException("关闭场景时不能再次启动。");
        if (current != null) Stop(current);
        var assets = new AssetIndex(projectRoot);
        ABMrg.Reset(assets);
        UnityEngine.Resources.Bind(assets);
        current = scene;
        tasks = new GameContext();
        UiVersion++;
    }

    internal static void Enqueue(Actor actor)
    {
        if (!IsRunning) throw new InvalidOperationException("请在游戏运行期间创建 Actor。");
        pending.Enqueue(actor);
    }

    internal static void Forget(GameObject owner) => owners.Remove(owner);

    public static void Tick(Scene scene, float dt, bool paused = false)
    {
        if (current != scene || stopping) return;
        if (!float.IsFinite(dt) || dt < 0) throw new ArgumentOutOfRangeException(nameof(dt));
        var step = paused ? 0 : Math.Clamp(dt * CuiGuang.Time.timeScale, 0, .1f);
        tasks?.Pump();
        Timer.Tick(step,dt);
        int count = pending.Count;
        for (int i = 0; i < count && pending.TryDequeue(out var actor); i++)
        {
            if (actor.Disposed) continue;
            actor.Spawn();
            if (actor.Disposed || !actor.isInit) continue;
            owners.Add(actor.GetGameObject().Raw,actor);
            active.Add(actor);
        }
        if (active.Count == 0) return;
        for (int i = 0; i < active.Count; i++)
        {
            var actor = active[i];
            if (actor.Disposed) continue;
            try
            {
                if (!actor.GetGameObject()) { actor.Dispose(); continue; }
                actor.SyncActive();
                if (actor.Active && !paused) actor.Update(step);
            }
            catch (Exception error) { Failed(actor,error); }
        }
        active.RemoveAll(static actor => actor.Disposed);
    }

    static void Failed(Actor actor, Exception error)
    {
        CuiGuang.Debug.Log(error.GetBaseException().Message);
        actor.Dispose();
    }

    public static void FixedUpdate(Scene scene)
    {
        if (current != scene || stopping) return;
        for (int i = 0; i < active.Count; i++)
            if (active[i] is { Active:true } actor)
                try { actor.FixedUpdate(CuiGuang.Time.fixedDeltaTime); }
                catch (Exception error) { Failed(actor,error); }
    }

    public static void LateUpdate(Scene scene)
    {
        if (current != scene || stopping) return;
        for (int i = 0; i < active.Count; i++)
            if (active[i] is { Active:true } actor)
                try { actor.LateUpdate(); }
                catch (Exception error) { Failed(actor,error); }
    }
    public static void Contact(Scene scene, GameObject owner, bool trigger)
    {
        if (current != scene || stopping || !owners.TryGetValue(owner,out var actor) || !actor.Active) return;
        try { if (trigger) actor.OnTriggerEnter(); else actor.OnCollisionEnter(); }
        catch (Exception error) { Failed(actor,error); }
    }

    public static void Stop(Scene scene)
    {
        if (current != scene || stopping) return;
        stopping = true;
        tasks?.Stop();
        tasks = null;
        try
        {
            UiManager.Reset();
            while (pending.TryDequeue(out var actor)) actor.Dispose();
            for (int i = active.Count - 1; i >= 0; i--) active[i].Dispose();
            ABMrg.RemoveInstances(scene);
        }
        finally
        {
            active.Clear();
            owners.Clear();
            EventMrg.Clear();
            Timer.Clear();
            Config.Reset();
            ProgressChanged = null;
            HotUpdateStarted = false;
            Tool.DeferredXlsxAssets.Clear();
            ABMrg.Reset(null);
            UnityEngine.Resources.Bind(null);
            current = null;
            UiVersion++;
            stopping = false;
        }
    }
}
