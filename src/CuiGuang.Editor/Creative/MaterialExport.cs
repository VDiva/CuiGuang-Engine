using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

abstract partial class MaterialWorkspace
{
    protected void ExportMaps(MaterialAsset material, int slot)
    {
        var slots = material.Slots.Keys.Union(material.Graphs.Keys).Append(slot).Distinct().Order().ToArray();
        int size = material.Graphs.GetValueOrDefault(slot)?.BakeSize ?? 1024;
        int[] sizes = [64,128,256,512,1024,2048];
        bool all = false, split = true, flip = false;
        float time = 0, edge = 0;
        var body = new StackPanel { Margin = new(20) };
        var dialog = new Window
        {
            Title = "导出 PBR 贴图组", Width = 434, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, Owner = Window.GetWindow(this), Background = B(Pane),
            Foreground = B(Fg), WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = body
        };
        var settings = new StackPanel();
        body.Children.Add(settings);
        Property(settings, "导出范围", Choice([$"当前槽 {slot+1}", $"全部 {slots.Length} 个材质槽"], 0, i => all = i == 1));
        Property(settings, "尺寸", Choice(sizes.Select(s => $"{s} × {s}").ToArray(), Array.IndexOf(sizes,size), i => size=sizes[i]));
        Property(settings, "时间 秒", Number(time, v => time = v, 0, 86400));
        Property(settings, "边缘融合 %", Number(0, v => edge = v / 100, 0, 50));
        settings.Children.Add(Toggle("额外拆分 AO、粗糙度、金属度和透明度", split, v => split=v).Margin(0,6));
        settings.Children.Add(Toggle("翻转法线绿色通道", flip, v => flip=v));
        var message = Text("输出底色与透明度、法线、ORM 和自发光 PNG。清单含色彩空间与发光倍率。左右、上下边缘融合可减少平铺接缝，设为 0 可保留原图。", Soft, 12);
        message.TextWrapping = TextWrapping.Wrap;
        settings.Children.Add(message.Margin(0,10));
        var warning = Text("按 UV 平面采样。视角、世界坐标、深度采用参考值，不含顶点位移、场景光照、粒子属性和溶解裁剪。", "#DFA86A", 11.5);
        warning.TextWrapping = TextWrapping.Wrap;
        settings.Children.Add(warning.Margin(0,0,0,14));
        var progress = Text("", Soft, 12);
        progress.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(progress);
        var run = Btn("选择目录并导出…", "输出到新的子目录，不覆盖已有文件", () => { });
        using var cancel = new CancellationTokenSource();
        bool running = false;
        var close = Btn("取消", "停止导出", () => dialog.Close());
        body.Children.Add(Row(run, close.Margin(8)).Margin(0,10,0,0));
        dialog.Closing += (_, e) =>
        {
            if (!running) return;
            cancel.Cancel();
            e.Cancel = true;
            progress.Text = "正在取消…";
        };
        dialog.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) dialog.Close(); };
        run.Click += async (_, _) =>
        {
            var picker = new OpenFolderDialog { Title = "选择 PBR 输出目录" };
            if (picker.ShowDialog(dialog) != true) return;
            var folder = Path.Combine(picker.FolderName, "PBR_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff"));
            if (Directory.Exists(folder)) { progress.Text = "同名目录已存在，请重新选择。"; return; }
            int[] selected = all ? slots : [slot];
            running = true;
            settings.IsEnabled = run.IsEnabled = false;
            bool completed = false;
            try
            {
                Directory.CreateDirectory(folder);
                foreach (int current in selected)
                {
                    progress.Text = $"正在烘焙槽 {current+1} · {size} × {size}";
                    await Task.Run(() => WriteMaps(folder, material, current, size, time, split, flip, edge, cancel.Token));
                }
                completed = true;
                Status($"已导出 {selected.Length} 个材质槽 · {folder}");
            }
            catch (OperationCanceledException) { Status($"已停止导出，已写入的文件保留在 {folder}"); }
            catch (Exception ex) { progress.Text = "导出失败 · " + ex.Message; }
            finally
            {
                running = false;
                settings.IsEnabled = run.IsEnabled = true;
                if (completed || cancel.IsCancellationRequested) dialog.Close();
            }
        };
        dialog.ShowDialog();
    }

    internal static void WriteMaps(string folder, MaterialAsset material, int index, int size, float time, bool split,
        bool flipGreen, float feather, CancellationToken cancel)
    {
        var maps = SurfaceGraph.ExportPbr(material, index, size, time, flipGreen, feather, cancel);
        string prefix = $"Slot_{index+1:D2}";
        foreach (var map in maps.Files(split))
        {
            cancel.ThrowIfCancellationRequested();
            var image = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, map.Bgra, size * 4);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using var stream = new FileStream(Path.Combine(folder, prefix + "_" + map.Name + ".png"), FileMode.CreateNew);
            png.Save(stream);
        }
        var source = material.Slots.GetValueOrDefault(index);
        using var header = new FileStream(Path.Combine(folder, prefix + ".json"), FileMode.CreateNew);
        JsonSerializer.Serialize(header, new
        {
            slot = index + 1, resolution = size, timeSeconds = time, normalGreenFlipped = flipGreen, feather,
            baseColor = "sRGB + straight alpha", otherMaps = "linear", orm = "R=AO, G=Roughness, B=Metallic",
            split, emissionMultiplier = maps.EmissionScale, alphaMode = source?.AlphaMode.ToString(), cutoff = source?.AlphaCutoff,
            projection = "UV plane with world=(u,0,v), normal=view=(0,0,1), depthFade=1"
        }, new JsonSerializerOptions { WriteIndented = true });
    }
}
