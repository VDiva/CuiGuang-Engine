using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    static int AnchorAxis(float min, float max) => (min, max) switch
    {
        (0, 0) => 0, (.5f, .5f) => 1, (1, 1) => 2, (0, 1) => 3, _ => -1
    };

    static FrameworkElement AnchorGraphic(int x, int y, double size)
    {
        var frame = new Canvas { Width = 34, Height = 34 };
        var box = new Border { Width = 26, Height = 26, BorderThickness = new(1), BorderBrush = B(Muted), Background = B(Dark) };
        frame.Children.Add(box);
        Canvas.SetLeft(box, 4); Canvas.SetTop(box, 4);
        int left = x == 3 ? 4 : 4 + x * 13, top = y == 3 ? 4 : 30 - y * 13;
        int right = x == 3 ? 30 : left, bottom = y == 3 ? 30 : top;
        void Stroke(int x1, int y1, int x2, int y2, string color) =>
            frame.Children.Add(new System.Windows.Shapes.Line
            {
                X1 = x1, X2 = x2, Y1 = y1, Y2 = y2, Stroke = B(color), StrokeThickness = 1.5
            });
        if (x != 3) Stroke(left, 1, left, 33, "#82CEA5");
        else { Stroke(left, top, right, top, "#82CEA5"); Stroke(left, bottom, right, bottom, "#82CEA5"); }
        if (y != 3) Stroke(1, top, 33, top, "#EF8778");
        else { Stroke(left, top, left, bottom, "#EF8778"); Stroke(right, top, right, bottom, "#EF8778"); }
        foreach (var (cx, cy) in new[] { (left, top), (left, bottom), (right, top), (right, bottom) }.Distinct())
        {
            var mark = Box(new Grid(), "#FFD48A");
            mark.Width = mark.Height = 5;
            frame.Children.Add(mark);
            Canvas.SetLeft(mark, cx - 2.5); Canvas.SetTop(mark, cy - 2.5);
        }
        return new Viewbox { Width = size, Height = size, Child = frame };
    }

    Button AnchorButton(GameObject owner, RectTransformComponent rect)
    {
        string[] horizontal = ["左", "居中", "右", "拉伸"];
        string[] vertical = ["下", "居中", "上", "拉伸"];
        int x = AnchorAxis(rect.AnchorMin.X, rect.AnchorMax.X), y = AnchorAxis(rect.AnchorMin.Y, rect.AnchorMax.Y);
        string Label(int col, int row) => $"{horizontal[col]}  ·  {vertical[row]}";
        bool custom = x < 0 || y < 0;
        var button = Btn(Row(custom ? Icon("frame", Soft, 19) : AnchorGraphic(x, y, 19),
            Text(custom ? "自定义" : Label(x, y)).Margin(6), Icon("down", Soft, 13)), "选择锚点预设", () => { });
        button.IsEnabled = UiLayout.CanEditAnchors(owner);
        if (!button.IsEnabled)
        {
            button.ToolTip = "根画布、由布局组控制的对象或禁用的矩形变换无法调整锚点";
            ToolTipService.SetShowOnDisabled(button, true);
        }
        button.Click += (_, _) =>
        {
            var popup = new Popup { PlacementTarget = button, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true };
            var grid = new UniformGrid { Rows = 5, Columns = 5 };
            void Heading(string text)
            {
                var heading = Text(text, Soft, 11.5);
                heading.HorizontalAlignment = HorizontalAlignment.Center;
                grid.Children.Add(heading);
            }
            Heading("");
            foreach (var label in horizontal) Heading(label);
            foreach (int row in new[] { 2, 1, 0, 3 })
            {
                Heading(vertical[row]);
                for (int i = 0; i < 4; i++)
                {
                    int col = i;
                    var tile = Btn(AnchorGraphic(col, row, 32), Label(col, row), () =>
                    {
                        bool reset = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
                        popup.IsOpen = false;
                        ApplyAnchors(owner, col, row, reset);
                    }, 42);
                    tile.Height = 42;
                    tile.Padding = new(2);
                    Highlight(tile, col == x && row == y);
                    grid.Children.Add(tile);
                }
            }
            var body = new StackPanel();
            body.Children.Add(Docked(null, Tool("close", "关闭", () => popup.IsOpen = false, 24), Text("锚点预设", Fg, 12, true)));
            body.Children.Add(grid);
            body.Children.Add(Text("按住 Alt 对齐锚点或沿拉伸方向铺满", Soft, 11.5).Margin(1, 6));
            var frame = Box(body.Margin(8, 5), Bg, corner: 4);
            frame.BorderBrush = B("#484C55"); frame.BorderThickness = new(1);
            frame.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { popup.IsOpen = false; e.Handled = true; } };
            popup.Child = frame;
            popup.Opened += (_, _) => grid.Children.OfType<Button>().First().Focus();
            popup.IsOpen = true;
        };
        return button;
    }

    void ApplyAnchors(GameObject owner, int horizontal, int vertical, bool reset)
    {
        var surface = screen.IsVisible ? screen : gameScreen;
        var before = playing ? null : scene.Clone();
        try
        {
            if (!UiLayout.ApplyAnchorPreset(owner, horizontal, vertical, (float)surface.ActualWidth, (float)surface.ActualHeight, reset)) return;
        }
        catch (Exception ex) { Log(ex.GetBaseException().Message); return; }
        if (before != null) RecordUndo(before, scene.Objects.IndexOf(selected));
        RebuildInspector();
    }
}
