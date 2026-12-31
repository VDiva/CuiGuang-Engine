using System.Reflection;
using UnityEngine;

namespace FrameWork;

public enum ActorType { Other, Player, Monster, PoHuai }
public enum Mode { Background, Normal, Popup, Control, Fx }

[AttributeUsage(AttributeTargets.Class, Inherited = true)]
public sealed class ActorInfoAttribute(string pack, string prefabName, bool isRelease = true) : Attribute
{
    public string PackName = pack;
    public string PrefabName = prefabName;
    public bool IsRelease = isRelease;
}

[AttributeUsage(AttributeTargets.Class, Inherited = true)]
public sealed class UiModeAttribute(Mode mode) : Attribute
{
    public Mode Mode = mode;
    public bool Permanent;
    public float AutoDestroyDelaySeconds = -1;
}

/// <summary>Spawning is deferred to the next game tick so derived constructors finish before Awake.</summary>
public class Actor : IDisposable
{
    readonly TaskCompletionSource<Actor> ready = new();
    GameObject? instance;
    internal Transform? Parent;
    internal bool Disposed { get; private set; }
    internal bool Active { get; private set; }
    internal Action<Actor>? Finished;
    int index = -999999;
    public ActorType type;
    public string actorName = "";
    public Task<Actor> Initialization => ready.Task;
    public bool isInit => instance != null;
    public Transform transform => GetGameObject().transform;
    public GameObject GetGameObject() => instance ?? throw new InvalidOperationException("请先等待 Actor.Initialization。");
    public T AddComponent<T>() where T : Component => GetGameObject().AddComponent<T>();
    public int GetIndex() => index;
    public void SetIndex(int value) => index = value;

    public Actor() : this(null) { }
    public Actor(Transform? trans)
    {
        Parent = trans;
        FrameworkLauncher.Enqueue(this);
    }
    public Task<Actor> SpawnObject(Transform? trans)
    {
        if (!isInit && !Disposed && trans != null) Parent = trans;
        return Initialization;
    }

    internal void Spawn()
    {
        if (Disposed) return;
        try
        {
            var info = GetType().GetCustomAttribute<ActorInfoAttribute>();
            if (string.IsNullOrWhiteSpace(info?.PrefabName))
                throw new InvalidOperationException($"{GetType().Name} 缺少 ActorInfo 的资源名。");
            instance = ABMrg.Spawn(info, Parent?.gameObject.Raw, this is UiActor);
            if (UiManager.IsRoot(this)) UnityEngine.Object.DontDestroyOnLoad(instance);
            actorName = instance.Raw.Name;
            Awake();
            if (Disposed) return;
            instance.SetActive(true);
            SyncActive();
            if (Disposed) return;
            Start();
            if (!Disposed) ready.TrySetResult(this);
        }
        catch (Exception error)
        {
            ready.TrySetException(error);
            Dispose();
            CuiGuang.Debug.Log(error.GetBaseException().Message);
        }
        finally
        {
            Finished?.Invoke(this);
            Finished = null;
        }
    }

    internal void SyncActive()
    {
        bool value = !Disposed && instance != null && instance.Raw.ActiveInHierarchy;
        if (value == Active) return;
        Active = value;
        if (value) OnEnable(); else OnDisable();
    }

    public void Dispose()
    {
        if (Disposed) return;
        Disposed = true;
        if (instance != null)
        {
            try { SyncActive(); } catch (Exception ex) { CuiGuang.Debug.Log(ex.Message); }
            try { OnDestroy(); } catch (Exception ex) { CuiGuang.Debug.Log(ex.Message); }
            FrameworkLauncher.Forget(instance.Raw);
            ABMrg.ReleaseInstantiate(instance);
            instance = null;
        }
        ready.TrySetCanceled();
        if (this is UiActor ui) UiManager.Forget(ui);
        Finished = null;
        Parent = null;
    }

    public virtual void Awake() { }
    public virtual void Start() { }
    public virtual void OnEnable() { }
    public virtual void OnDisable() { }
    public virtual void Update(float deltaTime) { }
    public virtual void FixedUpdate(float deltaTime) { }
    public virtual void LateUpdate() { }
    public virtual void OnTriggerEnter() { }
    public virtual void OnCollisionEnter() { }
    public virtual void OnDestroy() { }
}

public class UiActor : Actor
{
    protected UiActor() { }
    protected UiActor(Transform? parent) : base(parent) { }
    public virtual void Open(object[] objects) { }
    public virtual void OpenAnim() { }
    public virtual void OnClose() { }
    protected virtual void ShowUi(int index)
    {
        if (index == GetIndex()) _ = UiManager.OpenUi(GetType());
    }
    protected virtual void HideUi(int index)
    {
        if (index == -1 || index == GetIndex()) UiManager.HideUi(GetType());
    }
    protected virtual void RemoveUi(int index)
    {
        if (index == -1 || index == GetIndex()) UiManager.RemoveUi(GetType());
    }
    internal void Dispatch(UiMessageType action,int index)
    {
        if (action == UiMessageType.Show) ShowUi(index);
        else if (action == UiMessageType.Hide) HideUi(index);
        else if (action == UiMessageType.Remove) RemoveUi(index);
    }
    public void CloseUi() => UiManager.HideUi(GetType());
}
