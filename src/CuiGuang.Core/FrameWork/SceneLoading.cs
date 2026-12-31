using UnityEngine.SceneManagement;

namespace FrameWork;

public static partial class ABMrg
{
    public static Action? BeforeSceneLoading;
    public static Func<string,Task>? SceneLoading;
    public static Action<string>? SceneLoaded, SceneLoadingFinished;

    sealed class Transfer(string name, Action<float>? progress, Action? call, Action<Exception>? failure)
    {
        public readonly string Name = name;
        public readonly Action<float>? Progress = progress;
        public readonly Action? Call = call;
        public readonly Action<Exception>? Failure = failure;
        public readonly Queue<Func<Task>> Initializers = [];
        public UnityEngine.AsyncOperation? Operation;
        public Task Waiting = Task.CompletedTask;
        public float Reported = -1;
    }

    static Transfer? transfer;
    static void CancelTransfer()
    {
        if (transfer?.Operation is {} operation) operation.Cancelled = true;
        if (transfer?.Waiting is {} task && !task.IsCompletedSuccessfully)
            _ = task.ContinueWith(t => _ = t.Exception,TaskContinuationOptions.OnlyOnFaulted);
        transfer = null;
    }

    static void ResetScenes()
    {
        CancelTransfer();
        BeforeSceneLoading = null;
        SceneLoading = null;
        SceneLoaded = SceneLoadingFinished = null;
    }

    public static void RegisterSceneInitialization(Func<Task> initialize)
    {
        ArgumentNullException.ThrowIfNull(initialize);
        transfer?.Initializers.Enqueue(initialize);
    }

    public static void LoadScene(string name) => LoadSceneAsync(name);
    public static void LoadSceneAsync(string name, Action<float>? progress = null,
        Action? call = null, Action<Exception>? failure = null)
    {
        CancelTransfer();
        var next = transfer = new Transfer(name,progress,call,failure);
        try
        {
            if (!IsInitialized || CuiGuang.Core.PlaySession.Current == null)
                throw new InvalidOperationException("请先启动 PlaySession。");
            BeforeSceneLoading?.Invoke();
            if (transfer != next) return;
            progress?.Invoke(0);
            next.Waiting = SceneLoading?.Invoke(name) ?? Task.CompletedTask;
        }
        catch (Exception error) { Finish(next,error); }
    }

    // Poll Tasks on the play thread, even when the host has no SynchronizationContext.
    internal static void AdvanceScene()
    {
        if (transfer is not { } next || !next.Waiting.IsCompleted) return;
        try
        {
            next.Waiting.GetAwaiter().GetResult();
            if (next.Operation == null)
            {
                next.Operation = SceneManager.LoadSceneAsync(next.Name);
                next.Operation.allowSceneActivation = false;
            }
            var op = next.Operation;
            if (!op.isDone)
            {
                float value = op.progress;
                if (value > next.Reported && value > 0)
                {
                    next.Reported = value;
                    next.Progress?.Invoke(value);
                }
                if (value >= .9f) op.allowSceneActivation = true;
                return;
            }
            if (op.error != null) throw op.error;
            if (next.Initializers.TryDequeue(out var init))
            {
                next.Waiting = init();
                return;
            }
            next.Progress?.Invoke(1);
            if (transfer != next) return;
            next.Call?.Invoke();
            if (transfer == next) SceneLoaded?.Invoke(next.Name);
            Finish(next,null);
        }
        catch (Exception error) { Finish(next,error); }
    }

    static void Finish(Transfer next, Exception? error)
    {
        if (next != transfer) return;
        CancelTransfer();
        if (error != null)
        {
            CuiGuang.Debug.Log(error.GetBaseException().Message);
            try { next.Failure?.Invoke(error); } catch (Exception e) { CuiGuang.Debug.Log(e.Message); }
        }
        try { SceneLoadingFinished?.Invoke(next.Name); } catch (Exception e) { CuiGuang.Debug.Log(e.Message); }
    }
}
