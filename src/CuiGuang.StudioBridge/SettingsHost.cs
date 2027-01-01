using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using CuiGuang.Editor;
using CuiGuang.Updates;

namespace CuiGuang.StudioBridge;

// The renderer stays on its original thread. While modal, the document and the render command
// queue are paused, and a separate STA pumps WPF messages for the shared editor window.
internal sealed partial class SettingsHost : IDisposable
{
    [DllImport("user32.dll")] static extern nint GetParent(nint window);
    internal static nint OwnerOf(nint viewport) => GetParent(viewport);
    [DllImport("user32.dll")] static extern bool EnableWindow(nint window, bool enable);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint window);

    readonly nint viewport;
    readonly TaskCompletionSource<Dispatcher> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    StudioSettingsWindow? settings;
    WorkspaceWindow? workspace;
    ReferenceExplorer? references;

    internal SettingsHost(nint viewport)
    {
        this.viewport = viewport;
        if (viewport == 0) return; // Headless bridge checks have no owner.
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            ready.SetResult(dispatcher);
            try
            {
                settings = Prepare(new StudioSettingsWindow());
                workspace = Prepare(new WorkspaceWindow());
                references = Prepare(new ReferenceExplorer());
            }
            catch (Exception ex) { Console.Error.WriteLine(ex.GetBaseException().Message); }
            Dispatcher.Run();
        }) { IsBackground = true, Name = "Studio tools" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    Dispatcher UI => viewport != 0 ? ready.Task.GetAwaiter().GetResult()
        : throw new InvalidOperationException("编辑器窗口已关闭。");

    T Prepare<T>(T window) where T : Window
    {
        new WindowInteropHelper(window) { Owner = GetParent(viewport) }.EnsureHandle();
        return window;
    }

    T Modal<T>(JsonElement request, Func<T> edit)
    {
        var owner = GetParent(viewport);
        if (owner == 0 || owner != (nint)request.GetProperty("owner").GetInt64())
            throw new InvalidOperationException("编辑器窗口已关闭。");
        return UI.Invoke(() =>
        {
            if (GetParent(viewport) != owner) throw new InvalidOperationException("编辑器窗口已关闭。");
            // GPUI and WPF have separate dispatchers. Keep the owner disabled
            // only while the tool has exclusive access to the live document.
            bool disabled = !EnableWindow(owner, false);
            try { return edit(); }
            finally
            {
                if (disabled && GetParent(viewport) == owner)
                {
                    EnableWindow(owner, true);
                    SetForegroundWindow(owner);
                }
            }
        });
    }

    internal void ResetReferences()
    {
        if (viewport != 0) UI.BeginInvoke(() => references?.Reset());
    }

    internal void ShowReferences(ReferenceSnapshot snapshot,string path,Action<string> error) =>
        UI.BeginInvoke(() =>
        {
            try { (references ??= Prepare(new ReferenceExplorer())).OpenOrActivate(snapshot,path); }
            catch(Exception ex) { error(ex.GetBaseException().Message); }
        });

    public void Dispose()
    {
        if (viewport == 0) return;
        UI.Invoke(() =>
        {
            references?.Shutdown();
            workspace?.Close();
            settings?.Close();
            Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
        });
    }

    internal static string? PickColor(nint owner, string initial, bool alpha, Action<string> preview)
    {
        string? result = null;
        var thread = new Thread(() =>
        {
            bool disabled = false;
            try
            {
                var picker = new ColorPicker(initial, alpha, preview) { ShowInTaskbar = owner == 0 };
                if (owner != 0)
                {
                    new WindowInteropHelper(picker).Owner = owner;
                    disabled = !EnableWindow(owner, false);
                }
                if (picker.ShowDialog() == true) result = picker.Value;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex.GetBaseException().Message); }
            finally
            {
                if (disabled)
                {
                    EnableWindow(owner, true);
                    SetForegroundWindow(owner);
                }
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        }) { IsBackground = true, Name = "Studio color picker" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result;
    }

    internal string Show(JsonElement request, StudioDocument doc, string? root, bool editing,
        out bool sceneChanged,
        Func<string,string,string,Task<string>> build,Func<string,string,string,Task<PublishedUpdate>> exportDelta)
    {
        var page = request.GetProperty("page").GetString() switch
        {
            "build" => SettingsPage.Build, "run" => SettingsPage.Run,
            "project" => SettingsPage.Project, "preferences" => SettingsPage.Preferences,
            "layers" => SettingsPage.Layers,
            _ => throw new ArgumentException("未知的设置窗口。")
        };
        var result = Modal(request, () => (settings ??= Prepare(new StudioSettingsWindow())).Edit(
            root,doc.Scene.Name,doc.FilePath,page,build,doc.ExplicitProject,exportDelta,
            doc.Scene.Objects.Select(o => o.Layer).Distinct().ToArray(),editing ? doc.Scene : null));
        sceneChanged = result.Lighting != null;
        if (result.Lighting != null) doc.ApplyLighting(result.Lighting);
        return result.Message;
    }
}

internal sealed partial class StudioDocument
{
    internal void ApplyLighting(CuiGuang.Core.Scene snapshot)
    {
        var before = Capture(true);
        CuiGuang.Core.LightBaker.Apply(Scene, snapshot);
        Commit(before);
    }
}
