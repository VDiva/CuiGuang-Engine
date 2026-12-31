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
    void CreateLogicAsset(string path)
    {
        NewLogicAsset(Path.GetExtension(path), selected?.Get<AnimatorComponent>()).Save(path, overwrite: false);
    }

    static LogicAsset NewLogicAsset(string extension, AnimatorComponent? source)
    {
        var data = LogicAsset.Create(extension);
        if (data is ClipAsset clip && source != null)
        {
            clip.Clip = source.Clip;
            clip.Loop = source.Loop;
            clip.Speed = source.Speed;
            clip.FadeSeconds = source.FadeSeconds;
            if (clip is StateMachineAsset state)
                (state.MovingClip, state.JumpClip) = (source.MovingClip, source.JumpClip);
        }
        return data;
    }

    EditorPage EditLogicAsset(ProjectAsset item)
    {
        var data = LogicAsset.Load(item.Path);
        if (data is BlueprintAsset blueprint) return new LogicGraph(selected, scene, blueprint).Page();
        return new LogicForm(data, selected).Page();
    }

    static LogicAsset CopyAsset(LogicAsset source) =>
        JsonSerializer.Deserialize<LogicAsset>(JsonSerializer.SerializeToUtf8Bytes(source))!;

    void AddLogicButtons(GameObject owner, Component component, StackPanel settings)
    {
        // Linked assets already have a shared entry in the inspector. Expose only
        // the in-scene copies here, including objects imported from older projects.
        void Entry(string extension, Func<LogicAsset> read)
        {
            if (owner.AssetLinks.ContainsKey(extension)) return;
            string label = AssetKindOf(extension)!.Label;
            settings.Children.Add(Btn("编辑" + label, "修改此对象的配置，或另存为项目资源", () =>
                ShowInlinePage(extension, owner, label + " · " + owner.Name, () =>
                {
                    var form = new LogicForm(CopyAsset(read()), owner);
                    return form.Page(data =>
                    {
                        if (!owner.Components.Contains(component)) throw new InvalidOperationException("该组件已被移除。请另存为资源。");
                        data.Validate();
                        Remember();
                        if (component is AnimatorComponent animator) ((ClipAsset)data).Apply(animator);
                        else Assign((LogicAssetsComponent)component, CopyAsset(data));
                        RefreshAll();
                    });
                })));
        }
        if (component is AnimatorComponent animator &&
            !owner.AssetLinks.Keys.Any(k => k is ".cgstate" or ".cgclip" or ".cganim"))
        {
            Entry(".cgclip", () => NewLogicAsset(".cgclip", animator));
            Entry(".cgstate", () => NewLogicAsset(".cgstate", animator));
        }
        if (component is not LogicAssetsComponent cfg) return;
        if (cfg.Behavior != null) Entry(".cgbt", () => cfg.Behavior);
        if (cfg.Blackboard != null) Entry(".cgbb", () => cfg.Blackboard);
        if (cfg.Dialogue != null) Entry(".cgdialogue", () => cfg.Dialogue);
        if (cfg.Quest != null) Entry(".cgquest", () => cfg.Quest);
        if (cfg.Skill != null) Entry(".cgskill", () => cfg.Skill);
        if (cfg.Table != null) Entry(".cgtable", () => cfg.Table);
    }

    static void Assign(LogicAssetsComponent config, LogicAsset data)
    {
        switch (data)
        {
            case BehaviorAsset value: config.Behavior = value; break;
            case BlackboardAsset value: config.Blackboard = value; break;
            case DialogueAsset value: config.Dialogue = value; break;
            case QuestAsset value: config.Quest = value; break;
            case SkillAsset value: config.Skill = value; break;
            case TableAsset value: config.Table = value; break;
        }
    }

    GameObject ApplyLogicAsset(ProjectAsset item, GameObject target)
    {
        var data = LogicAsset.Load(item.Path);
        if (data is BlueprintAsset graph) ApplyRules(target, graph.Compile());
        else if (data is ClipAsset clip)
        {
            var animator = target.Components.OfType<AnimatorComponent>().FirstOrDefault() ?? new AnimatorComponent();
            clip.Apply(animator);
            animator.Enabled = true;
            if (!target.Components.Contains(animator)) target.Add(animator);
        }
        else
        {
            var config = target.Components.OfType<LogicAssetsComponent>().FirstOrDefault() ?? target.Add(new LogicAssetsComponent());
            config.Enabled = true;
            Assign(config, data);
        }
        return target;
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
            ApplyLogicAsset(item, actor);
            ApplyLogicAsset(item, actor);
        }
        if (actor.Components.Count != 3 || actor.Get<AnimatorComponent>() == null || actor.Get<VisualLogicComponent>() == null ||
            actor.Get<LogicAssetsComponent>() is not { Behavior: not null, Blackboard: not null, Dialogue: not null,
                Quest: not null, Skill: not null, Table: not null }) throw new InvalidOperationException("玩法资源挂载失败。");
        LogicForm.Check();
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
