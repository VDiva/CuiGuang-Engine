using System.IO;
using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;
using CuiGuang.Runtime;

namespace CuiGuang.Editor;

internal sealed record PortraitAnalysis(string Method, int Width, int Height, float Confidence,
    Dictionary<string, float[]> Joints, string[] Warnings, int W, int H, byte[] Pixels)
{
    internal Vector2 Reduced(float[] p) => new(p[0] * W / Width, p[1] * H / Height);
}

internal sealed record PortraitBuild(Rig2D Rig, string Directory, int FilledPixels, string[] Warnings);

internal static partial class RigPortrait
{
    static string Asset(string root, string path, string extension)
    {
        string assets = ProjectDatabase.Inside(root, Path.Combine(root, "Assets"));
        var result = ProjectDatabase.Inside(assets, path);
        string relative = Path.GetRelativePath(root, result).Replace('\\', '/');
        if (!RuntimeAssets.IsRuntimePath(relative) || !Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase)
            || relative.Split('/').Any(n => ProjectDatabase.ValidName(n) != n))
            throw new InvalidDataException($"请选择项目 Assets 下的 {extension} 文件。");
        return result;
    }

    internal static PortraitAnalysis Analyze(string root, string image, string background = "auto",
        Dictionary<string, float[]>? joints = null) =>
        AnalyzeFile(Asset(root, image, ".png"), background, joints);

    // The local picker can also read an external PNG explicitly selected by its user.
    // MCP always enters via Analyze and project path checks.
    internal static PortraitAnalysis AnalyzeFile(string image, string background, Dictionary<string, float[]>? joints = null)
    {
        using var file = File.OpenRead(image);
        if (file.Length > 32 * 1024 * 1024) throw new InvalidDataException("立绘文件不能超过 32 MiB。");
        var frame = new PngBitmapDecoder(file, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None).Frames[0];
        int width = frame.PixelWidth, height = frame.PixelHeight;
        if (width is < 32 or > 4096 || height is < 32 or > 4096)
            throw new InvalidDataException("PNG 立绘宽高均需在 32 至 4096 像素内。");
        var notes = new List<string>();
        BitmapSource source = frame;
        if (Math.Max(width, height) > 1600)
        {
            double ratio = 1600d / Math.Max(width, height);
            source = new TransformedBitmap(frame, new ScaleTransform(ratio, ratio));
            notes.Add("大图已等比缩至长边 1600 像素生成贴图，关节坐标仍按原图返回。");
        }
        int w = source.PixelWidth, h = source.PixelHeight;
        var pixels = new byte[w*h*4];
        new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, w*4, 0);

        var (matte, needsMask) = Prepare(pixels, w, h, background);
        var box = Bounds(pixels, w, h);
        Detection? detection = null;
        try { detection = Detect(pixels, w, h, box); }
        catch (Exception e) when (e is Microsoft.ML.OnnxRuntime.OnnxRuntimeException or DllNotFoundException
            or TypeInitializationException or BadImageFormatException)
        {
            notes.Add("本机推理组件不可用，请检查安装，已尝试使用立绘轮廓。");
        }
        if (needsMask)
        {
            if (detection == null || detection.Score < .30f)
                throw new InvalidDataException("未能从复杂背景分离单个人物。请改用透明底或纯色背景的全身 PNG。");
            ApplyMask(pixels, w, h, detection);
            box = Bounds(pixels, w, h);
            notes.Add("背景由人体分割模型移除，请检查发梢、鞋底和道具。");
        }
        bool reliable = detection != null && Reliable(detection, box);
        if (!reliable)
        {
            if (background == "keep" && box.W == w && box.H == h && (joints?.Count ?? 0) == 0)
                throw new InvalidDataException("未识别到单人全身姿态，请先去除背景或指定关节点。");
            notes.Add("未可靠识别全身姿态，已根据可见轮廓估算，建议先校正关节再生成。");
        }
        var pose = Locate(pixels, w, h, box, reliable ? detection : null);
        var mapped = pose.ToDictionary(k => k.Key, k => new[] { k.Value.X * width / w, k.Value.Y * height / h });
        if (joints != null)
            foreach (var (key, point) in joints)
            {
                if (!mapped.ContainsKey(key) || point is not { Length: 2 } ||
                    !(point[0] >= 0 && point[0] < width && point[1] >= 0 && point[1] < height))
                    throw new InvalidDataException($"关节 {key} 无效，坐标须为原图像素范围内的 [x,y]。");
                mapped[key] = [.. point];
            }
        float confidence = reliable ? detection!.Score : Math.Min(.45f, detection?.Score ?? 0);
        string method = (reliable ? "MediaPipe Pose" : "轮廓估算") + " · " + matte;
        if (joints?.Count > 0) method += " · 关节校正";
        return new(method, width, height, confidence, mapped, [.. notes], w, h, pixels);
    }

    internal static BitmapSource Bitmap(byte[] data, int w, int h)
    {
        var result = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, data, 4*w);
        result.Freeze();
        return result;
    }

    static void WritePng(Stream stream, BitmapSource image)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        encoder.Save(stream);
    }

    internal static PortraitBuild Create(string root, string path, PortraitAnalysis analysis, bool fill = true,
        bool draft = false)
    {
        string destination = Asset(root, path, ".cgrig2d");
        string parent = Path.GetDirectoryName(destination)!;
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException("请选择项目内已有的目标目录。");
        static bool Exists(string p) => Path.Exists(p) || Path.Exists(p + ".meta");
        string target = Path.ChangeExtension(destination, ".parts");
        if (draft)
        {
            for (int n = 2; Exists(target); n++)
                target = Path.Combine(parent, Path.GetFileNameWithoutExtension(path) + "-" + n + ".parts");
        }
        else if (Exists(target) || Exists(destination))
            throw new IOException("角色或拆图目录已存在，请使用新的角色名。");
        target = Asset(root, target, ".parts");
        var relative = Path.GetRelativePath(root, target).Replace('\\', '/');
        var points = analysis.Joints.ToDictionary(pair => pair.Key, pair => analysis.Reduced(pair.Value));
        var pieces = PortraitParts.Split(analysis.Pixels, analysis.W, analysis.H, points, fill);
        var rig = PortraitRig.Create(points, pieces, relative);
        var notes = new List<string>();
        if (pieces.Count != 15) notes.Add($"检测到 {pieces.Count} 个可见部件，完全遮挡的部位可能缺失。");
        if (fill) notes.Add("关节遮挡处根据邻近像素推补，原图未显示的细节需要人工核对。");
        int filled = pieces.Sum(p => p.FilledPixels);
        string stage = Path.Combine(parent, "." + Guid.NewGuid().ToString("N") + ".tmp");
        string active = stage;
        var written = new List<string>();
        Directory.CreateDirectory(stage);
        try
        {
            foreach (var piece in pieces)
            {
                string name = piece.Name + ".png";
                using var output = new FileStream(Path.Combine(stage, name), FileMode.CreateNew, FileAccess.Write);
                written.Add(name);
                WritePng(output, Bitmap(piece.Pixels, piece.Width, piece.Height));
            }
            // Publish the rig last so readers can never see a partial set of textures.
            if (Exists(target) || !draft && Exists(destination)) throw new IOException("目标被占用，请换一个名称。");
            Directory.Move(stage, target);
            active = target;
            if (!draft) rig.Save(destination, false);
        }
        catch
        {
            foreach (string name in written) File.Delete(ProjectDatabase.Inside(active, Path.Combine(active, name)));
            if (!Directory.EnumerateFileSystemEntries(active).Any()) Directory.Delete(active);
            throw;
        }
        return new(rig, relative, filled, [.. notes]);
    }
}
