using System.Collections;
using System.Runtime.CompilerServices;
using C = CuiGuang.Core;
using N = System.Numerics;

namespace UnityEngine;

public enum Space { World, Self }
[Flags] public enum HideFlags { None=0, HideInHierarchy=1, DontSave=52, HideAndDontSave=61 }

public abstract class Object
{
    internal virtual bool Alive => true;
    public static implicit operator bool(Object? item) => item?.Alive == true;
    public HideFlags hideFlags { get; set; }
    public static void Destroy(Object? target, float t = 0)
    {
        if (target != null) GameObject.Current.Scripts.ScheduleDestroy(target, t);
    }
    public static GameObject Instantiate(GameObject original) => Instantiate(original, null);
    public static GameObject Instantiate(GameObject original, Transform? parent) =>
        Clone(original, parent, null, null);
    static GameObject Clone(GameObject original, Transform? parent, Vector3? position, Quaternion? rotation)
    {
        var session = GameObject.Current;
        var raw = original.Template?.Instantiate(session.Scene) ?? session.Scene.DuplicateTree(original.Raw);
        var clone = GameObject.Wrap(raw);
        if (!session.Scene.Reparent(raw, parent?.gameObject.Raw, parent == null))
        {
            session.Scene.RemoveTree(raw);
            throw new InvalidOperationException("无法设置副本的父级");
        }
        if (position.HasValue && rotation.HasValue) clone.transform.SetPositionAndRotation(position.Value,rotation.Value);
        session.Scripts.AttachTree(raw);
        return clone;
    }
    public static GameObject Instantiate(GameObject original, Vector3 position, Quaternion rotation)
        => Clone(original, null, position, rotation);
    public static GameObject Instantiate(GameObject original, Vector3 position, Quaternion rotation, Transform parent)
        => Clone(original, parent, position, rotation);
    public static void DontDestroyOnLoad(Object target)
    {
        var obj = target switch { GameObject game => game, Component c => c.gameObject, _ => null };
        if (obj != null && obj.Raw.Parent == null) obj.Persistent = true;
        else Debug.LogWarning("DontDestroyOnLoad 需要根级对象或其组件。");
    }
}

public sealed class GameObject : Object
{
    static readonly ConditionalWeakTable<C.GameObject, GameObject> wrappers = new();
    internal static C.PlaySession Current => C.PlaySession.Current ?? throw new InvalidOperationException("需要运行中的场景");
    public C.GameObject Raw { get; }
    internal C.PrefabAsset? Template { get; set; }
    internal bool Removed, Persistent;
    internal static bool IsPersistent(C.GameObject obj) => wrappers.TryGetValue(obj,out var view) && view.Persistent;
    internal static void Invalidate(C.GameObject obj)
    {
        if (wrappers.TryGetValue(obj,out var view)) view.Removed = true;
    }
    public SceneManagement.Scene scene => new(Alive && Template == null ? C.PlaySession.Current?.Scenes?.Owner(Raw) : null);
    internal override bool Alive => !Removed;
    readonly Dictionary<C.Component, Component> views = [];
    Transform? pose;
    Camera? camera;

    GameObject(C.GameObject raw) => Raw = raw;
    public static GameObject Wrap(C.GameObject raw) => wrappers.GetValue(raw, static target => new GameObject(target));
    public GameObject(string name = "New Game Object")
    {
        Raw = new C.GameObject(name);
        wrappers.Add(Raw, this);
        Current.Scene.Objects.Add(Raw);
    }
    public GameObject(string name, params Type[] components) : this(name)
    {
        foreach (var type in components) AddComponent(type);
    }
    public string name { get => Raw.Name; set => Raw.Name = value; }
    C.UnityOrigin Metadata => Raw.UnitySource ?? new C.UnityOrigin("",0,"Untagged",0,[]);
    public string tag { get => Raw.UnitySource?.Tag ?? "Untagged"; set => Raw.UnitySource = Metadata with { Tag = value }; }
    public int layer
    {
        get => Raw.UnitySource?.Layer ?? 0;
        set => Raw.UnitySource = Metadata with { Layer = value is >=0 and <=31 ? value : throw new ArgumentOutOfRangeException(nameof(value)) };
    }
    public bool CompareTag(string value) => tag == value;
    public static GameObject? FindWithTag(string tag)
    {
        var item = Current.Scene.Objects.FirstOrDefault(o => o.ActiveInHierarchy && (o.UnitySource?.Tag ?? "Untagged") == tag);
        return item == null ? null : Wrap(item);
    }
    public static GameObject[] FindGameObjectsWithTag(string tag) => Current.Scene.Objects
        .Where(o=>o.ActiveInHierarchy && (o.UnitySource?.Tag ?? "Untagged")==tag).Select(Wrap).ToArray();
    public bool activeSelf => Raw.Enabled;
    public bool activeInHierarchy => Alive && Raw.ActiveInHierarchy;
    public Transform transform
    {
        get
        {
            if (pose is RectTransform rect && rect.Alive) return rect;
            if (Raw.Get<C.RectTransformComponent>() is { } layout) return (RectTransform)View(layout)!;
            if (pose is RectTransform) pose = null;
            return pose ??= new Transform { Host = this };
        }
    }
    public void SetActive(bool value)
    {
        if (Raw.Enabled == value) return;
        Raw.Enabled = value;
        C.PlaySession.Current?.Scripts.RefreshTree(Raw);
    }
    public static GameObject? Find(string name)
    {
        var obj = Current.Scene.Objects.FirstOrDefault(o => o.Name == name && o.ActiveInHierarchy);
        return obj == null ? null : Wrap(obj);
    }

