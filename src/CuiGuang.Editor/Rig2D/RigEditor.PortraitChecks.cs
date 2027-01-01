using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using CuiGuang.StudioBridge;

namespace CuiGuang.Editor;

internal sealed partial class RigEditor
{
    internal static void CheckPortrait(string image, string target)
    {
        var db = ProjectDatabase.Create(Path.GetFullPath(Path.Combine(target, "AirMail")), "2d");
        string source = Path.Combine(db.AssetRoot, "晴岚.png");
        File.Copy(image, source);
        var result = RigPortrait.Analyze(db.Root, source);
        if (result.Method.Contains("透明通道") && result.Confidence > .65f)
            TestBackground(db.Root, target, result);
        File.WriteAllText(Path.Combine(target, "joints.json"), JsonSerializer.Serialize(result.Joints, Rig2D.Json));
        File.WriteAllText(Path.Combine(target, "analysis.txt"), $"{result.Method} {result.Confidence}\n" + string.Join("\n", result.Warnings));
        File.WriteAllBytes(Path.Combine(target, "pose.png"), RigPortrait.Preview(result));
        void Capture(System.Windows.FrameworkElement element, string name, int w = 990, int h = 755)
        {
            element.UseLayoutRounding = true;
            System.Windows.Documents.TextElement.SetFontFamily(element, new("Microsoft YaHei UI"));
            element.Measure(new(w,h));
            element.Arrange(new(0, 0, w, h));
            element.UpdateLayout();
            var buffer = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            buffer.Render(element);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(buffer));
            using var stream = File.Create(Path.Combine(target, name + ".png"));
            png.Save(stream);
        }
        var panel = new PortraitPanel(source);
        panel.Display(result);
        Capture(panel, "portrait");
        panel.ShowPieces();
        Capture(panel, "parts");
        string path = Path.Combine(db.AssetRoot, "晴岚.cgrig2d");
        var built = RigPortrait.Create(db.Root, path, result);
        var rig = Rig2D.Load(path);
        if (rig.Ik.Count != 4 || rig.Clips.Count != 4 || rig.Slots.Count < 1 || rig.Slots.Any(s =>
            s.Mesh == null || !File.Exists(Path.Combine(db.Root, s.Texture))) || built.Rig.Revision != rig.Revision)
            throw new InvalidDataException("自动建角未能创建完整的角色。");
        try { RigPortrait.Create(db.Root, path, result); throw new InvalidOperationException("目标冲突未能拒绝。"); }
        catch (IOException) { }
        if (Rig2D.Load(path).Revision != rig.Revision) throw new InvalidDataException("目标冲突时修改了原角色。");
        File.AppendAllText(Path.Combine(target, "analysis.txt"), $"\n{rig.Slots.Count} layers, {built.FilledPixels} filled, " +
            $"{rig.Slots.Sum(s => s.Mesh!.Vertices.Count)} vertices, {rig.Clips.Sum(c => c.Keys.Count)} keys.");
        foreach (var clip in rig.Clips)
            File.WriteAllBytes(Path.Combine(target, clip.Name + ".png"), Rig2DPreview.Png(rig, db.Root, clip, clip.Duration * .45f, false));
        File.WriteAllBytes(Path.Combine(target, "setup.png"), Rig2DPreview.Png(rig, db.Root, null, 0, false));
        using var editor = new RigEditor(db.Root, path);
        editor.clip = rig.Clips.FindIndex(c => c.Name == "挥手");
        editor.Seek(rig.BoneIndex("hand.L.target"), editor.CurrentClip.Duration * .45f);
        Capture(editor, "editor", 1280, 830);
    }

    static void TestBackground(string root, string directory, PortraitAnalysis original)
    {
        foreach (bool gradient in new[] { false, true })
        {
            int w = original.W, h = original.H;
            var data = original.Pixels.ToArray();
            for (int i = 0; i < data.Length; i += 4)
            {
                float alpha = data[i+3] / 255f;
                float bg = gradient ? 64 + 122f * (i / 4 % w) / w : 242;
                for (int k = 0; k < 3; k++) data[i+k] = (byte)MathF.Round(float.Lerp(bg, data[i+k], alpha));
                data[i+3] = 255;
            }
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(RigPortrait.Bitmap(data, w, h)));
            string path = Path.Combine(root, "Assets", gradient ? "gradient.png" : "solid.png");
            using (var stream = File.Create(path)) png.Save(stream);
            var check = RigPortrait.Analyze(root, path, gradient ? "remove" : "auto");
            File.WriteAllBytes(Path.Combine(directory, "mask-" + Path.GetFileName(path)), RigPortrait.Preview(check));
            int overlap = 0, union = 0;
            for (int i = 3; i < data.Length; i += 4)
            {
                bool a = original.Pixels[i] >= 128, b = check.Pixels[i] >= 128;
                if (a && b) overlap++;
                if (a || b) union++;
            }
            double iou = (double)overlap / union;
            File.AppendAllText(Path.Combine(directory, "mask.txt"), $"{check.Method}    {iou:F3}\n");
            if (iou < (gradient ? .70 : .90)) throw new InvalidDataException("人物前景测试偏差过大。");
        }
    }
}
