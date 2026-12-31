using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    sealed record DraggedTab(Pane Id, Border Source, Point Start)
    {
        public bool Moving;
    }
    readonly record struct Landing(DockNode? Group, DropSide Side, Rect Area, int Index = -1);
    DraggedTab? dockDrag;
    readonly Canvas dropCanvas = new() { IsHitTestVisible = false, ClipToBounds = true };
    readonly TextBlock dropText = Text("", "#FFFFFF", 12, true);
    Border? dropTint;

    Landing LocateDrop(Point screenPoint)
    {
        Point p = desktop.PointFromScreen(screenPoint);
        Rect bounds = new(desktop.RenderSize);
        if (!bounds.Contains(p))
        {
            // The title bar and toolbar are still part of the main window.
            if (new Rect(RenderSize).Contains(PointFromScreen(screenPoint)))
                return new(null, p.Y < 0 ? DropSide.Top : DropSide.Bottom,
                    new Rect(0, p.Y < 0 ? 0 : bounds.Height * .75, bounds.Width, bounds.Height * .25));
            return new(null, DropSide.Outside, Rect.Empty);
        }
        static Rect Slice(Rect box, DropSide side, double share) => side switch
        {
            DropSide.Left => new(box.X, box.Y, box.Width * share, box.Height),
            DropSide.Right => new(box.Right - box.Width * share, box.Y, box.Width * share, box.Height),
            DropSide.Top => new(box.X, box.Y, box.Width, box.Height * share),
            DropSide.Bottom => new(box.X, box.Bottom - box.Height * share, box.Width, box.Height * share),
            _ => box
        };
        var outer = p.X < 14 ? DropSide.Left : bounds.Right - p.X < 14 ? DropSide.Right
            : p.Y < 7 ? DropSide.Top : bounds.Bottom - p.Y < 14 ? DropSide.Bottom : DropSide.Tabs;
        if (outer != DropSide.Tabs) return new(null, outer, Slice(bounds, outer, .25));
        foreach (var group in groups)
        {
            var rect = new Rect(group.Surface.TranslatePoint(default, desktop), group.Surface.RenderSize);
            if (!rect.Contains(p)) continue;
            double x = (p.X - rect.X) / rect.Width, y = (p.Y - rect.Y) / rect.Height;
            if (p.Y - rect.Y <= 33)
            {
                int index = 0;
                foreach (FrameworkElement tab in group.Tabs.Children)
                    if (p.X > tab.TranslatePoint(default, desktop).X + tab.ActualWidth / 2) index++;
                return new(group.Node, DropSide.Tabs, rect, index);
            }
            var side = Math.Min(x, 1 - x) < Math.Min(y, 1 - y)
                ? x < .24 ? DropSide.Left : x > .76 ? DropSide.Right : DropSide.Tabs
                : y < .26 ? DropSide.Top : y > .74 ? DropSide.Bottom : DropSide.Tabs;
            return new(group.Node, side, Slice(rect, side, .42));
        }
        return new(null, DropSide.Tabs, Rect.Empty);
    }

    void PreviewDock(Point pt)
    {
        var source = dockDrag!;
        source.Moving = true;
        source.Source.Opacity = .52;
        if (dropTint == null)
        {
            dropText.HorizontalAlignment = HorizontalAlignment.Center;
            dropTint = Box(Box(dropText.Margin(12, 6), "#EE183C5F", double.NaN, 4), "#442F80D7", double.NaN, 4);
            ((Border)dropTint.Child).HorizontalAlignment = HorizontalAlignment.Center;
            ((Border)dropTint.Child).VerticalAlignment = VerticalAlignment.Center;
            dropTint.BorderBrush = B(Accent);
            dropTint.BorderThickness = new(2);
            dropCanvas.Children.Add(dropTint);
        }
        var target = LocateDrop(pt);
        var title = panels[source.Id].Name;
        status.Text = "拖动「" + title + "」    边缘拆分  ·  中间合并  ·  窗口外浮动  ·  Esc 取消";
        var area = target.Area;
        bool invalid = target.Group?.Tabs is { Count: 1 } tabs && tabs[0] == source.Id;
        if (area.IsEmpty || invalid)
        {
            dropTint.Visibility = Visibility.Hidden;
            if (target.Side == DropSide.Outside) status.Text = "松开鼠标，将「" + title + "」作为浮动窗口";
            return;
        }
        dropTint.Visibility = Visibility.Visible;
        dropText.Text = title + "  ·  " + (target.Side switch
        {
            DropSide.Left => "停靠在左侧", DropSide.Right => "停靠在右侧",
            DropSide.Top => "停靠在上方", DropSide.Bottom => "停靠在下方",
            _ => target.Group == layout.Find(source.Id) ? "调整标签顺序" : "合并为标签"
        });
        Canvas.SetLeft(dropTint, area.Left); Canvas.SetTop(dropTint, area.Top);
        dropTint.Width = area.Width; dropTint.Height = area.Height;
    }

    void EndDockDrag()
    {
        var drag = dockDrag;
        dockDrag = null;
        if (dropTint != null) dropTint.Visibility = Visibility.Hidden;
        if (drag == null) return;
        drag.Source.Opacity = 1;
        if (drag.Source.IsMouseCaptured) drag.Source.ReleaseMouseCapture();
        if (drag.Moving) status.Text = "就绪";
    }

    void FinishDock(Pane pane, Point screenPoint)
    {
        var target = LocateDrop(screenPoint);
        if (target.Side == DropSide.Outside) FloatPanel(pane, screenPoint);
        else if (layout.Move(pane, target.Group, target.Side, target.Index)) ChangedLayout(pane);
    }

    void ChangedLayout(Pane pane)
    {
        zoom = null;
        collapsedBrowser = null;
        BuildWorkspace();
        ShowPane(pane);
        SaveLayout();
        Log("布局已更新  ·  " + panels[pane].Name);
    }

    void FloatPanel(Pane pane, Point position)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var (width, height) = pane switch
        {
            Pane.Inspector or Pane.Hierarchy => (350, 620),
            Pane.Project or Pane.Console => (680, 325),
            _ => (860, 560)
        };
        var info = new FloatingPane(pane, position.X / dpi.DpiScaleX - 75, position.Y / dpi.DpiScaleY - 21, width, height);
        if (layout.Move(pane, null, DropSide.Outside, floating: info)) ChangedLayout(pane);
        else Log("主窗口至少需要保留一个面板");
    }

    void ReturnPanel(Pane pane)
    {
        layout.Redock(pane);
        ChangedLayout(pane);
    }

    void RestoreFloating()
    {
        foreach (var spec in layout.Windows.ToArray())
        {
            if (!floatingWindows.TryGetValue(spec.Id, out var win))
            {
                var p = spec.Id;
                var w = Math.Clamp(spec.Width, 270, SystemParameters.VirtualScreenWidth);
                var h = Math.Clamp(spec.Height, 217, SystemParameters.VirtualScreenHeight);
                var x = Math.Clamp(spec.X, SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - w);
                var y = Math.Clamp(spec.Y, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - h);
                win = new Window
                {
                    Owner = this, Title = panels[p].Name + "  ·  淬光引擎", ShowInTaskbar = false,
                    WindowStyle = WindowStyle.ToolWindow, ResizeMode = ResizeMode.CanResize,
                    ShowActivated = !args.Contains("--check"), Background = B(Bg), Foreground = B(Fg),
                    FontFamily = FontFamily, FontSize = FontSize, UseLayoutRounding = true,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = args.Contains("--check") ? Left : x, Top = y, Width = w, Height = h, MinWidth = 270, MinHeight = 217
                };
                floatingWindows.Add(p, win);
                win.PreviewKeyDown += Shortcuts;
                win.Closing += (_, e) =>
                {
                    if (closingWorkspace || rebuilding) return;
                    e.Cancel = true;
                    Dispatcher.BeginInvoke(() => { if (floatingWindows.ContainsKey(p)) ReturnPanel(p); });
                };
                void RememberWindow()
                {
                    if (win.WindowState != WindowState.Normal) return;
                    int i = layout.Windows.FindIndex(f => f.Id == p);
                    if (i >= 0) layout.Windows[i] = new(p, win.Left, win.Top, win.Width, win.Height);
                }
                win.LocationChanged += (_, _) => RememberWindow();
                win.SizeChanged += (_, _) => RememberWindow();
                win.DragOver += (_, e) =>
                {
                    if (e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effects = DragDropEffects.Copy; e.Handled = true; }
                };
                win.AllowDrop = true;
                win.Drop += (_, e) =>
                {
                    if (e.Data.GetData(DataFormats.FileDrop) is string[] files) ImportFiles(files);
                };
            }
            win.Content ??= BuildGroup(DockNode.Group(spec.Id), true);
            if (!win.IsVisible) win.Show();
        }
    }
}
