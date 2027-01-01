using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using CuiGuang.Core;
using CuiGuang.StudioBridge;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    EditorPage EditRig2D(ProjectAsset asset)
    {
        var editor = new RigEditor(project!.Root, asset.Path);
        return new EditorPage(new PlayViewport { Child = editor }, () => editor.Dirty,
            editor.Save, editor.Dispose, editor.Undo, editor.Redo);
    }
}

internal sealed partial class RigEditor : DockPanel, IDisposable
{
    const string Panel = "#212731", Bar = "#282F3A", Ink = "#AFBDCD", Mint = "#66DCC2", Picked = "#254E61";
    readonly string root;
    string documentPath;
    readonly Rig2DPreview preview;
    readonly Board board;
    readonly RigTimeline timeline;
    readonly DockPanel lower = new();
    readonly StackPanel hierarchy = new(), inspector = new();
    readonly ScrollViewer treeScroll;
    readonly TextBlock counter = Text("", Ink, 12), hint = Text("", Ink, 11.5), title = Text("", Mint, 12, true);
    TextBlock? poseLabel;
    readonly Button setupButton, animateButton, rotateButton, moveButton, drawButton, overlayButton, playButton,
        clipButton, loopButton, insertButton, removeKey, boneList, slotList;
    readonly DispatcherTimer timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    readonly Stopwatch clock = new();
    Rig2D rig;
    RigBone2D Bone => rig.Bones[bone];
    RigClip2D CurrentClip => rig.Clips[clip];
    RigKey2D? KeyAtTime => CurrentClip.Keys.Find(k => k.Bone == Bone.Name && k.Time == time);
    int bone, clip, slot = -1;
    float time;
    bool setup, layers, move, drawing, overlay = true;
    bool Playing => timer.IsEnabled;

    // A drag commits once on release. Reuse the encoded document between edits,
    // and bound history by memory as well as by the number of undo steps.
    sealed record State(byte[] Data, int Bone, int Slot, int CurrentClip, float Time, bool Setup, bool Layers);
    readonly List<State> past = [], future = [];
    byte[] data, saved;
    string revision;
    internal bool Dirty => !ReferenceEquals(data, saved) && !data.AsSpan().SequenceEqual(saved);
    State Current => new(data, bone, slot, clip, time, setup, layers);
    byte[] Encode() => JsonSerializer.SerializeToUtf8Bytes(rig, Rig2D.Json);

