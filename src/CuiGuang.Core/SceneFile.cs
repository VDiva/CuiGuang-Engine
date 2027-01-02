using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using CuiGuang.Runtime;

namespace CuiGuang.Core;

// CGS1 embeds mesh buffers and textures (GZip binary).
// CGS2 is a Git-friendly plain-text JSON scene referencing external assets by path/GUID.
// CGP1 is a clean plain-text JSON prefab format with no synthetic camera/light wrappers.
public static partial class SceneFile
{
    static readonly object optionsGate = new();
    static JsonSerializerOptions? cachedOptions;
    static JsonSerializerOptions? cachedPrettyOptions;
    static int cachedRegistryVersion = -1;

    internal static JsonSerializerOptions JsonOptions => GetOptions(indented: false);
    static JsonSerializerOptions PrettyOptions => GetOptions(indented: true);

    static JsonSerializerOptions GetOptions(bool indented)
    {
        int version = ComponentRegistry.Version;
        if (cachedRegistryVersion == version && cachedOptions != null && cachedPrettyOptions != null)
            return indented ? cachedPrettyOptions : cachedOptions;
        lock (optionsGate)
        {
            version = ComponentRegistry.Version;
            if (cachedRegistryVersion != version || cachedOptions == null || cachedPrettyOptions == null)
            {
                var resolver = ComponentRegistry.CreateResolver();
                cachedOptions = new JsonSerializerOptions
                {
                    IncludeFields = true,
                    IgnoreReadOnlyProperties = true,
                    TypeInfoResolver = resolver
                };
                cachedPrettyOptions = new JsonSerializerOptions
                {
                    IncludeFields = true,
                    IgnoreReadOnlyProperties = true,
                    WriteIndented = true,
                    TypeInfoResolver = resolver
                };
                cachedRegistryVersion = version;
            }
            return indented ? cachedPrettyOptions : cachedOptions;
        }
    }

    const int Magic = 0x31534743;
    const string FormatCgs2 = "CGS2";
    const string FormatCgp1 = "CGP1";
    const string HeadWeightsField = "toonHeadWeightsBase64";
    const long MaxBytes = 512L * 1024 * 1024;
    const int MaxInlineMeshes = 10_000;

    static bool IsPrimitiveShape(string? source) =>
        source is "立方体" or "球体" or "平面" or "四边形" or "圆柱体" or "胶囊体" or "水流";

    static bool HasSceneCamera(Scene scene) =>
        scene.Objects.Any(o => o.Source == World.Camera || o.Components.Any(c => c is CameraComponent));

    // Documents are diffable by default. Archives, recovery snapshots and the
    // standalone player also need a self-contained stream independent of Assets.
    public static void Save(Scene scene, string path) => SaveText(scene, path);