    internal Component? View(C.Component source)
    {
        if (source is C.ScriptComponent spec) return Current.Scripts.Lookup(spec) as Component;
        if (views.TryGetValue(source, out var value)) return value;
        value = source switch
        {
            C.ColliderComponent { Shape: C.CollisionShape.Sphere } => new SphereCollider(),
            C.ColliderComponent => new BoxCollider(),
            C.RigidBodyComponent => new Rigidbody(),
            C.AnimatorComponent => new Animator(),
            C.VideoPlayerComponent => new global::FrameWork.Video.FrameworkVideoPlayer(),
            C.RectTransformComponent => pose = new RectTransform(),
            C.CanvasComponent => new Canvas(),
            C.UiControllerComponent controller => C.UiInput.View(controller.Kind),
            C.HudComponent { Widget: { } widget } => C.UiInput.View(widget.Kind),
            C.HudComponent { Kind: C.HudKind.Button } => new UI.Button(),
            C.HudComponent { Kind: C.HudKind.Label } => new TMPro.TextMeshProUGUI(),
            _ => null
        };
        if (value != null) { value.Host = this; value.Backing = source; views[source] = value; }
        return value;
    }

    public T AddComponent<T>() where T : Component => (T)AddComponent(typeof(T))!;
    public Component? AddComponent(Type type) =>
        type == typeof(Transform) ? transform : C.ScriptRuntime.AddComponent(Raw, type);
    public T? GetComponent<T>() where T : class
    {
        if (transform is T t) return t;
        if (C.UiLayout.HasCamera(Raw) && (camera ??= new Camera { Host = this }) is T viewCamera) return viewCamera;
        foreach (var component in Raw.Components)
        {
            if (component is T raw) return raw;
            if (View(component) is T found) return found;
        }
        return null;
    }
    public bool TryGetComponent<T>(out T? value) where T : class => (value = GetComponent<T>()) != null;
    public T[] GetComponents<T>() where T : class
    {
        var result = new List<T>();
        if (transform is T t) result.Add(t);
        if (C.UiLayout.HasCamera(Raw) && (camera ??= new Camera { Host = this }) is T viewCamera) result.Add(viewCamera);
        foreach (var c in Raw.Components)
            if (c is T raw) result.Add(raw);
            else if (c is not C.RectTransformComponent && View(c) is T view) result.Add(view);
        return result.ToArray();
    }
    public T? GetComponentInParent<T>(bool includeInactive = false) where T:class
    {
        for (var p=Raw; p!=null; p=p.Parent)
            if ((p==Raw || includeInactive || p.ActiveInHierarchy) && Wrap(p).GetComponent<T>() is { } found) return found;
        return null;
    }
    public T? GetComponentInChildren<T>(bool includeInactive = false) where T:class =>
        GetComponent<T>() ?? Current.Scene.DescendantsOf(Raw).Where(c=>includeInactive || c.ActiveInHierarchy)
            .Select(c=>Wrap(c).GetComponent<T>()).FirstOrDefault(c=>c!=null);
    public T[] GetComponentsInChildren<T>(bool includeInactive = false) where T:class =>
        Current.Scene.DescendantsOf(Raw).Where(c=>includeInactive || c.ActiveInHierarchy)
            .Prepend(Raw).SelectMany(c=>Wrap(c).GetComponents<T>()).ToArray();
}

