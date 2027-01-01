using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using CuiGuang.Core;
using SharpGLTF.Schema2;

namespace CuiGuang.StudioBridge.Modeling;

// Library is disposable. ProjectSettings describes how to create new instances.
// Only committed objects need a normal runtime GLB, which receives its own GUID.
internal static partial class ModelImports
{
    internal sealed record Settings(float scale = 1, int axis = 0, int collider = 0,
        bool normals = false, bool tangents = false, bool compact = false, int lod = 1)
    {
        internal Settings Check(string source)
        {
            if (scale is not (>= .0001f and <= 10000f) || axis is < 0 or > 3 || collider is < 0 or > 5 || lod is < 0 or > 3)
                throw new InvalidDataException("模型比例、轴向、碰撞体或 LOD 设置无效。");
            if (Path.GetExtension(source).Equals(".obj", StringComparison.OrdinalIgnoreCase) && Geometry)
                throw new InvalidDataException("请将 OBJ 另存为 GLB 后设置顶点属性。");
            return this;
        }

        internal bool Geometry => normals || tangents || compact;
    }

    static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    static string Key(string root, string source, string suffix)
    {
        source = ProjectDatabase.Inside(ProjectDatabase.Inside(root, Path.Combine(root, "Assets")), source);
        string key = ResourceFiles.ReadId(source) ?? Hash(Path.GetRelativePath(root, source).ToUpperInvariant());
        return ProjectDatabase.Inside(root, Path.Combine(root, "ProjectSettings", "ModelImports", key + suffix));
    }

    internal static Settings Read(string? root, string source)
    {
        if (string.IsNullOrEmpty(root)) return new();
        string path = Key(root, source, ".json");
        return File.Exists(path) ? ProjectDatabase.Read<Settings>(path).Check(source) : new();
    }

    static string PresetFile(string root) =>
        ProjectDatabase.Inside(root, Path.Combine(root, "ProjectSettings", "ModelImports", "project-preset.json"));

