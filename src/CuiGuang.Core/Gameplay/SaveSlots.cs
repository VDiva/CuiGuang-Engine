using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace CuiGuang.Gameplay;

/// <summary>Local JSON saves. Choose a private per-game directory. Writers should run on the same game thread.</summary>
public sealed class SaveSlots<T> where T : class
{
    sealed record Document(int Version, T Data);
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true };
    const int MaxBytes = 8 * 1024 * 1024;
    readonly string root;
    readonly int version;
    readonly Func<T, bool>? validate;
    public int Count { get; }

    public SaveSlots(string directory, int count = 3, int version = 1, Func<T, bool>? validate = null)
    {
        if (count <= 0 || version <= 0) throw new ArgumentOutOfRangeException(nameof(count));
        root = Path.GetFullPath(directory);
        Count = count;
        this.version = version;
        this.validate = validate;
    }

    public string FileName(int slot)
    {
        if (slot < 1 || slot > Count) throw new ArgumentOutOfRangeException(nameof(slot));
        return Path.Combine(root, $"slot-{slot}.json");
    }

    bool Read(string path, [NotNullWhen(true)] out T? result)
    {
        result = null;
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length > MaxBytes) return false;
            var doc = JsonSerializer.Deserialize<Document>(file, Json);
            if (doc?.Data == null || doc.Version != version || validate?.Invoke(doc.Data) == false) return false;
            result = doc.Data;
            return true;
        }
        catch (Exception e) when (e is JsonException or FileNotFoundException or DirectoryNotFoundException or InvalidDataException)
        {
            return false;
        }
    }

    public bool TryLoad(int slot, [NotNullWhen(true)] out T? result, out bool fromBackup)
    {
        string file = FileName(slot);
        fromBackup = false;
        if (Read(file, out result)) return true;
        fromBackup = Read(file + ".bak", out result);
        return fromBackup;
    }

    public void Save(int slot, T state)
    {
        string path = FileName(slot);
        ArgumentNullException.ThrowIfNull(state);
        if (validate?.Invoke(state) == false) throw new InvalidDataException("Game state failed validation.");
        Directory.CreateDirectory(root);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, new Document(version, state), Json);
                if (file.Length > MaxBytes) throw new InvalidDataException("Save exceeds 8 MiB.");
                file.Flush(true);
            }
            // Never rotate a damaged primary into the known-good backup.
            if (Read(path, out _)) File.Replace(temporary, path, path + ".bak");
            else File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
