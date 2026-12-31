using System.Text.Json;
using CuiGuang.Runtime;

namespace CuiGuang.Core;

/// <summary>Version-controlled player defaults. An empty StartScene means the current editor snapshot.</summary>
public sealed record ProjectSettings
{
    public string ProductName { get; init; } = "";
    public string CompanyName { get; init; } = "";
    public string Version { get; init; } = "1.0.0";
    public string StartScene { get; init; } = "";
    public int Width { get; init; } = 1440;
    public int Height { get; init; } = 855;
    public bool Fullscreen { get; init; }
    public bool Resizable { get; init; } = true;
    public bool Shadows { get; init; } = true;
    public int RenderHeight { get; init; } = 1080;
    public int FrameRate { get; init; }

    static string FilePath(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return ProjectDatabase.Inside(root,Path.Combine(root,"ProjectSettings","Player.json"));
    }

    public static ProjectSettings Load(string? root)
    {
        if (string.IsNullOrWhiteSpace(root)) return new();
        var file = FilePath(root);
        if (!File.Exists(file)) return new();
        try
        {
            var settings = ProjectDatabase.Read<ProjectSettings>(file);
            settings.Validate();
            return settings;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"项目设置格式无效，请检查 {file}。{ex.Message}");
        }
    }

    public void Save(string root)
    {
        Validate();
        var file = FilePath(root);
        if (StartScene.Length != 0) FindScene(root,StartScene);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        ProjectDatabase.Write(file,this);
    }

    public void Validate()
    {
        static bool SingleLine(string value,int length) =>
            value != null && value.Length <= length && !value.Any(char.IsControl);
        if (!SingleLine(ProductName,128) || !SingleLine(CompanyName,128))
            throw new InvalidDataException("产品名称和公司名称各限 128 个字符，请使用单行文本。");
        if (string.IsNullOrWhiteSpace(Version) || !SingleLine(Version,64))
            throw new InvalidDataException("请填写版本号，限 64 个字符的单行文本。");
        if (Width is <580 or >7680 || Height is <390 or >4320)
            throw new InvalidDataException("窗口宽度应为 580–7680，高度应为 390–4320。");
        if (RenderHeight is not (720 or 1080 or 1440 or 2160))
            throw new InvalidDataException("渲染高度应为 720、1080、1440 或 2160。");
        if (FrameRate is not (0 or 30 or 60 or 120))
            throw new InvalidDataException("请跟随显示器刷新率，或选择 30、60、120 帧。");
        if (StartScene == null) throw new InvalidDataException("请设置启动场景或选择当前场景。");
    }

    public static string[] Scenes(string? root) => string.IsNullOrWhiteSpace(root) ? [] :
        RuntimeAssets.SceneFiles(Path.GetFullPath(root)).Select(scene=>scene.Relative).ToArray();

    // Only use the enumerated path. A configured scene may have moved or become a link since the dialog opened.
    static string FindScene(string? root,string choice)
    {
        if (!string.IsNullOrWhiteSpace(root))
        {
            var entry = RuntimeAssets.SceneFiles(Path.GetFullPath(root))
                .FirstOrDefault(scene=>string.Equals(scene.Relative,choice,StringComparison.OrdinalIgnoreCase));
            if (entry != null) return entry.FullName;
        }
        throw new FileNotFoundException($"找不到可导出的启动场景，请重新选择。{choice}");
    }

    public static Scene ResolveScene(string? root,string choice,Scene current) =>
        choice == "" ? current : SceneFile.Load(FindScene(root,choice));
}
