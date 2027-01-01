using System.IO;
using System.Text.Json;

namespace CuiGuang.Editor;

// Shared by Studio and the full editor. These settings must never travel with a project.
internal sealed record EditorPreferences
{
    public bool AutoBackup { get; init; } = true;
    public int BackupSeconds { get; init; } = 90;
    public bool ClearOnPlay { get; init; }
    public bool SoftwareModelPreview { get; init; }
    // An empty path follows auto-detection. An IDE update can move a saved executable.
    public string ScriptEditor { get; init; } = "";
    public bool Grid { get; init; }
    public bool Snap { get; init; }
    public float MoveStep { get; init; } = .5f;
    public float RotateStep { get; init; } = 15f;
    public float ScaleStep { get; init; } = .1f;
    public float LookSensitivity { get; init; } = 1f;
    public bool InvertY { get; init; }
    public bool McpEnabled { get; init; } = true;

    internal static bool McpDisabledByEnvironment => Environment.GetEnvironmentVariable("CUIGUANG_MCP") == "0";
    // An unreadable file must not silently re-enable previously disabled access.
    internal static bool McpAllowed => !McpDisabledByEnvironment && Load(out var warning).McpEnabled && warning == null;

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true
    };
    static string FileName => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CuiGuang", "Editor", "preferences.json");

    public void Validate()
    {
        if (BackupSeconds is < 30 or > 3600)
            throw new InvalidDataException("自动备份间隔应为 30 至 3600 秒。");
        if (!(LookSensitivity is >= .1f and <= 4f))
            throw new InvalidDataException("视角灵敏度应在 0.1 至 4 之间。");
        if (!(MoveStep is >= .001f and <= 1000) || !(ScaleStep is >= .001f and <= 1000))
            throw new InvalidDataException("移动和缩放步长应在 0.001 至 1000 之间。");
        if (!(RotateStep is >= .01f and <= 360))
            throw new InvalidDataException("旋转步长应为 0.01 至 360 度。");
    }

    public static JsonElement Message() => JsonSerializer.SerializeToElement(Load(), Json);
    public static EditorPreferences Load() => Load(out _);
    public static EditorPreferences Load(out string? warning, string? file = null)
    {
        warning = null;
        try
        {
            file ??= FileName;
            if (!File.Exists(file)) return new();
            if (new FileInfo(file).Length > 64 * 1024) throw new InvalidDataException("文件过大。");
            var settings = JsonSerializer.Deserialize<EditorPreferences>(File.ReadAllText(file), Json)
                ?? throw new InvalidDataException("空的首选项文件。");
            settings.Validate();
            return settings;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            warning = "无法读取首选项，已使用默认值。保存后将替换原文件。";
            return new();
        }
    }

    public void Save(string? file = null)
    {
        Validate();
        file ??= FileName;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
            File.Move(temp, file, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