public abstract class Component : CuiGuang.Behaviour
{
    internal GameObject? Host;
    internal C.Component? Backing;
    public new GameObject gameObject => Host ??= GameObject.Wrap(base.gameObject);
    public new Transform transform => gameObject.transform;
    public string name { get => gameObject.name; set => gameObject.name = value; }
    public string tag { get => gameObject.tag; set => gameObject.tag = value; }
    public bool CompareTag(string value) => gameObject.CompareTag(value);
    internal override bool Alive => !Destroyed && (Host == null || Host.Alive) &&
        (Backing == null || gameObject.Raw.Components.Contains(Backing));
    public new T? GetComponent<T>() where T:class => gameObject.GetComponent<T>();
    public T[] GetComponents<T>() where T:class => gameObject.GetComponents<T>();
    public bool TryGetComponent<T>(out T? value) where T:class => gameObject.TryGetComponent(out value);
    public T? GetComponentInParent<T>(bool includeInactive = false) where T:class => gameObject.GetComponentInParent<T>(includeInactive);
    public T? GetComponentInChildren<T>(bool includeInactive = false) where T:class => gameObject.GetComponentInChildren<T>(includeInactive);
    public T[] GetComponentsInChildren<T>(bool includeInactive = false) where T:class => gameObject.GetComponentsInChildren<T>(includeInactive);
}

public sealed class Camera : Component
{
    public static Camera? main => C.PlaySession.Current?.Scene.Objects.FirstOrDefault(
        o => o.Source == C.World.Camera && o.ActiveInHierarchy) is { } source ? GameObject.Wrap(source).GetComponent<Camera>() : null;
    public float fieldOfView => C.FlyCamera.Fov * Mathf.Rad2Deg;
    public int pixelWidth => Screen.width;
    public int pixelHeight => Screen.height;
    internal C.FlyCamera View()
    {
        var view = new C.FlyCamera();
        view.Match(gameObject.Raw);
        return view;
    }
    public Vector3 WorldToScreenPoint(Vector3 position)
    {
        var camera = View();
        var local = N.Vector3.Transform(position,camera.View);
        var clip = N.Vector4.Transform(new N.Vector4(local,1),camera.Projection((float)pixelWidth/pixelHeight));
        return new((clip.X/clip.W+1)*pixelWidth*.5f,(clip.Y/clip.W+1)*pixelHeight*.5f,-local.Z);
    }
    public Vector3 ScreenToWorldPoint(Vector3 position)
    {
        var camera = View();
        float x = position.x/pixelWidth, y = 1-position.y/pixelHeight, aspect = (float)pixelWidth/pixelHeight;
        var ray = camera.Ray(x,y,aspect);
        return camera.RayOrigin(x,y,aspect) + ray*(position.z/N.Vector3.Dot(camera.Forward,ray));
    }
    C.CameraProjectionComponent Projection()
    {
        return gameObject.Raw.Components.OfType<C.CameraProjectionComponent>().FirstOrDefault()
            ?? gameObject.Raw.Add(new C.CameraProjectionComponent());
    }
    public bool orthographic
    {
        get => gameObject.Raw.Get<C.CameraProjectionComponent>() is { Enabled:true, Orthographic:true };
        set { var lens=Projection(); lens.Enabled=true; lens.Orthographic=value; }
    }
    public float orthographicSize
    {
        get => gameObject.Raw.Get<C.CameraProjectionComponent>()?.OrthographicSize ?? 5;
        set => Projection().OrthographicSize=value;
    }
}

public abstract class Behaviour : Component
{
    public bool enabled
    {
        get => Backing?.Enabled ?? Spec?.Enabled ?? true;
        set
        {
            if (Backing != null) Backing.Enabled = value;
            else if (Spec != null && Spec.Enabled != value) { Spec.Enabled = value; Runtime?.RefreshTree(gameObject.Raw); }
        }
    }
    public bool isActiveAndEnabled => Alive && enabled && gameObject.activeInHierarchy;
}

public abstract class MonoBehaviour : Behaviour
{
    public new Coroutine StartCoroutine(IEnumerator routine) => StartJob(routine);
}