    internal RigEditor(string root, string path)
    {
        this.root = root;
        documentPath = path;
        rig = Rig2D.Load(path);
        revision = rig.Revision;
        data = saved = Encode();
        preview = new(root);
        board = new Board(this);
        timeline = new RigTimeline(Seek, MoveKey);
        Background = B("#141921");
        LastChildFill = true;
        Focusable = true;
        ClipToBounds = true;
        setupButton = Btn("绑定", "编辑骨架与附件", () => Mode(true), 56);
        animateButton = Btn("动画", "姿势变化自动写入当前帧", () => Mode(false), 56);
        rotateButton = Btn(Caption("rotate", "旋转"), "沿骨骼拖动旋转  E", () => SelectTool(false));
        moveButton = Btn(Caption("move", "移动"), "拖动关节或附件  W", () => SelectTool(true));
        drawButton = Btn(Caption("plus", "画骨"), "在画布拖出子骨，靠近父骨末端会自动吸附  N", DrawTool);
        overlayButton = Btn(Caption("eye", "骨骼"), "显示或隐藏骨骼  B", ToggleBones);
        var actions = Row(setupButton, animateButton, Line(), moveButton, rotateButton, drawButton, Line(), overlayButton,
            Tool("expand", "适合窗口  F", board.Fit), Line(),
            Btn(Caption("import", "立绘建角", Mint), "单张 PNG 自动拆图、补全、蒙皮和生成动作", ImportPortrait),
            WeightMenu(), IkMenu(), MotionMenu(), TemplateMenu(), SpineMenu());
        AddEdge(Box(Docked(actions.Margin(8), null, title.Margin(10)), Bar, 42), Dock.Top);
        AddEdge(Box(hint.Margin(12), Panel, 27), Dock.Bottom);

        playButton = Tool("play", "播放 / 暂停  空格", TogglePlayback, 34);
        clipButton = Btn("", "切换动作", ChooseClip, 130);
        loopButton = Btn("循环", "切换循环或单次播放", () => Edit(() => CurrentClip.Loop = !CurrentClip.Loop));
        insertButton = Btn(Caption("plus", "关键帧", Mint), "记录当前关节姿态  K", InsertKey);
        removeKey = Tool("trash", "删除当前关键帧  Delete", DeleteKey);
        counter.Width = 127;
        var transport = Row(clipButton, Tool("plus", "新建空动作", AddClip),
            Tool("panels", "复制动作", DuplicateClip), Tool("trash", "删除动作", DeleteClip), Line(),
            Btn("◀", "上一个关键帧", () => NextKey(-1), 31), playButton,
            Tool("right", "下一个关键帧", () => NextKey(1)), loopButton, counter.Margin(10), Line(), insertButton, removeKey);
        var strip = Box(transport.Margin(8), Bar, 37);
        SetDock(strip, Dock.Top);
        lower.Children.Add(strip);
        lower.Children.Add(timeline);
        lower.Height = 190;
        AddEdge(lower, Dock.Bottom);
        SizeChanged += (_, _) => lower.Height = Math.Clamp(ActualHeight * .29, 155, 220);

        boneList = Btn("骨骼", "查看父子层级", () => ShowLayers(false), 74);
        slotList = Btn("附件", "图层从上到下，点击编辑绑定", () => ShowLayers(true), 74);
        treeScroll = Scroll(hierarchy);
        var add = Tool("plus", "添加子骨或附件", () => { if (layers) AddSlot(); else AddBone(); });
        var left = Below(Box(Row(boneList, slotList, add).Margin(7), Bar, 36), treeScroll);
        AddEdge(new Border { Width = 205, Background = B(Panel), Child = left }, Dock.Left);
        AddEdge(new Border { Width = 248, Background = B(Panel), Child = Scroll(inspector.Margin(12, 7)) }, Dock.Right);
        Children.Add(board);
        timer.Tick += Tick;
        IsVisibleChanged += (_, _) => { if (!IsVisible && Playing) { Stop(); Inspect(); } };
        PreviewKeyDown += Shortcut;
        Refresh();
    }

    void AddEdge(UIElement element, Dock dock)
    {
        SetDock(element, dock);
        Children.Add(element);
    }

    internal void Save(string path)
    {
        board.Finish();
        bool existing = File.Exists(path);
        rig.Save(path, overwrite: existing, expectedRevision: existing ? revision : null);
        documentPath = path;
        revision = rig.Revision;
        saved = data;
    }

    void Restore(State state)
    {
        Stop();
        drawing = brushing = false;
        data = state.Data;
        rig = JsonSerializer.Deserialize<Rig2D>(data, Rig2D.Json)!;
        (bone, slot, clip, time, setup, layers) = (state.Bone, state.Slot, state.CurrentClip, state.Time, state.Setup, state.Layers);
        preview.Clear();
        Refresh();
    }

    void Travel(List<State> from, List<State> to)
    {
        board.Finish();
        if (from.Count == 0) return;
        to.Add(Current);
        var target = from[^1];
        from.RemoveAt(from.Count - 1);
        Restore(target);
    }

    internal void Undo() => Travel(past, future);
    internal void Redo() => Travel(future, past);

    void Edit(Action action, bool rebuild = true)
    {
        Stop();
        var before = Current;
        try
        {
            action();
            Commit(before, rebuild);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or FormatException
            or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            Restore(before);
            Error(e.Message);
        }
    }

    void Commit(State before, bool rebuild = true)
    {
        rig.Validate();
        var next = Encode();
        if (!next.AsSpan().SequenceEqual(data))
        {
            past.Add(before);
            while (past.Count > 1 && (past.Count > 60 || past.Sum(x => (long)x.Data.Length) > 32 * 1024 * 1024))
                past.RemoveAt(0);
            future.Clear();
            data = next;
        }
        if (rebuild) Refresh();
        else
        {
            if (!setup && poseLabel != null) poseLabel.Text = PoseCaption;
            Paint();
        }
    }

