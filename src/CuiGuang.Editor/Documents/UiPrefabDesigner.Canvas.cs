using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

internal sealed partial class UiPrefabDesigner
{
    readonly record struct Device(string Name, int Width, int Height, int X, int Top, int Bottom);
    static readonly Device[] Devices =
    [
        new("桌面 16∶9",1280,720,0,0,0), new("全高清",1920,1080,0,0,0),
        new("平板 4∶3",1024,768,0,0,0), new("超宽屏",2560,1080,0,0,0),
        new("手机竖屏",390,844,0,47,34), new("手机横屏",844,390,47,0,21),
        new("小屏手机",360,640,0,24,16)
    ];
    readonly ComboBox devices = new() { Width = 104, ItemsSource = Devices.Select(d => d.Name).Append("自定义").ToArray(), SelectedIndex = 0 };
    readonly TextBlock zoomReadout = Text("100%", Soft, 11);
    Rect Safe
    {
        get
        {
            if ((uint)devices.SelectedIndex < Devices.Length && Devices[devices.SelectedIndex] is { } device &&
                (device.X != 0 || device.Top != 0 || device.Bottom != 0))
                return new(device.X, device.Top, width - device.X * 2, height - device.Top - device.Bottom);
            return new(width * .05, height * .05, width * .9, height * .9);
        }
    }

