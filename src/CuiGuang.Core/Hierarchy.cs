using System.Numerics;

namespace CuiGuang.Core;

public partial class Scene
{
    // Objects defines sibling order, even if a parent is stored after its children.
    public IEnumerable<GameObject> ChildrenOf(GameObject? parent) =>
        Objects.Where(item => item.Parent == parent);

    public IEnumerable<GameObject> DescendantsOf(GameObject root)
    {
        foreach (var item in Objects)
            for (var p = item.Parent; p != null; p = p.Parent)
                if (p == root) { yield return item; break; }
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

    /// <summary>Return false without mutation if the new local transform would require shear.</summary>
    public bool Reparent(GameObject child, GameObject? parent, bool keepWorld = true)
    {
        if (!TryPlacement(child, parent, keepWorld, out var local)) return false;
        if (child.Parent == parent) return true;
        child.Parent = parent;
        (child.Position, child.Rotation, child.Scale) = local;
        return true;
    }

    bool TryPlacement(GameObject child, GameObject? parent, bool keepWorld,
        out (Vector3 Position, Vector3 Rotation, Vector3 Scale) local)
    {
        local = (child.Position, child.Rotation, child.Scale);
        if (!Objects.Contains(child) || (parent != null && !Objects.Contains(parent))) return false;
        if (parent != null && child.Source is World.Camera or World.Light) return false;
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
        if (subtreeRoot != null) ScriptReferences.Remap(copies.Values);
        foreach (var item in items)
        {
            var copy = copies[item];
            if (item.Parent != null)
                copy.Parent = item == subtreeRoot ? item.Parent : copies[item.Parent];
            target.Objects.Add(copy);
        }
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
        tree.Add(root);
        Objects.RemoveAll(tree.Contains);
        root.Parent = null;
        return true;
    }
}