    void Error(string message)
    {
        hint.Text = message;
        hint.Foreground = B("#FFAC82");
        hint.ToolTip = message;
    }

    void Template(Rig2D template)
    {
        drawing = brushing = false;
        Edit(() =>
        {
            rig = template;
            setup = rig.Slots.Count == 0;
            layers = false;
            overlay = true;
            bone = clip = 0;
            slot = -1;
            time = 0;
            preview.Clear();
        });
        board.Fit();
    }

    void Mode(bool bind)
    {
        Stop();
        setup = bind;
        if (!bind) { layers = false; slot = -1; }
        Refresh();
    }

    void DrawTool()
    {
        drawing = !drawing;
        overlay = true;
        layers = false;
        slot = -1;
        Mode(true);
    }

    void SelectTool(bool translate) { drawing = brushing = false; move = translate; Refresh(); }
    void ToggleBones() { overlay = !overlay; Refresh(); }

    static string Unique(string prefix, IEnumerable<string> existing)
    {
        var names = existing.ToHashSet();
        for (int i = 1; ; i++) if (!names.Contains(prefix + i)) return prefix + i;
    }

    void ChooseClip() => Menu(clipButton, rig.Clips.Select((c, i) => (c.Name, $"{c.Duration:0.###} s",
        (Action)(() => { clip = i; time = 0; Mode(false); }))).ToArray());

    void AddClip() => Edit(() =>
    {
        clip = rig.Clips.Count;
        rig.Clips.Add(new() { Name = Unique("动作 ", rig.Clips.Select(c => c.Name)) });
        time = 0;
        setup = layers = false;
        slot = -1;
    });

    void DuplicateClip() => Edit(() =>
    {
        var copy = JsonSerializer.Deserialize<RigClip2D>(JsonSerializer.Serialize(CurrentClip, Rig2D.Json), Rig2D.Json)!;
        copy.Name = Unique("副本 ", rig.Clips.Select(c => c.Name));
        clip = rig.Clips.Count;
        rig.Clips.Add(copy);
        setup = layers = false;
        slot = -1;
    });

    void DeleteClip()
    {
        if (rig.Clips.Count <= 1) { Error("角色至少需要保留一个动作。"); return; }
        Edit(() => { rig.Clips.RemoveAt(clip); clip = Math.Max(0, clip - 1); time = 0; });
    }

    RigKey2D EnsureKey()
    {
        if (KeyAtTime is { } existing) return existing;
        var key = CurrentClip.Sample(Bone.Name, time);
        CurrentClip.Keys.Add(key);
        return key;
    }

    void InsertKey()
    {
        if (setup) Mode(false);
        Edit(() => EnsureKey());
    }

    void DeleteKey()
    {
        if (!setup && KeyAtTime is { } key) Edit(() => CurrentClip.Keys.Remove(key));
    }

    void MoveKey(int index, float from, float to)
    {
        Seek(index, from);
        if (KeyAtTime is { } key) Edit(() => time = key.Time = Math.Clamp(to, 0, CurrentClip.Duration));
    }

    void Seek(int index, float seconds)
    {
        Stop();
        bool rebuild = setup || index != bone;
        setup = layers = false;
        slot = -1;
        bone = index;
        time = Math.Clamp(seconds, 0, CurrentClip.Duration);
        if (rebuild) Refresh();
        else { Paint(); Inspect(); }
    }

    void NextKey(int direction)
    {
        var track = CurrentClip.Keys.Where(k => k.Bone == Bone.Name).Select(k => k.Time);
        Seek(bone, direction > 0 ? track.Where(t => t > time).DefaultIfEmpty(CurrentClip.Duration).Min()
            : track.Where(t => t < time).DefaultIfEmpty(0).Max());
    }

