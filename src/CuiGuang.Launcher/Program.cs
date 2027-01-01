using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

// IncludeAllContentForSelfExtract makes BaseDirectory the extracted bundle directory.
var mcp = args is ["--mcp"];
var report = args is ["--scene-performance", ..] or ["--edit-bench"] or ["--review-game", ..];
var bridge = mcp || report || args is ["--model-studio", ..] or ["--check-model-studio", ..]
    or ["--model-rig", ..] or ["--check-model-rig", ..];
var root = Path.Combine(AppContext.BaseDirectory, "Studio");
var start = new ProcessStartInfo(bridge
    ? Path.Combine(root, "bridge", "CuiGuang.StudioBridge.exe")
    : Path.Combine(root, "cuiguang-studio.exe"))
{
    UseShellExecute = false,
    CreateNoWindow = bridge,
    RedirectStandardInput = mcp,
    RedirectStandardOutput = mcp || report
};
if (Environment.ProcessPath is { } launcher)
    start.Environment["CUIGUANG_LAUNCHER_PATH"] = launcher;
foreach (var argument in args)
    start.ArgumentList.Add(argument);

try
{
    using var studio = Process.Start(start);
    if (mcp)
    {
        // A GUI-subsystem launcher cannot rely on the console child inheriting
        // the client's redirected handles. Relay bytes verbatim, including EOF.
        var input = studio.StandardInput.BaseStream;
        _ = Task.Run(async () =>
        {
            try { await Console.OpenStandardInput().CopyToAsync(input); }
            catch (IOException) { }
            finally { input.Dispose(); }
        });
    }
    if (mcp || report)
    {
        try { await studio.StandardOutput.BaseStream.CopyToAsync(Console.OpenStandardOutput()); }
        catch (IOException) { if (!studio.HasExited) studio.Kill(); }
    }
    studio.WaitForExit();
    return studio.ExitCode;
}
catch (Win32Exception error)
{
    if (mcp || report) Console.Error.WriteLine(error.Message);
    else MessageBoxW(IntPtr.Zero, $"无法启动淬光 Studio。\n{error.Message}\n{start.FileName}", "淬光 Studio", 0x10);
    return 1;
}

[DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);
