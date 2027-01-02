using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using CuiGuang.Core;
using CuiGuang.Editor;

namespace CuiGuang.StudioBridge;

// Geometry is immutable. History retains references to it and copies only the editable state.
// A continuous drag records a single transaction on its first edit.
internal sealed partial class StudioDocument
{
    readonly ComponentCatalog catalog = new();

    internal ComponentCatalog ScriptCatalog()
    {
        if (ProjectRoot.Length==0) catalog.Refresh([]);
        else
        {
            var assets = Runtime.RuntimeAssets.GameScripts(ProjectRoot).Select(Asset).ToArray();
            foreach(var asset in assets) properties.Remember(asset);
            catalog.Refresh(assets,Settings);
        }
        return catalog;
    }
    readonly ScriptProperties properties = new();
    abstract record HistoryEntry(int Selection, long Revision);
    sealed record State(Scene Scene, int Selection, long Revision) : HistoryEntry(Selection, Revision);
    readonly List<HistoryEntry> undo = [], redo = [];
    long revision, saved, serial;
    public Scene Scene { get; private set; } = null!;
    public string FilePath { get; private set; } = "";
    public string ProjectRoot { get; private set; } = "";
    public ProjectSettings? Settings { get; private set; }
    public void ReloadSettings()
    {
        Settings = ProjectRendering.LoadSettings(ProjectRoot);
        inspectorSchema = InspectorSchema.Read(ProjectRoot);
        properties.SetParseOptions(GameCompiler.ScriptOptions.From(Settings).Parse);
    }
    public string[] LayerLabels() => Settings?.PhysicsLayers is { } layers
        ? Enumerable.Range(0, PhysicsLayers.Count).Select(layers.GetLabel).ToArray() : [];
    public bool ExplicitProject { get; private set; }
    public string ProjectFile { get; private set; } = "";
    public int Selected { get; set; }
    public GameObject Object => Scene.Objects[Selected];
    public bool Dirty => revision != saved;
    internal long EditRevision => revision;
    public bool CanUndo => undo.Count != 0;
    public bool CanRedo => redo.Count != 0;
    public GameObject MainCamera => World.FindMainCamera(Scene) ?? throw new InvalidDataException("场景缺少摄像机。");
    readonly GameObject fallbackSun = new("默认平行光") { Source = World.Light };
    public GameObject Sun => World.FindPrimaryLight(Scene) ?? fallbackSun;
    ProjectDatabase? projectDb;
    ProjectDatabase? directAssets;
    readonly SceneGuidIndex sceneGuids = new();
    readonly Dictionary<string,(long,long,string)?> prefabVersions = [];
    int[]? affected;
    long backedRevision = -1;
    (long length, long ticks, string digest)? diskVersion;

