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
internal static class SettingsHost
{
    [DllImport("user32.dll")] static extern nint GetParent(nint window);
    [DllImport("user32.dll")] static extern bool EnableWindow(nint window, bool enable);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint window);

    internal static string Show(nint viewport, JsonElement request, StudioDocument doc, string? root,
        Func<string,string,Task<string>> build,Func<string,string,string,Task<PublishedUpdate>> exportDelta)
    {
        var page = request.GetProperty("page").GetString() switch
        {
            "build" => SettingsPage.Build, "run" => SettingsPage.Run,
            "project" => SettingsPage.Project, "preferences" => SettingsPage.Preferences,
            _ => throw new ArgumentException("未知的设置窗口。")
        };
        nint owner = viewport == 0 ? 0 : GetParent(viewport);
        if (viewport != 0 && (owner == 0 || owner != (nint)request.GetProperty("owner").GetInt64()))
            throw new InvalidOperationException("编辑器窗口已关闭。");

        string result = "";
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var window = new StudioSettingsWindow(root,doc.Scene.Name,doc.FilePath,page,build,doc.ExplicitProject,exportDelta);
                // WPF only disables owners on the same dispatcher. Our owner is the GPUI window.
                if (owner != 0)
                {
                    new WindowInteropHelper(window).Owner = owner;
                    EnableWindow(owner, false);
                }
                window.ShowDialog();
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
        return result;
    }
}
