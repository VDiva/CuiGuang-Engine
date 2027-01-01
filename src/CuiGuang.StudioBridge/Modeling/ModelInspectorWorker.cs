using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.PlayKit.Animation;

namespace CuiGuang.StudioBridge.Modeling;

// The inspector runs outside the scene renderer. Each request produces one JSON
// line, followed only for pose requests by a fixed-size BGRA image.
internal static partial class ModelInspectorWorker
{
    public static int Run()
    {
        var output = Console.Out;
        var pixels = Console.OpenStandardOutput();
        Console.SetOut(TextWriter.Null);
        using var preview = new ModelPosePreview();
        while (Console.ReadLine() is { } line)
        {
            byte[]? frame = null;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var request = doc.RootElement;
                var root = request.GetProperty("root").GetString()!;
                var source = request.GetProperty("source").GetString()!;
                object reply;
                switch (request.GetProperty("op").GetString())
                {
                    case "inspect":
                        var before = Stamp(source);
                        var dependencies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        var issues = new List<string>();
                        var details = ModelInspection.Read(root, source, dependencies, issues);
                        CheckVersion(source, before);
                        var settings = ModelImports.Read(root, source);
                        reply = new { details, settings, issues, preset = ModelImports.Preset(root),
                            dependencies, stamp = before, size = new FileInfo(source).Length };
                        break;
                    case "preset":
                        CheckVersion(source,request.GetProperty("stamp").GetString()!);
                        ModelImports.SavePreset(root, source, request.GetProperty("settings").Deserialize<ModelImports.Settings>()
                            ?? throw new InvalidDataException("导入预设无效。"));
                        reply = new { path = source };
                        break;
                    case "settings":
                        CheckVersion(source, request.GetProperty("stamp").GetString()!);
                        ModelImports.Save(root, source, request.GetProperty("settings").Deserialize<ModelImports.Settings>()
                            ?? throw new InvalidDataException("导入设置无效。"),
                            request.TryGetProperty("previous",out var previous) ? previous.Deserialize<ModelImports.Settings>() : null);
                        reply = new { path = source };
                        break;
                    case "extract":
                        CheckVersion(source, request.GetProperty("stamp").GetString()!);
                        reply = new { path = ModelPart.Extract(root, source, request.GetProperty("images").GetBoolean()) };
                        break;
                    case "pose":
                        frame = preview.Render(root, source, request.GetProperty("generation").GetInt64(),
                            request.GetProperty("clip").GetInt32(), request.GetProperty("normalized").GetSingle(),
                            request.TryGetProperty("view", out var view) ? view.Deserialize<ModelPosePreview.View>() : null);
                        reply = new { bytes = frame.Length, sample = preview.Stats };
                        break;
                    case "trim":
                        string path = Save(root, source, request.GetProperty("stamp").GetString()!,
                            request.GetProperty("clip").GetInt32(), request.GetProperty("start").GetSingle(),
                            request.GetProperty("end").GetSingle(), request.GetProperty("name").GetString()!,
                            request.GetProperty("glb").GetBoolean());
                        reply = new { path };
                        break;
                    default: throw new InvalidDataException("未知的模型操作。");
                }
                output.WriteLine(JsonSerializer.Serialize(reply));
            }
            catch (Exception error)
            {
                frame = null;
                output.WriteLine(JsonSerializer.Serialize(new { error = error.GetBaseException().Message }));
            }
            output.Flush();
            if (frame is not null)
            {
                pixels.Write(frame);
                pixels.Flush();
            }
        }
        return 0;
    }

    static string Stamp(string source)
    {
        var file = new FileInfo(source);
        return $"{file.Length}-{file.LastWriteTimeUtc.Ticks}";
    }

    static void CheckVersion(string source, string expected)
    {
        if (Stamp(source) != expected) throw new IOException("源模型已更改，请刷新后重新选择动作。");
    }

    static string Save(string root, string source, string stamp, int clip, float start, float end,
        string name, bool glb)
    {
        name = StudioDocument.ValidateAssetName(name);
        string extension = glb ? ".glb" : ".cganim";
        if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请填写不带扩展名的片段名称。");
        CheckVersion(source, stamp);
        var model = ModelInspection.LoadAnimationSource(root, source);
        string directory = Path.GetDirectoryName(Path.GetFullPath(source))!;
        string path = ProjectDatabase.Inside(directory, Path.Combine(directory, ProjectDatabase.ValidName(name + extension)));
        if (Path.Exists(path) || Path.Exists(path + ".meta"))
            throw new IOException("同名资源或元数据已存在，请换一个片段名称。");

        var data = ModelClipExporter.Trim(model, clip, start, end, name);
        if (data.Length > 128L << 20) throw new InvalidDataException("片段超过 128 MiB，请先减小模型或纹理。");
        string temp = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            if (glb)
            {
                using var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write);
                stream.Write(data);
            }
            else AnimationPanel.CreateClip(temp, name + ".glb", data);
            CheckVersion(source, stamp);
            if (Path.Exists(path + ".meta")) throw new IOException("同名元数据已存在，请换一个片段名称。");
            File.Move(temp, path, overwrite: false);
        }
        finally { File.Delete(temp); }
        return path;
    }
}
