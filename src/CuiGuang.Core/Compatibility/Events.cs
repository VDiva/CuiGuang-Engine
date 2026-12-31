namespace UnityEngine.Events;

public delegate void UnityAction();
public delegate void UnityAction<T0>(T0 arg0);
public delegate void UnityAction<T0, T1>(T0 arg0, T1 arg1);
public delegate void UnityAction<T0, T1, T2>(T0 arg0, T1 arg1, T2 arg2);
public delegate void UnityAction<T0, T1, T2, T3>(T0 arg0, T1 arg1, T2 arg2, T3 arg3);

// Copy on edits so nested invocation sees current
// subscriptions while in-flight dispatch keeps its original ordered snapshot.
public abstract class UnityEventBase
{
    Delegate[] callbacks = [];
    internal CuiGuang.Core.UiCall[] Persistent = [];
    public int GetPersistentEventCount() => Persistent.Length;
    public string GetPersistentMethodName(int index) => Persistent[index].Method;
    public Object? GetPersistentTarget(int index) => CuiGuang.Core.UiInput.Resolve(Persistent[index].Target);
    private protected ReadOnlySpan<Delegate> Listeners => callbacks;
    private protected void Add(Delegate listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        foreach (var item in listener.GetInvocationList())
            if (Array.IndexOf(callbacks, item) < 0) callbacks = [..callbacks, item];
    }

    private protected void Remove(Delegate listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        foreach (var item in listener.GetInvocationList())
        {
            int index = Array.IndexOf(callbacks, item);
            if (index < 0) continue;
            var next = new Delegate[callbacks.Length - 1];
            Array.Copy(callbacks, next, index);
            Array.Copy(callbacks, index + 1, next, index, next.Length - index);
            callbacks = next;
        }
    }

    private protected bool Live(Delegate listener)
    {
        if (listener.Target is not Object target || target.Alive) return true;
        Remove(listener);
        return false;
    }

    public void RemoveAllListeners() => callbacks = [];
}

public class UnityEvent : UnityEventBase
{
    public void AddListener(UnityAction call) => Add(call);
    public void RemoveListener(UnityAction call) => Remove(call);
    public void Invoke()
    {
        CuiGuang.Core.UiInput.Fire(Persistent,null);
        foreach (var listener in Listeners)
            if (Live(listener)) ((UnityAction)listener)();
    }
}

public class UnityEvent<T0> : UnityEventBase
{
    public void AddListener(UnityAction<T0> call) => Add(call);
    public void RemoveListener(UnityAction<T0> call) => Remove(call);
    public void Invoke(T0 arg0)
    {
        if (Persistent.Length!=0) CuiGuang.Core.UiInput.Fire(Persistent,arg0);
        foreach (var listener in Listeners)
            if (Live(listener)) ((UnityAction<T0>)listener)(arg0);
    }
}

public class UnityEvent<T0, T1> : UnityEventBase
{
    public void AddListener(UnityAction<T0, T1> call) => Add(call);
    public void RemoveListener(UnityAction<T0, T1> call) => Remove(call);
    public void Invoke(T0 arg0, T1 arg1)
    {
        foreach (var listener in Listeners)
            if (Live(listener)) ((UnityAction<T0, T1>)listener)(arg0, arg1);
    }
}

public class UnityEvent<T0, T1, T2> : UnityEventBase
{
    public void AddListener(UnityAction<T0, T1, T2> call) => Add(call);
    public void RemoveListener(UnityAction<T0, T1, T2> call) => Remove(call);
    public void Invoke(T0 arg0, T1 arg1, T2 arg2)
    {
        foreach (var listener in Listeners)
            if (Live(listener)) ((UnityAction<T0, T1, T2>)listener)(arg0, arg1, arg2);
    }
}

public class UnityEvent<T0, T1, T2, T3> : UnityEventBase
{
    public void AddListener(UnityAction<T0, T1, T2, T3> call) => Add(call);
    public void RemoveListener(UnityAction<T0, T1, T2, T3> call) => Remove(call);
    public void Invoke(T0 arg0, T1 arg1, T2 arg2, T3 arg3)
    {
        foreach (var listener in Listeners)
            if (Live(listener)) ((UnityAction<T0, T1, T2, T3>)listener)(arg0, arg1, arg2, arg3);
    }
}
