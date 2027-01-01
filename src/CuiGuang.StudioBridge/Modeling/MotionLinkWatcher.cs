using CuiGuang.Core;

namespace CuiGuang.StudioBridge.Modeling;

// No scene access here. Publishing a GLB triggers the normal debounced asset
// refresh, including Studio's checks for play mode and unfinished edits.
internal sealed class MotionLinkWatcher(string root, Action<string,bool> report) : IDisposable
{
    readonly object gate = new();
    readonly HashSet<string> pending = new(StringComparer.OrdinalIgnoreCase);
    readonly CancellationTokenSource stop = new();
    FileSystemWatcher? rigs;
    bool running, all;

    void Report(string message, bool warning)
    {
        if (stop.IsCancellationRequested) return;
        try { report(message, warning); }
        catch (IOException) { } // The host may close the pipe before the last conversion returns.
        catch (ObjectDisposedException) { }
    }

    public void Queue(string[]? paths)
    {
        lock (gate)
        {
            if (stop.IsCancellationRequested || !Directory.Exists(Path.Combine(root, "ProjectSettings", "ModelMotionLinks"))) return;
            if (paths == null) all = true;
            else
            {
                foreach (var path in paths)
                    if (LinkedAssetWatcher.IsModelDependency(path) || Path.GetExtension(path).ToLowerInvariant() is
                        ".glb" or ".gltf" or ".fbx" or ".cgmodel" or ".cganim" or ".json")
                        pending.Add(path);
                if (pending.Count == 0) return;
            }
            if (running) return;
            running = true;
            // Procedural .cganim sources use WPF to evaluate their training rig.
            var worker = new Thread(Run) { IsBackground = true, Name = "Shared animation refresh" };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }
    }

    void WatchRigs()
    {
        lock (gate)
        {
            if (rigs != null || stop.IsCancellationRequested) return;
            var folder = ProjectDatabase.Inside(root, Path.Combine(root, "ProjectSettings", "ModelRigs"));
            if (!Directory.Exists(folder)) return;
            rigs = new FileSystemWatcher(folder, "*.json");
            rigs.Changed += (_, e) => Queue([e.FullPath]);
            rigs.Created += (_, e) => Queue([e.FullPath]);
            rigs.Deleted += (_, e) => Queue([e.FullPath]);
            rigs.Renamed += (_, e) => Queue([e.OldFullPath, e.FullPath]);
            rigs.Error += (_, _) => Queue(null);
            rigs.EnableRaisingEvents = true;
        }
    }

    void Run()
    {
        while (true)
        {
            HashSet<string>? changed;
            lock (gate)
            {
                if (stop.IsCancellationRequested || !all && pending.Count == 0) { running = false; return; }
                changed = all ? null : new(pending, StringComparer.OrdinalIgnoreCase);
                pending.Clear();
                all = false;
            }
            try
            {
                WatchRigs();
                foreach (var config in Directory.EnumerateFiles(MotionLink.Folder(root), "*.json"))
                {
                    if (stop.IsCancellationRequested) break;
                    try
                    {
                        var link = MotionLink.Read(root, config);
                        if (link.Refresh(root, changed, stop.Token))
                            Report($"已同步共享动作 · {link.Output.Relative}", false);
                    }
                    catch (Exception e) when (e is not OutOfMemoryException && !stop.IsCancellationRequested)
                    { Report("共享动作未更新 · " + e.GetBaseException().Message, true); }
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Report("共享动作未更新 · " + e.GetBaseException().Message, true);
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            stop.Cancel();
            rigs?.Dispose();
        }
    }
}
