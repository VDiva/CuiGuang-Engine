using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CuiGuang.Core;

namespace CuiGuang.Editor;

partial class Studio
{
    static void CheckColors(string dir)
    {
        static void Require(bool ok, string what)
        {
            if (!ok) throw new InvalidOperationException("调色盘检查失败 · " + what);
        }
        static Slider Channel(ColorPicker picker, int index) =>
            (Slider)((Grid)((DockPanel)picker.Channels.Children[index]).Children[2]).Children[^1];

        Require(ColorPicker.TryParse("#812F", true, out var shortColor) && shortColor == Color.FromArgb(136,17,34,255),
            "简写 ARGB");
        Require(!ColorPicker.TryParse("#80112233", false, out _) && !ColorPicker.TryParse("##123456", true, out _),
            "拒绝非法色值");
        var p = new ColorPicker("#80000000", true);
        p.HsvMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Channel(p, 0).Value = 120;
        Channel(p, 1).Value = 100;
        Channel(p, 2).Value = 100;
        Require(p.Value == "#8000FF00", "黑色提亮时保留色相、饱和度和透明度");
        p.RgbMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Channel(p, 2).Value = 255;
        Channel(p, 3).Value = 0;
        Require(p.Value == "#0000FFFF" && UiRichText.SceneColor(p.Value).W == 0, "透明色保留 RGB");
        p.HexBox.Text = "#GGGGGG";
        Require(!p.Accept.IsEnabled && p.Value == "#0000FFFF", "无效输入不提交");
        p.HexBox.Text = "#B94CA3E6";
        Require(p.Accept.IsEnabled && Channel(p, 3).Value == 185 && Channel(p, 0).Value == 76, "色值与滑杆同步");
        var panel = (FrameworkElement)p.Content;
        panel.Measure(new Size(480, 720));
        panel.Arrange(new Rect(panel.DesiredSize));
        panel.UpdateLayout();
        var shot = new RenderTargetBitmap((int)panel.DesiredSize.Width, (int)panel.DesiredSize.Height, 96, 96, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var dc = background.RenderOpen()) dc.DrawRectangle(p.Background, null, new Rect(panel.DesiredSize));
        shot.Render(background);
        shot.Render(panel);
        WritePng(shot, Path.Combine(dir, "color-picker.png"));
        p.Close();
        var rgb = new ColorPicker("#22646C", false);
        Require(rgb.Channels.Children.Count == 3 && rgb.Value == "#22646C", "材质和特效只写 RGB");
        rgb.HexBox.Text = "#80FF00FF";
        Require(!rgb.Accept.IsEnabled, "RGB 不能写入透明度");
        rgb.Close();

        var image = new HudComponent { Color = "#80ABCDEF", Widget = new UiWidget { Kind = UiKind.Image } };
        var history = new List<string>();
        var row = (DockPanel)ColorPicker.Field(image.Color, true,
            s => { history.Add(image.Color); image.Color = s; }, s => image.Color = s);
        var input = row.Children.OfType<TextBox>().Single();
        input.Text = "#40123456";
        input.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, input, null)
            { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
        Require(image.Color == "#40123456", "Image 颜色手动输入");
        var swatch = row.Children.OfType<Border>().Single();
        foreach (bool apply in new[] { false, true })
        {
            bool live = false;
            row.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(async () =>
            {
                var window = Application.Current.Windows.OfType<ColorPicker>().Single();
                window.HexBox.Text = "#80ABCDEF";
                window.HexBox.Text = "#66123456";
                for (int i = 0; i < 25 && image.Color != window.Value; i++) await Task.Delay(20);
                live = image.Color == "#66123456";
                if (apply) window.Accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else window.Close();
            }));
            swatch.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            Require(live, "拖动时显示预览");
            Require(apply ? image.Color == "#66123456" && history.Count == 2 && history[^1] == "#40123456"
                : image.Color == "#40123456" && history.Count == 1, "调色取消和一次提交");
        }
    }
}
