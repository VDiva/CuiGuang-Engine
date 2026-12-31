using System.ComponentModel;
using System.Runtime.InteropServices;
using CuiGuang.Updates;

namespace CuiGuang.Player;

internal sealed class UpdateWindow : IProgress<UpdateProgress>
{
    // Progress is reported by workers. Coalesce updates and only touch controls on the UI thread.
    UpdateProgress? latest;
    void IProgress<UpdateProgress>.Report(UpdateProgress value) => Interlocked.Exchange(ref latest, value);

    public static UpdateSession Prepare(string gameRoot, bool interactive)
    {
        if (!interactive || !UpdateSession.IsConfigured(gameRoot))
            return UpdateSession.PrepareAsync(gameRoot).GetAwaiter().GetResult();

        using var stop = new CancellationTokenSource();
        using var window = new NativeWindow("游戏更新", 460, 156);
        InitCommonControls();
        nint Control(string name, string text, int x, int y, int width, int height, int id = 0)
        {
            const uint childVisible = 0x50000000;
            var control = NativeWindow.CreateWindowExW(0, name, text, childVisible,
                x, y, width, height, window.Handle, id, 0, 0);
            if (control == 0) throw new Win32Exception();
            NativeWindow.SendMessageW(control, 0x0030, GetStockObject(17), 0); // WM_SETFONT
            return control;
        }
        var status = Control("STATIC", "正在检查版本…", 20, 20, 420, 40);
        var bar = Control("msctls_progress32", "", 20, 65, 420, 10);
        var cancel = Control("BUTTON", "取消更新", 332, 100, 108, 32, 2);
        window.Show();

        var progress = new UpdateWindow();
        var task = UpdateSession.PrepareAsync(gameRoot, progress, stop.Token);
        while (!task.IsCompleted)
        {
            window.Pump(allowFullscreenSwitch: false);
            if (!stop.IsCancellationRequested && (window.Closing || window.CancelPressed))
            {
                NativeWindow.EnableWindow(cancel, false);
                NativeWindow.SetWindowTextW(status, "正在取消更新，检查本地版本…");
                stop.Cancel();
            }
            if (!stop.IsCancellationRequested && Interlocked.Exchange(ref progress.latest, null) is { } report)
            {
                double amount = report.Total <= 0 ? 0 : Math.Clamp((double)report.Completed / report.Total, 0, 1);
                NativeWindow.SetWindowTextW(status, report.Total <= 0 ? report.Message : $"{report.Message}    {amount:P0}");
                NativeWindow.SendMessageW(bar, 0x0402, (int)(amount * 100), 0); // PBM_SETPOS
            }
            NativeWindow.Wait(33);
        }
        return task.GetAwaiter().GetResult();
    }

    [DllImport("comctl32.dll")] static extern void InitCommonControls();
    [DllImport("gdi32.dll")] static extern nint GetStockObject(int index);
}
