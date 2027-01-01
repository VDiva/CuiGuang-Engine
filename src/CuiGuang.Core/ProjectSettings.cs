using System.Text.Json;
using CuiGuang.Runtime;

namespace CuiGuang.Core;

/// <summary>Version-controlled player defaults. An empty StartScene means the current editor snapshot.</summary>
public sealed record ProjectSettings
{
    public string ProductName { get; init; } = "";
    public string CompanyName { get; init; } = "";
    public string Version { get; init; } = "1.0.0";
    public string ApplicationIdentifier { get; init; } = "";
    public int BuildNumber { get; init; } = 1;
    public string DefaultIcon { get; init; } = "";
    public string StartScene { get; init; } = "";
    public int Width { get; init; } = 1440;
    public int Height { get; init; } = 855;
    public bool Fullscreen { get; init; }
    public bool Resizable { get; init; } = true;
    public bool AllowFullscreenSwitch { get; init; } = true;
    public bool RunInBackground { get; init; } = true;
    public bool ForceSingleInstance { get; init; }
    public bool UsePlayerLog { get; init; } = true;
    public bool DevelopmentBuild { get; init; }
    public bool ObfuscateScripts { get; init; } = true;
    public bool AllowUnsafeCode { get; init; }
    public string ScriptingDefineSymbols { get; init; } = "";
    public bool Shadows { get; init; } = true;
    public RenderPipelineAsset RenderPipeline { get; init; } = new();
    public int RenderHeight { get; init; } = 1080;
    public int FrameRate { get; init; }
    internal const bool DefaultUseBepu3D = true;
    /// <summary>Missing settings use BepuPhysics. Persist false to keep an explicit lightweight solver selection.</summary>
    public bool UseBepu3D { get; init; } = DefaultUseBepu3D;
    public PhysicsLayers PhysicsLayers { get; init; } = new();
    public InputProfile Input { get; init; } = new();
    public AudioMix AudioMix { get; init; } = new();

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
        if (!GameFiles.Exists(file)) return new();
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
        if (StartScene.Length != 0) FindScene(root,StartScene);
        if (DefaultIcon.Length != 0) ProjectIcon.Png(root,DefaultIcon,64);
        Write(root);
    }

    // The snapshot is written before Assets are copied. Resolve build inputs against the project only.
    internal void Write(string root)
    {
        var file = FilePath(root);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        ProjectDatabase.Write(file,this);
    }

    public string[] DefineSymbols()
    {
        if (ScriptingDefineSymbols == null || ScriptingDefineSymbols.Length > 2048)
            throw new InvalidDataException("脚本宏定义最多 2048 个字符。");
        var symbols = ScriptingDefineSymbols.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var symbol in symbols)
        {
            if (symbol is "true" or "false" || !(char.IsLetter(symbol[0]) || symbol[0] == '_') ||
                symbol.Any(c => !char.IsLetterOrDigit(c) && c != '_'))
                throw new InvalidDataException($"脚本宏名称无效「{symbol}」。请用英文分号分隔，以字母或下划线开头。");
            if (symbol is "DEBUG" or "DEVELOPMENT_BUILD")
                throw new InvalidDataException($"「{symbol}」由开发构建开关控制。");
        }
        return symbols.Distinct(StringComparer.Ordinal).ToArray();
    }

    public void Validate()
    {
        static bool SingleLine(string value,int length) =>
            value != null && value.Length <= length && !value.Any(char.IsControl);
        if (!SingleLine(ProductName,128) || !SingleLine(CompanyName,128))
            throw new InvalidDataException("产品名称和公司名称各限 128 个字符，请使用单行文本。");
        if (string.IsNullOrWhiteSpace(Version) || !SingleLine(Version,64))
            throw new InvalidDataException("请填写版本号，限 64 个字符的单行文本。");
        if (!SingleLine(ApplicationIdentifier, 155) || ApplicationIdentifier.Length > 0 &&
            (!ApplicationIdentifier.Contains('.') || ApplicationIdentifier.Split('.').Any(part =>
                part.Length == 0 || !char.IsAsciiLetter(part[0]) || !part.All(char.IsAsciiLetterOrDigit))))
            throw new InvalidDataException("应用标识请使用 com.company.game 格式，至少两段，每段以英文字母开头，仅含字母和数字。");
        if (BuildNumber is < 1 or > 2100000000)
            throw new InvalidDataException("构建号应为 1 到 2100000000 之间的整数。");
        if (DefaultIcon == null || DefaultIcon.Length != 0 && !ProjectIcon.ValidPath(DefaultIcon))
            throw new InvalidDataException("游戏图标请选择 Assets 下的 PNG、JPG 或 ICO 文件。");
        DefineSymbols();
        if (Width is <580 or >7680 || Height is <390 or >4320)
            throw new InvalidDataException("窗口宽度应为 580–7680，高度应为 390–4320。");
        if (RenderHeight is not (720 or 1080 or 1440 or 2160))
            throw new InvalidDataException("渲染高度应为 720、1080、1440 或 2160。");
        if (FrameRate is not (0 or 30 or 60 or 120))
            throw new InvalidDataException("请跟随显示器刷新率，或选择 30、60、120 帧。");
        if (RenderPipeline == null) throw new InvalidDataException("渲染管线设置不能为空。");
        RenderPipeline.Validate();
        if (PhysicsLayers == null) throw new InvalidDataException("层与碰撞矩阵设置不能为空。");
        PhysicsLayers.Validate();
        if (Input == null || AudioMix == null) throw new InvalidDataException("输入和混音设置不能为空。");
        Input.Resolve();
        AudioMix.Validate();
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