public class Transform : Component, IEnumerable<Transform>
{
    internal Transform() { }
    C.GameObject Raw => gameObject.Raw;
    C.Scene Scene => GameObject.Current.Scene;
    internal virtual N.Matrix4x4 LocalToWorld => Raw.World;
    public virtual Vector3 position { get => LocalToWorld.Translation; set => Raw.WorldPosition = value; }
    public virtual Vector3 localPosition { get => Raw.Position; set => Raw.Position = value; }
    public Vector3 localScale { get => Raw.Scale; set => Raw.Scale = value; }
    public Vector3 localEulerAngles { get => Raw.Rotation; set => Raw.Rotation = value; }
    public Quaternion localRotation { get => Quaternion.Euler(localEulerAngles); set => localEulerAngles = value.eulerAngles; }
    public Quaternion rotation
    {
        get
        {
            var q = localRotation;
            for (var p=Raw.Parent; p!=null; p=p.Parent) q = Quaternion.Euler(p.Rotation)*q;
            return q;
        }
        set => localRotation = parent is { } p ? Quaternion.Inverse(p.rotation)*value : value;
    }
    public Vector3 eulerAngles { get => rotation.eulerAngles; set => rotation = Quaternion.Euler(value); }
    public Vector3 forward { get => rotation*Vector3.forward; set => rotation=Quaternion.LookRotation(value); }
    public Vector3 right => rotation*Vector3.right;
    public Vector3 up => rotation*Vector3.up;
    public Transform? parent { get => Raw.Parent is { } p ? GameObject.Wrap(p).transform : null; set => SetParent(value); }
    public Transform root => parent?.root ?? this;
    public int childCount => Scene.ChildrenOf(Raw).Count();
    public Transform GetChild(int index) => GameObject.Wrap(Scene.ChildrenOf(Raw).ElementAt(index)).transform;
    public void SetParent(Transform? parent, bool worldPositionStays = true)
    {
        if (!Scene.Reparent(Raw, parent?.Raw, worldPositionStays))
            throw new InvalidOperationException("无法设置父级，层级成环或变换包含剪切");
        GameObject.Current.Scripts.RefreshTree(Raw);
    }
    public new Transform? Find(string path)
    {
        var node=Raw;
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            node = Scene.ChildrenOf(node).FirstOrDefault(c=>c.Name==part);
            if (node == null) return null;
        }
        return GameObject.Wrap(node).transform;
    }
    public IEnumerator<Transform> GetEnumerator() => Scene.ChildrenOf(Raw).Select(o=>GameObject.Wrap(o).transform).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    public void SetPositionAndRotation(Vector3 pos, Quaternion rot) { position=pos; rotation=rot; }
    public void Translate(Vector3 delta, Space relativeTo = Space.Self) =>
        position += relativeTo == Space.Self ? rotation*delta : delta;
    public void Translate(float x,float y,float z,Space relativeTo=Space.Self) => Translate(new(x,y,z),relativeTo);
    public void Rotate(Vector3 angles, Space relativeTo = Space.Self)
    {
        var q = Quaternion.Euler(angles);
        if (relativeTo == Space.Self) localRotation *= q;
        else rotation = q * rotation;
    }
    public void Rotate(float x,float y,float z,Space relativeTo=Space.Self) => Rotate(new(x,y,z),relativeTo);
    public Vector3 TransformPoint(Vector3 point) => N.Vector3.Transform(point, LocalToWorld);
    public Vector3 InverseTransformPoint(Vector3 point) => N.Matrix4x4.Invert(LocalToWorld, out var inverse)
        ? N.Vector3.Transform(point, inverse) : throw new InvalidOperationException("变换不可逆");
    public Vector3 TransformDirection(Vector3 direction) => rotation * direction;
    public Vector3 InverseTransformDirection(Vector3 direction) => Quaternion.Inverse(rotation)*direction;
    public void LookAt(Vector3 point) => forward = point-position;
    public void LookAt(Transform target) => LookAt(target.position);
}

public abstract class Collider : Component
{
    internal C.ColliderComponent Data => (C.ColliderComponent)Backing!;
    public bool isTrigger { get => Data.Trigger; set => Data.Trigger=value; }
    public bool enabled { get=>Data.Enabled; set=>Data.Enabled=value; }
    public Vector3 center { get=>Data.Center; set=>Data.Center=value; }
    public Rigidbody? attachedRigidbody => GetComponent<Rigidbody>();
}
public sealed class BoxCollider : Collider
{
    public Vector3 size { get=>Data.Size; set=>Data.Size=value; }
}
public sealed class SphereCollider : Collider
{
    public float radius { get=>Data.Size.X*.5f; set=>Data.Size=new N.Vector3(Math.Abs(value)*2); }
}
public enum ForceMode { Force, Acceleration, Impulse, VelocityChange }
public sealed class Rigidbody : Component
{
    C.RigidBodyComponent Data => (C.RigidBodyComponent)Backing!;
    public bool useGravity { get=>Data.Gravity; set=>Data.Gravity=value; }
    public float mass { get=>Data.Mass; set=>Data.Mass=value; }
    public float drag { get=>Data.Drag; set=>Data.Drag=value; }
    public Vector3 velocity { get=>Data.Velocity; set=>Data.Velocity=value; }
    public Vector3 position { get=>transform.position; set=>transform.position=value; }
    public void MovePosition(Vector3 target) => position=target;
    public void AddForce(Vector3 force, ForceMode mode = ForceMode.Force)
    {
        if (mode is ForceMode.Force or ForceMode.Acceleration) force *= Time.fixedDeltaTime;
        if (mode is ForceMode.Acceleration or ForceMode.VelocityChange) velocity += force;
        else Data.AddImpulse(force);
    }
}
public sealed class Collision(GameObject other)
{
    public GameObject gameObject => other;
    public Transform transform => other.transform;
    public Collider? collider => other.GetComponent<Collider>();
    public Rigidbody? rigidbody => other.GetComponent<Rigidbody>();
}