    FrameworkElement Toolbar()
    {
        var tools = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        void Section(params UIElement[] children) => tools.Children.Add(Row(children).Margin(4, 3));
        devices.SelectionChanged += (_, _) =>
        {
            if ((uint)devices.SelectedIndex < Devices.Length)
            {
                var d = Devices[devices.SelectedIndex];
                SetDevice(d.Width, d.Height);
            }
        };
        void Override()
        {
            if (!int.TryParse(widthField.Text, out int x) || !int.TryParse(heightField.Text, out int y) ||
                x is < 128 or > 4096 || y is < 128 or > 4096)
            {
                Notice("宽高范围为 128 – 4096 像素。", true);
                return;
            }
            devices.SelectedIndex = Devices.Length;
            SetDevice(x,y);
        }
        foreach (var field in new[] { widthField, heightField })
            field.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Override(); e.Handled = true; } };
        Section(Caption("panels", "界面设计", Accent), Line(), devices, widthField.Margin(5), Text("×", Muted),
            heightField.Margin(5), Btn("应用", "预览指定分辨率", Override),
            Btn("↻", "交换宽高", () =>
            {
                if (devices.SelectedIndex is 4 or 5) devices.SelectedIndex = 9 - devices.SelectedIndex;
                else { devices.SelectedIndex = Devices.Length; SetDevice(height, width); }
            }));
        Section(Btn("−", "缩小", () => SetZoom(zoom.ScaleX / 1.25)), zoomReadout.Margin(4),
            Btn("＋", "放大", () => SetZoom(zoom.ScaleX * 1.25)), Btn("适应", "适应窗口", () => SetZoom(0)),
            Toggle("安全区", showSafe, b => { showSafe = b; Redraw(); }),
            Toggle("吸附", snap, b => snap = b));
        string[] align = ["左对齐","水平居中","右对齐","顶对齐","垂直居中","底对齐","水平等距","垂直等距"];
        Button? menu = null;
        menu = Btn("对齐与分布 ▾", "单选对齐父容器，多选以所选控件的外框对齐", () =>
            Menu(menu, align.Select((name, i) => (name, "", (Action)(() => Align(i)))).ToArray()));
        Section(menu);
        return Box(tools.Margin(6, 2), Header);
    }

    void SetDevice(float x, float y)
    {
        FinishDrag(false);
        StopMotion();
        board.Width = width = x;
        board.Height = height = y;
        widthField.Text = x.ToString(CultureInfo.InvariantCulture);
        heightField.Text = y.ToString(CultureInfo.InvariantCulture);
        SetZoom(0);
        if (content.IsLoaded) board.UpdateLayout();
        Redraw(true);
    }
    void SetZoom(double value) { zoomLevel = value <= 0 ? 0 : Math.Clamp(value, .05, 4); Fit(); }

    void Fit()
    {
        double ratio = zoomLevel > 0 ? zoomLevel :
            Math.Clamp(Math.Min((viewport.ActualWidth - 40) / width, (viewport.ActualHeight - 40) / height), .03, 2);
        zoom.ScaleX = zoom.ScaleY = ratio;
        zoomReadout.Text = $"{ratio:P0}";
        if (content.IsLoaded && animationDraft == null) DrawSelection();
    }

    UiView Project(PrefabAsset asset)
    {
        if (UiLayout.IsWorldRoot(asset.Root) && asset.Root.Get<RectTransformComponent>() is { } r &&
            Matrix4x4.Invert(asset.Root.World, out var inverse))
        {
            var size = Vector2.Max(r.SizeDelta, Vector2.One);
            float s = Math.Min(width / size.X, height / size.Y);
            var center = (r.Pivot - new Vector2(.5f)) * size;
            return new(asset.Tree, width, height, inverse * Matrix4x4.CreateTranslation(new Vector3(center,0)),
                Matrix4x4.CreateScale(2*s/width, 2*s/height, .0001f) * Matrix4x4.CreateTranslation(0,0,.5f), false);
        }
        return UiView.Game(asset.Tree, width, height);
    }

    void Redraw(bool rebuild = false)
    {
        if (disposed) return;
        if (animationDraft != null) { StopMotion(); rebuild = true; }
        view = Project(prefab);
        surface.DrawPreview(Tree, rebuild, view);
        DrawSelection();
    }

    static Point Pt(Vector2 p) => new(p.X, p.Y);
    static Vector2 Vec(Point p) => new((float)p.X,(float)p.Y);
    static Rect Bounds(UiQuad q)
    {
        var rect = new Rect(Pt(q.A),Pt(q.C));
        rect.Union(Pt(q.B)); rect.Union(Pt(q.D));
        return rect;
    }

    void DrawSelection()
    {
        overlay.Children.Clear();
        if (disposed || animationDraft != null || !content.IsLoaded) return;
        double px = 1 / zoom.ScaleX;
        var safe = Safe;
        if (showSafe)
        {
            var frame = new Rectangle { Width = safe.Width, Height = safe.Height, Stroke = B("#B370DCC3"),
                StrokeThickness = px, StrokeDashArray = [5, 4], IsHitTestVisible = false };
            Canvas.SetLeft(frame, safe.Left);
            Canvas.SetTop(frame, safe.Top);
            overlay.Children.Add(frame);
        }
        foreach (var node in selection)
        {
            if (!view.TryProject(node, out var q)) continue;
            var points = new[] { q.A,q.B,q.C,q.D };
            if (points.Any(p => !float.IsFinite(p.LengthSquared()))) continue;
            var line = new Polygon { Stroke = B(node == Current ? Accent : "#70DCC3"), StrokeThickness = px * 1.5,
                Points = new PointCollection(points.Select(Pt)), IsHitTestVisible = false };
            overlay.Children.Add(line);
            if (selection.Count != 1 || !UiLayout.CanEditAnchors(node)) continue;
            for (int i = 0; i < 8; i++)
            {
                var p = (i & 1) == 0 ? points[i/2] : (points[i/2] + points[(i/2+1)%4]) * .5f;
                var grip = new Rectangle { Width = 10*px, Height = 10*px, Tag = i, Stroke = B(Accent), Fill = B(Dark),
                    StrokeThickness = px * 1.5, Cursor = (i % 4) switch
                    { 0 => Cursors.SizeNWSE, 1 => Cursors.SizeNS, 2 => Cursors.SizeNESW, _ => Cursors.SizeWE } };
                Canvas.SetLeft(grip,p.X-5*px);
                Canvas.SetTop(grip,p.Y-5*px);
                overlay.Children.Add(grip);
            }
        }
        if (!view.TryProject(Current, out var active))
        {
            Notice($"{Current.Name}    ·    已隐藏或尺寸为零，可在右侧调整属性。", true);
            return;
        }
        var bounds = Bounds(active);
        var box = active.Box;
        bool outside = !new Rect(0,0,width,height).Contains(bounds);
        bool beyondSafe = showSafe && Current != Root && !safe.Contains(bounds);
        string prefix = selection.Count > 1 ? $"已选 {selection.Count} 项" : Current.Name;
        string note = outside ? "超出画幅" : beyondSafe ? "超出安全区" :
            !UiLayout.CanEditAnchors(Current) ? "位置由画布或布局组控制" : "拖动边角调整尺寸  ·  Ctrl 多选";
        Notice($"{prefix}    {box.Width / box.Scale:0.#} × {box.Height / box.Scale:0.#}    ·    {note}", outside || beyondSafe);
    }

    sealed record Grip(GameObject Node, RectTransformComponent Rect, UiQuad Quad, Vector2 Start, Vector2 Size);
    sealed class Drag(Snapshot before, Grip[] grips, int handle, Vector2 origin)
    {
        public readonly Snapshot Before = before;
        public readonly Grip[] Grips = grips;
        public readonly int Handle = handle;
        public readonly Vector2 Origin = origin;
        public bool Moved;
    }
    Drag? drag;

    Grip[] Editable()
    {
        var list = new List<Grip>();
        foreach (var node in selection)
        {
            if (!UiLayout.CanEditAnchors(node) || node.Get<RectTransformComponent>() is not { } rect ||
                !view.TryProject(node, out var quad)) return [];
            for (var p = node.Parent; p != null; p = p.Parent) if (selection.Contains(p)) return [];
            list.Add(new(node,rect,quad,rect.AnchoredPosition,rect.SizeDelta));
        }
        return list.ToArray();
    }

    void BeginDrag(object sender, MouseButtonEventArgs e)
    {
        if (animationDraft != null) Redraw(true);
        overlay.Focus();
        int handle = e.OriginalSource is Rectangle { Tag: int index } ? index : -1;
        var point = e.GetPosition(overlay);
        if (handle < 0)
        {
            var hit = surface.PickPreview(point) ?? Root;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { Select(hit,true); return; }
            if (!selection.Contains(hit)) Select(hit);
        }
        var grips = Editable();
        if (grips.Length != 0 && overlay.CaptureMouse()) drag = new(Capture(), grips, handle, Vec(point));
        e.Handled = true;
    }

    void MoveDrag(object sender, MouseEventArgs e)
    {
        if (drag is not { } d) return;
        var point = Vec(e.GetPosition(overlay));
        if (!d.Moved && (point - d.Origin).Length() * zoom.ScaleX < 2) return;
        d.Moved = true;
        bool grid = snap != Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        foreach (var g in d.Grips)
        {
            if (!g.Quad.TryDrag(d.Origin, point, out var delta)) continue;
            if (grid) delta = new(MathF.Round(delta.X / 4)*4, MathF.Round(delta.Y / 4)*4);
            if (d.Handle < 0) g.Rect.AnchoredPosition = g.Start + delta;
            else Resize(g,d.Handle,delta);
        }
        Redraw();
    }

    // Resize in local coordinates. Transform the pivot shift back into parent space
    // so that the opposite edge stays in place for rotated and mirrored controls.
    static void Resize(Grip g, int handle, Vector2 delta)
    {
        if (!Matrix4x4.Invert(g.Quad.ParentToWorld, out var parentInverse)) return;
        var local = g.Quad.LocalToWorld * parentInverse;
        if (!Matrix4x4.Invert(local, out var inverse)) return;
        var diff = Vector3.TransformNormal(new(delta,0), inverse);
        int x = handle is 0 or 6 or 7 ? -1 : handle is 2 or 3 or 4 ? 1 : 0;
        int y = handle is 0 or 1 or 2 ? 1 : handle is 4 or 5 or 6 ? -1 : 0;
        var box = g.Quad.Box;
        var extent = new Vector2(box.Width, box.Height) / box.Scale;
        var size = Vector2.Max(Vector2.One - extent, new Vector2(x * diff.X, y * diff.Y));
        var shift = size * (g.Rect.Pivot - new Vector2(x < 0 ? 1 : 0, y < 0 ? 1 : 0));
        var translated = Vector3.TransformNormal(new(shift,0), local);
        g.Rect.SizeDelta = g.Size + size;
        g.Rect.AnchoredPosition = g.Start + new Vector2(translated.X, translated.Y);
    }

    void FinishDrag(bool keep)
    {
        if (drag is not { } d) return;
        drag = null;
        overlay.ReleaseMouseCapture();
        if (!d.Moved) return;
        if (keep) Commit(d.Before);
        else Restore(d.Before);
        Refresh();
    }

    void Nudge(Vector2 delta)
    {
        var items = Editable();
        if (items.Length > 0) Edit(() => { foreach (var item in items) item.Rect.AnchoredPosition += delta; });
    }

    void Align(int command)
    {
        var items = Editable();
        bool distribute = command >= 6;
        if (items.Length == 0 || distribute && items.Length < 3)
        {
            Notice(distribute ? "请多选至少三个可移动的控件。" : "请选中不受布局组控制的独立控件。", true);
            return;
        }
        bool vertical = command is 3 or 4 or 5 or 7;
        double Start(Rect rect) => vertical ? rect.Top : rect.Left;
        double Size(Rect rect) => vertical ? rect.Height : rect.Width;
        var sorted = items.Select(g => (Grip:g, Box:Bounds(g.Quad))).OrderBy(i => Start(i.Box)).ToArray();
        Rect target = sorted[0].Box;
        foreach (var item in sorted) target.Union(item.Box);
        if (items.Length == 1)
            target = Current.Parent != null && view.TryProject(Current.Parent,out var q) ? Bounds(q) : new Rect(0,0,width,height);
        double gap = distribute ? (Size(target) - sorted.Sum(i => Size(i.Box))) / (items.Length - 1) : 0;
        Edit(() =>
        {
            double cursor = Start(target);
            foreach (var (g, box) in sorted)
            {
                double to = distribute ? cursor : Start(target) + (command%3) * .5 * (Size(target) - Size(box));
                float d = (float)(to - Start(box));
                var end = g.Quad.A + (vertical ? new Vector2(0,d) : new Vector2(d,0));
                if (g.Quad.TryDrag(g.Quad.A,end,out var move)) g.Rect.AnchoredPosition += move;
                cursor += Size(box) + gap;
            }
        });
    }
}
