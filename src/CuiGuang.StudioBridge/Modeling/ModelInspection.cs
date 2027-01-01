using System.Text.Json.Nodes;
using CuiGuang.Core;
using SharpGLTF.Schema2;

namespace CuiGuang.StudioBridge.Modeling;

// The project browser and inspector use the same source indices as the animator.
// In particular, names are neither unique nor mandatory in glTF.
internal static partial class ModelInspection
{
    internal sealed record Clip(string name, float duration, int channels, int fps);
    internal sealed record Shape(string name, int[] meshes);
    internal sealed record Details(int vertices, int triangles, string[] meshes, int nodes, int skins,
        string[] bones, string[] materials, int textures, Clip[] clips, int fps, string rig = "", string motionSource = "")
    {
        public Shape[] shapes { get; init; } = [];
        public Cost? cost { get; init; }
    }

    internal static string SourcePath(string? projectRoot, string file)
    {
        if (!string.IsNullOrEmpty(projectRoot))
        {
            var assets = ProjectDatabase.Inside(projectRoot, Path.Combine(projectRoot, "Assets"));
            file = ProjectDatabase.Inside(assets, file);
        }
        if (new FileInfo(file).Length > 128L << 20)
            throw new InvalidDataException("工作台支持最大 128 MiB 的模型。");
        return Path.GetFullPath(file);
    }

    public static Details Read(string? projectRoot, string file, ISet<string>? dependencies = null,
        ICollection<string>? issues = null)
    {
        if (Path.GetExtension(file).Equals(".obj", StringComparison.OrdinalIgnoreCase))
        {
            var obj = ModelLoader.Load(SourcePath(projectRoot, file), out var report);
            if (issues != null) Audit(obj,issues);
            return new(report.Vertices, report.Triangles, [obj.Name], 1, 0, [],
                obj.Meshes.Select(m => m.Material.Name).Distinct().ToArray(), 0, [], 30) { cost = Measure(obj) };
        }

        var model = LoadAnimationSource(projectRoot, file, dependencies);
        if (issues != null) Audit(model,issues);
        var rig = ModelRig.Load(projectRoot, file, model);
        string motion = "";
        try
        {
            if (projectRoot != null && MotionLink.ForModel(projectRoot,file) is { } link)
            {
                string source = link.Source.Resolve(projectRoot);
                string take = link.All ? $"全部 {link.Takes.Length} 段" : link.Takes[0].Name;
                dependencies?.Add(source);
                motion = (link.Direct == null ? "链接来源" : "直接引用") + "    " +
                    Path.GetRelativePath(Path.Combine(projectRoot,"Assets"),source) + "    ·    " + take;
                if (link.Controller != null)
                {
                    string control = link.Controller.Resolve(projectRoot);
                    dependencies?.Add(control);
                    motion += "    ·    " + Path.GetFileName(control);
                }
            }
        }
        catch (Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            motion = "动作引用需要检查 · " + e.Message;
            issues?.Add(motion);
        }
        return Describe(model) with { rig = !rig.Configured ? "" : rig.Humanoid ? "Humanoid" : "Generic", motionSource = motion,
            cost = Measure(model) };
    }

    internal static Details Describe(ModelRoot model)
    {
        int vertices = 0, triangles = 0;
        // SetBlendShape addresses a name across the actor. A material split
        // or a shared target on several meshes therefore remains one entry.
        Dictionary<string,List<int>> shapes = new(StringComparer.Ordinal);
        foreach (var mesh in model.LogicalMeshes)
        {
            int targets = 0;
            // Different material groups may index a shared position buffer.
            var positions = new HashSet<Accessor>();
            foreach (var part in mesh.Primitives)
            {
                if (part.GetVertexAccessor("POSITION") is not { } position) continue;
                targets = Math.Max(targets, part.MorphTargetsCount);
                if (positions.Add(position)) vertices = checked(vertices + position.Count);
                int count = part.IndexAccessor?.Count ?? position.Count;
                int faces = part.DrawPrimitiveType switch
                {
                    PrimitiveType.TRIANGLES => count / 3,
                    PrimitiveType.TRIANGLE_STRIP or PrimitiveType.TRIANGLE_FAN => Math.Max(0, count - 2),
                    _ => 0
                };
                triangles = checked(triangles + faces);
            }
            var labels = (mesh.Extras as JsonObject)?["targetNames"] as JsonArray;
            for (int k = 0; k < targets; k++)
            {
                string name = labels != null && k < labels.Count && labels[k] is JsonValue item &&
                    item.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text : $"Shape {k + 1}";
                if (!shapes.TryGetValue(name, out var owners)) shapes.Add(name, owners = []);
                if (owners.Count == 0 || owners[^1] != mesh.LogicalIndex) owners.Add(mesh.LogicalIndex);
            }
        }

        static string Label(string? name, string type, int index) =>
            string.IsNullOrWhiteSpace(name) ? $"{type} {index + 1}" : name;

        // glTF only specifies seconds. Use the workbench rate when present,
        // otherwise expose a 30 fps editing grid without resampling the curves.
        static int Rate(JsonNode? extras, int fallback) =>
            extras is JsonObject obj && obj["cuiguangFps"] is JsonValue rate &&
            rate.TryGetValue<int>(out var value) && value is >= 1 and <= 240 ? value : fallback;
        int fps = Rate(model.Extras, 30);
        return new(vertices, triangles,
            model.LogicalMeshes.Select((m, i) => Label(m.Name, "Mesh", i)).ToArray(),
            model.LogicalNodes.Count, model.LogicalSkins.Count,
            model.LogicalSkins.SelectMany(s => s.Joints).Distinct().Select((n, i) => Label(n.Name, "Bone", i)).ToArray(),
            model.LogicalMaterials.Select((m, i) => Label(m.Name, "Material", i)).ToArray(),
            model.LogicalTextures.Count,
            model.LogicalAnimations.Select((a, i) => new Clip(Label(a.Name, "Clip", i),
                a.Duration, a.Channels.Count, Rate(a.Extras, fps))).ToArray(),
            fps) { shapes = shapes.Select(pair => new Shape(pair.Key, pair.Value.ToArray())).ToArray() };
    }

    public static ModelRoot LoadAnimationSource(string? projectRoot, string file, ISet<string>? dependencies = null)
    {
        file = SourcePath(projectRoot, file);
        switch (Path.GetExtension(file).ToLowerInvariant())
        {
            case ".glb" or ".gltf": return ModelFiles.ReadSource(file, dependencies);
            case ".cgmodel": return ModelRoot.ParseGLB(File.ReadAllBytes(ModelImports.Native(projectRoot,file)));
            case ".fbx": break;
            default: throw new InvalidDataException("请选择 GLB、glTF 或 FBX 动画模型。");
        }

        return ModelRoot.ParseGLB(File.ReadAllBytes(ModelImports.Fbx(projectRoot, file, dependencies)));
    }
}