    internal static Settings? Preset(string? root)
    {
        if (string.IsNullOrEmpty(root)) return null;
        try
        {
            var path = PresetFile(root);
            return File.Exists(path) ? ProjectDatabase.Read<Settings>(path).Check("") : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static void SavePreset(string root, string source, Settings settings)
    {
        ModelInspection.SourcePath(root,source);
        settings.Check(source);
        var file = PresetFile(root);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        ProjectDatabase.Write(file,settings);
    }

    internal static void Save(string root, string source, Settings settings, Settings? expected = null)
    {
        var db = ProjectDatabase.Open(root);
        source = ProjectDatabase.Inside(db.AssetRoot, source);
        if (db.RefreshFile(source) is not { IsModel: true } and not { Extension: ".fbx" or ".cgmodel" })
            throw new InvalidDataException("请先在项目中选择模型。");
        settings.Check(source);
        if (expected != null && expected != Read(root,source))
            throw new IOException("其他窗口已更改导入设置，请刷新后重试。");
        var receipt = Key(root,source,".runtime.json");
        if (File.Exists(receipt))
        {
            var record = ProjectDatabase.Read<Receipt>(receipt);
            if (!Unmodified(db, db.At(source)!, db.Find(record.Id),record))
                throw new IOException("导入副本已修改或移除，已保留当前设置和副本。");
        }
        if (settings.Geometry) _ = Runtime(root, source, settings);
        var path = Key(root, source, ".json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ProjectDatabase.Write(path, settings);
    }

    sealed record Inputs(string Digest, Dictionary<string,string> Files);

    // A texture file may change independently of the FBX. Validate all
    // recorded input hashes, even when size and timestamps are preserved.
    static string Cache(string? root, string source, string version, Func<ISet<string>,byte[]> convert,
        ISet<string>? dependencies = null)
    {
        var local = string.IsNullOrEmpty(root)
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) : root;
        var folder = string.IsNullOrEmpty(root) ? Path.Combine("CuiGuang", "Studio") : "Library";
        string path = ProjectDatabase.Inside(local, Path.Combine(local, folder, "ModelImports", Hash(version) + ".glb"));
        string inputs = ProjectDatabase.Inside(local, path + ".json");
        string dir = Path.GetDirectoryName(source)!;
        string Input(string p) => ProjectDatabase.Inside(dir, Path.Combine(dir, p));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Thumbnails and inspection use different processes. Serialize a cache
        // miss so they do not convert the same file twice.
        using var mutex = new Mutex(false, @"Local\CuiGuangImport-" + Hash(path.ToUpperInvariant()));
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromMinutes(3))) throw new TimeoutException("模型转换等待超时。");
        }
        catch (AbandonedMutexException) { }
        try
        {
            if (File.Exists(path) && File.Exists(inputs))
            {
                try
                {
                    var record = ProjectDatabase.Read<Inputs>(inputs);
                    if (new FileInfo(path).Length <= 128L << 20 && ProjectFbx.Digest(path) == record.Digest &&
                        record.Files.All(p => ProjectFbx.Digest(Input(p.Key)) == p.Value))
                    {
                        dependencies?.UnionWith(record.Files.Keys.Select(Input));
                        return path;
                    }
                }
                catch (Exception e) when (e is not (OutOfMemoryException or UnauthorizedAccessException)) { }
            }
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var bytes = convert(paths);
            if (bytes.Length > 128L << 20) throw new InvalidDataException("转换后的模型超过 128 MiB。");
            ModelRoot.ParseGLB(bytes);
            Write(path, bytes, true);
            ProjectDatabase.Write(inputs, new Inputs(Convert.ToHexString(SHA256.HashData(bytes)),
                paths.ToDictionary(p => Path.GetRelativePath(dir, p), ProjectFbx.Digest)));
            dependencies?.UnionWith(paths);
            return path;
        }
        finally { mutex.ReleaseMutex(); }
    }

    static void Write(string path, byte[] bytes, bool replace)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write)) stream.Write(bytes);
            File.Move(temp, path, replace);
        }
        finally { File.Delete(temp); }
    }

    internal static string Fbx(string? root, string source, ISet<string>? dependencies = null)
    {
        source = ModelInspection.SourcePath(root, source);
        var cache = string.IsNullOrEmpty(root) ? null : ProjectFbx.CachePath(root, source);
        string digest = ProjectFbx.Digest(source);
        string version = "fbx-v2|" + source + "|" + digest;
        if (cache != null && File.Exists(cache)) version += "|" + ProjectFbx.Digest(cache);
        return Cache(root, source, version, paths =>
        {
            if (ProjectFbx.Original(source, cache) is { } original)
                return ModelFiles.BuildGlb(original).WriteGLB().ToArray();
            var bytes = CuiGuang.Modeling.FbxReader.Read(source, paths);
            if (ProjectFbx.Digest(source) != digest)
                throw new IOException("转换时 FBX 已更新，请重新选择模型。");
            return bytes;
        }, dependencies);
    }

    internal static string Runtime(string? root, string source, Settings options, ISet<string>? inputs = null,
        bool standalone = false)
    {
        var path = Path.GetExtension(source).ToLowerInvariant() switch
        {
            ".fbx" => Fbx(root,source,inputs),
            ".cgmodel" => Native(root,source),
            _ => source
        };
        bool converted = path != source;
        if (!options.Geometry && (!standalone || converted)) return path;
        string version = $"mesh-v2|{options.normals}|{options.tangents}|{options.compact}|{source}|" + ProjectFbx.Digest(path);
        return Cache(root,source,version,paths =>
        {
            var model = converted ? ModelRoot.ParseGLB(File.ReadAllBytes(path))
                : ModelInspection.LoadAnimationSource(root,source,paths);
            return Process(model,options);
        }, inputs);
    }

    internal static GameObject Load(string? root, string source, out ModelImportReport report)
    {
        // Files explicitly chosen outside the project are embedded in the
        // scene, like the existing GLB/OBJ import command.
        if (!string.IsNullOrEmpty(root) && !Path.GetFullPath(source).StartsWith(
            Path.Combine(root, "Assets") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) root = null;
        var options = Read(root, source);
        var item = ModelLoader.Load(Runtime(root, source, options), out report);
        item.Name = Path.GetFileNameWithoutExtension(source);
        Configure(item, options);
        return item;
    }

    internal static void Configure(GameObject item, Settings options)
    {
        item.Scale = new(options.scale);
        item.Rotation = options.axis switch
        {
            1 => new(-90, 0, 0), 2 => new(90, 0, 0), 3 => new(0, 180, 0), _ => default
        };
        if (options.lod >= 2 || options.lod == 1 && item.Meshes.Sum(m => (long)m.Indices.Length) >= 30000)
        {
            var radius = item.Bounds().Radius;
            if (!float.IsFinite(radius)) throw new InvalidDataException("无法确定 LOD 边界。");
            var animated = item.GetComponent<AnimatorComponent>() != null;
            item.Add(new LodGroupComponent
            {
                VirtualGeometry = !animated && options.lod is 1 or 3,
                MediumDistance = Math.Clamp(radius * 12, 3, 1000),
                FarDistance = Math.Clamp(radius * 32, 8, 3000),
                CullDistance = 0
            });
        }
        if (options.collider == 0 || item.GetComponent<ColliderComponent>() != null) return;
        var shape = options.collider switch
        {
            1 => CollisionShape.Box, 2 => CollisionShape.Sphere, 3 => CollisionShape.Capsule,
            4 => CollisionShape.ConvexHull, 5 => CollisionShape.StaticMesh,
            _ => throw new InvalidDataException("不支持的碰撞体。")
        };
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var mesh in item.Meshes)
            foreach (var v in mesh.Vertices)
            {
                min = Vector3.Min(min, v.Position);
                max = Vector3.Max(max, v.Position);
            }
        var center = (min + max) * .5f;
        var size = Vector3.Max(new Vector3(.001f), max - min);
        if (!float.IsFinite(size.Length()) || !float.IsFinite(center.Length()))
            throw new InvalidDataException("模型边界无效，无法自动生成碰撞体。");
        if (shape is CollisionShape.Sphere or CollisionShape.Capsule)
        {
            float radius = .0005f;
            foreach (var mesh in item.Meshes)
                foreach (var v in mesh.Vertices)
                {
                    var offset = v.Position - center;
                    if (shape == CollisionShape.Capsule) offset.Y = 0;
                    radius = Math.Max(radius, offset.Length());
                }
            size = new(radius * 2);
            if (shape == CollisionShape.Capsule) size.Y += max.Y - min.Y;
        }
        item.Add(new ColliderComponent { Shape = shape, Size = size, Center = center,
            Static = shape == CollisionShape.StaticMesh });
    }

    sealed record Receipt(string Id, string Digest, string[]? Dependencies = null);

    static bool Unmodified(ProjectDatabase db, ProjectAsset source, ProjectAsset? runtime, Receipt receipt) =>
        runtime is { Extension: ".glb" } && runtime.Id != source.Id &&
        ResourceFiles.ReadId(ProjectDatabase.Inside(db.AssetRoot,runtime.Path)) == runtime.Id &&
        ProjectFbx.Digest(runtime.Path) == receipt.Digest;

    internal static string[] InputsOf(ProjectDatabase db, ProjectAsset source)
    {
        string path = Key(db.Root, source.Path, ".runtime.json");
        if (!File.Exists(path)) return [];
        return ProjectDatabase.Read<Receipt>(path).Dependencies?.Select(s =>
            ProjectDatabase.Inside(db.AssetRoot, Path.Combine(db.AssetRoot,s))).ToArray() ?? [];
    }

    internal static ProjectAsset? Published(ProjectDatabase db, ProjectAsset source)
    {
        string receipt = Key(db.Root, source.Path, ".runtime.json");
        return File.Exists(receipt) ? ResolveRuntime(db, source, ProjectDatabase.Read<Receipt>(receipt)) : null;
    }

    static ProjectAsset? ResolveRuntime(ProjectDatabase db, ProjectAsset source, Receipt receipt)
    {
        if (db.Find(receipt.Id) is { } known) return known;
        // The Rig process may have published this GLB milliseconds before the
        // first drop, while Studio is still waiting for its directory watcher.
        var path = ProjectDatabase.Inside(db.AssetRoot,
            Path.Combine(db.AssetRoot, "Auto", "ModelImports", source.Id + ".glb"));
        if (!File.Exists(path) || ResourceFiles.ReadId(path) != receipt.Id) return null;
        return db.RefreshFile(path) is { } file && file.Id == receipt.Id ? file : null;
    }

    internal static ProjectAsset Publish(ProjectDatabase db, ProjectAsset source,
        Action<ProjectAsset,string>? beforeReplace = null, StudioDocument.PreparedLink? ready = null)
    {
        string receipt = Key(db.Root, source.Path, ".runtime.json");
        var options = Read(db.Root, source.Path);
        var existing = File.Exists(receipt) ? ProjectDatabase.Read<Receipt>(receipt) : null;
        if (source.Extension is not (".fbx" or ".cgmodel") && !options.Geometry && existing == null) return source;
        var previous = existing == null ? null : ResolveRuntime(db, source, existing);
        string folder = ProjectDatabase.Inside(db.AssetRoot, Path.Combine(db.AssetRoot, "Auto", "ModelImports"));
        var path = ProjectDatabase.Inside(db.AssetRoot, previous?.Path ?? Path.Combine(folder, source.Id + ".glb"));
        if (existing != null && !Unmodified(db,source,previous,existing))
            throw new IOException("导入副本已被编辑或移除，已停止覆盖。请恢复原始导入副本。");
        if (existing == null && (File.Exists(path) || Path.Exists(path + ".meta")))
            throw new IOException("导入副本已存在，无法覆盖。");
        var inputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (ready != null && (!ready.Cooked || ready.Source.Id != source.Id || ready.Options != options))
            throw new IOException("模型导入设置已更改，请重新同步。");
        if (ready != null) inputs.UnionWith(ready.CookedInputs);
        string candidate = ready?.RuntimePath ?? Runtime(db.Root,source.Path,options,inputs,standalone:true);
        string[] dependencies = inputs.Select(p => Path.GetRelativePath(db.AssetRoot,p)).ToArray();
        var hash = ready == null ? ProjectFbx.Digest(candidate) : Convert.ToHexString(ready.RuntimeStamp);
        if (previous != null && hash == existing!.Digest)
        {
            if (!(existing.Dependencies ?? []).SequenceEqual(dependencies))
                ProjectDatabase.Write(receipt, existing with { Dependencies = dependencies });
            return previous;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Directory.CreateDirectory(Path.GetDirectoryName(receipt)!);
        if (previous != null) beforeReplace?.Invoke(previous,candidate);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(candidate,temp,false);
            if (ProjectFbx.Digest(temp) != hash || existing != null && !Unmodified(db,source,previous,existing))
                throw new IOException("模型在导入期间已修改，已停止覆盖。");
            File.Move(temp,path,previous != null);
        }
        finally { File.Delete(temp); }
        var result = db.RefreshFile(path) ?? throw new IOException("无法索引导入的模型。");
        ProjectDatabase.Write(receipt, new Receipt(result.Id, hash, dependencies));
        return result;
    }
}
