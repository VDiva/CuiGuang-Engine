using System.Numerics;

namespace CuiGuang.Core;

public partial class GameObject
{
    internal void SyncChildOrder(List<GameObject> objects)
    {
        children.Clear();
        foreach (var item in objects)
            if (item.Parent == this) children.Add(item);
    }
}

public partial class Scene
{
    // Children are maintained directly on each GameObject for O(children) traversal.
    public IEnumerable<GameObject> ChildrenOf(GameObject? parent) =>
        parent == null ? Objects.Where(item => item.Parent == null) : parent.Children;

    public IEnumerable<GameObject> DescendantsOf(GameObject root)
    {
        var direct = root.Children;
        if (direct.Count == 0) yield break;
        var stack = new Stack<GameObject>(direct.Count);
        for (int i = direct.Count - 1; i >= 0; i--) stack.Push(direct[i]);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            yield return current;
            var kids = current.Children;
            for (int i = kids.Count - 1; i >= 0; i--) stack.Push(kids[i]);
        }
    }

    public (Vector3 Center, float Radius) BoundsOf(GameObject obj)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        obj.IncludeGeometry(ref min, ref max);
        foreach (var child in DescendantsOf(obj)) child.IncludeGeometry(ref min, ref max);
        return obj.FinishBounds(min, max);
    }

    public bool CanReparent(GameObject child, GameObject? parent, bool keepWorld = true) =>
        TryPlacement(child, parent, keepWorld, out _);

    /// <summary>Move siblings as a group. File order, editor display and direct traversal must agree.</summary>
    public void ReorderSiblings(IReadOnlyList<GameObject> nodes, GameObject? sibling, bool after = false)
    {
        if (nodes.Count == 0) return;
        // The caller can pass a read-only view of Objects itself.
        var order = nodes as GameObject[] ?? nodes.ToArray();
        var parent = nodes[0].Parent;
        var moved = order.ToHashSet();
        if (moved.Count != order.Length || order.Any(item => item.Parent != parent) ||
            Objects.Count(moved.Contains) != order.Length ||
            sibling != null && (sibling.Parent != parent || moved.Contains(sibling) || !Objects.Contains(sibling)))
            throw new ArgumentException("请选择同一父级下的场景对象。", nameof(nodes));
        Objects.RemoveAll(moved.Contains);
        int index = sibling == null ? Objects.Count : Objects.IndexOf(sibling) + (after ? 1 : 0);
        Objects.InsertRange(index, order);
        parent?.SyncChildOrder(Objects);
        NotifyStructureChanged();
    }

    /// <summary>Return false without mutation if the new local transform would require shear.</summary>
    public bool Reparent(GameObject child, GameObject? parent, bool keepWorld = true)
    {
        if (!TryPlacement(child, parent, keepWorld, out var local)) return false;
        if (child.Parent == parent) return true;
        child.Parent = parent;
        if (keepWorld)
            (child.Position, child.Rotation, child.Scale) = local;
        NotifyStructureChanged();
        return true;
    }

    bool TryPlacement(GameObject child, GameObject? parent, bool keepWorld,
        out (Vector3 Position, Vector3 Rotation, Vector3 Scale) local)
    {
        local = (child.Position, child.Rotation, child.Scale);
        if (!Objects.Contains(child) || (parent != null && !Objects.Contains(parent))) return false;
        for (var p = parent; p != null; p = p.Parent)
            if (p == child) return false;
        if (!keepWorld || child.Parent == parent) return true;

        var target = parent?.World ?? Matrix4x4.Identity;
        if (!Matrix4x4.Invert(target, out var inverse)) return false;
        var world = child.World;
        var matrix = world * inverse;
        local.Position = matrix.Translation;
        // Preserve Euler angles and signed scales exactly when only translation changes.
        var current = child.Parent?.World ?? Matrix4x4.Identity;
        current.Translation = target.Translation;
        if (current != target)
        {
            var x = new Vector3(matrix.M11, matrix.M12, matrix.M13);
            var y = new Vector3(matrix.M21, matrix.M22, matrix.M23);
            var z = new Vector3(matrix.M31, matrix.M32, matrix.M33);
            local.Scale = new Vector3(x.Length(), y.Length(), z.Length());
            if (local.Scale.X == 0 || local.Scale.Y == 0 || local.Scale.Z == 0) return false;
            if (Vector3.Dot(Vector3.Cross(x, y), z) < 0) local.Scale.X = -local.Scale.X;
            x /= local.Scale.X; y /= local.Scale.Y; z /= local.Scale.Z;
            // Remove yaw before measuring roll, keeping the result stable near ±90° pitch.
            float cosPitch = MathF.Sqrt(z.X * z.X + z.Z * z.Z);
            float yaw = cosPitch < 1e-6f ? 0 : MathF.Atan2(z.X, z.Z);
            var right = new Vector3(MathF.Cos(yaw), 0, -MathF.Sin(yaw));
            float roll = MathF.Atan2(-Vector3.Dot(y, right), Vector3.Dot(x, right));
            local.Rotation = new Vector3(MathF.Atan2(-z.Y, cosPitch), yaw, roll) / GameObject.Rad;
        }

        // Reject any approximation of a sheared matrix before relinking.
        var result = GameObject.Transform(local.Position, local.Rotation, local.Scale) * target;
        static bool Near(Vector3 a, Vector3 b) =>
            Vector3.DistanceSquared(a, b) <= 1e-9f * MathF.Max(1e-12f, a.LengthSquared());
        return Near(new(world.M11, world.M12, world.M13), new(result.M11, result.M12, result.M13))
            && Near(new(world.M21, world.M22, world.M23), new(result.M21, result.M22, result.M23))
            && Near(new(world.M31, world.M32, world.M33), new(result.M31, result.M32, result.M33))
            && Vector3.DistanceSquared(world.Translation, result.Translation) <=
                1e-9f * MathF.Max(1, world.Translation.LengthSquared());
    }

    static Dictionary<GameObject, GameObject> CloneInto(Scene target, List<GameObject> items, GameObject? subtreeRoot)
    {
        var copies = items.ToDictionary(item => item, item => item.Clone());
        // A play-mode scene clone keeps IDs. A second tree in the same scene must own its IDs.
        if (subtreeRoot != null)
        {
            foreach (var (original, copy) in copies)
            {
                if(original.CollaborationId!=Guid.Empty) copy.CollaborationId=Guid.NewGuid();
                foreach(var component in copy.Components)
                    if(component.CollaborationId!=Guid.Empty) component.CollaborationId=Guid.NewGuid();
                // Source markers identify legacy scene anchors. Their copies are ordinary
                // components and must not silently replace the current view or sun.
                if (original.Source == World.Camera)
                {
                    var camera = copy.GetComponent<CameraComponent>();
                    if (camera == null)
                    {
                        var lens = copy.Get<CameraProjectionComponent>();
                        camera = copy.Add(new CameraComponent
                        {
                            Orthographic = lens?.Orthographic == true, OrthographicSize = lens?.OrthographicSize ?? 5
                        });
                        copy.Rotation = new(copy.Rotation.X, -copy.Rotation.Y, copy.Rotation.Z);
                    }
                    camera.IsMain = false;
                    copy.Source = "";
                }
                else if (original.Source == World.Light)
                {
                    if (copy.GetComponent<LightComponent>() == null)
                    {
                        copy.Add(new LightComponent { Enabled = false });
                        copy.Rotation = new(copy.Rotation.X, -copy.Rotation.Y, copy.Rotation.Z);
                    }
                    copy.Source = "";
                }
            }
            ScriptReferences.Remap(copies.Values);
        }
        // Scene file order can differ from the order children were attached in.
        // Preserve both orders and never link a clone back to a source child.
        foreach (var item in items)
        {
            var copy = copies[item];
            foreach (var child in item.Children)
                if (copies.TryGetValue(child, out var childCopy)) childCopy.Parent = copy;
            if (item == subtreeRoot) copy.Parent = item.Parent;
            target.Objects.Add(copy);
        }
        target.NotifyStructureChanged();
        return copies;
    }

    public GameObject DuplicateTree(GameObject source)
    {
        if (!Objects.Contains(source) || source.Source is World.Camera or World.Light)
            throw new InvalidOperationException("无法复制该对象。");
        var tree = DescendantsOf(source).ToHashSet();
        tree.Add(source);
        var names = ChildrenOf(source.Parent).Select(item => item.Name).ToHashSet();
        var copy = CloneInto(this, Objects.Where(tree.Contains).ToList(), source)[source];
        for (int suffix = 1; names.Contains(copy.Name); suffix++) copy.Name = $"{source.Name} ({suffix})";
        return copy;
    }

    public bool RemoveTree(GameObject root)
    {
        if (!Objects.Contains(root) || root.Source is World.Camera or World.Light) return false;
        var tree = DescendantsOf(root).ToHashSet();
        foreach (var protectedNode in tree.Where(o => o.Source is World.Camera or World.Light).ToArray())
        {
            if (!Reparent(protectedNode, null, keepWorld: true))
                protectedNode.Parent = null;
            tree.Remove(protectedNode);
            foreach (var sub in DescendantsOf(protectedNode)) tree.Remove(sub);
        }
        tree.Add(root);
        Objects.RemoveAll(tree.Contains);
        root.Parent = null;
        NotifyStructureChanged();
        return true;
    }
}
