using System.IO;
using System.Text.Json;

namespace CuiGuang.PlayKit;

/// <summary>Save beside the target so a failed write cannot leave a half-written editor document.</summary>
internal static class PanelAssets
{
    static readonly JsonSerializerOptions Json = new()
    {
        IncludeFields = true, IgnoreReadOnlyProperties = true, PropertyNameCaseInsensitive = true, WriteIndented = true
    };
    public static T Read<T>(string path, int maxMiB) where T : class
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > maxMiB * 1024L * 1024) throw new InvalidDataException($"资源超过 {maxMiB} MiB。");
        return JsonSerializer.Deserialize<T>(stream, Json) ?? throw new InvalidDataException("空资源文件。");
    }
    public static void Write<T>(string path, T data, bool replace)
    {
        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        string temp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, data, Json);
            File.Move(temp, full, replace);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