    static (long, long, string)? Stamp(string path)
    {
        if (new FileInfo(path) is not { Exists:true } f) return null;
        using var input = File.OpenRead(path);
        return (f.Length,f.LastWriteTimeUtc.Ticks,Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input)));
    }

    public bool NeedsBackup => projectDb != null && Dirty && Interlocked.Read(ref backedRevision) != revision;
    public Task<string> Backup(CancellationToken cancellationToken = default)
    {
        var db = projectDb ?? throw new InvalidOperationException("请先打开项目，再备份场景。");
        cancellationToken.ThrowIfCancellationRequested();
        long current = revision;
        var snapshot = Scene.Clone();
        return SaveSnapshot();

        async Task<string> SaveSnapshot()
        {
            string path = await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return db.Backup(snapshot);
            }, cancellationToken).ConfigureAwait(false);
            Interlocked.Exchange(ref backedRevision, current);
            return path;
        }
    }

    public void RestoreBackup(string name)
    {
        var db = projectDb ?? throw new InvalidOperationException("请先打开项目。");
        string source = db.Backups().FirstOrDefault(p=>Path.GetFileName(p)==name)
            ?? throw new FileNotFoundException("备份已不存在。");
        if (File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("不支持链接文件。");
        var restored = SceneFile.Load(source);
        Scene = restored;
        collaborationBase=null;
        ClearRegions();
        Scene.SetDocumentPath(null);
        FilePath = "";
        diskVersion = null;
        Selected = 0;
        ClearHistory();
        properties.Reset();
        revision = ++serial;
        saved = -1;
        Interlocked.Exchange(ref backedRevision,revision);
    }

    void RememberScene()
    {
        if (projectDb == null || !FilePath.StartsWith(projectDb.AssetRoot+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            if (projectDb.At(FilePath) == null) projectDb.RefreshFile(FilePath);
            projectDb.RememberScene(FilePath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        { CuiGuang.Debug.Log("无法更新最近场景记录，"+e.Message); }
    }

    public static Scene Blank() => World.CreateEditorScene(empty: true);
    bool IsOrthographic => MainCamera.Get<CameraComponent>()?.Orthographic ??
        MainCamera.Get<CameraProjectionComponent>()?.Orthographic == true;

    public static readonly EnumerationOptions ScanOptions = new()
    {
        RecurseSubdirectories = true, IgnoreInaccessible = false,
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
    };

    public void CreateProject(string folder, string template = "3d", RenderPipelinePreset preset = RenderPipelinePreset.BuiltIn)
    {
        Open(ProjectStarter.Create(folder,template,preset));
    }

    public void Open(string path, bool empty = false, string? initialScene = null)
    {
        if (path.Length > 0) path = Path.GetFullPath(path);
        string root = "";
        bool project = path.EndsWith(".cgproject", StringComparison.OrdinalIgnoreCase);
        ProjectDatabase? database = null;
        string manifest = project ? path : "";
        if (project)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("找不到工程文件。");
            root = Path.GetDirectoryName(path)!;
            var assets = Path.Combine(root, "Assets");
            if (!Directory.Exists(assets)) throw new DirectoryNotFoundException("工程缺少 Assets 目录。");
            database = ProjectDatabase.Open(path);
            try
            {
                if (UiPrefabScripts.Sync(root) > 0) database.Refresh();
            }
            catch (Exception ex) { CuiGuang.Debug.Log("UI 绑定未更新 · " + ex.GetBaseException().Message); }
            if (!string.IsNullOrWhiteSpace(initialScene))
            {
                var scenePath = Path.GetFullPath(initialScene);
                path = database.Items.FirstOrDefault(f => f.Extension == ".cgs" &&
                    string.Equals(f.Path, scenePath, StringComparison.OrdinalIgnoreCase))?.Path
                    ?? throw new InvalidDataException("场景不在当前项目的资源索引中，请刷新场景列表。");
            }
            else path = database.LastScene()?.Path ?? database.Items.Where(f => f.Extension == ".cgs")
                .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).FirstOrDefault()?.Path ?? "";
            empty = path == "";
        }
        else if (path != "" && path.EndsWith(".cgs", StringComparison.OrdinalIgnoreCase))
        {
            for (var dir = Directory.GetParent(path); dir != null; dir = dir.Parent)
                if (dir.Name.Equals("Assets", StringComparison.OrdinalIgnoreCase) && dir.Parent != null &&
                    dir.Parent.EnumerateFiles("*.cgproject").Any())
                {
                    root = dir.Parent.FullName;
                    break;
                }
        }
        else if (empty) root = ProjectRoot;
        var links = new SceneFile.ReadScope(sceneGuids.Resolve);
        Scene next;
        bool converted = false;
        if (empty) next = (database ?? projectDb)?.Template is string template && root.Length!=0
            ? ProjectStarter.NewScene(template) : Blank();
        else if (path == "") next = Garden.Create();
        else if (path.EndsWith(".prefab",StringComparison.OrdinalIgnoreCase))
        {
            next = Blank();
            var prefab = PrefabAsset.Load(new ProjectAsset("",path,false,0,0),links);
            prefab.Instantiate(next);
            next.Name = prefab.Root.Name;
        }
        else next = SceneFile.Load(path,null,links);
        if (path.Length > 0 && !path.EndsWith(".cgs", StringComparison.OrdinalIgnoreCase))
        {
            converted = true;
            path = "";
        }
        var stamp = path == "" ? null : Stamp(path);
        bool sameProject = ProjectRoot != "" && root.Equals(ProjectRoot, StringComparison.OrdinalIgnoreCase);
        ExplicitProject = project || (sameProject && ExplicitProject);
        projectDb = project ? database : sameProject ? projectDb : null;
        directAssets = null;
        ProjectFile = project ? manifest : sameProject ? ProjectFile : "";
        Scene = next;
        ClearRegions();
        Selected = Math.Max(0, next.Objects.FindIndex(o => o.Meshes.Any(m => m.Material.Kind is not (1 or 7))));
        FilePath = path;
        ProjectRoot = root;
        ReloadSettings();
        prefabVersions.Clear();
        RememberPrefabBaselines(links);
        affected=null;
        properties.Reset();
        diskVersion = stamp;
        RememberBaseline();
        ClearHistory();
        revision = ++serial;
        saved = converted ? -1 : revision;
        if (!project) RememberScene();
    }

    ProjectAsset Asset(string path)
    {
        path=Path.GetFullPath(path);
        var file=new FileInfo(path);
        if(!file.Exists) throw new FileNotFoundException("找不到资源文件。");
        string id="";
        if(ProjectRoot.Length!=0 && path.StartsWith(Path.Combine(ProjectRoot,"Assets")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
        {
            try { id=ResourceFiles.ReadId(path) ?? ""; }
            catch(InvalidDataException) { }
        }
        return new ProjectAsset(id,path,false,file.LastWriteTimeUtc.Ticks,file.Length);
    }

    public void Save(string path, bool overwrite)
    {
        path = Path.GetFullPath(path);
        if (!path.EndsWith(".cgs", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择 .cgs 文件。");
        bool same = path.Equals(FilePath, StringComparison.OrdinalIgnoreCase);
        bool replace = same && overwrite && diskVersion.HasValue;
        if (!replace && File.Exists(path)) throw new IOException("目标已存在，请选择新文件名。");
        string staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            if (Scene.Objects.Any(o=>o.CollaborationId!=Guid.Empty)) SceneChanges.Assign(Scene);
            SceneFile.SaveText(Scene,staging,null,sceneGuids.Resolve);
            if (replace && Stamp(path) != diskVersion)
                throw new IOException("场景已在外部修改。请另存副本，避免覆盖其他编辑。");
            File.Move(staging, path, replace);
        }
        finally { if (File.Exists(staging)) File.Delete(staging); }
        FilePath = path;
        Scene.SetDocumentPath(path);
        diskVersion = Stamp(path);
        RememberBaseline();
        saved = revision;
        if (projectDb != null && !path.StartsWith(projectDb.AssetRoot+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
        {
            // A standalone copy must never execute code from the previous project.
            ExplicitProject = false;
            ProjectFile = ProjectRoot = "";
            Settings = null;
            projectDb = null;
            properties.Reset();
        }
        RememberScene();
    }

    // Scene history clones objects. Carry a session-only identity across those
    // snapshots, never into a saved file, duplicated subtree or play session.
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameObject, object> viewIds = new();
    internal object ViewId(GameObject node) => viewIds.GetOrCreateValue(node);
    State Capture(bool clone)
    {
        if (!clone) return new(Scene, Selected, revision);
        var copy = Scene.Clone();
        for (int i = 0; i < Scene.Objects.Count; ++i) viewIds.Add(copy.Objects[i], ViewId(Scene.Objects[i]));
        return new(copy, Selected, revision);
    }
    void ClearHistory()
    {
        Array.Clear(looks);
        beforeSolo = null;
        dragBefore = null;
        undo.Clear();
        redo.Clear();
    }
    void Commit(HistoryEntry state)
    {
        if (undo.Count == 64) undo.RemoveAt(0);
        undo.Add(state);
        redo.Clear();
        revision = ++serial;
    }
    void Restore(State state)
    {
        (Scene, Selected, revision) = (state.Scene, state.Selection, state.Revision);
        Scene.SetDocumentPath(FilePath);
    }

    public void History(bool forward)
    {
        affected = null;
        restoredGroup = null;
        restoredFields = EditFields.Node;
        localFlags = null;
        localFields = false;
        var (from, to) = forward ? (redo, undo) : (undo, redo);
        if (from.Count == 0) return;
        var entry = from[^1];
        if (entry is State snapshot)
        {
            to.Add(Capture(false));
            Restore(snapshot);
        }
        else
        {
            to.Add(SwapFields(entry));
            if (entry is LayerState or BatchState { Property: null }) restoredFields = EditFields.Layer;
            Selected = entry.Selection;
            revision = entry.Revision;
        }
        from.RemoveAt(from.Count - 1);
    }

    // Disk assets outlive scene history. Attaching a script or linking an instance is undoable.
    string? createdAsset;
    string? TakeCreatedAsset()
    {
        var result = createdAsset;
        createdAsset = null;
        return result;
    }

    internal static string ValidateAssetName(string name)
    {
        if (name != ProjectDatabase.ValidName(name) || name.StartsWith('.'))
            throw new InvalidDataException("请使用有效名称，首尾不要留空格。");
        string device = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (device is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (device.Length == 4 && (device[..3] is "COM" or "LPT") && "0123456789¹²³".Contains(device[3])))
            throw new InvalidDataException("该名称是系统保留名。");
        return name;
    }

    // Direct .cgs opens can resolve project assets without granting script execution.
    ProjectDatabase AssetDatabase() => ProjectRoot.Length==0
        ? throw new InvalidOperationException("请先新建或打开项目。")
        : ProjectDatabase.Open(ProjectFile.Length==0 ? ProjectRoot : ProjectFile);
    ProjectDatabase ResourceDatabase() => projectDb ?? (directAssets ??= AssetDatabase());

    // The inspector worker only publishes the new file. The live project's
    // database must own its GUID before it can be linked to scene objects.
    internal void IndexModelClip(string root, string path)
    {
        if (root.Length == 0 || !string.Equals(root, ProjectRoot, StringComparison.OrdinalIgnoreCase)) return;
        var project = ResourceDatabase();
        path = ProjectDatabase.Inside(project.AssetRoot, path);
        if (Path.GetExtension(path) is not (".glb" or ".cganim")) return;
        if (project.RefreshFile(path) is not { IsFolder: false })
            throw new IOException("片段已写入，但未建立索引。请检查资源目录。");
    }

    ProjectAsset CreateAsset(string type, string directory, string name, GameObject target, AssetTemplates templates, string config)
    {
        if (ProjectRoot.Length == 0) throw new InvalidOperationException("请先新建或打开项目。");
        bool script = type is "script" or "scriptAttach" or "uiBindings";
        if (!script && type is not ("folder" or "prefab" or "config")) throw new InvalidDataException("未知资源类型。");
        ValidateAssetName(name);
        if (script) ScriptTemplate.ValidateName(name, uiBindings: type == "uiBindings");
        var project = ResourceDatabase();
        if (script) project.Refresh(); // A class name must be unique across the project.
        if (type == "folder") return project.CreateFolder(directory,name);
        if (type == "uiBindings") directory = Path.Combine(project.AssetRoot, ProjectDatabase.AutoScriptFolder);
        string path = project.Destination(directory,name + (script ? ".cs" : type=="config" ? ".asset" : ".prefab"));
        if (Path.Exists(path) || Path.Exists(path + ".meta"))
            throw new IOException("同名资源或元数据已存在，请换一个名称。");
        if (script && project.Items.Any(item => item.Extension == ".cs" &&
            Path.GetFileNameWithoutExtension(item.Name).Equals(name,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("项目中已有同名脚本，请换一个类名。");
        if (type=="prefab" && (target.Source is World.Camera or World.Light ||
            Scene.DescendantsOf(target).Any(o=>o.Source is World.Camera or World.Light)))
            throw new InvalidOperationException("预制体不能包含主摄像机或平行光。");

        // Never hand the final destination to writers that can replace an existing file.
        string temp = Path.Combine(Path.GetDirectoryName(path)!, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            if (script || type=="config")
            {
                var source=type switch {
                    "config"=>AssetTemplates.Configuration(ProjectRoot,config),
                    "uiBindings"=>templates.UIBindings(Scene,target,name),
                    _=>ScriptTemplate.Source(name)
                };
                using var writer = new StreamWriter(new FileStream(temp,FileMode.CreateNew,FileAccess.Write));
                writer.Write(source);
            }
            else PrefabAsset.Save(Scene,target,temp,preserveUiClass:false);
            File.Move(temp,path,false);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return project.RefreshFile(path) ?? throw new IOException("资源已写入，但未建立索引。请检查资源目录。");
    }

    string? PrefabPath(GameObject target)
    {
        if (projectDb?.Find(target.PrefabId) is not { Extension:".prefab" } asset) return null;
        if (!prefabVersions.ContainsKey(asset.Id))
        {
            try { prefabVersions[asset.Id]=Stamp(asset.Path); }
            catch(IOException) { return null; }
            catch(UnauthorizedAccessException) { return null; }
        }
        return asset.Path;
    }

    // On Windows a reader opened without delete sharing can temporarily
    // prevent an atomic rename. Recheck both identity and revision after
    // each short wait. Never delete the original or fall back to truncation.
    internal static void CommitPrefab(string staging, string path, Func<bool> unchanged)
    {
        for (int attempt = 0; ; attempt++)
        {
            if (!unchanged()) throw new IOException("预制体已在外部修改，请先还原或另存新预制体。");
            try
            {
                File.Move(staging, path, true);
                return;
            }
            catch (Exception e) when (OperatingSystem.IsWindows() && attempt < 4 &&
                (e is UnauthorizedAccessException || e is IOException { HResult: unchecked((int)0x80070020) }) &&
                (File.GetAttributes(path) & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint)) == 0)
            {
                Thread.Sleep(4 << attempt);
            }
        }
    }

    GameObject UpdatePrefab(GameObject target, bool apply, bool preserveOverrides = false)
    {
        if (projectDb == null || target.PrefabId.Length==0) throw new InvalidOperationException("请打开实例所属项目。");
        projectDb.Refresh();
        var path=PrefabPath(target) ?? throw new FileNotFoundException("未找到关联的预制体。");
        var asset=Asset(path);
        if (asset.Id!=target.PrefabId ||
            File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("仅支持项目中已关联的原生预制体。");
        var current=Stamp(path);
        var template=PrefabAsset.Load(asset);
        if (apply || preserveOverrides) template.CaptureInstances(Scene);
        if (!apply)
        {
            var result=template.RefreshInstance(Scene,target,preserveOverrides);
            prefabVersions[asset.Id]=current;
            return result;
        }
        if (Scene.DescendantsOf(target).Any(o=>o.Source is World.Camera or World.Light))
            throw new InvalidOperationException("预制体不能包含主摄像机或平行光。");
        string staging=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            PrefabAsset.Save(Scene,target,staging);
            CommitPrefab(staging,path,() => Stamp(path)==prefabVersions[asset.Id] &&
                !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) && Asset(path).Id==target.PrefabId);
            PrefabAsset.Load(asset).Link(target);
            prefabVersions[asset.Id]=Stamp(path);
            if (target.UiClass != null)
            {
                try { UiPrefabScripts.Sync(ProjectRoot); }
                catch (Exception ex) { CuiGuang.Debug.Log("预制体已保存，UI 绑定未更新 · " + ex.GetBaseException().Message); }
            }
        }
        finally { if(File.Exists(staging)) File.Delete(staging); }
        return target;
    }

    static string ComponentName(GameObject node, Component c) => c switch
    {
        HudComponent { Widget: {} widget } => widget.Kind + "Component",
        HudComponent { Kind: HudKind.Label } when node.Get<RectTransformComponent>() != null => "TextComponent",
        HudComponent { Kind: HudKind.Button } => "ButtonComponent",
        UiControllerComponent ui => ui.Kind + "Component",
        _ => c.GetType().Name
    };

    static float[] TransformValues(GameObject node) =>
        [node.Position.X, node.Position.Y, node.Position.Z, node.Rotation.X, node.Rotation.Y,
            node.Rotation.Z, node.Scale.X, node.Scale.Y, node.Scale.Z];

    object DescribeNode(GameObject node, Dictionary<GameObject, int>? indices, ReferenceChoices references,
        PlayInspector? play = null, object?[]? rendererFields = null)
    {
        var runtime = play?.Session.Scripts;
        object Description(Component c)
        {
            // Three flags, channel mask and bake mode describe the renderer. Share only
            // within this reply, so schema and live edits stay fresh.
            int key = -1;
            if (rendererFields != null && c is MeshRendererComponent mesh && (uint)mesh.BakeMode < 4 &&
                (uint)mesh.LightingChannels < 8)
            {
                key = (mesh.LightingChannels << 5) | ((int)mesh.BakeMode << 3) | (mesh.Enabled ? 1 : 0) |
                    (mesh.CastShadows ? 2 : 0) | (mesh.ReceiveShadows ? 4 : 0);
                if (rendererFields[key] is {} cached) return cached;
            }
            string name = c is ScriptComponent script ? script.ClassName : ComponentName(node,c);
            var result = new
            {
                name,
                fields = inspectorSchema.Apply(name, c is ScriptComponent,
                    properties.Describe(c, ProjectRoot, Asset, references, node.Get<RectTransformComponent>() != null, node, runtime))
            };
            if (key >= 0) rendererFields![key] = result;
            return result;
        }
        var owner = node.Parent;
        int parent = owner == null ? -1 : play?.Id(owner) ?? indices?[owner] ?? Scene.Objects.IndexOf(owner);
        return new
        {
            name = node.Name, viewKey = InspectorKey(node), parent, layer = node.Layer, prefab = PrefabPath(node),
            modelSource = play == null ? SceneModelSource(node) : null,
            controller = node.AssetLinks.TryGetValue(".cgstate", out var linked) &&
                projectDb?.Find(linked) is { Extension: ".cgstate" } file ? file.Path : null,
            animationSource = node.Get<AnimatorComponent>() == null ? null :
                node.AssetLinks.GetValueOrDefault(".cganim") ?? (node.AssetId.Length > 0 ? node.AssetId : null),
            canEditAnchors = UiLayout.CanEditAnchors(node),
            source = node.Source, enabled = node.Enabled, meshes = node.Meshes.Count,
            meshTints = InspectorColors.MeshFields(node).ToArray(),
            playEdits = play?.PendingFields(play.Id(node)) ?? [],
            triangles = node.Meshes.Sum(mesh => (long)mesh.Indices.Length / 3),
            components = node.Components.Select(c => ComponentName(node, c)),
            properties = node.Components.Select(Description).ToArray(),
            values = TransformValues(node)
        };
    }

    public object Message(string kind, string device, bool skySettings = false, string? message = null)
    {
        var ids=affected;
        affected=null;
        var references = new ReferenceChoices(Scene);
        var indices = Scene.Objects.Select((node,i) => (node,i)).ToDictionary(x => x.node, x => x.i);
        var nodes = Scene.Objects.Select(node => DescribeNode(node, indices, references)).ToArray();
        return new { kind, name = Scene.Name, nodes, references=references.Options, id = Selected, path = FilePath, projectRoot = ProjectRoot, projectFile = ProjectFile, projectExplicit = ExplicitProject, device,
            message, preferences = kind == "loaded" ? EditorPreferences.Message() : (JsonElement?)null,
            layerLabels = kind == "loaded" ? LayerLabels() : null,
            template = projectDb?.Template ?? "3d", ortho = IsOrthographic,
            ids, skySettings, assetPath = TakeCreatedAsset(), canUndo = CanUndo, canRedo = CanRedo, dirty = Dirty };
    }

    internal enum EditFields { Node, Layer, Transform, Enabled }
    EditFields restoredFields;
    internal readonly record struct IncrementalEdit(int[] Updated, int[]? Selection,
        EditFields Fields = EditFields.Node, FlagEdit? Flags = null);

    public IncrementalEdit? TryTakeIncrementalIds(string op, JsonElement data)
    {
        if (op is "undo" or "redo" || localFields && op is ("property" or "addComponent"))
        {
            if (affected is not { Length: > 0 } local) return null;
            affected = null;
            localFields = false;
            bool history = op is "undo" or "redo";
            var flags = localFlags;
            localFlags = null;
            return new(local, history ? restoredGroup : local.Length > 1 ? local : null,
                history ? restoredFields : EditFields.Node, flags);
        }
        if (op is "enabled" or "reset" or "layer")
        {
            var batch = affected;
            affected = null;
            int[] updated = batch ?? [Selected];
            if (op == "enabled") updated = updated.Union(EnvironmentIds()).ToArray();
            return new(updated, batch, op switch
            {
                "layer" => EditFields.Layer, "enabled" => EditFields.Enabled, _ => EditFields.Transform
            });
        }
        if (op is "anchorPreset" or "alignCamera" or "panorama")
        {
            affected = null;
            return new([Selected], null);
        }
        if (op == "property")
        {
            if (affected is { Length: > 1 }) return null;
            affected = null;
            int idx = data.GetProperty("index").GetInt32();
            string propName = data.GetProperty("name").GetString() ?? "";
            if ((uint)Selected < Scene.Objects.Count && (uint)idx < Scene.Objects[Selected].Components.Count)
            {
                var comp = Scene.Objects[Selected].Components[idx];
                if (comp is CameraComponent or LightComponent or ClimateComponent &&
                    propName is "SolidBackground" or "ClearColor" or "IsMain" or "Depth" or "Kind" or "Enabled" or "DriveSun")
                    return new(EnvironmentIds().Prepend(Selected).Distinct().ToArray(), null);
                if (comp is ColliderComponent && propName == "Shape") return null;
                if (comp is UiControllerComponent { Kind: UiControllerKind.HorizontalLayoutGroup or UiControllerKind.VerticalLayoutGroup or UiControllerKind.GridLayoutGroup }
                    && propName == "Enabled")
                {
                    var owner = Scene.Objects[Selected];
                    var ids = new List<int> { Selected };
                    for (int i = 0; i < Scene.Objects.Count; i++)
                        if (Scene.Objects[i].Parent == owner) ids.Add(i);
                    return new(ids.ToArray(), null);
                }
            }
            return new([Selected], null);
        }
        return null;
    }

    public int[] TakeAffectedIds()
    {
        var ids = affected;
        affected = null;
        return ids is { Length: > 0 } ? ids : new[] { Selected };
    }

    internal readonly record struct LayerUpdate(int id, long viewKey, int layer);
    internal readonly record struct FlagValue(int id, long viewKey, int slot, bool value);
    internal sealed record FlagUpdate(string component, string field, FlagValue[] changes);
    internal readonly record struct StateUpdate(int id, long viewKey,
        [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] float[]? values,
        [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] bool? enabled);
    internal sealed record NodeReply(string kind, bool resetSelection, int id, int[]? ids, object[] updates,
        Dictionary<string,string[]>? references,
        [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
        bool? ortho, bool canUndo, bool canRedo, bool dirty,
        bool reconcile, bool background, string? message,
        [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
        ulong? reqId = null,
        [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
        LayerUpdate[]? layers = null,
        [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
        StateUpdate[]? states = null,
        [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
        FlagUpdate? flags = null);

    public NodeReply EditReply(IncrementalEdit edit, string op, bool acceptLayers, bool acceptStates = false,
        bool acceptFlags = false)
    {
        bool reset = op is "undo" or "redo" or "addComponent";
        // Negotiate each payload independently. A layer-only client still
        // needs full nodes for transforms and visibility.
        if (acceptFlags && edit.Flags is {} flags)
        {
            var property = flags.Property;
            var values = new FlagValue[flags.Items.Length];
            for (int i = 0; i < values.Length; ++i)
            {
                ref readonly var item = ref flags.Items[i];
                var node = Scene.Objects[item.Index];
                var component = node.Components[item.Slot];
                // The history item holds the old value. Read the live field
                // after the edit, since different nodes may restore different values.
                values[i] = new(item.Index, InspectorKey(node), item.Slot, (bool)property.GetValue(component)!);
            }
            return new NodeReply("nodeUpdated",reset,Selected,edit.Selection is { Length: > 1 } ? edit.Selection : null,
                [],null,null,CanUndo,CanRedo,Dirty,false,false,null,
                flags:new(property.ReflectedType!.Name,property.Name,values));
        }
        if (acceptStates && edit.Fields is EditFields.Enabled or EditFields.Transform)
            return StateReply(edit, reset);
        if (!acceptLayers || edit.Fields != EditFields.Layer)
            return NodeUpdatedMessage(edit.Updated, selectionIds:edit.Selection, resetSelection:reset);
        var changes = new LayerUpdate[edit.Updated.Length];
        for (int i = 0; i < changes.Length; ++i)
        {
            int id = edit.Updated[i];
            var node = Scene.Objects[id];
            changes[i] = new(id, InspectorKey(node), node.Layer);
        }
        // Changing a layer cannot select a different camera or projection.
        // Omit the unchanged value to avoid a full scene scan on every edit.
        return new NodeReply("nodeUpdated",reset,Selected,edit.Selection is { Length: > 1 } ? edit.Selection : null,
            [],null,null,CanUndo,CanRedo,Dirty,false,false,null,layers:changes);
    }

    NodeReply StateReply(IncrementalEdit edit, bool reset)
    {
        bool toggled = edit.Fields == EditFields.Enabled;
        // Disabling a parent can change the active camera, light or climate
        // elsewhere in the tree. Keep the projection and sky warnings current.
        List<int>? environments = null;
        if (toggled)
            foreach (int id in edit.Updated)
                if (Scene.Objects[id].GetComponent<EnvironmentComponent>() != null)
                    (environments ??= []).Add(id);
        int count = edit.Updated.Length - (environments?.Count ?? 0);
        if (count == 0)
            return NodeUpdatedMessage(edit.Updated, selectionIds:edit.Selection, resetSelection:reset);
        var changes = new StateUpdate[count];
        int index = 0;
        foreach (int id in edit.Updated)
        {
            var node = Scene.Objects[id];
            if (environments != null && node.GetComponent<EnvironmentComponent>() != null) continue;
            changes[index++] = new(id, InspectorKey(node), toggled ? null : TransformValues(node),
                toggled ? node.Enabled : null);
        }
        if (environments != null)
            return NodeUpdatedMessage(environments, selectionIds:edit.Selection, resetSelection:reset)
                with { states = changes };
        return new NodeReply("nodeUpdated",reset,Selected,edit.Selection is { Length: > 1 } ? edit.Selection : null,
            [],null,toggled ? IsOrthographic : null,CanUndo,CanRedo,Dirty,false,false,null,states:changes);
    }

    public NodeReply NodeUpdatedMessage(IReadOnlyList<int> updatedIds, bool reconcile = false, string? message = null,
        int[]? selectionIds = null, bool background = false, PlayInspector? play = null, bool resetSelection = false)
    {
        var references = new ReferenceChoices(play?.Session.Scene ?? Scene,play);
        // Avoid scanning all scene objects once per selected child. Only
        // index parents we actually need, including repeated/shared parents.
        Dictionary<GameObject,int>? parents = null;
        if (play == null && updatedIds.Count > 32)
        {
            foreach (int id in updatedIds)
                if ((uint)id < Scene.Objects.Count && Scene.Objects[id].Parent is {} parent)
                    (parents ??= new()).TryAdd(parent,-1);
            if (parents != null)
            {
                int pending = parents.Count;
                for (int i=0; i<Scene.Objects.Count && pending>0; i++)
                    if (parents.ContainsKey(Scene.Objects[i]))
                    {
                        parents[Scene.Objects[i]] = i;
                        pending--;
                    }
            }
        }
        object?[]? rendererFields = updatedIds.Count > 1 ? new object?[256] : null;
        var updates = updatedIds.Distinct().Where(i => (uint)i < (play?.Count ?? Scene.Objects.Count))
            .Select(i => (id:i, node:play == null ? Scene.Objects[i] : play.Inspect(i)))
            .Where(item => item.node != null)
            .Select(item => new { item.id, node = DescribeNode(item.node!, parents, references, play, rendererFields) }).ToArray();
        return new NodeReply("nodeUpdated",resetSelection,play is { Selected: >= 0 } ? play.Selected : Selected,
            selectionIds is { Length: > 1 } ? selectionIds : null, updates,
            references.Options.Count > 0 ? references.Options : null,
            IsOrthographic,CanUndo,CanRedo,Dirty,reconcile,background,message);
    }

    void BeginDragEdit(bool record, ReadOnlySpan<int> ids, bool ui = false)
    {
        // A continued sample may arrive after a save, undo, or target change.
        // Never fold a different set of objects into the previous field edit.
        if (!record && Dirty && !CanRedo && CanUndo &&
            undo[^1] is TransformState previous && previous.Matches(ids, ui)) return;
        Commit(CaptureTransforms(ids, ui, continuous: true));
    }

    RectTransformComponent? MovableRect() => Object.ActiveInHierarchy && UiLayout.CanEditAnchors(Object)
        ? Object.Get<RectTransformComponent>() : null;

    public float[]? UiRect(int width, int height)
    {
        if (MovableRect() is not {} rect || !UiLayout.TryResolve(Object,width,height,out var box) || !box.Visible)
            return null;
        return [Selected, box.X, box.Y, box.Width, box.Height, rect.AnchoredPosition.X, rect.AnchoredPosition.Y, box.Scale];
    }

    public object? ProjectedRect(UiView view)
    {
        var rect = MovableRect();
        if (rect == null && !UiLayout.IsWorldRoot(Object) || !view.TryProject(Object,out var quad) || !quad.Visible)
            return null;
        static float[] Clip(Vector4 p) => [p.X,p.Y,p.Z,p.W];
        var xy = rect?.AnchoredPosition ?? new Vector2(Object.Position.X,Object.Position.Y);
        return new
        {
            id = Selected, anchored = rect != null, origin = new[] { xy.X,xy.Y,Object.Position.Z },
            size = new[] { quad.Viewport.X,quad.Viewport.Y },
            plane = new[] { Clip(quad.TopLeft),Clip(quad.TopRight-quad.TopLeft),Clip(quad.BottomLeft-quad.TopLeft) },
            pivot = Clip(quad.Pivot), axes = new[] { Clip(quad.AxisX),Clip(quad.AxisY),Clip(quad.AxisZ) }
        };
    }

    public void MoveUi(int id, Vector2 anchoredPosition, bool record, float? z = null)
    {
        if (id != Selected || MovableRect() is not {} rect)
            throw new InvalidOperationException("所选控件已改变或位置由布局组控制。");
        if (!float.IsFinite(anchoredPosition.X) || !float.IsFinite(anchoredPosition.Y) || !float.IsFinite(z ?? 0))
            throw new InvalidDataException("无效的 UI 锚点坐标。");
        BeginDragEdit(record, [id], ui: true);
        rect.AnchoredPosition = anchoredPosition;
        if (z.HasValue) Object.Position = Object.Position with { Z = z.Value };
    }

    public void Edit(JsonElement data, bool record, PlayInspector? play = null)
    {
        int index = data.GetProperty("id").GetInt32();
        if ((uint)index >= (play?.Count ?? Scene.Objects.Count)) throw new InvalidOperationException("所选对象已不存在。");
        var target = play?.Require(index) ?? Scene.Objects[index];
        var v = data.GetProperty("values").Deserialize<float[]>();
        bool enabled = data.GetProperty("enabled").GetBoolean();
        if (v is not {Length:9} || v.Any(n => !float.IsFinite(n))) throw new InvalidDataException("无效的变换。");
        if (data.TryGetProperty("field",out var field))
        {
            var axis = field.GetInt32();
            var ids = data.GetProperty("ids").Deserialize<int[]>() ?? [];
            if ((uint)axis >= 9 || !ids.Contains(index) || ids.Any(i => (uint)i >= (play?.Count ?? Scene.Objects.Count)))
                throw new InvalidOperationException("所选变换已改变。");
            if (play == null)
            {
                if (data.TryGetProperty("viewKeys",out _)) ValidateLocalIds(ids,index,data);
                BeginDragEdit(record, ids);
            }
            else play.Validate(ids);
            foreach (int id in ids)
            {
                var item = play?.Require(id) ?? Scene.Objects[id];
                var row = axis < 3 ? item.Position : axis < 6 ? item.Rotation : item.Scale;
                row[axis % 3] = v[axis];
                if (axis < 3) item.Position = row;
                else if (axis < 6) item.Rotation = row;
                else item.Scale = row;
            }
            return;
        }
        if (play == null) BeginDragEdit(record, [index]);
        else if (index < play.Initial.Length) play.Touched.Add(index);
        target.Position = new(v[0],v[1],v[2]);
        target.Rotation = new(v[3],v[4],v[5]);
        target.Scale = new(v[6],v[7],v[8]);
        target.Enabled = enabled;
        play?.Session.Scripts.RefreshTree(target);
    }

    // Pair objects by their identity in the initial clone. Runtime list indices can
    // change after Destroy, Instantiate or a scene load. Never copy by name/index.
    public bool KeepTransforms(Scene playing, GameObject[] initial, int[] selection, bool positionOnly)
    {
        static bool Valid(Vector3 v)=>float.IsFinite(v.X)&&float.IsFinite(v.Y)&&float.IsFinite(v.Z);
        var ids=selection.Distinct().ToArray();
        if(ids.Length==0 || initial.Length!=Scene.Objects.Count) throw new InvalidOperationException("运行场景与原场景不匹配。");
        var active=playing.Objects.ToHashSet();
        var changed=false;
        foreach(int i in ids)
        {
            if((uint)i>=initial.Length || !active.Contains(initial[i])) throw new InvalidOperationException("对象已销毁或场景已切换，无法取回变换。");
            var source=initial[i];
            var target=Scene.Objects[i];
            if(source.Parent!=(target.Parent==null ? null : initial[Scene.Objects.IndexOf(target.Parent)]))
                throw new InvalidOperationException("对象的父级已改变，不能直接取回局部变换。");
            if(!Valid(source.Position)||!positionOnly && (!Valid(source.Rotation)||!Valid(source.Scale)))
                throw new InvalidDataException("运行变换含有无效数值，未应用任何更改。");
            changed|=source.Position!=target.Position || !positionOnly && (source.Rotation!=target.Rotation||source.Scale!=target.Scale);
        }
        if(changed)
        {
            Commit(CaptureTransforms(ids));
            foreach(int i in ids)
            {
                var source=initial[i];
                var target=Scene.Objects[i];
                target.Position=source.Position;
                if(!positionOnly) (target.Rotation,target.Scale)=(source.Rotation,source.Scale);
            }
        }
        Selected=ids[0];
        affected=ids;
        return changed;
    }

    public AssetPlacement PreviewPlacement(string path, Scene? visible = null, Modeling.ModelPart? part = null,
        PreparedModel? prepared = null) =>
        new(Scene, Asset(path), visible, projectRoot: ProjectRoot, part: part, prepared: prepared);

    public void Place(AssetPlacement preview, FlyCamera camera)
    {
        if (Scene != preview.Original || preview.Asset is {} source && Asset(source.Path) != source)
            throw new InvalidOperationException("场景或资源在拖动期间发生变化，请重新拖入。");
        if (preview.Shape is {} shape)
        {
            Change("create", JsonSerializer.SerializeToElement(new { shape }), camera, preview);
            return;
        }
        var path = preview.Asset!.Path;
        int id = Selected;
        if (preview.Root == null || preview.Part?.kind == "clip" && preview.MaterialTarget != null)
        {
            id = preview.MaterialTarget == null ? -1 : Scene.Objects.IndexOf(preview.MaterialTarget);
            if (preview.Part is {} part)
            {
                if (id < 0) throw new InvalidOperationException("请将此子资源拖到模型上。");
                Change("modelPart", JsonSerializer.SerializeToElement(new { path, id, part }), camera, preview);
                return;
            }
            if (id < 0) throw new InvalidOperationException("请把材质拖到带网格的模型上。");
        }
        string op = preview.Root == null ? "material" : preview.Prefab == null ? "import" : "instantiate";
        Change(op, JsonSerializer.SerializeToElement(new { path, id }), camera, preview);
    }

    public void Change(string op, JsonElement data, FlyCamera camera) => Change(op, data, camera, null);

    static string ObjectName(string value)
    {
        string name = value.Trim();
        if (name.Length is 0 or > 256 || name.Any(char.IsControl)) throw new InvalidDataException("请输入有效名称。");
        return name;
    }

    void Change(string op, JsonElement data, FlyCamera camera, AssetPlacement? preview, PreparedModel? prepared = null)
    {
        GameObject Node(int index) => (uint)index < Scene.Objects.Count ? Scene.Objects[index] :
            throw new InvalidOperationException("所选对象已不存在。");
        string Text(string k) => data.GetProperty(k).GetString() ?? "";
        int Number(string k) => data.GetProperty(k).GetInt32();
        affected=null;
        restoredGroup=null;
        localFlags=null;
        localFields=false;
        if (op == "skySettings")
        {
            SelectSkySettings();
            return;
        }
        if (op == "createAsset" && Text("type") == "modelVariant")
        {
            MakeVariant(Text("path"), data.TryGetProperty("rebind", out var bind) && bind.GetBoolean() ? Number("id") : null);
            return;
        }
        if (op == "createAsset" && Text("type") == "fbx")
        {
            createdAsset = Modeling.ProjectFbx.Create(ResourceDatabase(),Text("directory"),Text("name"));
            return;
        }
        if (op == "createAsset" && Text("type") == "uiPrefab")
        {
            var project = ResourceDatabase();
            string path = project.Destination(Text("directory"), ValidateAssetName(Text("name")) + ".prefab");
            UiPrefabScripts.Create(project.Root, path);
            project.Refresh();
            createdAsset = path;
            try { GameCompiler.CreateIdeProject(ProjectRoot); }
            catch (Exception ex) { CuiGuang.Debug.Log("UI 已创建，C# 工程同步失败 · " + ex.GetBaseException().Message); }
            return;
        }
        int targetId = data.TryGetProperty("id", out var id) ? id.GetInt32() : Selected;
        var target = Node(targetId);
        if (op == "reloadInspector")
        {
            inspectorSchema = InspectorSchema.Read(ProjectRoot,true);
            if (data.TryGetProperty("ids",out var keep)) affected = keep.EnumerateArray().Select(i=>Scene.Objects.IndexOf(Node(i.GetInt32()))).ToArray();
            return;
        }
        if (op is "copyObjects" or "copyComponent" or "pasteObjects" or "pasteComponentValues" or "resetComponent" or "resetProperty" or "removeComponent" or "attachScript" or "applyComponentPreset")
        {
            EditSelection(op, target, data);
            return;
        }
        if (op == "panorama")
        {
            SetPanorama(data, target);
            return;
        }
        if(op=="applyPrefab")
        {
            if(!data.GetProperty("confirmed").GetBoolean()) throw new InvalidOperationException("请确认更新预制体。");
            UpdatePrefab(target,true);
            CuiGuang.Debug.Log("已更新预制体，其他实例可通过同步保留覆写。");
            return;
        }
        if (op == "createAsset")
        {
            var type = Text("type");
            if (type=="resource")
            {
                if (ProjectRoot.Length==0) throw new InvalidOperationException("请先新建或打开项目。");
                string name = ValidateAssetName(Text("name"));
                var project = ResourceDatabase();
                string? material = data.TryGetProperty("parentMaterial",out var source) ? source.GetString() : null;
                var ext = Text("extension");
                var template = ext == ".cgstate" ? SceneAssetApplication.NewLogicAsset(ext, target.Get<AnimatorComponent>()) : null;
                createdAsset = ResourceFiles.Create(project,Text("directory"),name,ext,material,template);
                return;
            }
            var templates=new AssetTemplates();
            int[] attachIds = type == "scriptAttach" && data.TryGetProperty("ids",out var selection)
                ? selection.EnumerateArray().Select(x=>x.GetInt32()).Distinct().ToArray() : [targetId];
            if (!attachIds.Contains(targetId)) throw new InvalidOperationException("所选对象已改变。");
            var attachTargets = attachIds.Select(Node).ToArray();
            var created = CreateAsset(type,Text("directory"),Text("name"),target,templates,type=="config"?Text("config"):"");
            if (created.Extension == ".cs")
            {
                properties.Remember(created);
                try { GameCompiler.CreateIdeProject(ProjectRoot); }
                catch (Exception ex) { CuiGuang.Debug.Log("脚本已创建，但 C# 工程同步失败 · " + ex.GetBaseException().Message); }
            }
            if (type is "scriptAttach" or "prefab" or "uiBindings")
            {
                var previous = Capture(true);
                if(type=="prefab")
                {
                    PrefabAsset.Load(created).Link(target);
                    prefabVersions[created.Id]=Stamp(created.Path);
                }
                else
                {
                    var attached=new ScriptComponent { ClassName=Path.GetFileNameWithoutExtension(created.Path), AssetPath=created.Id };
                    templates.Bind(attached);
                    foreach (var owner in attachTargets) owner.Add((ScriptComponent)attached.Clone());
                    if (attachIds.Length > 1) affected = attachIds;
                }
                Selected = Scene.Objects.IndexOf(target);
                Commit(previous);
            }
            createdAsset = created.Path;
            return;
        }
        bool multiple = data.TryGetProperty("ids", out var ids) && ids.ValueKind == JsonValueKind.Array && ids.GetArrayLength() > 1;
        if (op == "rename")
        {
            if (multiple) throw new InvalidOperationException("不支持此批量操作。");
            string name = ObjectName(Text("name"));
            Commit(new NameState(targetId, ViewId(target), target.Name, Selected, revision));
            target.Name = name;
            Selected = targetId;
            return;
        }
        if (TryLocalEdit(op,targetId,data,ids,multiple)) return;
        if (!multiple && op == "addComponent" && Text("type") == "LODGroup")
        {
            var previous = new LodState(targetId,ViewId(target),target.Components.Count,null,targetId,Selected,revision);
            Add(target,"LODGroup");
            Commit(previous);
            Selected = targetId;
            MarkLodUpdate(targetId);
            return;
        }
        GameObject? Parent() => data.TryGetProperty("parent", out var p) && p.GetInt32() >= 0 ? Node(p.GetInt32()) : null;
        var before = Capture(true);
        try
        {
            if (multiple)
            {
                var group=ids.EnumerateArray().Select(n=>Node(n.GetInt32())).Distinct().ToList();
                var set=group.ToHashSet();
                bool HasAncestor(GameObject node)
                {
                    for(var p=node.Parent;p!=null;p=p.Parent) if(set.Contains(p)) return true;
                    return false;
                }
                if (op is "delete" or "duplicate" or "reparent") group.RemoveAll(HasAncestor);
                if (op is "delete" or "duplicate" && group.Any(o=>o.Source is World.Light or World.Camera))
                    throw new InvalidOperationException("请选择普通对象，排除主摄像机和平行光。");
                switch(op)
                {
                    case "duplicate": group=group.Select(Scene.DuplicateTree).ToList(); break;
                    case "delete":
                        var fallback=group[0].Parent;
                        foreach(var obj in group) if(!Scene.RemoveTree(obj)) throw new InvalidOperationException("对象不可删除。");
                        group=[fallback ?? MainCamera];
                        break;
                    case "reparent":
                        var destination=Parent();
                        foreach(var obj in group) if(!Scene.Reparent(obj,destination,UiLayout.KeepWorldOnDrop(obj,destination)))
                            throw new InvalidOperationException("无法设置父级，已取消整组操作。");
                        break;
                    case "addComponent": foreach(var obj in group) Add(obj,Text("type")); break;
                    case "property":
                        SetProperty(target,group,data);
                        break;
                    default: throw new InvalidOperationException("不支持此批量操作。");
                }
                if(Scene.Objects.Count>10000) throw new InvalidOperationException("场景最多支持 10000 个对象。");
                affected=group.Select(obj=>Scene.Objects.IndexOf(obj)).ToArray();
                Selected=affected[0];
                Commit(before);
                return;
            }
            switch (op)
            {
                case "refreshPrefab": target=UpdatePrefab(target,false,true); break;
                case "revertPrefab": target=UpdatePrefab(target,false); break;
                case "create":
                    var shape = Text("shape");
                    int count = Scene.Objects.Count;
                    target = SceneObjectFactory.Create(Scene, shape, Parent());
                    if (preview?.Root is {} placed) target.Position = placed.Position;
                    if (Scene.Objects.Count == count)
                    {
                        Selected = Scene.Objects.IndexOf(target);
                        CuiGuang.Debug.Log($"已选中 {target.Name}。");
                        return;
                    }
                    // Give a new object its name in the same undo entry, never rename an existing EventSystem.
                    if (data.TryGetProperty("initialName", out var initialName) && initialName.ValueKind != JsonValueKind.Null)
                        target.Name = ObjectName(initialName.GetString() ?? "");
                    break;
                case "modelPart":
                    var part = Modeling.ModelPart.From(data) ?? throw new InvalidDataException("缺少模型子资源。");
                    target = part.Apply(ProjectRoot, Asset(Text("path")), Scene, target, preview?.MaterialMesh,
                        (prepared ?? preview?.Prepared)?.Item);
                    break;
                case "import":
                    var modelAsset = preview?.Asset ?? Asset(Text("path"));
                    var report = preview?.Report ?? prepared?.Report ?? default;
                    var item = preview?.Root?.Clone() ?? prepared?.Item ?? Modeling.ModelImports.Load(ProjectRoot, modelAsset.Path, out report);
                    if (ProjectRoot.Length != 0 &&
                        modelAsset.Path.StartsWith(Path.Combine(ProjectRoot, "Assets") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                        (modelAsset.Id == "" || ResourceDatabase().At(modelAsset.Path)?.Id != modelAsset.Id))
                    {
                        ResourceDatabase().RefreshFile(modelAsset.Path);
                        modelAsset = Asset(modelAsset.Path);
                    }
                    preview?.Part?.Check(modelAsset.Path);
                    if (preview?.Part?.kind != "mesh")
                    {
                        item.AssetId = ProjectRoot.Length > 0 && modelAsset.Id.Length > 0
                            ? PublishModel(ResourceDatabase(), modelAsset).Id : modelAsset.Id;
                        Modeling.MotionLink.ApplyController(ProjectRoot, modelAsset.Path, item);
                        if (preview?.Part is { kind: "clip" } clip) clip.SelectClip(item);
                    }
                    CuiGuang.Debug.Log($"导入 {item.Name} · {report}");
                    var parent = Parent();
                    string name = item.Name;
                    var names = Scene.ChildrenOf(parent).Select(o => o.Name).ToHashSet();
                    for (int i = 1; names.Contains(item.Name); i++) item.Name = $"{name} ({i})";
                    Scene.Objects.Add(item);
                    if (parent != null && !Scene.Reparent(item, parent, false)) throw new InvalidOperationException("无法设置父级。");
                    target = item;
                    break;
                case "instantiate":
                    var asset = preview?.Asset ?? Asset(Text("path"));
                    if (asset.Extension!=".prefab") throw new InvalidDataException("请选择预制体。");
                    target=(preview?.Prefab ?? PrefabAsset.Load(asset)).Instantiate(Scene, Parent());
                    if(asset.Id!="" && projectDb?.Find(asset.Id)==null) projectDb?.RefreshFile(asset.Path);
                    break;
                case "applyAsset":
                    var database = ResourceDatabase();
                    var linkedPath = ProjectDatabase.Inside(database.AssetRoot,Path.GetFullPath(Text("path")));
                    var linked = database.RefreshFile(linkedPath) ?? throw new InvalidDataException("项目中找不到此资源。");
                    if (linked.Extension != ".cgstate" ||
                        !Modeling.MotionLink.ApplyController(ProjectRoot, database.Find(target.AssetId)?.Path, target, linked))
                        target = SceneAssetApplication.Apply(Scene,linked,target);
                    SceneAssetApplication.Link(target,linked);
                    break;
                case "stage2d":
                    // A map copied into an open project may not yet have a sidecar.
                    var maps = ResourceDatabase();
                    var mapPath = ProjectDatabase.Inside(maps.AssetRoot,Path.GetFullPath(Text("path")));
                    if (!File.Exists(mapPath) || !mapPath.EndsWith(".cg2d",StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("请选择项目内的 .cg2d 资源。");
                    var stageFile = maps.RefreshFile(mapPath) ?? throw new InvalidDataException("找不到项目中的 2D 资源。");
                    Stage2DComponent.Attach(target,stageFile);
                    break;
                case "effect":
                    var effectPath=Path.GetFullPath(Text("path"));
                    if (!Path.GetExtension(effectPath).Equals(".cgfx",StringComparison.OrdinalIgnoreCase) || !File.Exists(effectPath))
                        throw new InvalidDataException("请选择有效的粒子特效文件。");
                    var effectId=ProjectRoot.Length==0 ? "" : ResourceFiles.EffectId(ResourceDatabase(),effectPath);
                    ParticleAsset.Apply(effectPath,target);
                    if (effectId=="") target.AssetLinks.Remove(".cgfx");
                    else target.AssetLinks[".cgfx"]=effectId;
                    break;
                case "material":
                    if (target.Meshes.Count==0) throw new InvalidOperationException("请先选择带网格的对象。");
                    var material=Path.GetFullPath(Text("path"));
                    if (ProjectRoot.Length==0)
                    {
                        if (!Path.GetExtension(material).Equals(".cgmat",StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("请打开材质所属工程。");
                        Modeling.ModelPart.ApplySurface(target, MaterialAsset.Load(material), "", preview?.MaterialMesh);
                        break;
                    }
                    var (materialId,surface)=ResourceFiles.LoadSurface(ResourceDatabase(),material);
                    Modeling.ModelPart.ApplySurface(target, surface, materialId, preview?.MaterialMesh);
                    break;
                case "duplicate": target = Scene.DuplicateTree(target); break;
                case "delete":
                    var fallback = target.Parent;
                    if (!Scene.RemoveTree(target)) throw new InvalidOperationException("场景必须保留主摄像机和太阳光。");
                    // Resolve the camera after removal: the deleted tree could own the active camera.
                    target = fallback ?? MainCamera;
                    break;
                case "reparent":
                    var nextParent = Parent();
                    if (!Scene.Reparent(target,nextParent,UiLayout.KeepWorldOnDrop(target,nextParent)))
                        throw new InvalidOperationException("无法重新设置父级，可能存在循环或不可逆变换。");
                    break;
                case "alignCamera":
                    target = MainCamera;
                    camera.Align(target);
                    break;
                case "addComponent": Add(target, Text("type")); break;
                case "anchorPreset":
                    if (!SetAnchorPreset(target,data)) return;
                    break;
                case "property":
                    SetProperty(target,[target],data);
                    break;
                default: throw new InvalidOperationException("无法识别的操作 " + op);
            }
            if (Scene.Objects.Count > 10000) throw new InvalidOperationException("场景最多支持 10000 个对象。");
            Selected = Scene.Objects.IndexOf(target);
            Commit(before);
        }
        catch { Restore(before); throw; }
    }

    void Add(GameObject o, string type)
    {
        if (ScriptLibrary.BuiltinType(type) is { } builtin)
        {
            o.Components.AddRange(catalog.Plan(o, new ScriptComponent { ClassName = builtin.FullName! }));
            return;
        }
        if (type is "Text" or "Canvas" || UiWidgets.Known(type))
        {
            SceneObjectFactory.AddUIComponent(o, SceneObjectFactory.CreateUIComponent(type));
            return;
        }
        Component c = type switch
        {
            "NavLink" => new NavLinkComponent(),
            "SpriteRenderer" => new SpriteRendererComponent(), "Tilemap" => new TilemapComponent(),
            "Rigidbody2D" => new Rigidbody2DComponent(), "BoxCollider2D" => new Collider2DComponent(),
            "CircleCollider2D" => new Collider2DComponent { Shape = CollisionShape2D.Circle },
            "CylinderCollider" => new ColliderComponent { Shape = CollisionShape.Cylinder },
            "ConvexHullCollider" => new ColliderComponent { Shape = CollisionShape.ConvexHull },
            "StaticMeshCollider" => new ColliderComponent { Shape = CollisionShape.StaticMesh, Static = true },
            "CapsuleCollider" => new ColliderComponent { Shape = CollisionShape.Capsule, Size = new(1, 2, 1) },
            "CameraZone" => new CameraZoneComponent(),
            "Rope" => new RopeComponent(), "ThirdPersonCamera" => new ThirdPersonCameraComponent(),
            "BoxCollider" => new ColliderComponent(), "SphereCollider" => new ColliderComponent { Shape = CollisionShape.Sphere },
            "Rigidbody" => new RigidBodyComponent(), "Rotate" => new RotateComponent(), "Bob" => new BobComponent(),
            "WaterFlow" => new WaterFlowComponent(),
            "Cloth" => new ClothComponent(),
            "Strand" => new StrandComponent(),
            "SuspendedMotion" => new SuspendedMotionComponent(),
            "WaterFloat" => new WaterFloatComponent(),
            "WaterReflection" => new WaterReflectionComponent(),
            "Radiance" => new RadianceComponent(),
            "Climate" => ClimateComponent.CreateWeather(),
            "MeshRenderer" => new MeshRendererComponent(), "Camera" => new CameraComponent(),
            "DirectionalLight" => new LightComponent(),
            "Light" => new PointLightComponent(), "SpotLight" => new SpotLightComponent(), "AudioSource" => new AudioSourceComponent(),
            "CharacterController" => new CharacterComponent(), "FollowCamera" => new CameraFollowComponent(),
            "Particles" => new ParticlesComponent(), "Pickup" => new PickupComponent(), "HUD" => new HudComponent(),
            "LODGroup" => new LodGroupComponent(),
            "RectLight" => new RectLightComponent(),
            "ReflectionProbe" => new ReflectionProbeComponent(),
            "LightProbeVolume" => new LightProbeVolumeComponent(),
            "PostProcessVolume" => new PostProcessVolumeComponent(),
            "DecalProjector" => new DecalProjectorComponent(),
            "LayeredMaterial" => new LayeredMaterialComponent(),
            "LocalFogVolume" => new LocalFogVolumeComponent(),
            "SkyAtmosphere" => new SkyAtmosphereComponent(),
            "LensFlare" => new LensFlareComponent(),
            "WindZone" => new WindZoneComponent(),
            "AirFlow" => new AirFlowComponent(),
            "FluidField" => new FluidFieldComponent(),
            "FluidEmitter" => new FluidEmitterComponent(),
            "CineCamera" => new CineCameraComponent(),
            "WeatherDirector" => new WeatherDirectorComponent(),
            "MeshDistanceField" => new MeshDistanceFieldComponent(),
            "FoliagePatch" => new FoliagePatchComponent(),
            "TerrainRenderer" => new TerrainRendererComponent(),
            "SceneCapture" => new SceneCaptureComponent(),
            "CaptureDisplay" => new CaptureDisplayComponent(),
            "Highlight" => new HighlightComponent(),
            "LineRenderer" => new LineRendererComponent(),
            "TrailRenderer" => new TrailRendererComponent(),
            "Billboard" => new BillboardComponent(),
            "Light2D" => new Light2DComponent(),
            "ShadowCaster2D" => new ShadowCaster2DComponent(),
            "SpriteMask" => new SpriteMaskComponent(),
            "PixelPerfectCamera" => new PixelPerfectCameraComponent(),
            "SortingGroup2D" => new SortingGroup2DComponent(),
            "Environment" => EnvironmentComponent.ForPreset(Settings?.RenderPipeline.Preset ?? RenderPipelinePreset.BuiltIn),
            "VideoPlayer" => new VideoPlayerComponent(),
            "RectTransform" => new RectTransformComponent(), "VisualLogic" => new VisualLogicComponent(),
            "Timeline" => new TimelineComponent(), "MaterialGraph" => new MaterialGraphComponent(),
            "Animator" => new AnimatorComponent(), "NavMeshAgent" => new NavAgentComponent(),
            "NetworkRoom" => new Networking.NetworkRoomComponent(),
            "NetworkTransform" => new Networking.NetworkTransform(),
            "NetworkAnimator" => new Networking.NetworkAnimator(),
            _ => throw new InvalidDataException("未知组件。")
        };
        if (o.Components.Any(existing => existing.GetType() == c.GetType()) && c is not (HudComponent or ColliderComponent or Collider2DComponent or VisualLogicComponent))
            throw new InvalidOperationException("对象已包含该组件。");
        if (c is ClimateComponent climate && SceneComponentField.WeatherConflict(Scene, climate) is { } conflict)
            throw new InvalidOperationException(conflict);
        if (c is AirFlowComponent air && SceneComponentField.AirConflict(Scene,air) is { } airConflict)
            throw new InvalidOperationException(airConflict);
        if (c is ThirdPersonCameraComponent && o.GetComponent<CameraComponent>() == null) o.Add(new CameraComponent());
        if (c is CharacterComponent or RopeComponent)
        {
            if (!o.Components.OfType<ColliderComponent>().Any()) o.Add(new ColliderComponent());
            if (!o.Components.OfType<RigidBodyComponent>().Any()) o.Add(new RigidBodyComponent());
        }
        o.Add(c);
    }
}
