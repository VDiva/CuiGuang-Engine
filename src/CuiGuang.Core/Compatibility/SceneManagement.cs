using System.Collections;
using UnityEngine.Events;
using C = CuiGuang.Core;

namespace UnityEngine
{
    public sealed class AsyncOperation : Object, IEnumerator
    {
        volatile float value;
        Action<AsyncOperation>? listeners;
        volatile bool finished;
        public bool isDone => finished;
        public bool allowSceneActivation { get; set; } = true;
        public float progress => finished ? 1 : value;
        public Exception? error { get; private set; }
        internal bool Cancelled;
        public event Action<AsyncOperation> completed
        {
            add { if (isDone) value?.Invoke(this); else listeners += value; }
            remove { listeners -= value; }
        }
        internal void ReadProgress(float ratio) { if (!isDone) value = .9f * ratio; }
        internal void Finish(Exception? failure)
        {
            if (isDone) return;
            error = failure;
            value = 1;
            finished = true;
            var invoke = listeners;
            listeners = null;
            if (invoke != null)
                foreach (Action<AsyncOperation> callback in invoke.GetInvocationList())
                    if (callback.Target is not Object obj || obj.Alive)
                        try { callback(this); } catch (Exception e) { Debug.LogException(e); }
        }
        object? IEnumerator.Current => null;
        bool IEnumerator.MoveNext() => !isDone;
        void IEnumerator.Reset() => throw new NotSupportedException();
    }
}

namespace UnityEngine.SceneManagement
{
    public enum LoadSceneMode { Single, Additive }

    public readonly struct Scene : IEquatable<Scene>
    {
        internal readonly C.SceneSession.Loaded? Data;
        internal Scene(C.SceneSession.Loaded? scene) => Data = scene;
        public string name => Data?.Name ?? "";
        public string path => Data?.Path ?? "";
        public int handle => Data?.Handle ?? 0;
        public int buildIndex => Data?.Index ?? -1;
        public bool isLoaded => Data?.LoadedNow == true;
        public bool IsValid() => isLoaded;
        public int rootCount => GetRootGameObjects().Length;
        public GameObject[] GetRootGameObjects() => isLoaded ? Data!.Host.Roots(Data) : [];
        public void GetRootGameObjects(List<GameObject> result)
        {
            result.Clear();
            result.AddRange(GetRootGameObjects());
        }
        public bool Equals(Scene other) => Data == other.Data;
        public override bool Equals(object? obj) => obj is Scene value && Equals(value);
        public override int GetHashCode() => handle;
        public static bool operator ==(Scene a,Scene b) => a.Equals(b);
        public static bool operator !=(Scene a,Scene b) => !a.Equals(b);
    }

    public static class SceneManager
    {
        static C.SceneSession State => C.PlaySession.Current?.Scenes ?? throw new InvalidOperationException("需要运行中的场景");
        public static int sceneCount => C.PlaySession.Current?.Scenes?.LoadedScenes.Count ?? 0;
        public static int sceneCountInBuildSettings => State.Catalog.Length;
        public static Scene GetActiveScene() => new(C.PlaySession.Current?.Scenes?.Active);
        public static Scene GetSceneAt(int index) => new(State.LoadedScenes[index]);
        public static Scene GetSceneByName(string name) => new(State.FindLoaded(name));
        public static Scene GetSceneByPath(string path) => new(State.FindLoaded(path));
        public static Scene GetSceneByBuildIndex(int index) => new(State.LoadedScenes.FirstOrDefault(s => s.Index == index));
        public static bool SetActiveScene(Scene scene) => State.Select(scene.Data);
        public static void LoadScene(string sceneName, LoadSceneMode mode = LoadSceneMode.Single)
            => State.Load(State.Find(sceneName),mode,false);
        public static void LoadScene(int sceneBuildIndex, LoadSceneMode mode = LoadSceneMode.Single)
            => State.Load(sceneBuildIndex,mode,false);
        public static AsyncOperation LoadSceneAsync(string sceneName, LoadSceneMode mode = LoadSceneMode.Single)
            => State.Load(State.Find(sceneName),mode,true);
        public static AsyncOperation LoadSceneAsync(int sceneBuildIndex, LoadSceneMode mode = LoadSceneMode.Single)
            => State.Load(sceneBuildIndex,mode,true);
        public static AsyncOperation UnloadSceneAsync(Scene scene) => State.Unload(scene.Data);
        public static AsyncOperation UnloadSceneAsync(string name) => State.Unload(State.FindLoaded(name));
        public static AsyncOperation UnloadSceneAsync(int buildIndex) => UnloadSceneAsync(GetSceneByBuildIndex(buildIndex));
        public static event UnityAction<Scene,LoadSceneMode>? sceneLoaded;
        public static event UnityAction<Scene>? sceneUnloaded;
        public static event UnityAction<Scene,Scene>? activeSceneChanged;
        internal static void NotifyLoaded(C.SceneSession.Loaded scene, LoadSceneMode mode)
            => Call(sceneLoaded, x => x(new Scene(scene),mode));
        internal static void NotifyUnloaded(C.SceneSession.Loaded scene)
            => Call(sceneUnloaded, x => x(new Scene(scene)));
        internal static void NotifyActive(C.SceneSession.Loaded before,C.SceneSession.Loaded next)
            => Call(activeSceneChanged, x => x(new Scene(before),new Scene(next)));
        static void Call<T>(T? listeners,Action<T> invoke) where T:Delegate
        {
            if (listeners == null) return;
            foreach (T action in listeners.GetInvocationList())
                if (action.Target is not Object target || target.Alive)
                    try { invoke(action); } catch (Exception ex) { Debug.LogException(ex); }
        }
        internal static void Reset() { sceneLoaded = null; sceneUnloaded = null; activeSceneChanged = null; }
    }
}
