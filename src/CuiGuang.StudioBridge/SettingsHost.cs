using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Interop;
using System.Windows.Threading;
using CuiGuang.Editor;
using CuiGuang.Updates;

namespace CuiGuang.StudioBridge;

// The renderer stays on its original thread. While modal, the document and the render command
// queue are paused, and a separate STA pumps WPF messages for the shared editor window.
internal static partial class SettingsHost
{
    [DllImport("user32.dll")] static extern nint GetParent(nint window);
    internal static nint OwnerOf(nint viewport) => GetParent(viewport);
    [DllImport("user32.dll")] static extern bool EnableWindow(nint window, bool enable);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint window);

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

    internal static string Show(nint viewport, JsonElement request, StudioDocument doc, string? root, bool editing,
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
        nint owner = viewport == 0 ? 0 : GetParent(viewport);
        if (viewport != 0 && (owner == 0 || owner != (nint)request.GetProperty("owner").GetInt64()))
            throw new InvalidOperationException("编辑器窗口已关闭。");

        string result = "";
        CuiGuang.Core.Scene? lighting = null;
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var window = new StudioSettingsWindow(root,doc.Scene.Name,doc.FilePath,page,build,doc.ExplicitProject,exportDelta,
                    usedLayers: doc.Scene.Objects.Select(o => o.Layer).Distinct().ToArray(),currentScene:editing ? doc.Scene : null);
                // WPF only disables owners on the same dispatcher. Our owner is the GPUI window.
                if (owner != 0)
                {
                    new WindowInteropHelper(window).Owner = owner;
                    EnableWindow(owner, false);
                }
                if(window.ShowDialog()==true) lighting = window.PendingLighting;
                result = window.ResultMessage;
            }
            catch (Exception e) { failure = ExceptionDispatchInfo.Capture(e); }
            finally
            {
                if (owner != 0 && GetParent(viewport) == owner)
                {
                    EnableWindow(owner, true);
                    SetForegroundWindow(owner);
                }
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        }) { IsBackground = true, Name = "Studio settings" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
        sceneChanged = lighting != null;
        if (lighting != null) doc.ApplyLighting(lighting);
        return result;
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