    public static void SaveBinary(Scene scene, string path)
    {
        string temp = path + "." + Guid.NewGuid() + ".tmp";
        try
        {
            using (var file = File.Create(temp)) Write(scene, file);
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    // Editor sessions can validate an existing sidecar index. Runtime packs,
    // unsupported volumes, standalone callers and portable builds keep the
    // normal resolver. Never retain an index outside its owning document.
    internal delegate IReadOnlyDictionary<string,string>? GuidIndex(string projectRoot, bool relative);

    static IReadOnlyDictionary<string,string> ResolveGuids(string? root, GuidIndex? index, bool relative)
    {
        if (index != null && !string.IsNullOrWhiteSpace(root) && GameFiles.At(root) == null &&
            index(root,relative) is {} current) return current;
        return relative ? BuildGuidToPathMap(root) : BuildGuidToFullPathMap(root);
    }

    // Lives for one scene operation, including reads of its prefab baselines.
    // A nested project can own the same GUID. Never query a document's mutable
    // index for a second root while the first root's map is still in use.
    internal sealed class ReadScope(GuidIndex? index = null, string? saveRoot = null,
        IReadOnlyDictionary<string,string>? relative = null)
    {
        readonly Dictionary<string,IReadOnlyDictionary<string,string>> roots = new(StringComparer.Ordinal);
        readonly Dictionary<string,MaterialAsset> materials = new(StringComparer.Ordinal);
        readonly Dictionary<string,string> templatePaths = new(StringComparer.OrdinalIgnoreCase);

        internal string? Find(string root,string guid)
        {
            if (root == saveRoot && relative != null)
            {
                if (templatePaths.TryGetValue(guid,out var found)) return found;
                if (!relative.TryGetValue(guid,out var path)) return null;
                var full = Path.Combine(root,path);
                // A replacement may have reused the old path since the outer
                // save scanned Assets. Check each used sidecar once, without
                // rescanning unrelated files or changing mounted archives.
                if (GameFiles.At(root) == null &&
                    !string.Equals(ReadSceneGuid(full+".meta"),guid,StringComparison.OrdinalIgnoreCase))
                    throw new IOException($"预制体或引用资源已变化，请刷新后再保存 · {path}");
                return templatePaths[guid]=full;
            }
            if (!roots.TryGetValue(root,out var paths))
                roots[root] = paths = ResolveGuids(root,roots.Count == 0 ? index : null,false);
            return paths.GetValueOrDefault(guid);
        }

        internal MaterialAsset Surface(string path)
        {
            if (!materials.TryGetValue(path,out var material))
                materials[path] = material = MaterialAsset.Load(path);
            return material;
        }
    }

    public static void SaveText(Scene scene, string path, string? projectRoot = null) =>
        SaveText(scene,path,projectRoot,null);

    internal static void SaveText(Scene scene, string path, string? projectRoot, GuidIndex? index)
    {
        string temp = path + "." + Guid.NewGuid() + ".tmp";
        string? root = projectRoot ?? InferProjectRoot(path);
        try
        {
            using (var file = File.Create(temp)) WriteJsonDocument(scene, file, FormatCgs2, 2, root, embedUnlinkedMeshes: root == null,index);
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal static void SavePrefab(Scene prefabTree, string path, string? projectRoot = null)
    {
        string temp = path + "." + Guid.NewGuid() + ".tmp";
        string? root = projectRoot ?? InferProjectRoot(path);
        try
        {
            using (var file = File.Create(temp)) WriteJsonDocument(prefabTree, file, FormatCgp1, version: 1, root, embedUnlinkedMeshes: root == null);
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    // The simulation shares one object list across scenes. Filter before assigning
    // parent indices and mesh IDs, without touching the live hierarchy or prefabs.
    static Scene SceneDocument(Scene scene)
    {
        // Scene handles are already invalid during OnApplicationQuit and OnDestroy.
        if (PlaySession.Current?.Scene != scene ||
            !scene.Objects.Exists(o => o.Parent == null && o.Persistent)) return scene;
        var result = new Scene { Name = scene.Name, SunIntensity = scene.SunIntensity, Shadows = scene.Shadows, Direction=scene.Direction };
        foreach (var node in scene.Objects)
        {
            var root = node;
            while (root.Parent != null) root = root.Parent;
            if (!root.Persistent) result.Objects.Add(node);
        }
        if (!HasSceneCamera(result))
            throw new InvalidDataException("常驻对象不会保存到场景中，请给普通场景添加摄像机。");
        return result;
    }

    static void CheckInlineMesh(Mesh mesh, ref long budget)
    {
        if (mesh.ToonHeadWeights is { } weights && weights.Length != mesh.VertexCount)
            throw new InvalidDataException("头部权重数量与网格顶点数量不一致，未覆盖原文件。");
        budget -= (long)mesh.VertexCount * Marshal.SizeOf<Vertex>() + mesh.Indices.Length * 4L +
            (mesh.BaseColorBgra?.LongLength ?? 0) + (mesh.ToonHeadWeights?.LongLength ?? 0);
        if (budget < 0) throw new InvalidDataException("场景资源超过 512 MB，未覆盖原文件。");
        if (mesh.VertexCount > 8_000_000 || mesh.Indices.Length > 24_000_000 || mesh.TextureWidth > 8192 || mesh.TextureHeight > 8192)
            throw new InvalidDataException("单个模型或贴图过大，未覆盖原文件。");
    }

    public static void Write(Scene scene, Stream file)
    {
        scene = SceneDocument(scene);
        if (scene.Objects.Count > 10000 || scene.Objects.Any(o => o.Meshes.Count > 10000))
            throw new InvalidDataException("场景中的对象或网格数量超过 10000。");
        var indices = new Dictionary<GameObject, int>();
        foreach (var item in scene.Objects)
            if (!indices.TryAdd(item, indices.Count)) throw new InvalidDataException("场景中有重复的对象引用。");
        var options = JsonOptions;
        var unique = new Dictionary<Mesh, int>();
        long budget = MaxBytes;
        using (var packed = new GZipStream(file, CompressionLevel.Fastest, leaveOpen: true))
        using (var writer = new BinaryWriter(packed))
        {
            writer.Write(Magic);
            writer.Write(scene.Name);
            writer.Write(scene.SunIntensity);
            writer.Write(scene.Shadows);
            writer.Write(scene.Objects.Count);
            foreach (var o in scene.Objects)
            {
                // CGS1 has no scene extension block. Attach optional metadata once.
                bool direction = o == scene.Objects[0] && !scene.Direction.Empty;
                if (o.Parent == null && !direction) writer.Write(JsonSerializer.Serialize(o, options));
                else
                {
                    var data = JsonSerializer.SerializeToNode(o, options)!.AsObject();
                    if (o.Parent != null)
                        data["ParentIndex"] = indices.TryGetValue(o.Parent,out int parent) ? parent :
                            throw new InvalidDataException("场景包含无效的父级。");
                    if (direction) data["direction"]=JsonSerializer.SerializeToNode(scene.Direction,options);
                    writer.Write(data.ToJsonString());
                }
                writer.Write(o.Meshes.Count);
                foreach (var rendered in o.Meshes)
                {
                    var m = rendered.RestMesh ?? rendered;
                    // A repeated mesh stores its table index instead of another material/buffer block.
                    if (unique.TryGetValue(m, out int id)) { writer.Write("@" + id); continue; }
                    unique.Add(m, unique.Count);
                    CheckInlineMesh(m, ref budget);
                    // CGS1 has no extension block. Older readers ignore extra material JSON properties.
                    if (m.ToonHeadWeights is { } weights)
                    {
                        var material = JsonSerializer.SerializeToNode(m.Material, options)!.AsObject();
                        material[HeadWeightsField] = JsonValue.Create(weights);
                        writer.Write(material.ToJsonString(options));
                    }
                    else writer.Write(JsonSerializer.Serialize(m.Material, options));
                    writer.Write(m.Vertices.Length);
                    writer.Write(MemoryMarshal.AsBytes(m.Vertices.AsSpan()));
                    writer.Write(m.Indices.Length);
                    writer.Write(MemoryMarshal.AsBytes(m.Indices.AsSpan()));
                    writer.Write(m.TextureWidth);
                    writer.Write(m.TextureHeight);
                    if (m.BaseColorBgra != null) writer.Write(m.BaseColorBgra);
                }
            }
        }
    }

    /// <summary>Write a Git-friendly plain-text JSON CGS2 scene referencing external assets by path/GUID.</summary>
    public static void WriteText(Scene scene, Stream file, string? projectRoot = null) =>
        WriteJsonDocument(scene, file, FormatCgs2, version: 2, projectRoot ?? InferProjectRoot(scene.SourcePath), embedUnlinkedMeshes: false);

    static void WriteJsonDocument(Scene scene, Stream file, string format, int version, string? projectRoot,
        bool embedUnlinkedMeshes, GuidIndex? index = null)
    {
        if (format == FormatCgs2) scene = SceneDocument(scene);
        if (scene.Objects.Count > 10000 || scene.Objects.Any(o => o.Meshes.Count > 10000))
            throw new InvalidDataException("场景中的对象或网格数量超过 10000。");
        var indices = new Dictionary<GameObject, int>();
        foreach (var item in scene.Objects)
            if (!indices.TryAdd(item, indices.Count)) throw new InvalidDataException("场景中有重复的对象引用。");

        var options = JsonOptions;
        var guidToRelative = scene.Objects.Any(o => o.AssetId.Length != 0 || o.MaterialId.Length != 0 ||
            o.PrefabId.Length != 0 || o.AssetLinks.Count != 0)
            ? ResolveGuids(projectRoot,index,true) : new Dictionary<string,string>();
        var models = new Dictionary<string,GameObject?>(StringComparer.OrdinalIgnoreCase);
        // Diff once per revision. A changed disk template must not turn new
        // defaults into spurious local overrides on an older scene instance.
        var templates = new ReadScope(saveRoot:projectRoot,relative:guidToRelative);
        foreach (var group in scene.Objects.Where(o => o.PrefabRevision != null && !string.IsNullOrEmpty(o.PrefabId))
                     .GroupBy(o => o.PrefabId))
        {
            if (projectRoot == null || templates.Find(projectRoot,group.Key) is not {} path ||
                !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) continue;
            var template = PrefabAsset.Load(new ProjectAsset(group.Key,path,false,0,0),templates);
            template.CaptureInstances(group);
        }
        var materials = new Dictionary<string,MaterialAsset>(StringComparer.Ordinal);
        // Maps are immutable and shared by instances. Verify a pair only once
        // per save, so changed disk assets are still checked on the next save.
        var verifiedMaps = new Dictionary<TextureMap,TextureMap>(ReferenceEqualityComparer.Instance);
        var uniqueMeshes = new Dictionary<Mesh, int>();
        var primitives = new Dictionary<string,Mesh>();
        var primitiveIds = new Dictionary<Mesh,int>();
        bool IsUnmodifiedPrimitive(GameObject item)
        {
            if (!IsPrimitiveShape(item.Source) || item.Meshes.Count != 1 ||
                item.Meshes[0].BaseColorBgra != null || item.Meshes[0].ToonHeadWeights != null) return false;
            if (!primitives.TryGetValue(item.Source, out var original))
                primitives[item.Source] = original = World.Primitive(item.Source).Meshes[0];
            var mesh = item.Meshes[0].RestMesh ?? item.Meshes[0];
            return mesh.Material == original.Material && mesh.Vertices.AsSpan().SequenceEqual(original.Vertices) &&
                mesh.Indices.AsSpan().SequenceEqual(original.Indices);
        }
        var inlineMeshes = new JsonArray();
        var objectNodes = new JsonArray();
        long budget = MaxBytes;

        foreach (var o in scene.Objects)
        {
            bool builtInPrimitive = IsUnmodifiedPrimitive(o);
            GameObject? source = null;
            bool referencedExternalModel = false;
            if (!builtInPrimitive && !embedUnlinkedMeshes && o.Meshes.Count > 0 && !string.IsNullOrEmpty(o.AssetId) &&
                guidToRelative.TryGetValue(o.AssetId, out var modelPath) &&
                Path.GetExtension(modelPath).ToLowerInvariant() is ".obj" or ".glb" or ".gltf")
            {
                if (!models.TryGetValue(modelPath,out source))
                {
                    // A stale or partially reimported source must not prevent saving the
                    // last working in-memory mesh. Only verified matches can be elided.
                    try { source = LoadModel(Path.Combine(projectRoot!,modelPath)); }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or JsonException or NotSupportedException or SharpGLTF.Validation.ModelException)
                    { source = null; }
                    models[modelPath] = source;
                }
                referencedExternalModel = source != null && o.Meshes.Count == source.Meshes.Count &&
                    o.Meshes.Zip(source.Meshes).All(pair => SameMesh(pair.First.RestMesh ?? pair.First,pair.Second));
            }
            string? matPath = o.MaterialId.Length == 0 ? null : guidToRelative.GetValueOrDefault(o.MaterialId);
            var view = o;
            // Compare before serialization, so every unchanged instance skips
            // encoding its external texture data as temporary base64 strings.
            if (!embedUnlinkedMeshes && matPath != null && matPath.EndsWith(".cgmat",StringComparison.OrdinalIgnoreCase)
                && o.MaterialSlots.Count != 0)
            {
                if (!materials.TryGetValue(matPath,out var linked))
                    materials[matPath] = linked = MaterialAsset.Load(Path.Combine(projectRoot!,matPath));
                if (SameMaterialSlots(o.MaterialSlots, linked.Slots, options, verifiedMaps))
                {
                    view = o.ForModelReference();
                    view.MaterialSlots.Clear();
                }
            }
            var node = referencedExternalModel
                ? SerializeLinkedModel(view, source!, options)
                : JsonSerializer.SerializeToNode(view, options)!.AsObject();
            if (o.Parent != null)
            {
                if (!indices.TryGetValue(o.Parent, out int parent))
                    throw new InvalidDataException("场景包含无效的父级。");
                node["ParentIndex"] = parent;
            }

            // Record human-readable project paths alongside GUIDs for Git readability.
            if (!string.IsNullOrEmpty(o.AssetId) && guidToRelative.TryGetValue(o.AssetId, out var assetPath))
                node["AssetPath"] = assetPath;
            if (matPath != null) node["MaterialPath"] = matPath;
            if (!ReferenceEquals(view,o))
            {
                node.Remove("MaterialSlots");
                node["ExternalSlots"] = true;
            }
            if (!string.IsNullOrEmpty(o.PrefabId) && guidToRelative.TryGetValue(o.PrefabId, out var prefabPath))
                node["PrefabPath"] = prefabPath;
            if (o.AssetLinks.Count > 0 && guidToRelative.Count > 0)
            {
                var linkPaths = new JsonObject();
                foreach (var (ext, id) in o.AssetLinks)
                    if (guidToRelative.TryGetValue(id, out var rel)) linkPaths[ext] = rel;
                if (linkPaths.Count > 0) node["AssetLinkPaths"] = linkPaths;
            }

            if (builtInPrimitive)
            {
                // Preserve shared buffers for instancing and for CGS1 replay fingerprints.
                var primitive=o.Meshes[0].RestMesh ?? o.Meshes[0];
                primitiveIds.TryAdd(primitive,primitiveIds.Count);
                node["PrimitiveId"] = primitiveIds[primitive];
                node["PrimitiveShape"] = o.Source;
            }
            else if (referencedExternalModel) node["ExternalMesh"] = true;
            else if (o.Meshes.Count > 0)
            {
                var meshIndices = new JsonArray();
                foreach (var rendered in o.Meshes)
                {
                    var m = rendered.RestMesh ?? rendered;
                    if (!uniqueMeshes.TryGetValue(m, out int id))
                    {
                        if (uniqueMeshes.Count >= MaxInlineMeshes)
                            throw new InvalidDataException($"独立内嵌网格超过 {MaxInlineMeshes} 个，未覆盖原文件。请拆分场景或复用模型资源。");
                        id = uniqueMeshes.Count;
                        uniqueMeshes.Add(m, id);
                        CheckInlineMesh(m, ref budget);
                        var meshObj = new JsonObject
                        {
                            ["material"] = JsonSerializer.SerializeToNode(m.Material, options),
                            ["vertexCount"] = m.Vertices.Length,
                            ["verticesBase64"] = Convert.ToBase64String(MemoryMarshal.AsBytes(m.Vertices.AsSpan())),
                            ["indexCount"] = m.Indices.Length,
                            ["indicesBase64"] = Convert.ToBase64String(MemoryMarshal.AsBytes(m.Indices.AsSpan())),
                            ["textureWidth"] = m.TextureWidth,
                            ["textureHeight"] = m.TextureHeight
                        };
                        if (m.BaseColorBgra != null)
                            meshObj["baseColorBgraBase64"] = Convert.ToBase64String(m.BaseColorBgra);
                        if (m.ToonHeadWeights is { } weights)
                            meshObj[HeadWeightsField] = JsonValue.Create(weights);
                        inlineMeshes.Add(meshObj);
                    }
                    meshIndices.Add(id);
                }
                node["MeshIndices"] = meshIndices;
            }

            else if (IsPrimitiveShape(o.Source) || !string.IsNullOrEmpty(o.AssetId))
                node["MeshIndices"] = new JsonArray(); // an intentionally empty renderer

            objectNodes.Add(node);
        }

        var root = new JsonObject
        {
            ["format"] = format,
            ["version"] = version,
            ["name"] = scene.Name,
            ["sunIntensity"] = scene.SunIntensity,
            ["shadows"] = scene.Shadows,
            ["objects"] = objectNodes
        };
        if (inlineMeshes.Count > 0) root["meshes"] = inlineMeshes;
        if (format == FormatCgs2 && !scene.Direction.Empty)
            root["direction"]=JsonSerializer.SerializeToNode(scene.Direction,options);

        using var writer = new Utf8JsonWriter(file, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        root.WriteTo(writer, PrettyOptions);
        writer.Flush();
    }

    public static Scene Load(string path) => Load(path, null);

    public static Scene Load(string path, string? projectRoot) => Load(path,projectRoot,null);

    internal static Scene Load(string path, string? projectRoot, ReadScope? scope)
    {
        using var file = GameFiles.OpenRead(path);
        var full = Path.GetFullPath(path);
        var result = ReadCore(file, null, projectRoot ?? InferProjectRoot(full), out _, scope);
        result.SourcePath = full;
        return result;
    }

    internal static Scene LoadPrefabScene(Stream file, string path, out bool isLegacyCgs1, ReadScope? scope)
    {
        var full = Path.GetFullPath(path);
        var result = ReadCore(file, null, InferProjectRoot(full), out isLegacyCgs1,scope);
        result.SourcePath = full;
        return result;
    }

    public static Scene Read(Stream file) => ReadCore(file, null, null, out _);
    internal static Scene Read(Stream file, Action<float>? progress, string? projectRoot = null) => ReadCore(file, progress, projectRoot, out _);

    // One load owns both the decoded rigs and any fallback address index.
    // Never cache rig bytes across opens. Bind resets each actor's playback.
    sealed class SceneRigs(string root)
    {
        static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase) { ".cgrig2d" };
        readonly Dictionary<string,Rig2D> loaded = new(StringComparer.OrdinalIgnoreCase);
        readonly Lazy<IReadOnlyDictionary<string,string>?> guids = new(() => SceneGuidIndex.RuntimePaths(root));
        Dictionary<string,string?>? paths;
        AssetIndex? fallback;

        public Rig2D Read(string asset)
        {
            if (!loaded.TryGetValue(asset,out var rig)) loaded[asset] = rig = Load(asset);
            return rig;
        }

        Rig2D Load(string asset)
        {
            // AssetIndex matches only compact IDs. A dashed GUID may itself be
            // a filename, and a missing or ambiguous ID may resolve as an alias.
            if (fallback == null && GameFiles.At(root) == null)
            {
                bool byId = asset.Length == 32 && Guid.TryParseExact(asset,"N",out _);
                string? candidate = byId ? guids.Value?.GetValueOrDefault(asset) : asset.Replace('\\','/');
                if (candidate != null && candidate.StartsWith(AssetIndex.Prefix,StringComparison.OrdinalIgnoreCase) &&
                    candidate.EndsWith(".cgrig2d",StringComparison.OrdinalIgnoreCase))
                {
                    // A validated GUID already has a unique physical path.
                    // Plain path references need only the visible rig names.
                    string? path = byId ? candidate : (paths ??= VisiblePaths()).GetValueOrDefault(candidate);
                    using var stream = path == null ? null : RuntimeAssets.OpenLooseStream(root,path,byId ? asset : null);
                    if (stream != null) return Rig2D.Read(stream);
                }
            }
            return Skeleton2DComponent.Read(fallback ??= new AssetIndex(root),asset);
        }

        Dictionary<string,string?> VisiblePaths()
        {
            var result = new Dictionary<string,string?>(StringComparer.OrdinalIgnoreCase);
            string assets = Path.Combine(root,"Assets");
            if (!Directory.Exists(assets) || !RuntimeAssets.LocalRoot(assets)) return result;
            foreach (string path in RuntimeAssets.PickerFiles(assets,Extensions))
            {
                string relative = Path.GetRelativePath(root,path).Replace('\\','/');
                // Case-sensitive folders can contain ambiguous full addresses.
                if (!result.TryAdd(relative,relative)) result[relative] = null;
            }
            return result;
        }
    }

    static Scene ReadCore(Stream file, Action<float>? progress, string? projectRoot, out bool isLegacyCgs1, ReadScope? scope = null)
    {
        byte[] header = new byte[4];
        int read = file.ReadAtLeast(header, 2, throwOnEndOfStream: false);
        if (read < 2) throw new InvalidDataException("无法识别的场景版本。");
        using var stream = new PrefixedReadStream(header, read, file);
        isLegacyCgs1 = header[0] == 0x1F && header[1] == 0x8B;
        scope ??= new();
        var scene = isLegacyCgs1 ? ReadBinaryCgs1(stream, progress) : ReadTextJson(stream, progress, projectRoot,scope);
        if (isLegacyCgs1 && !string.IsNullOrEmpty(projectRoot))
        {
            // The standalone Game.cgs snapshot embeds target models but keeps
            // source motions in the mounted asset archive, once per source.
            Dictionary<string,byte[]> curves = [];
            foreach (var item in scene.Objects)
                if (item.GetComponent<AnimatorComponent>() is { MotionLibrary: { } library } animator)
                {
                    if (scope.Find(projectRoot,library.Asset) is not {} path)
                        throw new InvalidDataException($"找不到引用的动作 · {item.Name} · {library.Asset}");
                    if (!curves.TryGetValue(library.Asset,out var bytes))
                        curves[library.Asset] = bytes = MotionLibrary.Read(path);
                    animator.UseMotionLibrary(library,bytes);
                }
        }
        SceneRigs? rigs = null;
        if (!string.IsNullOrEmpty(projectRoot))
            foreach (var owner in scene.Objects)
                foreach (var component in owner.Components)
                    if (component is Skeleton2DComponent { Asset.Length: > 0 } skeleton)
                    {
                        // Resolve before the first editor pick or draw. Game instances keep their own playheads.
                        try
                        {
                            skeleton.Bind((rigs ??= new SceneRigs(projectRoot)).Read(skeleton.Asset));
                        }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
                        {
                            CuiGuang.Debug.Log($"无法载入 2D 骨骼角色 {owner.Name} · {e.Message}");
                        }
                    }
                    else if (component is PostProcessVolumeComponent volume)
                    {
                        try { volume.RefreshProfile(projectRoot); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
                        {
                            // Linked looks have a complete embedded fallback, even in standalone archives.
                            CuiGuang.Debug.Log($"后处理体积 {owner.Name} 沿用内嵌配置。{e.Message}");
                        }
                    }
        return scene;
    }

    static Scene ReadBinaryCgs1(Stream file, Action<float>? progress)
    {
        var options = JsonOptions;
        using var packed = new GZipStream(file, CompressionMode.Decompress, leaveOpen: true);
        using var reader = new BinaryReader(packed);
        if (reader.ReadInt32() != Magic) throw new InvalidDataException("无法识别的场景版本。");
        var scene = new Scene { Name = reader.ReadString(), SunIntensity = reader.ReadSingle(), Shadows = reader.ReadBoolean() };
        int Count(int max)
        {
            int n = reader.ReadInt32();
            return n >= 0 && n <= max ? n : throw new InvalidDataException("场景数据超出范围。");
        }
        long budget = MaxBytes;
        var unique = new List<Mesh>();
        T[] Buffer<T>(int n) where T : unmanaged
        {
            budget -= n * (long)Marshal.SizeOf<T>();
            if (budget < 0) throw new InvalidDataException("场景资源超过 512 MB。");
            T[] items = new T[n];
            packed.ReadExactly(MemoryMarshal.AsBytes(items.AsSpan()));
            return items;
        }
        int objects = Count(10000);
        var parents = new int[objects];
        Array.Fill(parents, -1); // Original CGS1 objects have no ParentIndex and remain roots.
        for (int i = 0; i < objects; i++)
        {
            using var data = JsonDocument.Parse(reader.ReadString());
            if (i==0 && data.RootElement.TryGetProperty("direction",out var direction))
                scene.Direction = SceneDirection.Read(direction,options);
            var o = data.RootElement.Deserialize<GameObject>(options) ?? throw new InvalidDataException();
            if (o.Name == null || o.Source == null || o.AssetId == null || o.MaterialId == null || o.PrefabId == null ||
                o.Components == null || o.Components.Any(c => c == null))
                throw new InvalidDataException("场景包含无效组件。");
            if (data.RootElement.TryGetProperty("ParentIndex", out var parent))
            {
                if (parent.ValueKind != JsonValueKind.Number || !parent.TryGetInt32(out int index)
                    || (uint)index >= objects)
                    throw new InvalidDataException("场景包含无效的父级。");
                parents[i] = index;
            }
            int meshes = Count(10000);
            for (int m = 0; m < meshes; m++)
            {
                string entry = reader.ReadString();
                if (entry.StartsWith('@'))
                {
                    if (!int.TryParse(entry.AsSpan(1), out int index) || (uint)index >= unique.Count) throw new InvalidDataException();
                    o.Meshes.Add(unique[index]); continue;
                }
                // Keep the direct deserializer for ordinary meshes without a weight map.
                using var extra = entry.Contains(HeadWeightsField, StringComparison.Ordinal) ? JsonDocument.Parse(entry) : null;
                var mat = (extra == null ? JsonSerializer.Deserialize<Material>(entry, options)
                    : extra.RootElement.Deserialize<Material>(options)) ?? throw new InvalidDataException();
                var v = Buffer<Vertex>(Count(8_000_000));
                var weights = extra == null ? null : ReadHeadWeights(extra.RootElement, v.Length, ref budget);
                var t = Buffer<int>(Count(24_000_000));
                if (t.Length == 0 || t.Length % 3 != 0 || t.Any(k => (uint)k >= v.Length)) throw new InvalidDataException();
                int w = Count(8192), h = Count(8192);
                if ((w == 0) != (h == 0)) throw new InvalidDataException();
                o.Meshes.Add(new(v, t, mat) { TextureWidth = w, TextureHeight = h,
                    BaseColorBgra = w == 0 ? null : Buffer<byte>(w * h * 4), ToonHeadWeights = weights });
                unique.Add(o.Meshes[^1]);
            }
            o.RestoreSurfaceShaders();
            scene.Objects.Add(o);
            progress?.Invoke((i + 1f) / Math.Max(1, objects));
        }
        if (!HasSceneCamera(scene))
            throw new InvalidDataException("场景至少需要一个摄像机。");
        LinkParents(scene.Objects, parents);
        return scene;
    }

    static bool SameMesh(Mesh a, Mesh b) => a.Material == b.Material &&
        a.TextureWidth == b.TextureWidth && a.TextureHeight == b.TextureHeight &&
        (a.ToonHeadWeights == b.ToonHeadWeights || a.ToonHeadWeights != null && b.ToonHeadWeights != null &&
            a.ToonHeadWeights.AsSpan().SequenceEqual(b.ToonHeadWeights)) &&
        a.BaseColorBgra.AsSpan().SequenceEqual(b.BaseColorBgra) &&
        a.Vertices.AsSpan().SequenceEqual(b.Vertices) && a.Indices.AsSpan().SequenceEqual(b.Indices);

    static GameObject LoadModel(string path) => ModelLoader.Load(path);

    static Scene ReadTextJson(Stream file, Action<float>? progress, string? projectRoot, ReadScope scope)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(file); }
        catch (JsonException ex) { throw new InvalidDataException("无法解析文本场景文件。", ex); }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var fmtProp) ||
                fmtProp.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("无法识别的场景版本。");
            string format = fmtProp.GetString()!;
            bool isPrefab = format == FormatCgp1;
            if ((!isPrefab && format != FormatCgs2) || !root.TryGetProperty("version",out var version) ||
                version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int number) || number != (isPrefab ? 1 : 2))
                throw new InvalidDataException("无法识别的场景版本。");

            var options = JsonOptions;
            var scene = new Scene
            {
                Name = root.TryGetProperty("name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String
                    ? nameProp.GetString()! : "新场景",
                SunIntensity = root.TryGetProperty("sunIntensity", out var sunProp) && sunProp.TryGetSingle(out float sun) && float.IsFinite(sun)
                    ? sun : 1f,
                Shadows = !root.TryGetProperty("shadows", out var shProp) || shProp.ValueKind != JsonValueKind.False
            };

            long budget = MaxBytes;
            if (!isPrefab && root.TryGetProperty("direction",out var direction))
                scene.Direction=SceneDirection.Read(direction,options);
            var meshTable = new List<Mesh>();
            if (root.TryGetProperty("meshes", out var meshesProp) && meshesProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var mElem in meshesProp.EnumerateArray())
                {
                    if (meshTable.Count >= MaxInlineMeshes) throw new InvalidDataException($"场景中的网格数量超过 {MaxInlineMeshes}。");
                    meshTable.Add(ReadJsonMesh(mElem, options, ref budget));
                }
            }

            if (!root.TryGetProperty("objects", out var objectsProp) || objectsProp.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("场景缺少对象列表。");
            int count = objectsProp.GetArrayLength();
            if (count > 10000) throw new InvalidDataException("场景中的对象数量超过 10000。");
            var parents = new int[count];
            Array.Fill(parents, -1);

            var primitiveMeshes = new Dictionary<(string Shape,int Id),Mesh>();
            var models = new Dictionary<string,GameObject>(StringComparer.OrdinalIgnoreCase);
            var motionData = new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
            byte[] MotionFile(string path)
            {
                if (!motionData.TryGetValue(path,out var bytes))
                    motionData[path] = bytes = MotionLibrary.Read(path);
                return bytes;
            }
            string? ResolveAssetFile(string? relative, string? guid)
            {
                if (string.IsNullOrWhiteSpace(projectRoot)) return null;
                // The old path may have been reused after a rename. Resolve identity first.
                if (!string.IsNullOrWhiteSpace(guid))
                    return scope.Find(projectRoot,guid);
                if (!string.IsNullOrWhiteSpace(relative))
                {
                    string path = ProjectDatabase.Inside(Path.Combine(projectRoot,"Assets"),Path.Combine(projectRoot,relative));
                    if (GameFiles.Exists(path)) return path;
                }
                return null;
            }

            int i = 0;
            foreach (var elem in objectsProp.EnumerateArray())
            {
                var o = elem.Deserialize<GameObject>(options) ?? throw new InvalidDataException("场景对象无效。");
                if (o.Name == null || o.Source == null || o.AssetId == null || o.MaterialId == null || o.PrefabId == null ||
                o.Components == null || o.Components.Any(c => c == null))
                    throw new InvalidDataException("场景包含无效组件。");
                if (elem.TryGetProperty("ParentIndex", out var parent))
                {
                    if (parent.ValueKind != JsonValueKind.Number || !parent.TryGetInt32(out int index)
                        || (uint)index >= count)
                        throw new InvalidDataException("场景包含无效的父级。");
                    parents[i] = index;
                }

                if (elem.TryGetProperty("MeshIndices", out var idxProp) && idxProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var idxElem in idxProp.EnumerateArray())
                    {
                        if (!idxElem.TryGetInt32(out int meshIdx) || (uint)meshIdx >= meshTable.Count)
                            throw new InvalidDataException("场景包含无效的网格索引。");
                        o.Meshes.Add(meshTable[meshIdx]);
                    }
                }
                else if (elem.TryGetProperty("PrimitiveShape", out var primProp) && primProp.ValueKind == JsonValueKind.String
                    && IsPrimitiveShape(primProp.GetString()))
                {
                    string shape = primProp.GetString()!;
                    int id = elem.TryGetProperty("PrimitiveId",out var identifier) && identifier.TryGetInt32(out int numberId)
                        ? numberId : -1;
                    if (!primitiveMeshes.TryGetValue((shape,id),out var primitive))
                        primitiveMeshes[(shape,id)] = primitive = World.Primitive(shape).Meshes[0];
                    o.Meshes.Add(primitive);
                }
                else if (!string.IsNullOrEmpty(o.AssetId) || (elem.TryGetProperty("AssetPath", out var ap) && ap.ValueKind == JsonValueKind.String))
                {
                    string? relPath = elem.TryGetProperty("AssetPath", out var ap2) && ap2.ValueKind == JsonValueKind.String ? ap2.GetString() : null;
                    if (ResolveAssetFile(relPath, o.AssetId) is { } modelFile &&
                        Path.GetExtension(modelFile).ToLowerInvariant() is ".obj" or ".glb" or ".gltf")
                    {
                        if (!models.TryGetValue(modelFile,out var model))
                            models[modelFile] = model = LoadModel(modelFile);
                        o.Meshes.AddRange(model.Meshes);
                        o.ImportedModel = model.ImportedModel;
                        RestoreModelSlots(elem, o, model);
                        for (int c=0; c<o.Components.Count; c++)
                            if (o.Components[c] is AnimatorComponent animator &&
                                elem.GetProperty("Components")[c].TryGetProperty("ExternalAnimation",out var flag) &&
                                flag.ValueKind == JsonValueKind.True)
                                animator.Data = model.GetComponent<AnimatorComponent>()?.Data ??
                                    (animator.MotionLibrary != null ? MotionFile(modelFile) :
                                        throw new InvalidDataException($"模型缺少动画 · {modelFile}"));
                    }
                    else if (elem.TryGetProperty("ExternalMesh",out var external) && external.ValueKind == JsonValueKind.True)
                        throw new InvalidDataException($"找不到外链模型 · {relPath ?? o.AssetId}");
                }
                else if (IsPrimitiveShape(o.Source) && o.Meshes.Count == 0)
                {
                    o.Meshes.AddRange(World.Primitive(o.Source).Meshes);
                }

                if (projectRoot != null)
                    foreach (var animator in o.Components.OfType<AnimatorComponent>())
                        if (animator.MotionLibrary is { } library)
                        {
                            var motionPath = ResolveAssetFile(null,library.Asset) ??
                                throw new InvalidDataException($"找不到引用的动作 · {o.Name} · {library.Asset}");
                            animator.UseMotionLibrary(library,MotionFile(motionPath));
                        }
                if (elem.TryGetProperty("ExternalSlots", out var slots) && slots.ValueKind == JsonValueKind.True)
                {
                    if (ResolveAssetFile(null, o.MaterialId) is not { } surface || !surface.EndsWith(".cgmat",StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"找不到外链材质 · {o.MaterialId}");
                    // Per-object mutable slots, shared immutable maps. Do not
                    // re-apply the asset's tint or graph over scene overrides.
                    o.MaterialSlots.Clear();
                    foreach (var (slot,value) in scope.Surface(surface).Slots) o.MaterialSlots[slot] = value.Clone();
                }
                else if (!elem.TryGetProperty("MaterialSlots",out _) && !string.IsNullOrEmpty(o.MaterialId) && o.Meshes.Count > 0)
                {
                    string? matRel = elem.TryGetProperty("MaterialPath", out var mp) && mp.ValueKind == JsonValueKind.String ? mp.GetString() : null;
                    if (ResolveAssetFile(matRel, o.MaterialId) is { } matFile &&
                        Path.GetExtension(matFile).Equals(".cgmat", StringComparison.OrdinalIgnoreCase))
                    {
                        try { scope.Surface(matFile).Apply(o, o.MaterialId); }
                        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException) { }
                    }
                }

                o.RestoreSurfaceShaders();
                scene.Objects.Add(o);
                i++;
                progress?.Invoke((float)i / Math.Max(1, count));
            }

            if (!isPrefab && !HasSceneCamera(scene))
                throw new InvalidDataException("场景至少需要一个摄像机。");
            LinkParents(scene.Objects, parents);
            return scene;
        }
    }

    static byte[]? ReadHeadWeights(JsonElement elem, int vertexCount, ref long budget)
    {
        if (!elem.TryGetProperty(HeadWeightsField, out var field)) return null;
        budget -= vertexCount;
        if (budget < 0) throw new InvalidDataException("场景资源超过 512 MB。");
        var weights = new byte[vertexCount];
        if (field.ValueKind != JsonValueKind.String ||
            !Convert.TryFromBase64String(field.GetString()!, weights, out int count) || count != vertexCount)
            throw new InvalidDataException("场景网格头部权重缓冲区无效。");
        return weights;
    }

    static Mesh ReadJsonMesh(JsonElement elem, JsonSerializerOptions options, ref long budget)
    {
        try
        {
            var mat = elem.TryGetProperty("material", out var matProp)
                ? matProp.Deserialize<Material>(options) ?? new Material("标准材质")
                : new Material("标准材质");
            int vertexCount = elem.GetProperty("vertexCount").GetInt32();
            int indexCount = elem.GetProperty("indexCount").GetInt32();
            int w = elem.TryGetProperty("textureWidth", out var wp) ? wp.GetInt32() : 0;
            int h = elem.TryGetProperty("textureHeight", out var hp) ? hp.GetInt32() : 0;
            if (vertexCount < 0 || vertexCount > 8_000_000 || indexCount <= 0 || indexCount > 24_000_000 ||
                indexCount % 3 != 0 || w < 0 || w > 8192 || h < 0 || h > 8192 || (w == 0) != (h == 0))
                throw new InvalidDataException("场景网格数据超出范围。");
            long vertexBytes = (long)vertexCount * Marshal.SizeOf<Vertex>();
            long indexBytes = (long)indexCount * 4L;
            long texBytes = (long)w * h * 4L;
            budget -= vertexBytes + indexBytes + texBytes;
            if (budget < 0) throw new InvalidDataException("场景资源超过 512 MB。");
            var weights = ReadHeadWeights(elem, vertexCount, ref budget);

            byte[] rawVertices = Convert.FromBase64String(elem.GetProperty("verticesBase64").GetString() ?? "");
            byte[] rawIndices = Convert.FromBase64String(elem.GetProperty("indicesBase64").GetString() ?? "");
            if (rawVertices.Length != vertexBytes || rawIndices.Length != indexBytes)
                throw new InvalidDataException("场景网格缓冲区长度无效。");
            var vertices = new Vertex[vertexCount];
            rawVertices.AsSpan().CopyTo(MemoryMarshal.AsBytes(vertices.AsSpan()));
            var indices = new int[indexCount];
            rawIndices.AsSpan().CopyTo(MemoryMarshal.AsBytes(indices.AsSpan()));
            if (indices.Any(k => (uint)k >= vertexCount))
                throw new InvalidDataException("场景网格索引越界。");
            byte[]? bgra = null;
            if (w > 0)
            {
                bgra = Convert.FromBase64String(elem.GetProperty("baseColorBgraBase64").GetString() ?? "");
                if (bgra.Length != texBytes) throw new InvalidDataException("场景贴图缓冲区长度无效。");
            }
            return new Mesh(vertices, indices, mat) { TextureWidth = w, TextureHeight = h,
                BaseColorBgra = bgra, ToonHeadWeights = weights };
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException or JsonException)
        {
            throw new InvalidDataException("场景网格数据无效。", ex);
        }
    }

    internal static string? InferProjectRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            if (GameFiles.RootFor(path) is { } root) return root;
            var dir = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(path)) ?? "");
            for (; dir != null; dir = dir.Parent)
            {
                if (dir.Exists && Directory.Exists(Path.Combine(dir.FullName, "Assets")) &&
                    dir.EnumerateFiles("*.cgproject").Any())
                    return dir.FullName;
                if (string.Equals(dir.Name, "Assets", StringComparison.OrdinalIgnoreCase) && dir.Parent?.Exists == true)
                    return dir.Parent.FullName;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return null;
    }

    static Dictionary<string, string> BuildGuidToPathMap(string? projectRoot)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(projectRoot)) return map;
        foreach (var (guid, fullPath) in BuildGuidToFullPathMap(projectRoot))
            map[guid] = Path.GetRelativePath(projectRoot, fullPath).Replace('\\', '/');
        return map;
    }

    internal static string? ReadSceneGuid(string meta)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(meta));
        return doc.RootElement.ValueKind == JsonValueKind.Object &&
            doc.RootElement.TryGetProperty("Guid", out var id) && id.ValueKind == JsonValueKind.String &&
            Guid.TryParse(id.GetString(),out var parsed) && parsed != Guid.Empty ? parsed.ToString("N") : null;
    }

    static Dictionary<string, string> BuildGuidToFullPathMap(string? projectRoot)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(projectRoot)) return map;
        if (GameFiles.At(projectRoot) != null)
        {
            foreach (var entry in RuntimeAssets.Enumerate(projectRoot))
                if (entry.Id.Length != 0 && !map.TryAdd(entry.Id, entry.FullName))
                    throw new InvalidDataException($"资源 GUID 重复 · {entry.Relative}");
            return map;
        }
        string assets = Path.Combine(projectRoot, "Assets");
        if (!Directory.Exists(assets)) return map;
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
        };
        try
        {
            foreach (var meta in Directory.EnumerateFiles(assets, "*.meta", opts))
            {
                string target = meta[..^5];
                if (!File.Exists(target) || File.GetAttributes(target).HasFlag(FileAttributes.ReparsePoint) || new FileInfo(meta).Length > 4096) continue;
                try
                {
                    if (ReadSceneGuid(meta) is {} guid && !map.TryAdd(guid, target))
                        throw new InvalidDataException($"资源 GUID 重复 · {target}");
                }
                catch (Exception ex) when (ex is JsonException or IOException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return map;
    }

    // Validate even forward references in linear time, without recursing into untrusted input.
    static void LinkParents(List<GameObject> objects, int[] parents)
    {
        var state = new byte[parents.Length]; // 0 unseen, 1 current path, 2 validated
        for (int i = 0; i < objects.Count; i++)
        {
            int p = i;
            while (p >= 0 && state[p] == 0) { state[p] = 1; p = parents[p]; }
            if (p >= 0 && state[p] == 1) throw new InvalidDataException("场景中的父子关系存在循环。");
            for (p = i; p >= 0 && state[p] == 1; p = parents[p]) state[p] = 2;
            if (parents[i] >= 0) objects[i].Parent = objects[parents[i]];
        }
    }

    sealed class PrefixedReadStream(byte[] prefix, int count, Stream inner) : Stream
    {
        int offset;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            if (this.offset < count)
            {
                int take = Math.Min(buffer.Length, count - this.offset);
                prefix.AsSpan(this.offset, take).CopyTo(buffer);
                this.offset += take;
                return take;
            }
            return inner.Read(buffer);
        }
    }
}