    void TogglePlayback()
    {
        if (Playing) { Stop(); Refresh(); return; }
        if (setup) Mode(false);
        if (time >= CurrentClip.Duration) time = 0;
        clock.Restart();
        timer.Start();
        Refresh();
    }

    void Stop()
    {
        if (!Playing) return;
        timer.Stop();
        clock.Stop();
        playButton.Content = Icon("play", Mint);
        inspector.IsEnabled = true;
    }

    void Tick(object? sender, EventArgs args)
    {
        time += (float)clock.Elapsed.TotalSeconds;
        clock.Restart();
        if (time >= CurrentClip.Duration)
        {
            if (!CurrentClip.Loop) { Seek(bone, CurrentClip.Duration); return; }
            time %= CurrentClip.Duration;
        }
        Paint();
    }

    void Shortcut(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox || Keyboard.Modifiers != ModifierKeys.None || e.IsRepeat ||
            board.IsMouseCaptured || timeline.IsMouseCaptured) return;
        switch (e.Key)
        {
            case Key.Space: TogglePlayback(); break;
            case Key.F: board.Fit(); break;
            case Key.B: ToggleBones(); break;
            case Key.E: SelectTool(false); break;
            case Key.W: SelectTool(true); break;
            case Key.N: DrawTool(); break;
            case Key.K: InsertKey(); break;
            case Key.Delete: DeleteKey(); break;
            default: return;
        }
        e.Handled = true;
    }

    void Refresh()
    {
        void Mark(Button button, bool on) => button.Background = B(on ? Picked : "Transparent");
        Mark(setupButton, setup);
        Mark(animateButton, !setup);
        if (!setup || layers) drawing = false;
        if (!setup || !layers || slot < 0 || rig.Slots[slot].Mesh == null) brushing = false;
        Mark(weightButton, brushing);
        Mark(drawButton, drawing);
        Mark(moveButton, !drawing && !brushing && move);
        Mark(rotateButton, !drawing && !brushing && !move);
        board.Cursor = drawing || brushing ? Cursors.Cross : Cursors.Arrow;
        Mark(overlayButton, overlay);
        Mark(boneList, !layers);
        Mark(slotList, layers);
        Mark(loopButton, CurrentClip.Loop);
        loopButton.Content = CurrentClip.Loop ? "循环" : "单次";
        clipButton.Content = Docked(null, Icon("down", Ink, 12), Text(CurrentClip.Name, Fg, 12, true));
        clipButton.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        clipButton.Background = B("#171D27");
        playButton.Content = Icon(Playing ? "pause" : "play", Mint);
        inspector.IsEnabled = !Playing;
        title.Text = $"{rig.Bones.Count} 骨骼   /   {rig.Slots.Count} 附件   /   {rig.Ik.Count} IK   /   {rig.Clips.Count} 动作";
        hint.Foreground = B(Ink);
        hint.Text = (setup ? "绑定模式   ·   编辑静止姿势和附件" : "动画模式   ·   调整关节自动打帧")
            + "      " + (drawing ? "拖出子骨，靠近骨尖自动吸附" : move ? "拖动平移" : "拖动旋转")
            + "      中键平移画布      滚轮缩放      F 居中      空格播放";
        hint.ToolTip = null;
        if (brushing) hint.Text = $"权重笔刷   ·   {Bone.Name}      左键增加      Shift + 左键减弱      蓝色 0 → 黄色 1      E 退出";
        else if (!setup && IsTarget(Bone.Name)) hint.Text = "IK 目标   ·   拖动粉色菱形控制末端并自动打帧      B 隐藏骨骼      空格播放";
        Tree();
        Inspect();
        Paint();
    }

    void Paint()
    {
        counter.Text = $"{time:0.000}  /  {CurrentClip.Duration:0.###} 秒";
        insertButton.IsEnabled = setup || KeyAtTime == null;
        removeKey.IsEnabled = !setup && KeyAtTime != null;
        timeline.Update(rig, CurrentClip, bone, time);
        board.InvalidateVisual();
    }

    public void Dispose()
    {
        timer.Stop();
        timer.Tick -= Tick;
    }
}
