global using System.IO;
using CuiGuang.Core;
using CuiGuang.Modeling;

namespace CuiGuang.Art;

public enum ArtTask { Prefab, Glb, Blend, Fbx, Merge, Split, Unwrap, InspectUv, Materials }

public sealed record ArtResult(string Summary, IReadOnlyList<string> Paths);

public static class ArtPipeline
{
    public static ArtResult Run(string source, string destination, ArtTask task, string? blender = null, bool flipNormalY = false)
    {
        source = Path.GetFullPath(source);
        destination = Path.GetFullPath(destination);
        if (task == ArtTask.Materials)
            return Materials.Generate(source, destination, flipNormalY);
        if (!File.Exists(source)) throw new FileNotFoundException("请选择模型、场景或预制体文件。", source);
        using var job = new Scratch();
        string name = Path.GetFileNameWithoutExtension(source);
        var scene = Read(source, job, blender);
        if (!scene.Objects.Any(o => o.Meshes.Count > 0)) throw new InvalidDataException("没有可转换的三角形网格。");
        var summary = Describe(scene);
        if (task == ArtTask.InspectUv) return UvReport.Inspect(scene, name, destination);
        if (task is ArtTask.Merge or ArtTask.Split)
        {
            scene = MeshTools.Process(scene, task == ArtTask.Merge);
            summary += "  →  " + Describe(scene);
            name += task == ArtTask.Merge ? "-合并" : "-拆分";
        }
        if (task == ArtTask.Prefab || task is ArtTask.Merge or ArtTask.Split)
        {
            var root = new GameObject(name);
            scene.Objects.Insert(0, root);
            foreach (var node in scene.Objects.Skip(1).Where(o => o.Parent == null))
                if (!scene.Reparent(node, root, false)) throw new InvalidDataException("无法创建预制体层级。");
            string prefab = Publish(destination, name + ".prefab", path =>
            {
                PrefabAsset.Save(scene, root, path);
                _ = PrefabAsset.Load(new ProjectAsset("", path, false, 0, 0));
            });
            return new(summary, [prefab]);
        }
        string glb = job.File("scene.glb");
        GlbWriter.Write(scene, glb, unwrap: task == ArtTask.Unwrap);
        _ = SharpGLTF.Schema2.ModelRoot.Load(glb);
        string export = glb;
        if (task == ArtTask.Unwrap) name += "-UV";
        if (task == ArtTask.Fbx)
        {
            export = job.File("result.fbx");
            FbxWriter.Write(glb, export);
        }
        if (task == ArtTask.Blend)
        {
            export = job.File("result.blend");
            Blender.Convert(job, blender, glb, export);
        }
        return new(summary, [Publish(destination, name + Path.GetExtension(export), path => File.Copy(export, path))]);
    }

    static string Describe(Scene scene) =>
        $"{scene.Objects.Count:N0} 个节点，{scene.Objects.Sum(o => o.Meshes.Count):N0} 个网格，" +
        $"{scene.Objects.SelectMany(o => o.Meshes).Sum(m => (long)m.Indices.Length / 3):N0} 个三角形";

    static Scene Read(string source, Scratch job, string? blender)
    {
        switch (Path.GetExtension(source).ToLowerInvariant())
        {
            case ".cgs":
            case ".prefab":
                var scene = SceneFile.Load(source);
                // Strip gameplay and engine-only components. Keep transformed parents of mesh nodes.
                var needed = new HashSet<GameObject>();
                foreach (var node in scene.Objects.Where(o => o.Meshes.Count > 0))
                    for (var p = node; p != null && needed.Add(p); p = p.Parent) { }
                scene.Objects.RemoveAll(o => !needed.Contains(o));
                foreach (var o in scene.Objects)
                {
                    o.Components.Clear();
                    o.PrefabId = o.AssetId = o.MaterialId = "";
                    if (o.Source is World.Camera or World.Light || o.Meshes.Count == 0) o.Source = "";
                }
                return scene;
            case ".obj": return new Scene { Objects = { ModelLoader.Load(source) } };
            case ".fbx":
                var converted = job.File("converted.glb");
                File.WriteAllBytes(converted, FbxReader.Read(source));
                return StaticImport.Read(converted, job);
            case ".blend":
                var imported = job.File("imported.glb");
                Blender.Convert(job, blender, source, imported);
                return StaticImport.Read(imported, job);
            case ".gltf":
            case ".glb": return StaticImport.Read(source, job);
            default: throw new InvalidDataException("支持 .glb、.gltf、.fbx、.blend、.obj、.cgs 和 .prefab 文件。");
        }
    }

    // Cross-volume writes are staged beside the destination. Move never replaces existing data.
    internal static string Publish(string folder, string fileName, Action<string> write)
    {
        Directory.CreateDirectory(folder);
        string tmp = Path.Combine(folder, ".art-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            write(tmp);
            string stem = Path.GetFileNameWithoutExtension(fileName);
            var ext = Path.GetExtension(fileName);
            for (int n = 1; n <= 10000; n++)
            {
                var path = Path.Combine(folder, n == 1 ? fileName : $"{stem} ({n}){ext}");
                if (Path.Exists(path) || Path.Exists(path + ".meta")) continue;
                try { File.Move(tmp, path, false); return path; }
                catch (IOException) when (Path.Exists(path)) { }
            }
            throw new IOException("目标目录存在过多同名文件。");
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
}

internal sealed class Scratch : IDisposable
{
    readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("CuiGuang-Art-");
    public string File(string name) => Path.Combine(directory.FullName, name);
    public void Dispose()
    {
        try { directory.Delete(true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
