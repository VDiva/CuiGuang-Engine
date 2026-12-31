using System.Collections;

namespace CuiGuang;

public sealed record WaitForSecondsRealtime(float waitTime);
public sealed record WaitForFixedUpdate;
public sealed record WaitForEndOfFrame;
public sealed record WaitUntil(Func<bool> Condition);
public sealed record WaitWhile(Func<bool> Condition);

public sealed class Coroutine
{
    internal readonly IEnumerator Root;
    internal long LastPass;
    readonly Stack<IEnumerator> stack = new();
    internal bool Done { get; private set; }
    bool advancing;
    object? waiting;
    int started;
    float until;
    internal Coroutine(IEnumerator root) { Root = root; stack.Push(root); }

    internal bool Ready(string phase)
    {
        if (Done || advancing) return false;
        if (waiting is WaitForFixedUpdate) return phase == "Fixed";
        if (waiting is WaitForEndOfFrame) return phase == "End";
        if (phase != "Frame" || Time.frameCount == started) return false;
        return waiting switch
        {
            WaitForSeconds => Time.time >= until,
            WaitForSecondsRealtime => Time.unscaledTime >= until,
            WaitUntil w => w.Condition(),
            WaitWhile w => !w.Condition(),
            Coroutine c => c.Done,
            _ => true
        };
    }

    internal void Advance()
    {
        advancing = true;
        try
        {
            while (!Done && stack.TryPeek(out var top))
            {
                if (!top.MoveNext()) { (stack.Pop() as IDisposable)?.Dispose(); continue; }
                waiting = top.Current;
                if (waiting is IEnumerator child)
                {
                    if (stack.Contains(child)) throw new InvalidOperationException("协程循环等待自身");
                    stack.Push(child);
                    continue;
                }
                started = Time.frameCount;
                if (waiting is WaitForSeconds w) until = Time.time + w.Seconds;
                if (waiting is WaitForSecondsRealtime r) until = Time.unscaledTime + r.waitTime;
                return;
            }
            Done = true;
        }
        catch { Done = true; throw; }
        finally { advancing = false; if (Done) Cancel(); }
    }
    internal void Cancel()
    {
        Done = true;
        if (advancing) return;
        while (stack.TryPop(out var e))
            try { (e as IDisposable)?.Dispose(); }
            catch (Exception ex) { Debug.Log(ex); }
    }
}
