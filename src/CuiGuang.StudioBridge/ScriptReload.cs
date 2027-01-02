using CuiGuang.Core;
using CuiGuang.Editor;

namespace CuiGuang.StudioBridge;

// Per-play watcher. Workers may compile source but only the game thread can
// install a library. Stopping play drops all results, including in-flight ones.
internal sealed class ScriptReload : IDisposable
{
    readonly FileSystemWatcher watcher;
    readonly string root;
    readonly Func<string[]> sources;
    readonly object gate = new();
    long revision, requested, due;
    Task<Build>? compiling;
    bool disposed;

    internal sealed record Build(int Count, GameCompiler.Result Result);

    public ScriptReload(string root, Func<string[]> sources)
    {
        this.root = root;
        this.sources = sources;
        watcher = new FileSystemWatcher(Path.Combine(root,"Assets"))
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName |
                           NotifyFilters.LastWrite | NotifyFilters.Size
        };
        watcher.Created += Changed;
        watcher.Changed += Changed;
        watcher.Renamed += Changed;
        watcher.Deleted += Changed;
        watcher.Error += (_, _) => Schedule();
        try { watcher.EnableRaisingEvents = true; }
        catch { watcher.Dispose(); throw; }
    }

    static bool Relevant(string? relative)
    {
        if (string.IsNullOrEmpty(relative)) return false;
        var parts = relative.Split(Path.DirectorySeparatorChar);
        if (parts.Any(p => p.StartsWith('.') || p.Equals("Editor", StringComparison.OrdinalIgnoreCase)))
            return false;
        return relative.EndsWith(".cs",StringComparison.OrdinalIgnoreCase) ||
               parts[0].Equals("Plugins",StringComparison.OrdinalIgnoreCase) &&
               relative.EndsWith(".dll",StringComparison.OrdinalIgnoreCase);
    }

    void Changed(object sender, FileSystemEventArgs e)
    {
        if (Relevant(e.Name) || e is RenamedEventArgs old && Relevant(old.OldName) ||
            e.ChangeType == WatcherChangeTypes.Renamed && Directory.Exists(e.FullPath))
            Schedule();
    }

    void Schedule()
    {
        lock (gate)
        {
            revision++;
            due = Environment.TickCount64 + 400;
        }
    }

    Build Compile()
    {
        try
        {
            var files = sources();
            return new(files.Length, GameCompiler.Compile(files, projectRoot:root));
        }
        catch (Exception ex)
        {
            return new(0, new(null,[new(ex.GetBaseException().Message,null,0)]));
        }
    }

    // Debounce atomic-save sequences and discard any obsolete compilation.
    public Build? Poll()
    {
        lock (gate)
        {
            if (disposed || compiling is { IsCompleted:false }) return null;
            if (compiling != null)
            {
                var completed = compiling;
                compiling = null;
                if (requested == revision) return completed.GetAwaiter().GetResult();
            }
            if (requested != revision && Environment.TickCount64 >= due)
            {
                requested = revision;
                compiling = Task.Run(Compile);
            }
            return null;
        }
    }

    public static void Install(PlaySession session, Build build, ref ScriptLibrary? active)
    {
        if (build.Result.Issues.Length != 0 || build.Count > 0 && build.Result.Assembly == null)
            throw new InvalidDataException("脚本编译失败。");
        var next = build.Result.Assembly is { } bytes ? new ScriptLibrary(bytes) : null;
        var previous = active;
        try
        {
            foreach (var owner in session.Scene.Objects)
                foreach (var script in owner.Components.OfType<ScriptComponent>())
                    if (ScriptLibrary.ResolveType(previous, script.ClassName) != null &&
                        ScriptLibrary.ResolveType(next, script.ClassName) == null)
                        throw new InvalidDataException($"正在使用的脚本已丢失 · {script.ClassName}");
            try { session.Scripts.Bind(session.Scene, next); }
            catch
            {
                session.Scripts.Bind(session.Scene, previous);
                throw;
            }
            active = next;
        }
        catch { next?.Dispose(); throw; }
        previous?.Dispose();
    }

    public void Dispose()
    {
        lock (gate) disposed = true;
        watcher.Dispose();
    }
}
