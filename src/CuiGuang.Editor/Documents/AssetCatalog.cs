using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    enum AssetFamily { Native, Creative, Logic, Play }
    sealed record AssetKind(string Extension, string Label, string Group, string Icon, AssetFamily Family, bool Place = true);
    // UI and ordinary prefabs share the same file format and editor.
    static readonly AssetKind uiPrefab = new(".prefab", "UI 预制体", "基础", "panels", AssetFamily.Native);
    static readonly AssetKind[] assetKinds =
    [
        new(".cgs", "场景", "基础", "scene", AssetFamily.Native, false),
        new(".prefab", "预制体", "基础", "panels", AssetFamily.Native),
        new(".cgbp", "事件蓝图", "基础", "tree", AssetFamily.Logic),
        new(".cs", "C# 脚本", "基础", "console", AssetFamily.Native),
        new(".cgmat", "材质", "基础", "material", AssetFamily.Creative),
        new(".cgmi", "材质实例", "基础", "sphere", AssetFamily.Creative),
        new(".cgclip", "动画序列", "动画与演出", "play", AssetFamily.Logic),
        new(".cgstate", "动画控制器", "动画与演出", "tree", AssetFamily.Logic),
        new(".cganim", "角色动画", "动画与演出", "game", AssetFamily.Play),
        new(".cgrig2d", "2D 骨骼角色", "动画与演出", "tree", AssetFamily.Native),
        new(".cgtimeline", "时间轴", "动画与演出", "clock", AssetFamily.Creative),
        new(".cgui", "UI 界面", "界面与特效", "panels", AssetFamily.Creative),
        new(".cg2d", "2D 工程", "界面与特效", "frame", AssetFamily.Native),
        new(".cgfx", "粒子特效", "界面与特效", "sun", AssetFamily.Play),
        new(".cgworld", "地形与植被", "世界与关卡", "leaf", AssetFamily.Creative),
        new(".cgphys", "物理场景", "世界与关卡", "cube", AssetFamily.Play, false),
        new(".cgnav", "导航网格", "世界与关卡", "grid", AssetFamily.Play, false),
        new(".cgplay", "关卡集", "世界与关卡", "scene", AssetFamily.Play, false),
        new(".cgbt", "AI 行为树", "AI 与玩法", "tree", AssetFamily.Logic),
        new(".cgbb", "AI 黑板", "AI 与玩法", "list", AssetFamily.Logic),
        new(".cgdialogue", "对话树", "AI 与玩法", "tree", AssetFamily.Logic),
        new(".cgquest", "任务配置", "AI 与玩法", "check", AssetFamily.Logic),
        new(".cgskill", "技能配置", "AI 与玩法", "game", AssetFamily.Logic),
        new(".cgtable", "数据表", "AI 与玩法", "grid", AssetFamily.Logic),
        new(".csv", "CSV 表格", "表格", "grid", AssetFamily.Native, false),
        new(".xlsx", "Excel 工作簿", "表格", "list", AssetFamily.Native, false),
        new(".cginput", "输入映射", "项目设置", "game", AssetFamily.Play, false),
        new(".cgaudio", "音频混音", "项目设置", "bars", AssetFamily.Play, false),
        new(".cgdisplay", "画面与辅助", "项目设置", "sliders", AssetFamily.Play, false)
    ];
    static AssetKind? AssetKindOf(string extension) => Array.Find(assetKinds, x => x.Extension == extension);
    static bool SupportsPlacement(ProjectAsset item) => item.IsModel || AssetKindOf(item.Extension)?.Place == true;

    // Called by the Rust Studio bridge. The template writers use exclusive moves and
    // never create .meta files. The caller indexes the asset once it has its final name.
    static void CreateAssetFile(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("创建资源需要绝对路径。");
        path = Path.GetFullPath(path);
        ProjectDatabase.ValidName(Path.GetFileName(path));
        if (Path.Exists(path)) throw new IOException("已有同名资源，请换一个名称。");
        string extension = Path.GetExtension(path).ToLowerInvariant();
        switch (AssetKindOf(extension))
        {
            case { Family: AssetFamily.Play }: CreatePlayAsset(path); break;
            case { Extension: ".cg2d" }: Create2DAsset(path); break;
            case { Extension: ".cgrig2d" }: Rig2D.Sample().Save(path, overwrite:false); break;
            case { Extension: ".xlsx" }: CreateSheetAsset(path); break;
            default: throw new NotSupportedException("无法创建此类型的资源  " + extension);
        }
    }

    MenuItem NewResourceMenu(string? directory)
    {
        var root = new MenuItem { Header = Caption("plus", "新建资源", Accent), InputGestureText = "›" };
        foreach (var group in assetKinds.GroupBy(x => x.Group))
        {
            var owner = root;
            if (group.Key != "基础")
            {
                owner = new() { Header = Caption(group.First().Icon, group.Key), InputGestureText = "›" };
                root.Items.Add(owner);
            }
            void AddOption(AssetKind entry)
            {
                var option = new MenuItem { Header = Caption(entry.Icon, entry.Label), InputGestureText = entry.Extension };
                option.Click += (_, _) => RequestResource(entry, directory);
                owner.Items.Add(option);
            }
            foreach (var entry in group)
            {
                AddOption(entry);
                if (entry.Extension == ".prefab") AddOption(uiPrefab);
            }
            if (group.Key == "基础" && ModelStudioAvailable)
            {
                var model = new MenuItem { Header = Caption("cube", "新建 FBX 模型…"), InputGestureText = ".fbx" };
                model.Click += (_, _) => ProjectAction(() => RequestFbx(directory));
                owner.Items.Add(model);
            }
        }
        return root;
    }

    void RequestResource(AssetKind kind, string? directory, ProjectAsset? parentMaterial = null, GameObject? scriptOwner = null)
    {
        if (project == null) ProjectHub(true);
        if (project == null) return;
        ProjectAction(() =>
        {
            directory ??= CurrentFolder;
            string stem = kind == uiPrefab ? "NewPanel" : kind.Extension == ".cs" ? "NewBehaviourScript" :
                kind.Extension == ".xlsx" && ProjectTables.InFolder(project.Root, directory) ? "Test" : parentMaterial != null
                ? Path.GetFileNameWithoutExtension(parentMaterial.Path) + "_实例" : "新建" + kind.Label;
            bool Taken(string candidate)
            {
                static bool Exists(string file) => Path.Exists(file) || Path.Exists(file + ".meta");
                if (Exists(Path.Combine(directory, candidate + kind.Extension))) return true;
                if (kind != uiPrefab) return false;
                var output = UiPrefabScripts.Output(project.Root, candidate);
                return Exists(output.Code) || Exists(output.Business);
            }
            string proposed = stem;
            for (int i = 1; Taken(proposed); i++) proposed = stem + i;
            if (ProjectNamePrompt("新建" + kind.Label, proposed, kind.Extension) is not string name) return;
            var item = CreateFromTemplate(directory, name, kind, parentMaterial);
            if (scriptOwner != null && scene.Objects.Contains(scriptOwner)) AttachScript(item.Path, scriptOwner);
            Log("已创建  ·  " + item.Name + "    双击编辑");
            if (kind.Extension == ".cgstate") UseResource(item);
        });
    }

    ProjectAsset CreateFromTemplate(string directory, string name, AssetKind kind, ProjectAsset? parent = null) =>
        CreateResourceFile(directory, name, kind.Extension, path => CreateAsset(kind, path, parent), uiGenerated: kind == uiPrefab);

    ProjectAsset CreateResourceFile(string directory, string name, string extension, Action<string> write, bool uiGenerated = false)
    {
        var path = project!.Destination(directory, name + extension);
        if (Path.Exists(path) || Path.Exists(path + ".meta")) throw new IOException("已有同名资源，请换一个名称。");
        write(path);
        SyncProject(generatedPrefab: uiGenerated ? path : null);
        var item = project.At(path) ?? throw new IOException("项目未能识别新资源。");
        RevealCreatedAsset(item);
        return item;
    }

    void RevealCreatedAsset(ProjectAsset item)
    {
        assetFilter.Clear();
        BrowseFolder(Path.GetDirectoryName(item.Path)!);
        if (activePage != null && !drawerOpen) ToggleDrawer();
        else if (activePage == null) ShowPane(Pane.Project);
        if (tiles.Children.OfType<Button>().FirstOrDefault(b => b.Tag is ProjectAsset a && a.Id == item.Id) is { } tile)
        {
            Highlight(tile, true); currentTile = tile;
            Dispatcher.InvokeAsync(() => tile.BringIntoView());
        }
    }

    void CreateAsset(AssetKind kind, string path, ProjectAsset? parent = null)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        switch (kind.Extension)
        {
            case ".cgs":
                var world = World.CreateEditorScene(false); world.Name = name;
                SceneFile.Save(world, path); break;
            case ".prefab" when kind == uiPrefab:
                UiPrefabScripts.Create(project!.Root, path); break;
            case ".prefab":
                var tree = World.CreateEditorScene(false);
                var root = primitives[0].Clone(); root.Name = name;
                tree.Objects.Add(root); PrefabAsset.Save(tree, root, path); break;
            case ".cs": WriteNewScript(path); break;
            case ".cg2d": Create2DAsset(path); break;
            case ".cgrig2d": Rig2D.Sample().Save(path, overwrite:false); break;
            case ".xlsx" when project != null && ProjectTables.InFolder(project.Root, path):
                CuiGuang.Tables.FrameworkSheet.CreateTemplate(path); break;
            case ".csv" or ".xlsx": CreateSheetAsset(path); break;
            case ".cgmi" when parent != null: new MaterialInstanceAsset { ParentId = parent.Id }.Save(path); break;
            default:
                switch (kind.Family)
                {
                    case AssetFamily.Creative: CreateCreativeAsset(path); break;
                    case AssetFamily.Logic: CreateLogicAsset(path); break;
                    case AssetFamily.Play: CreatePlayAsset(path); break;
                    default: throw new NotSupportedException(kind.Label);
                }
                break;
        }
    }

    EditorPage EditAsset(AssetKind kind, ProjectAsset item) => kind.Family switch
    {
        AssetFamily.Creative => EditCreativeAsset(item),
        AssetFamily.Logic => EditLogicAsset(item),
        AssetFamily.Play => EditPlayAsset(item),
        _ when item.Extension == ".prefab" => EditPrefab(item),
        _ when item.Extension == ".cg2d" => Edit2DAsset(item),
        _ when item.Extension == ".cgrig2d" => EditRig2D(item),
        _ when item.Extension is ".xlsx" or ".csv" => EditSheetAsset(item),
        _ => EditText(item)
    };
}
