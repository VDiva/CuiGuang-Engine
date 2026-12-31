using System.Reflection;
using System.Runtime.CompilerServices;
using U = UnityEngine;

namespace CuiGuang.Core;

public sealed partial class ScriptRuntime
{
    // A single installation stages a complete dependency graph. Constructors
    // and validation run before any changes to the owner's component list.
    sealed class Installation(GameObject owner, ScriptRuntime? runtime)
    {
        sealed class Step(Type type, Component raw, bool add)
        {
            public readonly Type Type = type;
            public readonly Component Raw = raw;
            public readonly bool Add = add;
            public Behaviour? Script;
        }

        readonly List<Step> planned = [];
        readonly List<Step> ordered = [];
        readonly List<Type> constraints = [];
        readonly List<ScriptReferences.Assignment> assignments = [];
        sealed record Rules(Type? Unique, Type[] Dependencies);
        // A static dictionary keyed by user types would pin every hot-reloaded assembly.
        static readonly ConditionalWeakTable<Type, Rules> rules = new();

        static Component? CreateNative(Type type)
        {
            if (type == typeof(U.Rigidbody)) return new RigidBodyComponent();
            if (type == typeof(U.Animator)) return new AnimatorComponent();
            if (type == typeof(U.BoxCollider)) return new ColliderComponent();
            if (type == typeof(U.SphereCollider)) return new ColliderComponent { Shape = CollisionShape.Sphere };
            if (type == typeof(U.RectTransform)) return new RectTransformComponent();
            if (type == typeof(U.Canvas)) return new CanvasComponent();
            if (type == typeof(U.UI.Button)) return new HudComponent { Kind = HudKind.Button, Text = "Button" };
            if (type == typeof(global::FrameWork.Video.FrameworkVideoPlayer)) return new VideoPlayerComponent();
            if (type == typeof(U.UI.Text) || type == typeof(TMPro.TMP_Text) || type == typeof(TMPro.TextMeshProUGUI))
                return new HudComponent { Kind = HudKind.Label };
            if (type.Assembly == typeof(U.Component).Assembly && type.Namespace is "UnityEngine" or "UnityEngine.UI" or "UnityEngine.EventSystems")
                return UiWidgets.Create(type.Name);
            return null;
        }

        bool Has(Type type)
        {
            if (type.IsAssignableFrom(typeof(U.Transform))) return true;
            if (type == typeof(U.Camera) && UiLayout.HasCamera(owner)) return true;
            if (planned.Any(p => type.IsAssignableFrom(p.Type))) return true;
            foreach (var raw in owner.Components)
            {
                if (raw is ScriptComponent spec)
                {
                    if (type.IsInstanceOfType(runtime?.Lookup(spec))) return true;
                }
                else if (type.IsInstanceOfType(U.GameObject.Wrap(owner).View(raw))) return true;
            }
            return false;
        }

        static Type? UniqueBase(Type type)
        {
            if (type == typeof(U.Rigidbody)) return type;
            // The topmost attributed base owns the single slot, including siblings.
            Type? group = null;
            for (Type? t = type; t != null && t != typeof(Behaviour); t = t.BaseType)
                if (t.IsDefined(typeof(U.DisallowMultipleComponent), false)) group = t;
            return group;
        }

        static Rules Describe(Type type)
        {
            List<Type> required = [];
            void Include(Type item)
            {
                if (item == null || !typeof(U.Component).IsAssignableFrom(item) || item.ContainsGenericParameters)
                    throw new InvalidOperationException($"无效的 RequireComponent 依赖 {item?.FullName ?? "null"}");
                // A concrete derived component also satisfies the base type.
                if (required.Any(item.IsAssignableFrom)) return;
                if (!item.IsAbstract) required.RemoveAll(t => t.IsAssignableFrom(item));
                required.Add(item);
            }
            foreach (var attr in type.GetCustomAttributes<U.RequireComponent>(inherit: true))
            {
                Include(attr.m_Type0);
                if (attr.m_Type1 != null) Include(attr.m_Type1);
                if (attr.m_Type2 != null) Include(attr.m_Type2);
            }
            return new Rules(UniqueBase(type), required.ToArray());
        }

