using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CuiGuang.Core;

namespace CuiGuang.Editor;

partial class Studio
{
    // One editor and project index for the lifetime of the parent Studio project.
    // File-specific pages are still created on demand and keyed by project asset ID.
    ProjectDatabase? assetHostProject;
    bool AssetHostConnected => assetHostProject != null;
    bool assetHostNeedsRefresh, hidingAssetHost;
    Window[] hiddenTools = [];
    sealed record AssetRequest(string Path, string? AnimationSource);

    static void SendAssetHost(string line)
    {
        try
        {
            using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
            output.WriteLine(line.Replace('\n', ' ').Replace('\r', ' '));
        }
        catch (IOException) { } // Parent closed its end while the editor was active.
    }

    void StartAssetHost()
    {
        ProjectStartup(null);
        projectBackups.Stop();
        // Create the HWND without showing it, activating it or loading the scene.
        new WindowInteropHelper(this).EnsureHandle();
        if (args.Contains("--check"))
        {
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, SelfCheck);
            return;
        }
        Debug.Sink = text => Dispatcher.BeginInvoke(() => Log(text));
        _ = Task.Run(ReadAssetRequests);
    }

    async Task ReadAssetRequests()
    {
        try
        {
            using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
            while (input.ReadLine() is { } line)
            {
                bool connected = await Dispatcher.InvokeAsync(() =>
                {
                    if (!AssetHostConnected || closingWorkspace) return false;
                    try { OpenHostedAsset(line); }
                    catch (Exception ex) { SendAssetHost("error:" + ex.GetBaseException().Message); }
                    return AssetHostConnected;
                });
                if (!connected) return;
            }
        }
        catch (IOException) { }
        catch (OperationCanceledException) { return; }

        // EOF (including a parent crash) is a real close. If the user cancels
        // the save prompt the window remains a regular, independent editor.
        while (!Dispatcher.HasShutdownStarted)
        {
            if (await Dispatcher.InvokeAsync(() =>
            {
                if (!AssetHostConnected || closingWorkspace) return true;
                if (hidingAssetHost || ComponentDispatcher.IsThreadModal) return false;
                assetHostProject = null;
                Close();
                return true;
            })) return;
            await Task.Delay(100);
        }
    }

    void OpenHostedAsset(string line)
    {
        if (hidingAssetHost || ComponentDispatcher.IsThreadModal || playing)
            throw new InvalidOperationException("请先关闭资源编辑器中的对话框或停止运行。");
        var request = JsonSerializer.Deserialize<AssetRequest>(line, JsonSerializerOptions.Web);
        var db = assetHostProject!;
        if (request?.Path == null || !Path.IsPathFullyQualified(request.Path))
            throw new InvalidDataException("请使用项目资源的绝对路径。");
        var file = new FileInfo(ProjectDatabase.Inside(db.AssetRoot, request.Path));
        if (!file.Exists) throw new FileNotFoundException("资源已移走或不存在。");
        if (assetHostNeedsRefresh || db.At(file.FullName) is not { } indexed ||
            file.LastWriteTimeUtc.Ticks != indexed.Modified || file.Length != indexed.Size)
        {
            SyncProject(false);
            assetHostNeedsRefresh = false;
        }
        if (db.At(file.FullName) is not { IsFolder: false } item || AssetKindOf(item.Extension) == null ||
            item.Extension is ".cgs" or ".cs")
            throw new InvalidDataException("请选择当前项目 Assets 下已识别的资源文件。");
        var source = item.Extension == ".cgstate" ? db.Find(request.AnimationSource) : null;
        if (source is not { Extension: ".glb" or ".gltf" or ".cganim" }) source = null;
        if (source != null) ProjectDatabase.Inside(db.AssetRoot, source.Path);

        // Reuse clean tabs unless the backing file or controller preview changed.
        // A live draft always wins, including when its file was edited externally.
        if (documents.Find(d => d.Asset?.Id == item.Id) is { } page &&
            (page.Asset != item || page.AnimationSource != source))
        {
            if (page.Frame.IsKeyboardFocusWithin) Keyboard.ClearFocus();
            if (!page.Page.Dirty()) ClosePage(page, false);
        }
        animationSource = source;
        try { UseResource(item); }
        finally { animationSource = null; }
        if (!IsVisible)
        {
            if (!IsLoaded) RememberProject();
            firstPage.Child = activePage?.Frame;
            secondPage.Child = partner?.Frame;
            foreach (var doc in documents)
                if (doc.Floating != null) doc.Floating.Content = doc.Frame;
            Show();
            foreach (var window in hiddenTools)
                if (OwnedWindows.Cast<Window>().Contains(window)) window.Show();
            hiddenTools = [];
            timer.Start();
            CompositionTarget.Rendering += Draw;
            // Self-checks skip the project timer setup (its default interval is zero).
            projectBackups.IsEnabled = !args.Contains("--check") && preferences.AutoBackup;
            if (documents.Count > 0) documentTimer.Start();
        }
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (!args.Contains("--check")) (documents.Find(d => d.Asset?.Id == item.Id)?.Floating ?? this).Activate();
    }

    void HideAssetHost()
    {
        if (hidingAssetHost || !IsVisible) return;
        hidingAssetHost = true;
        try
        {
            if (!args.Contains("--check") && !CanDiscard(true)) return;
            CompositionTarget.Rendering -= Draw;
            timer.Stop();
            projectBackups.Stop();
            CloseMediaPreview();
            referenceGraph?.Reset();
            // CanDiscard has asked about all edits. Anything still dirty was
            // explicitly discarded and must never reappear on the next open.
            ClosePages(documents.Where(d => d.Page.Dirty()), false);
            if (dirty)
            {
                var path = filePath;
                ReplaceScene(ReadInitialScene(ref path), path);
            }
            hiddenTools = OwnedWindows.Cast<Window>().Where(w => w.IsVisible).ToArray();
            foreach (var window in hiddenTools) window.Hide();
            Hide();
            // Removing the content from the visual tree pauses Unloaded-based
            // preview timers as well as controls listening to IsVisibleChanged.
            firstPage.Child = secondPage.Child = null;
            foreach (var doc in documents)
            {
                if (doc.Floating != null) doc.Floating.Content = null;
                if (doc.Page.Content is LogicGraph graph) graph.SuspendForHost();
            }
            documentTimer.Stop();
        }
        finally { hidingAssetHost = false; }
    }

    sealed partial class LogicGraph
    {
        // A live debugger survives scene-tab switches, but must release its
        // breakpoints and polling connection when the entire editor is hidden.
        public void SuspendForHost()
        {
            discovery?.Cancel();
            StopDebug();
        }
    }

    void UpdateAssetHostProject(ProjectDatabase? next)
    {
        if (assetHostProject == null) return;
        if (string.Equals(next?.ProjectFile, assetHostProject.ProjectFile, StringComparison.OrdinalIgnoreCase))
            assetHostProject = next;
        else
        {
            assetHostProject = null;
            SendAssetHost("detached");
        }
    }
}
