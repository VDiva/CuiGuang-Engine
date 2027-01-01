using System.Numerics;
using CuiGuang.Core;
using Node = SharpGLTF.Schema2.Node;
using ReadContext = SharpGLTF.Schema2.ReadContext;

namespace CuiGuang.Art;

internal static class StaticImport
{
    // Load external buffers and textures only from inside the model's folder.
    static ArraySegment<byte> Sidecar(string folder, string uri)
    {
        string relative = Uri.UnescapeDataString(uri);
        if (relative.Contains(':') || Path.IsPathRooted(relative))
            throw new InvalidDataException("模型只支持同一目录内的相对资源。");
        string file = Path.GetFullPath(relative, folder);
        string local = Path.GetRelativePath(folder, file);
        if (local.Split(Path.DirectorySeparatorChar)[0] == ".." || Path.IsPathRooted(local))
            throw new InvalidDataException("模型引用了目录外部文件。");
        for (var path = file; path != null && path != folder; path = Path.GetDirectoryName(path))
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("不能从链接读取模型附属文件。");
        return File.ReadAllBytes(file);
    }

    public static Scene Read(string path, Scratch job)
    {
        var context = ReadContext.Create(uri => Sidecar(Path.GetDirectoryName(path)!, uri));
        using var file = File.OpenRead(path);
        var model = context.ReadSchema2(file);
        var source = model.DefaultScene ?? model.LogicalScenes.FirstOrDefault() ?? throw new InvalidDataException("缺少默认场景。");
        var nodes = Node.Flatten(source).ToArray();
        if (nodes.Length > 9997) throw new InvalidDataException("模型超过预制体节点上限。");
        if (model.LogicalAnimations.Count > 0 || nodes.Any(n => n.Skin != null || n.MorphWeights?.Count > 0 || n.GetGpuInstancing() != null))
            throw new InvalidDataException("仅支持静态网格。请先烘焙动画、蒙皮、形态键或实例，再转换。");

        var scene = new Scene();
        var objects = new Dictionary<Node, GameObject>();
        foreach (var n in nodes)
        {
            string name = string.IsNullOrWhiteSpace(n.Name) ? "节点 " + (n.LogicalIndex + 1) : n.Name;
            var obj = Local(name, n.LocalMatrix);
            objects.Add(n, obj);
            scene.Objects.Add(obj);
            // Delegate all mesh and material decoding to the engine, in node-local coordinates.
            n.LocalMatrix = Matrix4x4.Identity;
        }
        string neutral = job.File("local.glb");
        model.SaveGLB(neutral);
        var loaded = ModelLoader.Load(neutral, Images.Decode);
        int cursor = 0;
        foreach (var node in nodes)
        {
            var obj = objects[node];
            if (node.VisualParent != null && !scene.Reparent(obj, objects[node.VisualParent], false))
                throw new InvalidDataException("模型节点父级无效。");
            if (node.Mesh == null) continue;
            foreach (var primitive in node.Mesh.Primitives)
            {
                if (primitive.GetVertexAccessor("POSITION") == null || !primitive.GetTriangleIndices().Any()) continue;
                if (loaded.MaterialSlots.TryGetValue(cursor, out var slot)) obj.MaterialSlots[obj.Meshes.Count] = slot;
                obj.Meshes.Add(loaded.Meshes[cursor++]);
            }
            if (obj.Meshes.Count != 0) obj.Source = "model";
        }
        if (cursor != loaded.Meshes.Count) throw new InvalidDataException("模型的节点与网格数量不匹配。");
        return scene;
    }

    // Invert CuiGuang's yaw-pitch-roll order, including the pitch singularity.
    static GameObject Local(string name, Matrix4x4 m)
    {
        if (!Matrix4x4.Decompose(m, out var scale, out var rotation, out var position))
            throw new InvalidDataException($"节点 {name} 的局部变换包含剪切。");
        var r = Matrix4x4.CreateFromQuaternion(rotation);
        float horizontal = MathF.Sqrt(r.M31 * r.M31 + r.M33 * r.M33);
        float yaw = horizontal < .00001f ? 0 : MathF.Atan2(r.M31, r.M33);
        float pitch = MathF.Atan2(-r.M32, horizontal);
        float roll = MathF.Atan2(-r.M21 * MathF.Cos(yaw) + r.M23 * MathF.Sin(yaw),
                                  r.M11 * MathF.Cos(yaw) - r.M13 * MathF.Sin(yaw));
        var obj = new GameObject(name) { Position = position, Rotation = new Vector3(pitch, yaw, roll) / GameObject.Rad, Scale = scale };
        foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
        {
            Vector3 original = Vector3.TransformNormal(axis, m);
            if (Vector3.Distance(original, Vector3.TransformNormal(axis, obj.World)) > .0001f * Math.Max(1, original.Length()))
                throw new InvalidDataException($"节点 {name} 的变换无法精确转换。请先在建模软件中应用变换。");
        }
        return obj;
    }
}
