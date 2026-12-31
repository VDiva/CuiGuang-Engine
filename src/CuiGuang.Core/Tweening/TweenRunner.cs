using CuiGuang.Core;

namespace CuiGuang;

internal sealed class TweenRunner(Scene scene)
{
    readonly List<Tween> roots = [];
    readonly Dictionary<object, GameObject> owners = new(ReferenceEqualityComparer.Instance);
    int version = -1, objectCount;
    long hierarchy;
    bool Changed => version != scene.StructureVersion || objectCount != scene.Objects.Count;

    void Invalidate()
    {
        owners.Clear();
        version = scene.StructureVersion;
        objectCount = scene.Objects.Count;
    }

    internal void Add(Tween tween) => roots.Add(tween);
    internal static object Key(object target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return target is Transform transform ? transform.Owner : target;
    }

    internal bool Contains(object? target)
    {
        if (target is not (GameObject or Component)) return true;
        // Build only when a tween needs a scene target. Adding a component to an
        // existing object can change just the hierarchy version.
        if (Changed || owners.Count == 0 || hierarchy != GameObject.HierarchyStateVersion && !owners.ContainsKey(target))
        {
            Invalidate();
            foreach (var owner in scene.Objects)
            {
                owners[owner] = owner;
                foreach (var component in owner.Components) owners[component] = owner;
            }
            hierarchy = GameObject.HierarchyStateVersion;
        }
        return owners.TryGetValue(target, out var node) &&
               (target is not Component part || node.Components.Contains(part));
    }

    internal void Tick(float scaled, float unscaled)
    {
        if (roots.Count == 0) return;
        if (Changed) Invalidate();
        // Callbacks can kill siblings or enqueue more work. Only visit the original
        // prefix and compact after dispatch. Joined children have one clock: their parent.
        for (int i = 0, count = roots.Count; i < count && i < roots.Count; i++)
        {
            var tween = roots[i];
            if (!tween.Root) continue;
            if (!tween.Valid(this)) tween.Kill();
            else tween.Tick(tween.Independent ? unscaled : scaled);
        }
        Compact();
    }

    internal void EndFrame()
    {
        if (roots.Count == 0 || !Changed) return;
        Invalidate();
        for (int i = 0, count = roots.Count; i < count && i < roots.Count; i++)
        {
            var tween = roots[i];
            if (tween.Root && !tween.Valid(this)) tween.Kill();
        }
        Compact();
    }

    void Compact()
    {
        roots.RemoveAll(static tween => !tween.Root);
        if (roots.Count == 0) Invalidate();
    }

    internal int Count(object? targetOrId = null) =>
        Visit(targetOrId == null ? null : Key(targetOrId), null);
    internal int Apply(object targetOrId, Action<Tween> action) => Visit(Key(targetOrId), action);
    internal int ApplyAll(Action<Tween> action) => Visit(null, action);

    int Visit(object? key, Action<Tween>? action)
    {
        int found = 0;
        for (int i = 0, count = roots.Count; i < count && i < roots.Count; i++)
        {
            var tween = roots[i];
            if (!tween.Root || key != null && !tween.Matches(key)) continue;
            action?.Invoke(tween);
            found++;
        }
        return found;
    }

    // Shutdown and script reload must not call into the departing script assembly.
    internal void Clear()
    {
        foreach (var tween in roots) tween.Release(false);
        roots.Clear();
        Invalidate();
    }
}
