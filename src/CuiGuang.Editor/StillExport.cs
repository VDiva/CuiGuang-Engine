using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using CuiGuang.Rendering;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    void ExportStill() => CreateStillDialog().ShowDialog();

    Window CreateStillDialog()
    {
        var dialog = ProjectDialog("导出高清渲染图", 420);
        dialog.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/CuiGuang.Editor;component/Settings/Controls.xaml", UriKind.Relative)
        });
        bool game = gameScreen.IsVisible && (gameView || !screen.IsVisible);
        var surface = game ? gameScreen : screen;
        double ratio = surface.ActualWidth > 1 && surface.ActualHeight > 1
            ? surface.ActualWidth / surface.ActualHeight : 16d / 9;
        int width = Math.Clamp((int)Math.Round(2048 * Math.Min(1, ratio)), 16, 2048);
        int height = Math.Clamp((int)Math.Round(2048 / Math.Max(1, ratio)), 16, 2048);
        (int Width, int Height)[] sizes = [(1920, 1080), (2560, 1440), (3840, 2160), (width, height)];
        var root = new StackPanel().Margin(22, 18);
        root.Children.Add(Caption("camera", "高清渲染图", Accent).Margin(0, 0, 0, 15));
        var form = new StackPanel();
        root.Children.Add(form);
        ComboBox Choice(string label, int index, params string[] items)
        {
            var picker = new ComboBox { ItemsSource = items, SelectedIndex = index, Height = 30 };
            AutomationProperties.SetName(picker, label);
            var title = Text(label, Soft);
            title.Width = 76;
            form.Children.Add(Docked(title, null, picker).Margin(0, 0, 0, 10));
            return picker;
        }
        var source = Choice("视角", game ? 1 : 0, "场景视角", "主相机");
        var size = Choice("分辨率", 0, "1920 × 1080   ·   1080p", "2560 × 1440   ·   1440p",
            "3840 × 2160   ·   4K（高显存占用）", $"{width} × {height}   ·   当前视口比例");
        var sampling = Choice("采样次数", 0, "4 次   ·   快速", "16 次   ·   精细");
        var alpha = new CheckBox { Content = "透明背景", ToolTip = "保留环境光照，隐藏背景天空。" };
        form.Children.Add(alpha.Margin(76, 3, 0, 12));
        var note = Text("使用当前渲染管线，隐藏网格、选中轮廓和编辑器控件。", Soft, 11.5);
        note.TextWrapping = TextWrapping.Wrap;
        var bar = new ProgressBar { Maximum = 100, Height = 5, Foreground = B(Accent), Background = B(Dark) };
        root.Children.Add(note);
        root.Children.Add(bar.Margin(0, 8, 0, 16));
        CancellationTokenSource? running = null;
        var cancel = Btn("取消", "", () => dialog.Close(), 70);
        dialog.Closing += (_, e) =>
        {
            if (running == null) return;
            e.Cancel = true;
            running.Cancel();
            cancel.IsEnabled = false;
            note.Text = "正在取消，等待当前采样结束…";
        };
        Button save = null!;
        save = PrimaryButton("导出 PNG…", async () =>
        {
            if (running != null) return;
            string? temporary = null;
            bool complete = false;
            try
            {
                var (w, h) = sizes[size.SelectedIndex];
                int samples = sampling.SelectedIndex == 0 ? 4 : 16;
                var picker = new SaveFileDialog
                {
                    Title = "保存高清渲染图", Filter = "PNG 图片|*.png", DefaultExt = ".png",
                    FileName = $"{string.Join("_", scene.Name.Split(Path.GetInvalidFileNameChars()))}-{w}x{h}.png",
                    AddExtension = true, OverwritePrompt = true
                };
                if (picker.ShowDialog(dialog) != true) return;
                string target = picker.FileName;
                if (!Path.GetExtension(target).Equals(".png", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("请使用 .png 文件扩展名。");
                bool replace = File.Exists(target);
                running = new CancellationTokenSource();
                var token = running.Token;
                form.IsEnabled = save.IsEnabled = false;
                note.Foreground = B(Soft);
                note.Text = "正在准备场景…";
                bar.Value = 0;
                // Snapshot on the owning dispatcher before handing immutable frame
                // data to the background renderer. Never access live controls there.
                var snapshot = new RenderSnapshot();
                snapshot.Capture(scene);
                var lens = camera;
                GameObject? main = null;
                if (source.SelectedIndex == 1)
                {
                    main = World.FindMainCamera(snapshot.Scene) ?? throw new InvalidDataException("场景中没有可用的主相机。");
                    lens = new FlyCamera();
                    lens.Match(main, w, h);
                }
                var sun = Light;
                var frame = new RenderFrame(w, h, lens.View, lens.Projection((float)w / h), lens.Position,
                    World.Sun(sun), sun.ActiveInHierarchy ? scene.SunIntensity : 0, sceneTime, scene.Shadows,
                    false, false, null)
                {
                    CameraOverride = main, AssetRoot = ProjectRoot, Pipeline = renderPipeline ?? sceneRenderer?.Pipeline.Asset,
                    TransparentBackground = alpha.IsChecked == true
                };
                bool software = sceneRenderer?.IsSoftware ?? args.Contains("--warp");
                var progress = new Progress<int>(percent =>
                {
                    if (running?.Token != token || token.IsCancellationRequested) return;
                    bar.Value = Math.Clamp(percent, 0, 100);
                    note.Text = percent >= 100 ? "正在写入 PNG…" : $"正在渲染   {w} × {h}   ·   {samples} 次采样   ·   {bar.Value:0}%";
                });
                string staging = temporary = Path.Combine(Path.GetDirectoryName(target)!, $".{Guid.NewGuid():N}.png.tmp");
                note.Text = "正在初始化渲染器…";
                await SaveStillAsync(snapshot,frame,samples,software,staging,progress,token);
                // Commit on the dispatcher after the last cancellation check. The
                // temporary PNG is in the same directory so replacement is atomic.
                token.ThrowIfCancellationRequested();
                File.Move(staging, target, replace);
                temporary = null;
                complete = true;
                Log("高清渲染图已保存  ·  " + target);
            }
            catch (OperationCanceledException) when (running?.IsCancellationRequested == true)
            {
                bar.Value = 0;
                note.Text = "已取消导出。";
            }
            catch (Exception ex)
            {
                bar.Value = 0;
                note.Foreground = B(SelectedGold);
                note.Text = "导出失败，" + ex.GetBaseException().Message;
            }
            finally
            {
                if (temporary != null)
                {
                    try { File.Delete(temporary); }
                    catch (Exception ex) { Log("未能清理临时图片  ·  " + ex.Message); }
                }
                running?.Dispose();
                running = null;
                form.IsEnabled = save.IsEnabled = cancel.IsEnabled = true;
            }
            if (complete) dialog.Close();
        }, 108);
        save.IsDefault = true;
        var buttons = Row(cancel.Margin(0, 0, 8, 0), save);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        root.Children.Add(buttons);
        dialog.Content = new Border { Background=B(Bg), Child=root };
        return dialog;
    }

    static Task SaveStillAsync(RenderSnapshot snapshot, RenderFrame frame, int samples, bool software,
        string staging, IProgress<int>? progress, CancellationToken token) => Task.Run(() =>
    {
        using var device = new Renderer(software);
        byte[] pixels = device.RenderStill(snapshot.Scene, frame, samples, progress, token);
        token.ThrowIfCancellationRequested();
        var image = BitmapSource.Create(frame.Width,frame.Height,96,96,PixelFormats.Bgra32,null,pixels,frame.Width*4);
        WritePng(image,staging);
    }, token);
}
