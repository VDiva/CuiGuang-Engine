using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace CuiGuang.Art;

public partial class ArtPanel
{
    ArtTask task;
    string? previousDefault;
    string? output;
    bool running;

    public ArtPanel()
    {
        InitializeComponent();
        Executable.Text = Blender.Find() ?? "";
        FirstTask.IsChecked = true;
    }

    void TaskChanged(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not RadioButton button || !Enum.TryParse(button.Tag.ToString(), out ArtTask newTask)) return;
        if ((task == ArtTask.Materials) != (newTask == ArtTask.Materials)) SourcePath.Clear();
        task = newTask;
        Heading.Text = button.Content.ToString();
        (Go.Content, Tips.Text) = task switch
        {
            ArtTask.Prefab => ("生成预制体", "将静态模型转为 .prefab，保留节点父子关系、局部变换和材质槽。导入后可单独选择车门、车轮等部件。"),
            ArtTask.Glb => ("导出 GLB", "导出静态网格、层级、顶点色和 PBR 贴图。可用 Blender 打开，或将 FBX 转为通用 GLB。"),
            ArtTask.Blend => ("保存 .blend", "通过本机 Blender 导入静态场景，将可编辑网格和内嵌贴图保存为新的 .blend 工程。"),
            ArtTask.Fbx => ("导出 FBX", "调用本机 Blender 导出静态 FBX。不同软件对顶点色、贴图和材质的支持可能有差异。"),
            ArtTask.Merge => ("合并并保存", "烘焙世界坐标，合并为单个对象。相同材质与贴图的网格共享一个材质槽，结果写入 .prefab。"),
            ArtTask.Split => ("拆分并保存", "按原始网格与相连的几何区域拆分，各部件使用独立的中心点。结果写入 .prefab。"),
            ArtTask.Unwrap => ("生成 UV 模型", "使用 Blender 智能投影重新展开 UV，输出新的 GLB。原贴图对齐会改变，适合重新绘制纹理前使用。"),
            ArtTask.InspectUv => ("检查 UV", "检查原始 UV 坐标，统计退化、越界与重叠区域，生成可视化 PNG 和逐网格 JSON 报告。"),
            _ => ("生成材质", "按下划线前缀分组，例如 石墙_BaseColor.png、石墙_Normal.png、石墙_AO.png、石墙_Roughness.png、石墙_Metallic.png。每组生成一份 .cgmat。")
        };
        InputTitle.Text = task == ArtTask.Materials ? "贴图文件夹" : "源文件";
        FlipY.Visibility = task == ArtTask.Materials ? Visibility.Visible : Visibility.Collapsed;
        SourceChanged(this, null);
        ResetResult();
        Status.Text = "支持的来源";
        Report.Text = task == ArtTask.Materials ? "拖入文件夹或手动选择。仅处理该层级的 PNG、JPEG、BMP、TIFF 文件。"
            : "可拖入 GLB、glTF、OBJ、淬光场景或预制体。FBX 和 .blend 需本机 Blender。仅转换静态网格，忽略脚本、动画、相机和特效。";
    }

    void ResetResult()
    {
        ShowOutput.Visibility = Preview.Visibility = Visibility.Collapsed;
        Preview.Source = null;
        output = null;
    }

    void SourceChanged(object sender, TextChangedEventArgs? e)
    {
        if (BlenderOptions == null) return;
        var path = SourcePath.Text.Trim();
        bool external = task is ArtTask.Blend or ArtTask.Fbx or ArtTask.Unwrap ||
            task != ArtTask.Materials && (path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".blend", StringComparison.OrdinalIgnoreCase));
        BlenderOptions.Visibility = external ? Visibility.Visible : Visibility.Collapsed;
        if (!Path.IsPathFullyQualified(path) || (Destination.Text.Length != 0 && Destination.Text != previousDefault)) return;
        var folder = task == ArtTask.Materials ? path : Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(folder)) Destination.Text = previousDefault = Path.Combine(folder, "淬光输出");
    }

    void SelectSource(object sender, RoutedEventArgs e)
    {
        if (task == ArtTask.Materials)
        {
            var folder = new OpenFolderDialog { Title = "选择贴图文件夹" };
            if (folder.ShowDialog() == true) SourcePath.Text = folder.FolderName;
            return;
        }
        var source = new OpenFileDialog { Filter = "模型和场景|*.glb;*.gltf;*.obj;*.fbx;*.blend;*.prefab;*.cgs" };
        if (source.ShowDialog() == true) SourcePath.Text = source.FileName;
    }

    void DragFile(object sender, DragEventArgs e)
    {
        e.Effects = !running && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void DropFile(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!running && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } paths) SourcePath.Text = paths[0];
    }

    void SelectFolder(object sender, RoutedEventArgs e)
    {
        var folder = new OpenFolderDialog { Title = "选择输出目录" };
        if (folder.ShowDialog() == true) Destination.Text = folder.FolderName;
    }

    void SelectBlender(object sender, RoutedEventArgs e)
    {
        var file = new OpenFileDialog { Filter = "Blender 主程序|blender.exe" };
        if (file.ShowDialog() == true) Executable.Text = file.FileName;
    }

    async void Execute(object sender, RoutedEventArgs e)
    {
        if (running) return;
        running = true;
        ResetResult();
        try
        {
            string input = SourcePath.Text.Trim(), dest = Destination.Text.Trim(), blender = Executable.Text;
            if (!Path.IsPathFullyQualified(input) || !Path.IsPathFullyQualified(dest)) throw new IOException("请完整选择来源和输出路径。");
            bool flip = FlipY.IsChecked == true;
            Options.IsEnabled = TaskMenu.IsEnabled = false;
            Status.Text = "正在处理";
            Report.Text = Path.GetFileName(input);
            Busy.Visibility = Visibility.Visible;
            Busy.IsIndeterminate = true;
            var result = await Task.Run(() => ArtPipeline.Run(input, dest, task, blender, flip));
            output = dest;
            ShowOutput.Visibility = Visibility.Visible;
            Status.Text = $"已生成 {result.Paths.Count} 个文件";
            Report.Text = result.Summary.Trim() + "\n" + string.Join("\n", result.Paths);
            Report.ScrollToHome();
            if (task == ArtTask.InspectUv)
            {
                using var stream = File.OpenRead(result.Paths[0]);
                Preview.Source = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                Preview.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            Status.Text = "处理未完成";
            Report.Text = ex.Message;
        }
        finally
        {
            running = false;
            Busy.IsIndeterminate = false;
            Busy.Visibility = Visibility.Hidden;
            TaskMenu.IsEnabled = Options.IsEnabled = true;
        }
    }

    void OpenOutput(object sender, RoutedEventArgs e)
    {
        if (output == null || !Directory.Exists(output)) return;
        try { Process.Start(new ProcessStartInfo(output) { UseShellExecute = true }); }
        catch (Exception ex) { Report.Text = ex.Message; }
    }
}
