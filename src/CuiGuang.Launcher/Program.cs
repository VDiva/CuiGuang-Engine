using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

// IncludeAllContentForSelfExtract makes BaseDirectory the extracted bundle directory.
var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Studio", "cuiguang-studio.exe"));
foreach (var argument in args)
    start.ArgumentList.Add(argument);

try
{
    using var studio = Process.Start(start);
    studio.WaitForExit();
    return studio.ExitCode;
}
catch (Win32Exception error)
{
    MessageBoxW(IntPtr.Zero, $"无法启动淬光 Studio。\n{error.Message}\n{start.FileName}", "淬光 Studio", 0x10);
    return 1;
}

[DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);
