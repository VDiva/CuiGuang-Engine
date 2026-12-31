using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    static bool IsTextFile(ProjectAsset item) => item.Extension is ".txt" or ".csv" or ".md" or ".json" or ".xml" or ".hlsl" or ".ini";

    EditorPage EditText(ProjectAsset item)
    {
        if (item.Size > 4 * 1024 * 1024) throw new InvalidOperationException("内置编辑器支持 4 MB 以内的文本文件。");
        using var reader = new StreamReader(item.Path, new System.Text.UTF8Encoding(false, true), true);
        var source = reader.ReadToEnd();
        var encoding = reader.CurrentEncoding;
        var box = new TextBox
        {
            Height = double.NaN, AcceptsReturn = true, AcceptsTab = true, VerticalContentAlignment = VerticalAlignment.Stretch,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(16, 12, 16, 12), FontFamily = new("Cascadia Mono, Consolas"), FontSize = 15, Text = source,
            UndoLimit = 250, Background = B("#191C21")
        };
        string saved = box.Text;
        var position = Text("", Accent, 12);
        var commands = Row(position.Margin(10));
        if (item.Extension == ".cs")
        {
            commands.Children.Add(Btn("编译项目", "先保存再编译  F6", () =>
            {
                var doc = documents.FirstOrDefault(d => d.Asset?.Id == item.Id);
                if (doc != null && (!doc.Page.Dirty() || SaveDocument(doc))) _ = CompileScripts();
            }));
            commands.Children.Add(Btn("保存并用 IDE 打开", "打开 C# 工程并定位到光标所在行", () =>
            {
                var doc = documents.Find(d => d.Asset?.Id == item.Id);
                if (doc == null) return;
                int line = box.GetLineIndexFromCharacterIndex(box.CaretIndex) + 1;
                if (!doc.Page.Dirty() || SaveDocument(doc)) EditScript(project?.Find(item.Id)?.Path, line);
            }));
        }
        void Cursor()
        {
            int line = box.GetLineIndexFromCharacterIndex(box.CaretIndex);
            if (line >= 0) position.Text = $"行 {line+1}    列 {box.CaretIndex - box.GetCharacterIndexFromLineIndex(line)+1}    ·    {encoding.WebName}";
        }
        box.SelectionChanged += (_, _) => Cursor();
        box.Loaded += (_, _) => Cursor();
        void Jump(int line) => Dispatcher.InvokeAsync(() =>
        {
            box.Focus();
            int index = Math.Clamp(line - 1, 0, Math.Max(0, box.LineCount - 1));
            box.ScrollToLine(index);
            box.Select(box.GetCharacterIndexFromLineIndex(index), box.GetLineLength(index));
        });
        var frame = Below(Box(Docked(null, commands, Text(item.Name).Margin(14)), Bg, 34), box);
        return new EditorPage(frame, () => box.Text != saved, path =>
        {
            var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmp, box.Text, encoding);
                File.Move(tmp, path, true);
                saved = box.Text;
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }, undo: () => box.Undo(), redo: () => box.Redo()) { GoToLine = Jump };
    }

    EditorPage PreviewFile(ProjectAsset item)
    {
        if (IsTextFile(item)) return EditText(item);
        var body = new Grid { Background = B(Dark) };
        var meta = Text(item.Name + "   ·   " + item.Size.ToString("N0") + " 字节", Soft).Margin(16,10);
        Action? dispose = null;
        if (item.IsModel)
        {
            var model = (GameObject)Resource(item);
            var display = new Scene(); display.Objects.Add(model);
            body.Children.Add(InspectGeometry(() => (display, model), out _));
            meta.Text += $"   ·   {model.Meshes.Count} 个网格   ·   {model.Meshes.Sum(m => m.Indices.Length / 3):N0} 个三角形";
        }
        else if (item.Extension is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".tiff")
        {
            using var file = File.OpenRead(item.Path);
            var bitmap = new System.Windows.Media.Imaging.BitmapImage();
            bitmap.BeginInit(); bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bitmap.StreamSource = file; bitmap.DecodePixelWidth = 2048; bitmap.EndInit();
            body.Children.Add(new Image { Source = bitmap, Stretch = Stretch.Uniform });
        }
        else if (item.Extension == ".cgr")
        {
            var tape = CuiGuang.Runtime.InputTape.Load(item.Path);
            var info = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(Caption("game", "输入回放    /    " + tape.Name, Accent));
            info.Children.Add(Text($"{tape.Frames.Count:N0} 帧   ·   {tape.Frames.Sum(f => f.Delta):F2} 秒").Margin(0, 14));
            info.Children.Add(Btn("在当前场景回放", "回放前将检查场景与录制版本是否一致", () =>
            {
                if (project?.Find(item.Id) is { } current) StartTape(true, current.Path);
            }));
            body.Children.Add(info);
        }
        else if (item.Extension is ".wav" or ".mp3" or ".wma" or ".mp4" or ".m4a")
        {
            var media = new MediaElement { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Stop, Source = new(item.Path) };
            var controls = Row(Tool("play","播放",media.Play),Tool("pause","暂停",media.Pause),Tool("stop","停止",media.Stop));
            controls.HorizontalAlignment = HorizontalAlignment.Center;
            body.Children.Add(Below(controls.Margin(10,12), media));
            dispose = media.Close;
        }
        else body.Children.Add(Text("文件位置    " + item.Path).Margin(24));
        return new(Below(meta, body), () => false, _ => { }, dispose);
    }

    FrameworkElement InspectGeometry(Func<(Scene scene, GameObject root)> get, out Action invalidate)
    {
        var image = new Image { Stretch = Stretch.Uniform, Cursor = Cursors.Hand };
        float angle = .57f, pitch = .37f, zoomLevel = 1;
        void Render()
        {
            var (source, root) = get();
            var (center, r) = source.BoundsOf(root);
            r = Math.Max(.1f, r);
            var dir = new System.Numerics.Vector3(MathF.Sin(angle)*MathF.Cos(pitch), MathF.Sin(pitch), MathF.Cos(angle)*MathF.Cos(pitch));
            var eye = center + dir * (r * 3.5f);
            var frame = new RenderFrame(768, 576, System.Numerics.Matrix4x4.CreateLookAt(eye, center, System.Numerics.Vector3.UnitY),
                System.Numerics.Matrix4x4.CreateOrthographic(r*3*zoomLevel, r*2.25f*zoomLevel, .01f, r*8), eye,
                System.Numerics.Vector3.Normalize(new(-.6f, .85f, .36f)), 1, 0, false, false, false, null);
            var pixels = renderer.Render(source, frame);
            image.Source = System.Windows.Media.Imaging.BitmapSource.Create(frame.Width, frame.Height, 96,96,PixelFormats.Bgra32,null,pixels,frame.Width*4);
        }
        Point last = default;
        image.MouseLeftButtonDown += (_,e) => { last = e.GetPosition(image); image.CaptureMouse(); };
        image.MouseLeftButtonUp += (_,_) => image.ReleaseMouseCapture();
        image.MouseMove += (_,e) =>
        {
            if (!image.IsMouseCaptured) return;
            var next = e.GetPosition(image);
            angle -= (float)(next.X-last.X)*.01f; pitch = Math.Clamp(pitch+(float)(next.Y-last.Y)*.01f, -1.5f, 1.5f);
            last = next; Render();
        };
        image.MouseWheel += (_,e) => { zoomLevel = Math.Clamp(zoomLevel * (e.Delta > 0 ? .9f : 1.1f), .2f, 4f); Render(); e.Handled = true; };
        invalidate = Render;
        Render();
        return Below(Text("拖动旋转    ·    滚轮缩放", Soft, 12).Margin(12, 8), image);
    }
}