        void Require(Type type)
        {
            if (Has(type)) return;
            // Reuse an unbound component even if it appears later in the scene file.
            // Its serialized state and ID must win over a generated default instance.
            if (runtime?.library is { } library)
                foreach (var raw in owner.Components)
                    if (raw is ScriptComponent spec && library.ScriptType(spec.ClassName) is { } found &&
                        type.IsAssignableFrom(found))
                    {
                        Visit(found, spec);
                        return;
                    }
            if (type.IsAbstract) constraints.Add(type);
            else Visit(type, null);
        }

        void Visit(Type type, ScriptComponent? existing)
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();
            var rule = rules.GetValue(type, Describe);
            if (rule.Unique is { } group && Has(group))
                throw new InvalidOperationException($"DisallowMultipleComponent 禁止重复添加 {group.FullName}");
            Component raw;
            if (existing != null) raw = existing;
            else if (typeof(U.MonoBehaviour).IsAssignableFrom(type))
            {
                if (runtime?.scene == null || runtime.stopping || !runtime.scene.Objects.Contains(owner))
                    throw new InvalidOperationException("脚本只能添加到运行中的场景");
                if (type.IsAbstract || type.IsGenericType || type.GetConstructor(Type.EmptyTypes) == null)
                    throw new InvalidOperationException($"不可实例化脚本 {type.FullName}");
                raw = new ScriptComponent { ClassName = type.FullName! };
            }
            else raw = CreateNative(type) ?? throw new NotSupportedException($"暂不支持组件 {type.FullName}");

            var step = new Step(raw is HudComponent { Kind: HudKind.Label, Widget:null } ? typeof(TMPro.TextMeshProUGUI) : type, raw, existing == null);
            planned.Add(step); // an edge back to this type closes a cycle
            foreach (var dependency in rule.Dependencies) Require(dependency);
            ordered.Add(step);
        }

        public U.Component? Install(Type type, ScriptComponent? existing = null)
        {
            try
            {
                Visit(type, existing);
                foreach (var constraint in constraints)
                    if (!Has(constraint)) throw new InvalidOperationException($"未找到可用的 {constraint.FullName} 派生组件");
                foreach (var step in ordered)
                    if (step.Raw is ScriptComponent spec)
                        step.Script = step.Add ? (Behaviour)Activator.CreateInstance(step.Type)!
                            : runtime!.library!.Instantiate(spec, assignments);
            }
            catch (Exception error)
            {
                Debug.Log($"{owner.Name} · {type.Name} · {error.GetBaseException().Message}");
                return null;
            }

            bool ui = false;
            foreach (var step in ordered)
            {
                if (step.Add) owner.Add(step.Raw);
                if (step.Script != null) runtime!.Attach(owner, (ScriptComponent)step.Raw, step.Script);
                ui |= step.Raw is HudComponent or CanvasComponent or RectTransformComponent or UiControllerComponent;
            }
            if (ui) global::FrameWork.FrameworkLauncher.NotifyUIChanged();
            if (existing != null)
            {
                // Scene and prefab loads resolve all owners together before any Awake.
                runtime!.references.AddRange(assignments);
                return null;
            }
            if (runtime?.scene is { } scene)
            {
                ScriptReferences.Bind(scene, runtime, assignments);
                foreach (var step in ordered)
                    if (step.Raw is ScriptComponent spec && runtime.lookup.TryGetValue(spec, out var item)) Sync(item, awakeOnly: true);
                foreach (var step in ordered)
                    if (step.Raw is ScriptComponent spec && runtime.lookup.TryGetValue(spec, out var item)) Sync(item);
            }
            return U.GameObject.Wrap(owner).View(planned[0].Raw);
        }
    }

    internal static U.Component? AddComponent(GameObject owner, Type type)
    {
        if (type == null) { Debug.Log("组件类型不能为空"); return null; }
        return new Installation(owner, PlaySession.Current?.Scripts).Install(type);
    }
}
