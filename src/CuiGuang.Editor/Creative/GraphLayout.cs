using System.IO;
using System.Text.Json;

namespace CuiGuang.Editor;

internal sealed record GraphLayout(double Left = 314, double Right = 214, double Bottom = .64, double Height = .44,
    double Width = .42, bool Details = true, bool? Library = null, int Dock = 0)
{
    static string FileName => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CuiGuang", "Editor", "material-layout.json");

    public static GraphLayout Read()
    {
        if (Environment.GetCommandLineArgs().Contains("--check")) return new();
        try
        {
            var l = JsonSerializer.Deserialize<GraphLayout>(File.ReadAllText(FileName));
            if (l is { Left: >= 100 and <= 1000, Right: >= 100 and <= 1000, Bottom: > 0 and < 10,
                Height: > 0 and < 1, Width: > 0 and < 1, Dock: >= 0 and <= 2 }) return l;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
        var temp = FileName + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            File.Move(temp, FileName, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
