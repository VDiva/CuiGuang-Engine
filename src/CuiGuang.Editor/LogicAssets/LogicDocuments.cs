using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    void OpenAnimationController()
    {
        if (playing) { Log("请先停止运行。"); return; }
        var owner = selected;
        if (owner.AssetLinks.TryGetValue(".cgstate", out var id))
        {
            if (project?.Find(id) is { Extension: ".cgstate" } linked)
                ProjectAction(() => UseResource(linked));
            else Log("找不到已关联的动画控制器，请检查项目资源。");
            return;
        }
        if (owner.Get<AnimatorComponent>() is not { } animator ||
            owner.AssetLinks.Keys.Any(k => k is ".cgclip" or ".cganim"))
        {
            RequestResource(AssetKindOf(".cgstate")!, null);
            return;
        }
        EditInlineLogic(owner, animator, ".cgstate", () => SceneAssetApplication.NewLogicAsset(".cgstate", animator));
    }

    void CreateLogicAsset(string path)
    {
        SceneAssetApplication.NewLogicAsset(Path.GetExtension(path), selected?.Get<AnimatorComponent>()).Save(path, overwrite: false);
    }

    // A Studio model may not be in the last saved scene. Resolve it by project ID
    // only for the initial asset tab, without changing the editor's selection.
    ProjectAsset? animationSource;

    EditorPage EditLogicAsset(ProjectAsset item)
    {
        var data = LogicAsset.Load(item.Path);
        if (data is BlueprintAsset blueprint)
            return new LogicGraph(selected, scene, blueprint) { DebugProjectRoot = ProjectRoot, BlueprintId = item.Id }.Page();
        // Prefer an explicitly supplied or selected actor. An adjacent, same-name
        // GLB lets a controller travel with its preview without storing a path.
        var preview = animationSource;
        if (data is StateMachineAsset && preview == null && selected?.Get<AnimatorComponent>() == null)
            preview = project?.At(Path.ChangeExtension(item.Path, ".glb"));
        if (data is StateMachineAsset && preview is { } source)
        {
            GameObject? model = null;
            try
            {
                if (source.Extension == ".cganim")
                {
                    var actor = new GameObject(source.Name);
                    SceneAssetApplication.ApplyMotion(source, actor);
                    model = actor;
                }
                else model = Resource(source) as GameObject;
            }
            catch (Exception ex) { Log("动画源读取失败，按片段序号编辑  ·  " + ex.GetBaseException().Message); }
            return new LogicForm(data, model) { DebugProjectRoot = ProjectRoot, PreferredActor = selected?.Name, ControllerId = item.Id }.Page();
        }
        return new LogicForm(data, selected) { DebugProjectRoot = ProjectRoot, PreferredActor = selected?.Name, ControllerId = item.Id }.Page();
    }

    static LogicAsset CopyAsset(LogicAsset source) =>
        JsonSerializer.Deserialize<LogicAsset>(JsonSerializer.SerializeToUtf8Bytes(source))!;

    void EditInlineLogic(GameObject owner, Component component, string extension, Func<LogicAsset> read)
    {
        string title = AssetKindOf(extension)!.Label + " · " + owner.Name;
        ShowInlinePage(extension, owner, title, () =>
        {
            var form = new LogicForm(CopyAsset(read()), owner) { DebugProjectRoot = ProjectRoot, PreferredActor = owner.Name };
            return form.Page(data =>
            {
                if (!owner.Components.Contains(component)) throw new InvalidOperationException("该组件已被移除。请另存为资源。");
                data.Validate();
                Remember();
                if (component is AnimatorComponent animator) ((ClipAsset)data).Apply(animator);
                else SceneAssetApplication.Assign((LogicAssetsComponent)component, CopyAsset(data));
                RefreshAll();
            });
        });
    }

    void AddLogicButtons(GameObject owner, Component component, StackPanel settings)
    {
        // Linked assets already have a shared entry in the inspector. Expose only
        // the in-scene copies here, including objects imported from older projects.
        void Entry(string extension, Func<LogicAsset> read)
        {
            if (owner.AssetLinks.ContainsKey(extension)) return;
            string label = AssetKindOf(extension)!.Label;
            settings.Children.Add(Btn("编辑" + label, "修改此对象的配置，或另存为项目资源", () =>
                EditInlineLogic(owner, component, extension, read)));
        }
        if (component is AnimatorComponent animator &&
            !owner.AssetLinks.Keys.Any(k => k is ".cgstate" or ".cgclip" or ".cganim"))
        {
            Entry(".cgclip", () => SceneAssetApplication.NewLogicAsset(".cgclip", animator));
            Entry(".cgstate", () => SceneAssetApplication.NewLogicAsset(".cgstate", animator));
        }
        if (component is not LogicAssetsComponent cfg) return;
        if (cfg.Behavior != null) Entry(".cgbt", () => cfg.Behavior);
        if (cfg.Blackboard != null) Entry(".cgbb", () => cfg.Blackboard);
        if (cfg.Dialogue != null) Entry(".cgdialogue", () => cfg.Dialogue);
        if (cfg.Quest != null) Entry(".cgquest", () => cfg.Quest);
        if (cfg.Skill != null) Entry(".cgskill", () => cfg.Skill);
        if (cfg.Table != null) Entry(".cgtable", () => cfg.Table);
    }

    void CheckLogicAssets(string dir)
    {
        Directory.CreateDirectory(dir);
        var actor = new GameObject("玩法资源测试");
        foreach (var ext in new[] { ".cgbp", ".cgclip", ".cgstate", ".cgbt", ".cgbb", ".cgdialogue", ".cgquest", ".cgskill", ".cgtable" })
        {
            var file = Path.Combine(dir, Guid.NewGuid().ToString("N") + ext);
            CreateLogicAsset(file);
            var item = new ProjectAsset("test", file, false, 0, 0);
            using var editor = EditLogicAsset(item);
            if (editor.Dirty() || editor.Content is Window) throw new InvalidOperationException("未嵌入的逻辑资源 " + ext);
            editor.Content.Measure(new Size(840, 550));
            editor.Content.Arrange(new Rect(0, 0, 840, 550));
            editor.Save(file);
            SceneAssetApplication.ApplyLogicAsset(item, actor);
            SceneAssetApplication.ApplyLogicAsset(item, actor);
        }
        if (actor.Components.Count != 3 || actor.Get<AnimatorComponent>() == null || actor.Get<VisualLogicComponent>() == null ||
            actor.Get<LogicAssetsComponent>() is not { Behavior: not null, Blackboard: not null, Dialogue: not null,
                Quest: not null, Skill: not null, Table: not null }) throw new InvalidOperationException("玩法资源挂载失败。");
        LogicForm.Check();
        var motion = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".cganim");
        CreatePlayAsset(motion);
        var previewModel = new GameObject("动画预览测试");
        SceneAssetApplication.ApplyMotion(new ProjectAsset("motion", motion, false, 0, 0), previewModel);
        LogicForm.CheckPlayback(previewModel);
        CuiGuang.Tables.TablesPanel.SelfTest(dir);
    }
}

