namespace CuiGuang.Core;

public enum UiLayer { Background, Normal, Popup, Control, Fx }

/// <summary>The asset defaults to the window class name. Use a full path for duplicate names.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = true)]
public sealed class UiModeAttribute(UiLayer mode, string? asset = null) : Attribute
{
    public UiLayer Mode { get; } = mode;
    public string? Asset { get; } = asset;
    public bool Permanent { get; set; }
    public float AutoDestroyDelaySeconds { get; set; } = -1;
    public bool Modal { get; set; }
}

/// <summary>One controller per window type. Bind controls in Start, refresh data in Open.</summary>
public abstract class UiActor
{
    internal UiTransition Transition = null!;
    internal bool Closing { get; private set; }
    int revision;
    public GameObject gameObject { get; private set; } = null!;
    public Transform transform { get; private set; } = null!;
    public int Index { get; private set; } = -1;
    public GameObject GetGameObject() => gameObject;
    public int GetIndex() => Index;

    internal void Bind(GameObject owner, int index)
    {
        gameObject = owner;
        transform = new(owner);
        Index = index;
        Transition = new(owner);
    }

    /// <summary>Generated UI prefabs bind their controls once, before user Awake.</summary>
    protected internal virtual void BindControls() { }
    public virtual void Awake() { }
    public virtual void OnEnable() { }
    public virtual void Start() { }
    public virtual void Open(object[] objects) { }
    public virtual void OpenAnim() => Transition.Open();
    protected virtual void CloseAnim(Action done) => Transition.Close(done);
    public virtual void OnClose() { }
    public virtual void OnDisable() { }
    public virtual void OnDestroy() { }

    internal void ResetAnimation()
    {
        revision++;
        Closing = false;
        Transition.Reset();
    }

    /// <summary>Animate out, then hide. Reopening invalidates even a custom animation's callback.</summary>
    public void CloseUi()
    {
        if (Closing || UiManager.GetUiByType(GetType()) != this || !gameObject.ActiveInHierarchy) return;
        Closing = true;
        int token = revision;
        void Done()
        {
            if (token == revision && UiManager.GetUiByType(GetType()) == this)
                UiManager.HideUi(Index);
        }
        try { CloseAnim(Done); }
        catch { Done(); throw; }
    }
}
