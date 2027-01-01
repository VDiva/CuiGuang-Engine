using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

internal sealed partial class RigEditor
{
    void ImportPortrait()
    {
        Stop();
        board.Finish();
        var owner = Window.GetWindow(this);
        var picker = new OpenFileDialog
        {
            Title = "选择单人全身立绘 · 推荐透明底或纯色底", Filter = "PNG 立绘|*.png",
            InitialDirectory = Path.Combine(root, "Assets")
        };
        if (picker.ShowDialog(owner) != true) return;
        var panel = new PortraitPanel(picker.FileName);
        var dialog = new Window
        {
            Title = "立绘建角  /  " + Path.GetFileName(picker.FileName), Owner = owner, Content = panel,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, ShowInTaskbar = false,
            Background = B(Panel), FontFamily = new("Microsoft YaHei UI"),
            Width = Math.Min(SystemParameters.WorkArea.Width * .94, 1030),
            Height = Math.Min(SystemParameters.WorkArea.Height * .92, 805), MinWidth = 688, MinHeight = 490
        };
        dialog.Loaded += (_, _) => panel.LoadImage("auto");
        if (dialog.ShowDialog() != true || panel.Analysis is not { } analysis) return;
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            var build = RigPortrait.Create(root, documentPath, analysis, panel.Fill, draft: true);
            Template(build.Rig);
            hint.Text = $"已生成 {rig.Slots.Count} 个部件和 {rig.Clips.Count} 段动作   ·   贴图已写入 {build.Directory}   ·   Ctrl+S 保存角色";
            hint.Foreground = B(Mint);
            hint.ToolTip = string.Join(Environment.NewLine, build.Warnings);
        }
        catch (Exception e)
        {
            Error(e.Message);
            MessageBox.Show(owner, e.Message, "立绘建角", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { Mouse.OverrideCursor = null; }
    }

    sealed class PortraitPanel : DockPanel
    {
        readonly string file;
        readonly TextBlock info = Text("", Mint, 12, true), stats = Text("", Ink, 12),
            help = Text("", Ink, 12), selected = Text("拖动圆点，校正关节位置", Fg, 12);
        readonly Button generate, restore, joints, pieces;
        readonly Button[] backgroundButtons;
        readonly PoseBoard pose;
        readonly CheckBox fill = new() { Content = "补全关节遮挡", IsChecked = true, Foreground = B(Fg) };
        Dictionary<string, float[]> initial = [];
        internal PortraitAnalysis? Analysis { get; private set; }
        internal bool Fill => fill.IsChecked == true;
        bool busy;
        string background = "auto";

        internal PortraitPanel(string file)
        {
            this.file = file;
            Background = B("#151C26");
            pose = new(this) { Focusable = true };
            var sidebar = new DockPanel { Width = 286, Background = B(Panel) };
            SetDock(sidebar, Dock.Right);
            Children.Add(sidebar);
            var main = new StackPanel { Margin = new(18, 14, 18, 12) };
            TextBlock Paragraph(string label, string color = Ink)
            {
                var control = Text(label, color, 12);
                control.TextWrapping = TextWrapping.Wrap;
                control.LineHeight = 21;
                return control;
            }
            var cancel = Btn("取消", "", () => { if (IsLoaded) Window.GetWindow(this)?.Close(); }, 64);
            generate = Btn("生成角色与动作", "生成部件 PNG 并替换当前草稿", () =>
            {
                if (Analysis != null && IsLoaded) Window.GetWindow(this)!.DialogResult = true;
            }, 165);
            generate.Background = B("#166657");
            generate.Height = cancel.Height = 37;
            var buttons = Row(cancel, generate.Margin(10, 0)).Margin(14, 14);
            SetDock(buttons, Dock.Bottom);
            sidebar.Children.Add(buttons);
            main.Children.Add(Text("从单张立绘建角", Fg, 18, true).Margin(0, 3, 0, 9));
            main.Children.Add(Text(Path.GetFileName(file), Ink, 12).Margin(0, 0, 0, 7));
            main.Children.Add(info);
            main.Children.Add(stats.Margin(0, 7));
            main.Children.Add(Caption("scene", "背景处理", Mint).Margin(0, 15, 0, 9));
            backgroundButtons = [Btn("自动", "使用透明度、纯色边缘或人体分割", () => LoadImage("auto"), 64),
                Btn("保留", "保留原始透明度和背景", () => LoadImage("keep"), 64),
                Btn("去背景", "从背景提取人物", () => LoadImage("remove"), 82)];
            main.Children.Add(Row(backgroundButtons));
            main.Children.Add(Caption("target", "关节位置", Mint).Margin(0, 21, 0, 8));
            main.Children.Add(selected);
            main.Children.Add(Paragraph("按住圆点拖动。滚轮放大细看，中键平移，双击空白处复位。左右按人物自身区分。").Margin(0, 7));
            restore = Btn("重置关节", "撤销所有手动校正", () =>
            {
                if (Analysis == null) return;
                Analysis.Joints.Clear();
                foreach (var item in initial) Analysis.Joints.Add(item.Key, [.. item.Value]);
                ShowPose();
            });
            main.Children.Add(restore);
            main.Children.Add(Caption("tree", "分层与绑定", Mint).Margin(0, 19, 0, 8));
            fill.Click += (_, _) => { if (pose.Sheet) ShowPieces(); };
            main.Children.Add(fill);
            main.Children.Add(Paragraph("根据相邻颜色和纹理补绘关节。生成多骨权重、手脚 IK 及待机、行走、挥手和攻击。").Margin(0, 7));
            help.TextWrapping = TextWrapping.Wrap;
            help.LineHeight = 20;
            main.Children.Add(help.Margin(0, 5));
            main.Children.Add(Paragraph("生成时写入新贴图目录。草稿可撤销，已写入的 PNG 会保留。").Margin(0, 10));
            sidebar.Children.Add(Scroll(main));

            joints = Btn("关节校正", "检查全身姿态", ShowPose, 90);
            pieces = Btn("部件预览", "按实际形状检查拆图及补全", ShowPieces, 90);
            var bar = Box(Docked(Row(joints, pieces).Margin(10), Tool("expand", "适合画布", pose.Fit).Margin(12), new Border()), Bar, 45);
            SetDock(bar, Dock.Top);
            Children.Add(bar);
            Children.Add(pose);
            SetBusy(false);
        }

        void SetBusy(bool pending)
        {
            busy = pending;
            foreach (var b in backgroundButtons) b.IsEnabled = !pending;
            generate.IsEnabled = joints.IsEnabled = pieces.IsEnabled = fill.IsEnabled = !pending && Analysis != null;
            restore.IsEnabled = !pending && Analysis != null;
            pose.IsEnabled = !pending;
            pose.Cursor = pending ? Cursors.Wait : Cursors.Arrow;
        }

        internal async void LoadImage(string mode)
        {
            if (busy) return;
            var old = Analysis;
            SetBusy(true);
            info.Text = "正在本地识别人物…";
            try
            {
                var result = await Task.Run(() => RigPortrait.AnalyzeFile(file, mode));
                background = mode;
                Display(result, old == null || old.Width != result.Width || old.Height != result.Height ? null : old.Joints
                    .Where(k => !initial[k.Key].SequenceEqual(k.Value)).ToDictionary(k => k.Key, k => k.Value));
            }
            catch (Exception ex)
            {
                info.Text = "识别失败";
                help.Foreground = B("#FFA985");
                help.Text = ex.Message;
                Analysis = null;
                pose.Clear();
            }
            finally { SetBusy(false); }
        }

        internal void Display(PortraitAnalysis data, Dictionary<string, float[]>? corrected = null)
        {
            Analysis = data;
            initial = data.Joints.ToDictionary(k => k.Key, k => k.Value.ToArray());
            if (corrected != null)
                foreach (var (key, point) in corrected) Analysis.Joints[key] = point;
            info.Text = data.Method;
            string[] modes = ["auto", "keep", "remove"];
            for (int i = 0; i < modes.Length; i++) backgroundButtons[i].Background = B(background == modes[i] ? Picked : Bar);
            pose.Image = RigPortrait.Bitmap(data.Pixels, data.W, data.H);
            help.Foreground = B("#FFCB87");
            help.Text = string.Join(" ", data.Warnings);
            ShowPose();
            SetBusy(false);
        }

        internal void ShowPose()
        {
            if (Analysis is not { } data) return;
            pose.Sheet = false;
            joints.Background = B(Picked);
            pieces.Background = B("Transparent");
            stats.Text = $"{data.Width} × {data.Height}    ·    {data.Joints.Count} 点    ·    置信度 {data.Confidence:P0}";
            selected.Text = "拖动圆点，校正关节位置";
            pose.Fit();
        }

        internal void ShowPieces()
        {
            if (Analysis is not { } data || busy) return;
            SetBusy(true);
            try
            {
                var coords = data.Joints.ToDictionary(k => k.Key, k => data.Reduced(k.Value));
                var split = PortraitParts.Split(data.Pixels, data.W, data.H, coords, Fill);
                pose.Images = split.Select(p => (Label: p.Name, Image: RigPortrait.Bitmap(p.Pixels, p.Width, p.Height))).ToArray();
                pose.Sheet = true;
                pose.InvalidateVisual();
                pieces.Background = B(Picked);
                joints.Background = B("Transparent");
                stats.Text = $"{split.Count} 个部件    ·    补绘 {split.Sum(p => p.FilledPixels):N0} 像素";
                selected.Text = "切回「关节校正」可继续调整";
            }
            catch (Exception e) { help.Text = e.Message; }
            finally { SetBusy(false); }
        }

        sealed class PoseBoard : FrameworkElement
        {
            readonly PortraitPanel panel;
            internal BitmapSource? Image;
            internal (string Label, BitmapSource Image)[] Images = [];
            internal bool Sheet;
            string? focus;
            Point last;
            Vector offset;
            double zoom = 1;
            bool pan;

            internal PoseBoard(PortraitPanel panel)
            {
                this.panel = panel;
                ClipToBounds = true;
                MouseLeave += (_, _) => { if (!IsMouseCaptured) { focus = null; InvalidateVisual(); } };
                LostMouseCapture += (_, _) => pan = false;
                SizeChanged += (_, _) => Fit();
            }
            internal void Clear() { Image = null; Images = []; Sheet = false; Fit(); }
            internal void Fit() { zoom = 1; offset = default; focus = null; InvalidateVisual(); }
            Rect Frame
            {
                get
                {
                    var data = panel.Analysis!;
                    double scale = zoom * .92 * Math.Min(ActualWidth / data.Width, ActualHeight / data.Height);
                    double w = data.Width * scale, h = data.Height * scale;
                    return new((ActualWidth-w)/2 + offset.X, (ActualHeight-h)/2 + offset.Y, w, h);
                }
            }

            protected override void OnRender(DrawingContext dc)
            {
                dc.DrawRectangle(B("#161E28"), null, new(RenderSize));
                if (panel.Analysis == null || Image == null || ActualWidth < 5 || ActualHeight < 5) return;
                if (Sheet)
                {
                    int columns = ActualWidth > ActualHeight * 1.2 ? 5 : ActualWidth < ActualHeight * .8 ? 3 : 4;
                    double w = (ActualWidth-12)/columns, h = (ActualHeight-12)/Math.Ceiling((double)Images.Length/columns);
                    for (int i = 0; i < Images.Length; i++)
                    {
                        var (label, image) = Images[i];
                        var x = 6 + (i%columns)*w;
                        var y = 6 + (i/columns)*h;
                        dc.DrawRoundedRectangle(B("#242F3C"), null, new(x+4,y+4,Math.Max(0,w-8),Math.Max(0,h-8)), 5, 5);
                        var scale = Math.Max(.001, Math.Min((w-25)/image.PixelWidth, (h-42)/image.PixelHeight));
                        double iw = image.PixelWidth * scale, ih = image.PixelHeight * scale;
                        dc.DrawImage(image, new(x+(w-iw)/2, y+(h-20-ih)/2, iw, ih));
                        var caption = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                            new Typeface("Segoe UI"), 12, B(Ink), VisualTreeHelper.GetDpi(this).PixelsPerDip);
                        dc.DrawText(caption, new(x+(w-caption.Width)/2, y+h-27));
                    }
                    return;
                }
                var frame = Frame;
                dc.DrawRectangle(B("#243140"), null, frame);
                dc.DrawImage(Image, frame);
                RigPortrait.Overlay(dc, panel.Analysis, frame, focus);
            }

            string? Pick(Point point)
            {
                if (panel.Analysis is not { } data || Sheet) return null;
                var frame = Frame;
                double nearest = 16;
                string? found = null;
                foreach (var (name, p) in data.Joints)
                {
                    var pos = new Point(frame.X + frame.Width * p[0] / data.Width, frame.Y + frame.Height * p[1] / data.Height);
                    if ((pos - point).Length < nearest) { nearest = (pos-point).Length; found = name; }
                }
                return found;
            }

            protected override void OnMouseDown(MouseButtonEventArgs e)
            {
                if (Sheet || panel.Analysis == null || IsMouseCaptured) return;
                last = e.GetPosition(this);
                focus = Pick(last);
                pan = e.ChangedButton == MouseButton.Middle;
                if (pan || e.ChangedButton == MouseButton.Left && focus != null) CaptureMouse();
                else if (e.ClickCount == 2) Fit();
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                if (Sheet || panel.Analysis is not { } data) return;
                var mouse = e.GetPosition(this);
                if (!IsMouseCaptured) focus = Pick(mouse);
                else if (pan) offset += mouse - last;
                else if (focus != null)
                {
                    var frame = Frame;
                    data.Joints[focus] = [(float)Math.Clamp((mouse.X-frame.X)*data.Width/frame.Width,0,data.Width-1),
                        (float)Math.Clamp((mouse.Y-frame.Y)*data.Height/frame.Height,0,data.Height-1)];
                }
                if (focus != null)
                {
                    var p = data.Joints[focus];
                    panel.selected.Text = $"{focus}     {p[0]:0.#}, {p[1]:0.#} px";
                }
                last = mouse;
                Cursor = pan ? Cursors.ScrollAll : focus == null ? Cursors.Arrow : Cursors.Hand;
                InvalidateVisual();
            }
            protected override void OnMouseUp(MouseButtonEventArgs e)
            {
                if (IsMouseCaptured) ReleaseMouseCapture();
            }
            protected override void OnMouseWheel(MouseWheelEventArgs e)
            {
                if (Sheet || IsMouseCaptured) return;
                var center = new Point(ActualWidth / 2, ActualHeight / 2);
                double next = Math.Clamp(zoom * (e.Delta > 0 ? 1.15 : 1/1.15), .5, 9);
                offset = (e.GetPosition(this) - center) * (1 - next/zoom) + offset * (next/zoom);
                zoom = next;
                InvalidateVisual();
                e.Handled = true;
            }
        }
    }
}
