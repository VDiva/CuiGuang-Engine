using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace CuiGuang.Gameplay;

// The portable player opens its store before any game code runs. A write commits both
// generations in a single transaction. Opaque slot keys never turn into host file paths.
internal static class PortableSaves
{
    internal static Func<string, string?>? Read;
    internal static Action<string, string, bool>? Write;
}

/// <summary>Versioned JSON saves. Choose a private per-game directory. Writers should run on the same game thread.</summary>
public sealed class SaveSlots<T> where T : class
{
    sealed record Document(int Version, T Data);
    sealed record Envelope(int Version, JsonElement Data);
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true };
    const int MaxBytes = 8 * 1024 * 1024;
    readonly string root;
    readonly int version;
    readonly Func<T, bool>? validate;
    readonly Func<int, JsonElement, T?>? migrate;
    public int Count { get; }

    public SaveSlots(string directory, int count = 3, int version = 1, Func<T, bool>? validate = null)
        : this(directory, version, null, count, validate) { }

    /// <summary>Map an older Data payload to the current schema. Return null for unsupported versions.
    /// Loading never rewrites the original. The next explicit save backs up a valid legacy document.</summary>
    public SaveSlots(string directory, int version, Func<int, JsonElement, T?>? migrate,
        int count = 3, Func<T, bool>? validate = null)
    {
        if (count <= 0 || version <= 0) throw new ArgumentOutOfRangeException(nameof(count));
        root = Path.GetFullPath(directory);
        Count = count;
        this.version = version;
        this.validate = validate;
        this.migrate = migrate;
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
            Envelope? doc;
            if (PortableSaves.Read is {} read)
            {
                var json = read(path);
                if (json == null || System.Text.Encoding.UTF8.GetByteCount(json) > MaxBytes) return false;
                doc = JsonSerializer.Deserialize<Envelope>(json, Json);
            }
            else
            {
                using var file = File.OpenRead(path);
                if (file.Length > MaxBytes) return false;
                doc = JsonSerializer.Deserialize<Envelope>(file, Json);
            }
            if (doc == null || doc.Version <= 0 || doc.Version > version ||
                doc.Data.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return false;
            var data = doc.Version == version ? doc.Data.Deserialize<T>(Json) : migrate?.Invoke(doc.Version, doc.Data);
            if (data == null || validate?.Invoke(data) == false) return false;
            result = data;
            return true;
        }
        catch (Exception e) when (e is JsonException or FileNotFoundException or DirectoryNotFoundException or InvalidDataException
            or KeyNotFoundException or FormatException or OverflowException or InvalidOperationException)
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
        if (PortableSaves.Write is {} write)
        {
            string json = JsonSerializer.Serialize(new Document(version, state), Json);
            if (System.Text.Encoding.UTF8.GetByteCount(json) > MaxBytes) throw new InvalidDataException("Save exceeds 8 MiB.");
            write(path, json, Read(path, out _));
            return;
        }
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
