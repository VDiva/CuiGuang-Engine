using System.Collections;
using C = CuiGuang.Core;

namespace CuiGuang.Core
{
    public sealed class SceneLoadOperation : IEnumerator
    {
        volatile float value;
        Action<SceneLoadOperation>? listeners;
        volatile bool finished;
        public bool isDone => finished;
        public bool allowSceneActivation { get; set; } = true;
        public float progress => finished ? 1 : value;
        public Exception? error { get; private set; }
        internal bool Cancelled { get; private set; }
        public void Cancel() { if (!finished) Cancelled = true; }
        public event Action<SceneLoadOperation> completed
        {
            add { if (isDone) value?.Invoke(this); else listeners += value; }
            remove { listeners -= value; }
        }
        internal void ReadProgress(float ratio) { if (!isDone) value = .9f * ratio; }
        internal void RemoveListeners(ScriptLibrary library) => listeners = library.Detach(listeners);
        internal void Finish(Exception? failure)
        {
            if (isDone) return;
            error = failure;
            value = 1;
            finished = true;
            var invoke = listeners;
            listeners = null;
            if (invoke != null)
                foreach (Action<SceneLoadOperation> callback in invoke.GetInvocationList())
                    if (callback.Target is not Behaviour { Destroyed:true })
                        try { callback(this); } catch (Exception e) { Debug.Log(e); }
        }
        object? IEnumerator.Current => null;
        bool IEnumerator.MoveNext() => !isDone;
        void IEnumerator.Reset() => throw new NotSupportedException();
    }
}

namespace CuiGuang.Core
{
    public enum LoadSceneMode { Single, Additive }

    public readonly struct SceneHandle : IEquatable<SceneHandle>
    {
        internal readonly C.SceneSession.Loaded? Data;
        internal SceneHandle(C.SceneSession.Loaded? scene) => Data = scene;
        public string name => Data?.Name ?? "";
        public string path => Data?.Path ?? "";
        public int handle => Data?.Handle ?? 0;
        public int buildIndex => Data?.Index ?? -1;
        public bool isLoaded => Data?.LoadedNow == true;
        public bool isPersistent => Data != null && Data == Data.Host.Persistent;
        public bool IsValid() => isLoaded;
        public int rootCount => GetRootGameObjects().Length;
        public GameObject[] GetRootGameObjects() => isLoaded ? Data!.Host.Roots(Data) : [];
        public void GetRootGameObjects(List<GameObject> result)
        {
            result.Clear();
            result.AddRange(GetRootGameObjects());
        }
        public bool Equals(SceneHandle other) => Data == other.Data;
        public override bool Equals(object? obj) => obj is SceneHandle value && Equals(value);
        public override int GetHashCode() => handle;
        public static bool operator ==(SceneHandle a,SceneHandle b) => a.Equals(b);
        public static bool operator !=(SceneHandle a,SceneHandle b) => !a.Equals(b);
    }

    public static class SceneManager
    {
        static C.SceneSession State => C.PlaySession.Current?.Scenes ?? throw new InvalidOperationException("需要运行中的场景");
        public static int sceneCount => C.PlaySession.Current?.Scenes?.LoadedScenes.Count ?? 0;
        public static int sceneCountInBuildSettings => State.Catalog.Length;
        public static SceneHandle GetActiveScene() => new(C.PlaySession.Current?.Scenes?.Active);
        /// <summary>Runtime-only roots, separate from the list of loaded level scenes.</summary>
        public static SceneHandle GetPersistentScene() => new(C.PlaySession.Current?.Scenes?.Persistent);
        public static SceneHandle GetSceneAt(int index) => new(State.LoadedScenes[index]);
        public static SceneHandle GetSceneByName(string name) => new(State.FindLoaded(name));
        public static SceneHandle GetSceneByPath(string path) => new(State.FindLoaded(path));
        public static SceneHandle GetSceneByBuildIndex(int index) => new(State.LoadedScenes.FirstOrDefault(s => s.Index == index));
        public static bool SetActiveScene(SceneHandle scene) => State.Select(scene.Data);
        public static void LoadScene(string sceneName, LoadSceneMode mode = LoadSceneMode.Single)
            => State.Load(State.Find(sceneName),mode,false);
        public static void LoadScene(int sceneBuildIndex, LoadSceneMode mode = LoadSceneMode.Single)
            => State.Load(sceneBuildIndex,mode,false);
        public static SceneLoadOperation LoadSceneAsync(string sceneName, LoadSceneMode mode = LoadSceneMode.Single)
            => State.Load(State.Find(sceneName),mode,true);
        public static SceneLoadOperation LoadSceneAsync(int sceneBuildIndex, LoadSceneMode mode = LoadSceneMode.Single)
            => State.Load(sceneBuildIndex,mode,true);
        public static SceneLoadOperation UnloadSceneAsync(SceneHandle scene) => State.Unload(scene.Data);
        public static SceneLoadOperation UnloadSceneAsync(string name) => State.Unload(State.FindLoaded(name));
        public static SceneLoadOperation UnloadSceneAsync(int buildIndex) => UnloadSceneAsync(GetSceneByBuildIndex(buildIndex));
        public static event Action<SceneHandle,LoadSceneMode>? sceneLoaded;
        public static event Action<SceneHandle>? sceneUnloaded;
        public static event Action<SceneHandle,SceneHandle>? activeSceneChanged;
        internal static void NotifyLoaded(C.SceneSession.Loaded scene, LoadSceneMode mode)
            => Call(sceneLoaded, x => x(new SceneHandle(scene),mode));
        internal static void NotifyUnloaded(C.SceneSession.Loaded scene)
            => Call(sceneUnloaded, x => x(new SceneHandle(scene)));
        internal static void NotifyActive(C.SceneSession.Loaded before,C.SceneSession.Loaded next)
            => Call(activeSceneChanged, x => x(new SceneHandle(before),new SceneHandle(next)));
        static void Call<T>(T? listeners,Action<T> invoke) where T:Delegate
        {
            if (listeners == null) return;
            foreach (T action in listeners.GetInvocationList())
                if (action.Target is not Behaviour { Destroyed:true })
                    try { invoke(action); } catch (Exception ex) { Debug.Log(ex); }
        }
        internal static void RemoveListeners(ScriptLibrary library)
        {
            sceneLoaded = library.Detach(sceneLoaded);
            sceneUnloaded = library.Detach(sceneUnloaded);
            activeSceneChanged = library.Detach(activeSceneChanged);
        }
        internal static void Reset() { sceneLoaded = null; sceneUnloaded = null; activeSceneChanged = null; }
    }
}
