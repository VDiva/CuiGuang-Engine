using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge.Modeling;

// A real binary FBX of AddPrimitive("cube"), converted once from our own GLB.
// Creating an asset must not block the scene thread on a Blender process.
internal static class ProjectFbx
{
    static readonly byte[] Starter = ReadStarter();

    static byte[] ReadStarter()
    {
        using var stream = typeof(ProjectFbx).Assembly.GetManifestResourceStream("Modeling.StarterCube.fbx")
            ?? throw new FileNotFoundException("缺少 FBX 立方体模板。");
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        return data;
    }

    public static string Create(ProjectDatabase project, string directory, string name)
    {
        if (name.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        var file = project.Destination(directory, StudioDocument.ValidateAssetName(name) + ".fbx");
        if (Path.Exists(file) || Path.Exists(file + ".meta"))
            throw new IOException("同名资源或元数据已存在，请换一个名称。");
        string temp = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                output.Write(Starter);
            File.Move(temp, file, false);
        }
        finally { File.Delete(temp); }
        project.Refresh();
        return project.At(file)?.Path ?? throw new IOException("FBX 已写入，但未建立资源索引。");
    }

    // Use the asset GUID so renames don't break the editing cache. Only trust
    // the cache as long as the FBX bytes match the exact file we exported.
    public static string? CachePath(string? root, string file)
    {
        if (root == null) return null;
        try
        {
            string assets = ProjectDatabase.Inside(root, Path.Combine(root, "Assets"));
            ProjectDatabase.Inside(assets, file);
            string meta = ProjectDatabase.Inside(assets, file + ".meta");
            if (!File.Exists(meta) || new FileInfo(meta).Length > 65536) return null;
            using var json = JsonDocument.Parse(File.ReadAllBytes(meta));
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("Guid", out var guid) || guid.ValueKind != JsonValueKind.String ||
                !Guid.TryParse(guid.GetString(),out var id) || id == Guid.Empty) return null;
            return ProjectDatabase.Inside(root, Path.Combine(root, "Library", "ModelStudio", id.ToString("N") + ".glb"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public static string Digest(string file)
    {
        using var input = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(input));
    }

    public static ModelDocument? Original(string file, string? cache)
    {
        if (new FileInfo(file).Length == Starter.Length && File.ReadAllBytes(file).AsSpan().SequenceEqual(Starter))
        {
            var cube = new ModelDocument();
            cube.AddPrimitive("cube", default);
            return cube;
        }
        if (cache == null || !File.Exists(cache)) return null;
        try { return ModelFiles.FromFbxCache(cache, Digest(file)); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Library is disposable. A stale or unreadable cache must not
            // prevent the user from opening the actual FBX as a copy.
            return null;
        }
    }
}

internal static partial class ModelFiles
{
    public static ModelDocument FromFbxCache(string file, string hash)
    {
        var doc = ReadGltf(file, false, hash);
        CheckMesh(doc);
        return doc;
    }

    public static void CacheFbx(ModelDocument model, string cache, string hash)
    {
        var glb = BuildGlb(model);
        ((JsonObject)glb.Extras!)["cuiguangFbxHash"] = hash;
        Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
        var temp = cache + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                glb.WriteGLB(stream);
            File.Move(temp, cache, overwrite:true);
        }
        finally { File.Delete(temp); }
    }
}
