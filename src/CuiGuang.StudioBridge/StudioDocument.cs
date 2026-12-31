using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.Editor;

namespace CuiGuang.StudioBridge;

// Geometry is immutable. History retains references to it and copies only the editable state.
// A continuous drag records a single transaction on its first edit.
internal sealed class StudioDocument
{
    readonly ComponentCatalog catalog = new();

    internal ComponentCatalog ScriptCatalog()
    {
        if (ProjectRoot.Length==0) catalog.Refresh([]);
        else
        {
            var assets = Directory.EnumerateFiles(Path.Combine(ProjectRoot,"Assets"),"*.cs",ScanOptions).Select(Asset).ToArray();
            foreach(var asset in assets) properties.Remember(asset);
            catalog.Refresh(assets);
        }
        return catalog;
    }
    readonly ScriptProperties properties = new();
    record State(Scene Scene, int Selection, long Revision);
    readonly List<State> undo = [], redo = [];
    long revision, saved, serial;
    public Scene Scene { get; private set; } = null!;
    public string FilePath { get; private set; } = "";
    public string ProjectRoot { get; private set; } = "";
    public bool ExplicitProject { get; private set; }
    public string ProjectFile { get; private set; } = "";
    public int Selected { get; set; }
    public GameObject Object => Scene.Objects[Selected];
    public bool Dirty => revision != saved;
    public bool CanUndo => undo.Count != 0;
    public bool CanRedo => redo.Count != 0;
    public GameObject MainCamera => Scene.Objects.Single(o => o.Source == World.Camera);
    public GameObject Sun => Scene.Objects.Single(o => o.Source == World.Light);
    ProjectDatabase? projectDb;
    ProjectDatabase? directAssets;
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
    public Task<string> Backup()
    {
        var db = projectDb ?? throw new InvalidOperationException("请先打开项目，再备份场景。");
        long current = revision;
        var snapshot = Scene.Clone();
        return SaveSnapshot();

        async Task<string> SaveSnapshot()
        {
            string path = await Task.Run(() => db.Backup(snapshot)).ConfigureAwait(false);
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
        FilePath = "";
        diskVersion = null;
        Selected = 0;
        undo.Clear(); redo.Clear();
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
            if (projectDb.At(FilePath) == null) projectDb.Refresh();
            projectDb.RememberScene(FilePath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        { CuiGuang.Debug.Log("无法更新最近场景记录，"+e.Message); }
    }

    public static Scene Blank()
    {
        var scene = World.Create(false);
        scene.Objects.RemoveAll(o => o.Source is not (World.Camera or World.Light));
        return scene;
    }

    public static readonly EnumerationOptions ScanOptions = new()
    {
        RecurseSubdirectories = true, IgnoreInaccessible = false,
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
    };

    public void CreateProject(string folder, string template = "3d")
    {
        Open(ProjectStarter.Create(folder,template));
    }

    public void Open(string path, bool empty = false)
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
            path = database.LastScene()?.Path ?? database.Items.Where(f => f.Extension == ".cgs")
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
        Scene next;
        bool converted = false;
        if (empty) next = (database ?? projectDb)?.Template is string template && root.Length!=0
            ? ProjectStarter.NewScene(template) : Blank();
        else if (path == "") next = World.Create();
        else if (Path.GetExtension(path).ToLowerInvariant() is ".unity" or ".prefab" && !NativePackage(path))
        {
            var imported = UnityImport.Read(path);
            next = imported.Scene;
            foreach (var note in imported.Notes.Take(15)) CuiGuang.Debug.Log(note);
            converted = true;
            path = "";
        }
        else next = SceneFile.Load(path);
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
        Selected = Math.Max(0, next.Objects.FindIndex(o => o.Meshes.Any(m => m.Material.Kind is not (1 or 7))));
        FilePath = path;
        ProjectRoot = root;
        prefabVersions.Clear();
        affected=null;
        properties.Reset();
        diskVersion = stamp;
        undo.Clear(); redo.Clear();
        revision = ++serial;
        saved = converted ? -1 : revision;
        if (!project) RememberScene();
    }

    static bool NativePackage(string path)
    {
        using var file = File.OpenRead(path);
        return file.ReadByte() == 0x1f && file.ReadByte() == 0x8b;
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
            catch(InvalidDataException) { } // A Unity sidecar is not a native project GUID.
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
            SceneFile.Save(Scene, staging);
            if (replace && Stamp(path) != diskVersion)
                throw new IOException("场景已在外部修改。请另存副本，避免覆盖其他编辑。");
            File.Move(staging, path, replace);
        }
        finally { if (File.Exists(staging)) File.Delete(staging); }
        FilePath = path;
        diskVersion = Stamp(path);
        saved = revision;
        if (projectDb != null && !path.StartsWith(projectDb.AssetRoot+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
        {
            // A standalone copy must never execute code from the previous project.
            ExplicitProject = false;
            ProjectFile = ProjectRoot = "";
            projectDb = null;
            properties.Reset();
        }
        RememberScene();
    }

    State Capture(bool clone) => new(clone ? Scene.Clone() : Scene, Selected, revision);
    void Commit(State state)
    {
        if (undo.Count == 64) undo.RemoveAt(0);
        undo.Add(state);
        redo.Clear();
        revision = ++serial;
    }
    void Restore(State state) => (Scene, Selected, revision) = (state.Scene, state.Selection, state.Revision);

    public void History(bool forward)
    {
        var (from, to) = forward ? (redo, undo) : (undo, redo);
        if (from.Count == 0) return;
        to.Add(Capture(false));
        Restore(from[^1]);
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

    static string ValidateAssetName(string name, bool script)
    {
        if (name != ProjectDatabase.ValidName(name) || name.StartsWith('.'))
            throw new InvalidDataException("请使用有效名称，首尾不要留空格。");
        string device = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (device is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (device.Length == 4 && (device[..3] is "COM" or "LPT") && "0123456789¹²³".Contains(device[3])))
            throw new InvalidDataException("该名称是系统保留名。");
        if (script && (!Microsoft.CodeAnalysis.CSharp.SyntaxFacts.IsValidIdentifier(name) ||
            Microsoft.CodeAnalysis.CSharp.SyntaxFacts.GetKeywordKind(name) != Microsoft.CodeAnalysis.CSharp.SyntaxKind.None ||
            name is "MonoBehaviour" or "UnityEngine" or "Vector3" or "Time" or "SerializeField" or "SerializeFieldAttribute"
                or "speed" or "axis" or "Update"))
            throw new InvalidDataException("请输入有效的 C# 类名，例如 SpinController，无需输入扩展名。");
        return name;
    }

    static string ComponentSource(string name) => $$"""
        using UnityEngine;

        public sealed class {{name}} : MonoBehaviour
        {
            // 在检视面板中调整每秒旋转角度和旋转轴。
            [Header("旋转设置"), Tooltip("每秒旋转角度，负值反向旋转"), Range(-180f, 180f)]
            [SerializeField] private float speed = 30f;
            [SerializeField] private Vector3 axis = new(0f, 1f, 0f);

            private void Update()
            {
                transform.Rotate(axis * (speed * Time.deltaTime));
            }
        }

        """;

    // Direct .cgs opens can resolve project assets without granting script execution.
    ProjectDatabase AssetDatabase() => ProjectRoot.Length==0
        ? throw new InvalidOperationException("请先新建或打开项目。")
        : ProjectDatabase.Open(ProjectFile.Length==0 ? ProjectRoot : ProjectFile);
    ProjectDatabase ResourceDatabase() => projectDb ?? (directAssets ??= AssetDatabase());

    ProjectAsset CreateAsset(string type, string directory, string name, GameObject target, AssetTemplates templates, string config)
    {
        if (ProjectRoot.Length == 0) throw new InvalidOperationException("请先新建或打开项目。");
        bool script = type is "script" or "scriptAttach" or "uiBindings";
        if (!script && type is not ("folder" or "prefab" or "config")) throw new InvalidDataException("未知资源类型。");
        ValidateAssetName(name,script);
        var project = AssetDatabase();
        if (type == "folder") return project.CreateFolder(directory,name);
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
                    _=>ComponentSource(name)
                };
                using var writer = new StreamWriter(new FileStream(temp,FileMode.CreateNew,FileAccess.Write));
                writer.Write(source);
            }
            else PrefabAsset.Save(Scene,target,temp);
            File.Move(temp,path,false);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        project.Refresh();
        return project.At(path) ?? throw new IOException("资源已写入，但未建立索引。请检查资源目录。");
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

    GameObject UpdatePrefab(GameObject target, bool apply)
    {
        if (projectDb == null || target.PrefabId.Length==0) throw new InvalidOperationException("请打开实例所属项目。");
        projectDb.Refresh();
        var path=PrefabPath(target) ?? throw new FileNotFoundException("未找到关联的预制体。");
        var asset=Asset(path);
        if (asset.Id!=target.PrefabId || !NativePackage(path) ||
            File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("仅支持项目中已关联的原生预制体。");
        if (!apply)
        {
            var current=Stamp(path);
            var result=PrefabAsset.Load(asset).RefreshInstance(Scene,target);
            prefabVersions[asset.Id]=current;
            return result;
        }
        if (Scene.DescendantsOf(target).Any(o=>o.Source is World.Camera or World.Light))
            throw new InvalidOperationException("预制体不能包含主摄像机或平行光。");
        string staging=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            PrefabAsset.Save(Scene,target,staging);
            if (Stamp(path)!=prefabVersions[asset.Id] || Asset(path).Id!=target.PrefabId)
                throw new IOException("预制体已在外部修改，请先还原或另存新预制体。");
            File.Move(staging,path,true);
            prefabVersions[asset.Id]=Stamp(path);
        }
        finally { if(File.Exists(staging)) File.Delete(staging); }
        return target;
    }

    public object Message(string kind, string device)
    {
        var ids=affected;
        affected=null;
        var references = new ReferenceChoices(Scene);
        static string ComponentName(GameObject node, Component c) => c switch
        {
            HudComponent { Widget: {} widget } => widget.Kind + "Component",
            HudComponent { Kind: HudKind.Label } when node.Get<RectTransformComponent>() != null => "TextComponent",
            HudComponent { Kind: HudKind.Button } => "ButtonComponent",
            UiControllerComponent ui => ui.Kind + "Component",
            _ => c.GetType().Name
        };
        object Description(GameObject node, Component c) => new
        {
            name = c is ScriptComponent script ? script.ClassName : ComponentName(node,c),
            fields = properties.Describe(c,ProjectRoot,Asset,references,node.Get<RectTransformComponent>() != null,node).ToArray()
        };
        var indices = Scene.Objects.Select((node,i) => (node,i)).ToDictionary(x => x.node, x => x.i);
        var nodes = Scene.Objects.Select(node => new
        {
            name = node.Name, parent = node.Parent == null ? -1 : indices[node.Parent], prefab=PrefabPath(node),
            canEditAnchors = UiLayout.CanEditAnchors(node),
            source = node.Source, enabled = node.Enabled, meshes = node.Meshes.Count,
            triangles = node.Meshes.Sum(mesh => (long)mesh.Indices.Length / 3),
            components = node.Components.Select(c => ComponentName(node,c)), properties = node.Components.Select(c => Description(node,c)).ToArray(),
            values = new[] { node.Position.X, node.Position.Y, node.Position.Z, node.Rotation.X, node.Rotation.Y,
                node.Rotation.Z, node.Scale.X, node.Scale.Y, node.Scale.Z }
        }).ToArray();
        return new { kind, name = Scene.Name, nodes, references=references.Options, id = Selected, path = FilePath, projectRoot = ProjectRoot, projectFile = ProjectFile, projectExplicit = ExplicitProject, device,
            preferences = kind == "loaded" ? EditorPreferences.Message() : (JsonElement?)null,
            template = projectDb?.Template ?? "3d", ortho = MainCamera.Get<CameraProjectionComponent>()?.Orthographic == true,
            ids, assetPath = TakeCreatedAsset(), canUndo = CanUndo, canRedo = CanRedo, dirty = Dirty };
    }

    void BeginDragEdit(bool record)
    {
        if (record) Commit(Capture(true));
        else if (!Dirty) { revision = ++serial; redo.Clear(); }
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
        BeginDragEdit(record);
        rect.AnchoredPosition = anchoredPosition;
        if (z.HasValue) Object.Position = Object.Position with { Z = z.Value };
    }

    public void Edit(JsonElement data, bool record)
    {
        var target = Scene.Objects[data.GetProperty("id").GetInt32()];
        var v = data.GetProperty("values").Deserialize<float[]>();
        bool enabled = data.GetProperty("enabled").GetBoolean();
        if (v is not {Length:9} || v.Any(n => !float.IsFinite(n))) throw new InvalidDataException("无效的变换。");
        BeginDragEdit(record);
        target.Position = new(v[0],v[1],v[2]);
        target.Rotation = new(v[3],v[4],v[5]);
        target.Scale = new(v[6],v[7],v[8]);
        target.Enabled = enabled;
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
            Commit(Capture(true));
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

    public void Change(string op, JsonElement data, FlyCamera camera)
    {
        GameObject Node(int index) => (uint)index < Scene.Objects.Count ? Scene.Objects[index] :
            throw new InvalidOperationException("所选对象已不存在。");
        string Text(string k) => data.GetProperty(k).GetString() ?? "";
        int Number(string k) => data.GetProperty(k).GetInt32();
        var target = data.TryGetProperty("id", out var id) ? Node(id.GetInt32()) : Object;
        affected=null;
        if(op=="applyPrefab")
        {
            if(!data.GetProperty("confirmed").GetBoolean()) throw new InvalidOperationException("请确认更新预制体。");
            UpdatePrefab(target,true);
            CuiGuang.Debug.Log("已更新预制体，其他实例可通过还原同步。");
            return;
        }
        if (op == "createAsset")
        {
            var type = Text("type");
            if (type=="resource")
            {
                if (ProjectRoot.Length==0) throw new InvalidOperationException("请先新建或打开项目。");
                string name = ValidateAssetName(Text("name"),false);
                var project = ResourceDatabase();
                string? material = data.TryGetProperty("parentMaterial",out var source) ? source.GetString() : null;
                createdAsset = ResourceFiles.Create(project,Text("directory"),name,Text("extension"),material);
                return;
            }
            var templates=new AssetTemplates();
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
                    projectDb?.Refresh();
                    target.PrefabId=created.Id;
                    prefabVersions[created.Id]=Stamp(created.Path);
                }
                else
                {
                    var attached=new ScriptComponent { ClassName=Path.GetFileNameWithoutExtension(created.Path), AssetPath=created.Id };
                    templates.Bind(attached);
                    target.Add(attached);
                }
                Selected = Scene.Objects.IndexOf(target);
                Commit(previous);
            }
            createdAsset = created.Path;
            return;
        }
        GameObject? Parent() => data.TryGetProperty("parent", out var p) && p.GetInt32() >= 0 ? Node(p.GetInt32()) : null;
        var before = Capture(true);
        try
        {
            if (data.TryGetProperty("ids",out var ids) && ids.ValueKind==JsonValueKind.Array && ids.GetArrayLength()>1)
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
                        var fallback=group[0].Parent ?? MainCamera;
                        foreach(var obj in group) if(!Scene.RemoveTree(obj)) throw new InvalidOperationException("对象不可删除。");
                        group=[fallback];
                        break;
                    case "reparent":
                        var destination=Parent();
                        foreach(var obj in group) if(!Scene.Reparent(obj,destination,UiLayout.KeepWorldOnDrop(obj,destination)))
                            throw new InvalidOperationException("无法设置父级，已取消整组操作。");
                        break;
                    case "enabled": foreach(var obj in group) obj.Enabled=data.GetProperty("value").GetBoolean(); break;
                    case "reset": foreach(var obj in group) { obj.Position=obj.Rotation=Vector3.Zero; obj.Scale=Vector3.One; } break;
                    case "addComponent": foreach(var obj in group) Add(obj,Text("type")); break;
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
                case "revertPrefab": target=UpdatePrefab(target,false); break;
                case "create":
                    var shape = Text("shape");
                    int count = Scene.Objects.Count;
                    target = SceneObjectFactory.Create(Scene, shape, Parent());
                    if (Scene.Objects.Count == count)
                    {
                        Selected = Scene.Objects.IndexOf(target);
                        CuiGuang.Debug.Log(shape == "camera" ? "已选中主摄像机。使用 Ctrl+Shift+F 对齐当前视角。" : $"已选中 {target.Name}。");
                        return;
                    }
                    break;
                case "import":
                    var item = ModelLoader.Load(Path.GetFullPath(Text("path")));
                    item.AssetId = Asset(Text("path")).Id;
                    var parent = Parent();
                    string name = item.Name;
                    var names = Scene.ChildrenOf(parent).Select(o => o.Name).ToHashSet();
                    for (int i = 1; names.Contains(item.Name); i++) item.Name = $"{name} ({i})";
                    Scene.Objects.Add(item);
                    if (parent != null && !Scene.Reparent(item, parent, false)) throw new InvalidOperationException("无法设置父级。");
                    target = item;
                    break;
                case "instantiate":
                    var asset = Asset(Text("path"));
                    if (asset.Extension!=".prefab") throw new InvalidDataException("请选择预制体。");
                    if (NativePackage(asset.Path))
                    {
                        target=PrefabAsset.Load(asset).Instantiate(Scene, Parent());
                        if(asset.Id!="" && projectDb?.Find(asset.Id)==null) projectDb?.Refresh();
                    }
                    else
                    {
                        var imported=UnityImport.Read(asset.Path);
                        var objects=imported.Scene.Objects.Where(x=>x.Source is not (World.Light or World.Camera)).ToList();
                        target=objects.Single(o=>o.Parent==null);
                        Scene.Objects.AddRange(objects);
                        if (!Scene.Reparent(target,Parent(),false)) throw new InvalidDataException("无法放置预制体。");
                        foreach(var note in imported.Notes.Take(10)) CuiGuang.Debug.Log(note);
                    }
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
                        MaterialAsset.Load(material).Apply(target,"");
                        break;
                    }
                    var (materialId,surface)=ResourceFiles.LoadSurface(ResourceDatabase(),material);
                    surface.Apply(target,materialId);
                    break;
                case "attachScript":
                    var source=Asset(Text("path"));
                    if (source.Id=="" && source.Extension==".cs" && ExplicitProject)
                        source=ProjectDatabase.Open(ProjectFile).At(source.Path) ?? source;
                    if (source.Extension!=".cs" || source.Id=="") throw new InvalidDataException("请打开工程，将脚本放入 Assets 后刷新资源索引。");
                    properties.Remember(source);
                    var registry=ScriptCatalog();
                    var selected=data.TryGetProperty("className",out var className) ? className.GetString() : null;
                    var requested=registry.FromFile(source.Path,selected);
                    target.Components.AddRange(registry.Plan(target,requested));
                    break;
                case "rename":
                    string newName = Text("name").Trim();
                    if (newName.Length is 0 or > 256 || newName.Any(char.IsControl)) throw new InvalidDataException("请输入有效名称。");
                    target.Name = newName;
                    break;
                case "duplicate": target = Scene.DuplicateTree(target); break;
                case "delete":
                    var fallback = target.Parent ?? MainCamera;
                    if (!Scene.RemoveTree(target)) throw new InvalidOperationException("场景必须保留主摄像机和太阳光。");
                    target = fallback;
                    break;
                case "reparent":
                    var nextParent = Parent();
                    if (!Scene.Reparent(target,nextParent,UiLayout.KeepWorldOnDrop(target,nextParent)))
                        throw new InvalidOperationException("无法重新设置父级，可能存在循环或不可逆变换。");
                    break;
                case "alignCamera":
                    target = MainCamera;
                    target.Position = camera.Position;
                    target.Rotation = new(camera.Pitch / GameObject.Rad, camera.Yaw / GameObject.Rad, 0);
                    var lens = target.Components.OfType<CameraProjectionComponent>().FirstOrDefault();
                    if (camera.Orthographic || lens != null)
                    {
                        lens ??= target.Add(new CameraProjectionComponent());
                        lens.Enabled=true;
                        lens.Orthographic=camera.Orthographic;
                        if (camera.Orthographic) lens.OrthographicSize=camera.OrthoHeight*.5f;
                    }
                    break;
                case "addComponent": Add(target, Text("type")); break;
                case "anchorPreset":
                    if (!UiLayout.ApplyAnchorPreset(target,Number("horizontal"),Number("vertical"),
                        data.GetProperty("width").GetSingle(),data.GetProperty("height").GetSingle(),
                        data.TryGetProperty("reset",out var reset) && reset.GetBoolean())) return;
                    break;
                case "removeComponent":
                    int index=Number("index");
                    if (target.Components.Any(c=>c is ScriptComponent) || target.Components[index] is RectTransformComponent or CanvasComponent or UiControllerComponent)
                        ScriptCatalog().CheckRemoval(target,target.Components[index]);
                    if (target.Components[index] is ParticlesComponent) target.AssetLinks.Remove(".cgfx");
                    target.Components.RemoveAt(index);
                    break;
                case "property":
                    var c = target.Components[Number("index")];
                    properties.Set(c,Text("name"),data.GetProperty("value").ToString(),ProjectRoot,Asset,Scene,target);
                    break;
                default: throw new InvalidOperationException("无法识别的操作 " + op);
            }
            if (Scene.Objects.Count > 10000) throw new InvalidOperationException("场景最多支持 10000 个对象。");
            Selected = Scene.Objects.IndexOf(target);
            Commit(before);
        }
        catch { Restore(before); throw; }
    }

    static void Add(GameObject o, string type)
    {
        if (type is "Text" or "Canvas" || UiWidgets.Known(type))
        {
            SceneObjectFactory.AddUIComponent(o, SceneObjectFactory.CreateUIComponent(type));
            return;
        }
        Component c = type switch
        {
            "BoxCollider" => new ColliderComponent(), "SphereCollider" => new ColliderComponent { Shape = CollisionShape.Sphere },
            "Rigidbody" => new RigidBodyComponent(), "Rotate" => new RotateComponent(), "Bob" => new BobComponent(),
            "Light" => new PointLightComponent(), "SpotLight" => new SpotLightComponent(), "AudioSource" => new AudioSourceComponent(),
            "CharacterController" => new CharacterComponent(), "FollowCamera" => new CameraFollowComponent(),
            "Particles" => new ParticlesComponent(), "Pickup" => new PickupComponent(), "HUD" => new HudComponent(),
            "LODGroup" => new LodGroupComponent(), "Environment" => new EnvironmentComponent(),
            "VideoPlayer" => new VideoPlayerComponent(),
            "RectTransform" => new RectTransformComponent(), "VisualLogic" => new VisualLogicComponent(),
            "Timeline" => new TimelineComponent(), "MaterialGraph" => new MaterialGraphComponent(),
            "Animator" => new AnimatorComponent(), "NavMeshAgent" => new NavAgentComponent(),
            "NetworkRoom" => new Networking.NetworkRoomComponent(),
            "NetworkTransform" => new Networking.NetworkTransform(),
            "NetworkAnimator" => new Networking.NetworkAnimator(),
            _ => throw new InvalidDataException("未知组件。")
        };
        if (o.Components.Any(existing => existing.GetType() == c.GetType()) && c is not (HudComponent or ColliderComponent or VisualLogicComponent))
            throw new InvalidOperationException("对象已包含该组件。");
        if (c is CharacterComponent)
        {
            if (!o.Components.OfType<ColliderComponent>().Any()) o.Add(new ColliderComponent());
            if (!o.Components.OfType<RigidBodyComponent>().Any()) o.Add(new RigidBodyComponent());
        }
        o.Add(c);
    }
}
