namespace CuiGuang.StudioBridge;

// This watcher never reads the scene or runs user code. Studio decides when a
// batch may be applied, after playback and any active field edits finish.
internal sealed class LinkedAssetWatcher : IDisposable
{
    readonly object gate = new();
    readonly FileSystemWatcher files;
    readonly System.Threading.Timer timer;
    readonly HashSet<string> pending = new(StringComparer.OrdinalIgnoreCase);
    readonly Action<string[], bool, string[][]> report;
    readonly List<string[]> renames = [];
    Modeling.MotionLinkWatcher? motions;
    bool structural;
    bool disposed;

    internal static bool IsModelDependency(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".bin" or ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp" or ".ktx2";
    internal static bool Supports(string path) => IsModelDependency(path) || Path.GetExtension(path).ToLowerInvariant() is
        ".obj" or ".glb" or ".gltf" or ".fbx" or ".cgmodel" or ".cgmat" or ".cgmi" or ".cgfx" or ".cgstate" or ".cgclip" or ".cganim" or ".cgbp"
        or ".cgbt" or ".cgbb" or ".cgdialogue" or ".cgskill" or ".cgquest" or ".cgtable" or ".cgvolume" or ".cgrig2d";

    // FileSystemWatcher may only report a parent directory when a whole folder moves.
    internal static int SyncUiChanges(string root, string[] paths, bool structural) =>
        paths.Any(path => path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) ||
            (structural && Directory.Exists(path))) ? Editor.UiPrefabScripts.Sync(root) : 0;

    public LinkedAssetWatcher(string root, Action<string[]> report) : this(root, (paths, _, _) => report(paths)) { }

    internal void WatchMotionLinks(Action<string, bool> report)
    {
        motions = new Modeling.MotionLinkWatcher(Path.GetDirectoryName(files.Path)!, report);
        motions.Queue(null);
    }

    public LinkedAssetWatcher(string root, Action<string[], bool, string[][]> report)
    {
        this.report = report;
        files = new FileSystemWatcher(Path.Combine(root, "Assets"))
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.DirectoryName
        };
        timer = new(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
        files.Created += Changed;
        files.Changed += Changed;
        files.Deleted += Changed;
        files.Renamed += (_, e) =>
        {
            lock (gate)
            {
                if (disposed) return;
                if (Visible(e.OldFullPath) && Visible(e.FullPath)) renames.Add([e.OldFullPath, e.FullPath]);
                Enqueue(e.OldFullPath, true);
                Enqueue(e.FullPath, true);
            }
        };
        files.Error += (_, _) => Enqueue(files.Path, true);
        files.EnableRaisingEvents = true;
    }

    void Changed(object sender, FileSystemEventArgs e) => Enqueue(e.FullPath, e.ChangeType != WatcherChangeTypes.Changed);

    static bool Visible(string path) => !Path.GetFileName(path).StartsWith('.') &&
        !Path.GetFileName(path).StartsWith("~$") && Path.GetExtension(path).ToLowerInvariant() is not (".tmp" or ".meta");

    void Enqueue(string path, bool structure)
    {
        structure &= Visible(path);
        var asset = path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) ? path[..^5] : path;
        if (!structure && !Supports(asset) && !asset.EndsWith(".prefab",StringComparison.OrdinalIgnoreCase)) return;
        lock (gate)
        {
            if (disposed) return;
            structural |= structure;
            pending.Add(path);
            timer.Change(420, Timeout.Infinite);
        }
    }

    void Flush()
    {
        string[] changed;
        string[][] moved;
        bool refresh;
        lock (gate)
        {
            if (disposed || pending.Count == 0) return;
            changed = pending.ToArray();
            pending.Clear();
            moved = renames.ToArray();
            renames.Clear();
            refresh = structural;
            structural = false;
        }
        try
        {
            report(changed, refresh, moved);
            motions?.Queue(changed);
        }
        catch (IOException) { } // The parent closed the pipe during shutdown.
    }

    public void Dispose()
    {
        lock (gate) disposed = true;
        motions?.Dispose();
        files.Dispose();
        timer.Dispose();
    }
}