// Coalesce typing in one control, but keep graph operations and saved states individually undoable.
sealed class LogicHistory
{
    static readonly JsonSerializerOptions Json = new() { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };
    readonly List<string> undo = [], redo = [];
    Func<LogicAsset>? capture;
    Action<LogicAsset>? restore;
    string current = "", saved = "";
    object? lastInput;
    bool restoring;
    public void Start(Func<LogicAsset> read, Action<LogicAsset> write)
    {
        capture = read;
        restore = write;
        current = saved = JsonSerializer.Serialize(read(), Json);
    }

    public void Changed(object? input = null)
    {
        if (capture == null || restoring) return;
        string next = JsonSerializer.Serialize(capture(), Json);
        if (current == next) return;
        if (input == null || input != lastInput)
        {
            undo.Add(current);
            while (undo.Count > 1 && (undo.Count > 64 || undo.Sum(s => (long)s.Length) > 4_000_000)) undo.RemoveAt(0);
        }
        lastInput = input;
        current = next;
        redo.Clear();
    }

    void Move(List<string> source, List<string> destination)
    {
        if (source.Count == 0) return;
        lastInput = null;
        destination.Add(current);
        current = source[^1];
        source.RemoveAt(source.Count - 1);
        restoring = true;
        try { restore!(JsonSerializer.Deserialize<LogicAsset>(current, Json)!); }
        finally { restoring = false; }
    }

    public EditorPage Page(FrameworkElement content, Action<LogicAsset, string> save, Action? dispose = null) =>
        new(content, () => saved != current, path =>
        {
            var asset = capture!();
            save(asset, path);
            saved = current = JsonSerializer.Serialize(asset, Json);
            lastInput = null;
        }, dispose, () => Move(undo, redo), () => Move(redo, undo));
}
