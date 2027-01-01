using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;
using UiCanvas = System.Windows.Controls.Canvas;

namespace CuiGuang.Editor;

/// <summary>An isolated prefab tree. No PlaySession, user code or live scene is required.</summary>
internal sealed partial class UiPrefabDesigner
{
    readonly ProjectDatabase? project;
    readonly Func<ScriptLibrary?> library;
    PrefabAsset prefab;
    Scene Tree => prefab.Tree;
    GameObject Root => prefab.Root;
    readonly List<GameObject> selection = [];
    GameObject Current => selection[^1];
    readonly StackPanel tree = new(), properties = new();
    readonly ScrollViewer details;
    readonly Grid content = new(), board = new() { Background = B("#202A37"), ClipToBounds = true };
    readonly GameSurface surface = new() { IsHitTestVisible = false };
    readonly UiCanvas overlay = new() { Background = Brushes.Transparent, Focusable = true };
    readonly TextBlock status = Text("", Soft, 11);
    readonly TextBlock count = Text("", Muted, 11);
    readonly ScrollViewer viewport = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = B("#131619") };
    readonly Grid frame = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly ScaleTransform zoom = new();
    readonly TextBox widthField = new() { Width = 52 }, heightField = new() { Width = 52 };
    readonly HashSet<GameObject> collapsed = [];
    readonly record struct Snapshot(PrefabAsset Asset, int[] Selection, int Revision);
    readonly List<Snapshot> undo = [], redo = [];
    int revision, saved, next;
    bool refreshing, disposed, showSafe = true, snap = true;
    float width = 1280, height = 720;
    double zoomLevel;
    UiView view;
    UiVisualState? buttonState;
    readonly DispatcherTimer motionTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    readonly System.Diagnostics.Stopwatch motionClock = new();
    PrefabAsset? animationDraft;
    UiTransition? motion;
    double motionLength;
    int section;
    static readonly (string Label, string Key)[] Controls =
    [
        ("面板", "panel"), ("文字", "tmpText"), ("按钮", "button"), ("图片", "image"), ("原始图片", "rawImage"),
        ("开关", "toggle"), ("滑动条", "slider"), ("输入框", "inputField"), ("滚动列表", "scrollView"),
        ("水平布局", "horizontalLayoutGroup"), ("垂直布局", "verticalLayoutGroup"), ("网格布局", "gridLayoutGroup")
    ];

    internal UiPrefabDesigner(PrefabAsset asset, ProjectDatabase? db, Func<ScriptLibrary?> scripts)
    {
        prefab = asset;
        project = db;
        library = scripts;
        selection.Add(Root);
        content.Tag = this;
        var inputs = new ResourceDictionary { Source = new Uri("/CuiGuang.Editor;component/Settings/Controls.xaml", UriKind.Relative) };
        foreach (var key in new[] { typeof(ComboBox), typeof(ComboBoxItem) })
            content.Resources.Add(key, inputs[key]);
        details = Scroll(properties);
        surface.PreviewButtonState = hud => Current.Components.Contains(hud) ? buttonState : null;
        board.Children.Add(surface);
        board.Children.Add(overlay);
        board.LayoutTransform = zoom;
        frame.Children.Add(board);
        viewport.Content = frame;
        viewport.SizeChanged += (_, _) => Fit();
        viewport.PreviewMouseWheel += (_, e) =>
        {
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
            SetZoom(zoom.ScaleX * (e.Delta > 0 ? 1.2 : 1 / 1.2));
            e.Handled = true;
        };
        overlay.MouseLeftButtonDown += BeginDrag;
        overlay.MouseMove += MoveDrag;
        overlay.MouseLeftButtonUp += (_, _) => FinishDrag(true);
        overlay.LostMouseCapture += (_, _) => FinishDrag(false);
        overlay.PreviewKeyDown += OnKey;
        motionTimer.Tick += (_, _) => Animate();

        var left = Below(Box(Docked(Caption("tree", "层级", Accent), count, new Border()).Margin(10), Header, 33),
            Below(Palette(), Scroll(tree)));
        left.Width = 197;
        var right = Below(Tabs(), details);
        right.Width = 273;
        properties.Margin = new(10, 4, 10, 12);
        var middle = new DockPanel();
        var message = Box(status.Margin(10), Header, 28);
        DockPanel.SetDock(message, Dock.Bottom);
        middle.Children.Add(message);
        middle.Children.Add(viewport);
        content.Children.Add(Below(Toolbar(), Docked(Box(left), Box(right), middle)));
        content.Loaded += (_, _) => { Fit(); Redraw(true); };
        content.Unloaded += (_, _) => { FinishDrag(false); StopMotion(); };
        SetDevice(width, height);
        Refresh();
    }

    public EditorPage Page() => new(content, () => revision != saved || drag?.Moved == true, path =>
    {
        FinishDrag(true);
        if (project != null && Root.UiClass != null && !System.IO.File.Exists(path))
            UiPrefabScripts.Create(project.Root, path, prefab);
        else PrefabAsset.Save(Tree, Root, path);
        saved = revision;
    }, () =>
    {
        disposed = true;
        StopMotion();
        surface.Dispose();
        undo.Clear();
        redo.Clear();
    }, () => Step(false), () => Step(true));

    Snapshot Capture() => new(prefab.Clone(), selection.Select(node => Tree.Objects.IndexOf(node)).ToArray(), revision);
    void Restore(Snapshot snapshot)
    {
        prefab = snapshot.Asset;
        revision = snapshot.Revision;
        selection.Clear();
        selection.AddRange(snapshot.Selection.Select(i => Tree.Objects[i]));
        collapsed.Clear();
    }

    void Commit(Snapshot before)
    {
        undo.Add(before);
        if (undo.Count > 60) undo.RemoveAt(0);
        revision = ++next;
        redo.Clear();
    }

    void Step(bool forward)
    {
        FinishDrag(false);
        var from = forward ? redo : undo;
        if (from.Count == 0) return;
        (forward ? undo : redo).Add(Capture());
        Restore(from[^1]);
        from.RemoveAt(from.Count - 1);
        Refresh();
    }

    void Edit(Action change, bool rebuild = true)
    {
        if (refreshing || disposed) return;
        FinishDrag(true);
        StopMotion();
        var before = Capture();
        try
        {
            change();
            Tree.NotifyStructureChanged();
        }
        catch (Exception ex)
        {
            Restore(before);
            Refresh();
            Notice(ex.GetBaseException().Message, true);
            return;
        }
        Commit(before);
        if (rebuild) Refresh();
        else { Hierarchy(); Redraw(true); }
    }

    void Notice(string text, bool warning = false)
    {
        status.Text = text;
        status.ToolTip = text;
        status.Foreground = B(warning ? SelectedGold : Soft);
    }

    void Select(GameObject target, bool multi = false)
    {
        SetSelection(target, multi);
        Refresh();
        details.ScrollToTop();
        overlay.Focus();
    }

    void SetSelection(GameObject target, bool multi = false)
    {
        if (!multi) selection.Clear();
        if (!selection.Remove(target) || selection.Count == 0) selection.Add(target);
        foreach (var node in selection)
            for (var p = node.Parent; p != null; p = p.Parent) collapsed.Remove(p);
        buttonState = null;
    }

    void Refresh()
    {
        if (disposed || refreshing) return;
        refreshing = true;
        try
        {
            StopMotion();
            Hierarchy();
            Inspector();
            Redraw(true);
        }
        finally { refreshing = false; }
    }

    void Add(string kind)
    {
        Edit(() =>
        {
            var parent = Current;
            if (parent.Get<RectTransformComponent>() == null)
                throw new InvalidOperationException("请选择具有矩形变换的父节点。");
            // Factory normally adds scene-level Canvas/EventSystem. Take only the
            // control so these helpers cannot become siblings of the prefab root.
            var node = SceneObjectFactory.Create(new Scene(), kind);
            node.Parent = parent;
            Tree.Objects.Add(node);
            string name = node.Name;
            for (int n = 2; parent.Children.Any(o => o != node && o.Name == node.Name); n++)
                node.Name = name + n;
            if (kind == "button")
            {
                var spec = node.Get<HudComponent>()!;
                spec.Text = "按钮";
                spec.ButtonStyle = new();
                node.Get<RectTransformComponent>()!.SizeDelta = new(152, 44);
            }
            if (kind == "tmpText") node.Get<HudComponent>()!.Text = "新文字";
            SetSelection(node);
            section = 0;
        });
    }

    void Duplicate()
    {
        if (Current == Root) return;
        Edit(() =>
        {
            var node = Tree.DuplicateTree(Current);
            if (UiLayout.CanEditAnchors(node)) node.Get<RectTransformComponent>()!.AnchoredPosition += new Vector2(12, -12);
            SetSelection(node);
        });
    }

    void Remove()
    {
        if (selection.Contains(Root)) return;
        Edit(() =>
        {
            var parent = Current.Parent!;
            foreach (var child in selection.ToArray())
                if (Tree.Objects.Contains(child)) Tree.RemoveTree(child);
            SetSelection(Tree.Objects.Contains(parent) ? parent : Root);
        });
    }

    void Reorder(int step)
    {
        if (Current.Parent is not {} parent) return;
        var siblings = parent.Children.ToList();
        int i = siblings.IndexOf(Current) + step;
        if ((uint)i >= siblings.Count) return;
        Edit(() =>
        {
            Tree.ReorderSiblings([Current], siblings[i], step > 0);
            OrderTree();
        });
    }

    void OrderTree()
    {
        // Rendering uses scene order, while generated bindings use child paths.
        var nodes = Tree.DescendantsOf(Root).Prepend(Root).ToArray();
        Tree.Objects.Clear();
        Tree.Objects.AddRange(nodes);
    }

    void Hierarchy()
    {
        tree.Children.Clear();
        count.Text = Tree.Objects.Count.ToString();
        void Branch(GameObject node, int depth)
        {
            var marker = Btn(node.Children.Count == 0 ? "·" : collapsed.Contains(node) ? "▸" : "▾", "展开或折叠", () =>
            {
                if (!collapsed.Remove(node)) collapsed.Add(node);
                Hierarchy();
            }, 20);
            marker.Padding = new(0);
            var button = Btn(Text(node.Name, node.ActiveInHierarchy ? Fg : Muted, 12), node.Name + "    Ctrl 多选 · 拖到另一项下更改父级",
                () => Select(node, Keyboard.Modifiers.HasFlag(ModifierKeys.Control)));
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            Highlight(button, selection.Contains(node));
            button.AllowDrop = true;
            Point? start = null;
            button.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(button);
            button.PreviewMouseMove += (_, e) =>
            {
                if (start is not {} a || e.LeftButton != MouseButtonState.Pressed || node == Root ||
                    (e.GetPosition(button) - a).Length < 6) return;
                start = null;
                DragDrop.DoDragDrop(button, new DataObject(typeof(GameObject), node), DragDropEffects.Move);
            };
            button.Drop += (_, e) =>
            {
                if (e.Data.GetData(typeof(GameObject)) is not GameObject child || !Tree.Objects.Contains(child) ||
                    child == Root || child.Parent == node || !Tree.CanReparent(child, node, false)) return;
                Edit(() =>
                {
                    Tree.Reparent(child, node, false);
                    OrderTree();
                    SetSelection(child);
                });
                e.Handled = true;
            };
            tree.Children.Add(Docked(marker, null, button).Margin(Math.Min(80, 3 + depth * 12), 1, 3));
            if (!collapsed.Contains(node)) foreach (var child in node.Children) Branch(child, depth + 1);
        }
        Branch(Root, 0);
    }

    FrameworkElement Palette()
    {
        var wrap = new WrapPanel();
        foreach (var (label, key) in Controls)
            wrap.Children.Add(Btn("+ " + label, "添加到当前节点下", () => Add(key), 86).Margin(1, 1));
        var ops = Row(Btn("复制", "Ctrl+D", Duplicate), Btn("删除", "删除所选分支", Remove),
            Btn("↑", "向前一层", () => Reorder(-1)), Btn("↓", "向后一层", () => Reorder(1)));
        return Below(wrap.Margin(7, 5), ops.Margin(7, 3));
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        int d = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        switch (e.Key)
        {
            case Key.Escape: FinishDrag(false); break;
            case Key.Delete: Remove(); break;
            case Key.D when ctrl: Duplicate(); break;
            case Key.Z when ctrl: Step(false); break;
            case Key.Y when ctrl: Step(true); break;
            case Key.Left: Nudge(new(-d,0)); break;
            case Key.Right: Nudge(new(d,0)); break;
            case Key.Up: Nudge(new(0,d)); break;
            case Key.Down: Nudge(new(0,-d)); break;
            default: return;
        }
        e.Handled = true;
    }

    void PlayMotion(bool open)
    {
        StopMotion();
        animationDraft = prefab.Clone();
        motion = new UiTransition(animationDraft.Root);
        var timing = Root.Get<CanvasComponent>()?.WindowMotion;
        motionLength = open ? timing?.OpenSeconds ?? .22 : timing?.CloseSeconds ?? .14;
        if (open) motion.Open(); else motion.Close(() => { });
        motionClock.Restart();
        surface.DrawPreview(animationDraft.Tree, true, Project(animationDraft));
        overlay.Children.Clear();
        motionTimer.Start();
    }

    void Animate()
    {
        if (motion == null || animationDraft == null) return;
        var dt = motionClock.Elapsed.TotalSeconds;
        motionClock.Restart();
        motionLength -= dt;
        motion.Tick((float)dt);
        surface.DrawPreview(animationDraft.Tree, false, Project(animationDraft));
        if (motionLength < -.28) { StopMotion(); Redraw(true); }
    }

    void StopMotion()
    {
        motionTimer.Stop();
        motion = null;
        animationDraft = null;
    }
}
