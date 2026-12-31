using CuiGuang.Editor;

namespace CuiGuang.StudioBridge;

// The bridge can be asleep waiting for a viewport command. Run the import on a timer
// instead of depending on a render frame or on the user selecting the project tab.
internal sealed class WorkbookWatcher : IDisposable
{
    readonly FileSystemWatcher watcher;
    readonly System.Threading.Timer timer;
    readonly string root;
    readonly Action<int, string?> report;
    volatile bool disposed;

    public WorkbookWatcher(string root, Action<int, string?> report)
    {
        this.root = root;
        this.report = report;
        watcher = new FileSystemWatcher(Path.Combine(root, "Assets"))
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
        };
        timer = new(_ => Refresh(), null, Timeout.Infinite, Timeout.Infinite);
        watcher.Created += Changed;
        watcher.Changed += Changed;
        watcher.Renamed += Changed;
        watcher.Deleted += Changed;
        watcher.Error += (_, _) => Schedule();
        watcher.EnableRaisingEvents = true;
        Refresh();
    }

    void Changed(object sender, FileSystemEventArgs e)
    {
        bool Relevant(string path) => ProjectTables.InFolder(root, path) &&
            !path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);
        if (Relevant(e.FullPath) || e is RenamedEventArgs moved && Relevant(moved.OldFullPath)) Schedule();
    }

    void Schedule()
    {
        if (!disposed) timer.Change(450, Timeout.Infinite);
    }

    public void Refresh()
    {
        if (disposed) return;
        int count = 0;
        string? error = null;
        try { count = ProjectTables.Sync(root); }
        catch (Exception ex) { error = ex.GetBaseException().Message; }
        if (!disposed) report(count, error);
    }

    public void Dispose()
    {
        disposed = true;
        watcher.Dispose();
        timer.Dispose();
    }
}
