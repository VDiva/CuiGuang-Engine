#Requires -Version 7.2
# Interactive Windows regression. Probe only the instance started here.
param(
    [string]$Studio = "$PSScriptRoot\..\..\src\CuiGuang.StudioRust\target\release\cuiguang-studio.exe",
    [string]$Project = "$PSScriptRoot\..\..\Samples\LumenTrial\LumenTrial.cgproject",
    [string]$Output = "$PSScriptRoot\..\..\work\viewport-ready-$([Guid]::NewGuid().ToString('N'))",
    [ValidateRange(5, 300)][int]$TimeoutSeconds = 45,
    [switch]$Screenshots,
    [switch]$Flight,
    [switch]$ExpandScene
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'An interactive Windows desktop is required.' }
$Studio = (Resolve-Path -LiteralPath $Studio).Path
$Project = (Resolve-Path -LiteralPath $Project).Path
if (![IO.File]::Exists($Studio) -or [IO.Path]::GetExtension($Studio) -ne '.exe') { throw 'Specify a Studio executable.' }
if (![IO.File]::Exists($Project) -or [IO.Path]::GetExtension($Project) -notin '.cgproject', '.cgs') {
    throw 'Specify a .cgproject or .cgs file.'
}
$projectName = if ([IO.Path]::GetExtension($Project) -eq '.cgproject') { [IO.Path]::GetFileNameWithoutExtension($Project) }
$homeDir = (New-Item -ItemType Directory -Path $Output).FullName
if ($Screenshots) { Add-Type -AssemblyName System.Drawing }

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class StudioViewportProbe {
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    delegate bool Callback(IntPtr window, IntPtr context);
    [DllImport("user32.dll")] static extern bool EnumWindows(Callback callback, IntPtr context);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint id);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern int GetWindowTextW(IntPtr window, StringBuilder text, int count);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string name, string title);
    [DllImport("user32.dll")] static extern uint GetWindowLongW(IntPtr window, int index);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr window, uint message, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern uint MapVirtualKeyW(uint key, uint mapType);
    [DllImport("user32.dll")] static extern int MapWindowPoints(IntPtr from, IntPtr to, ref Rect rect, uint count);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);

    public static bool Owned(IntPtr window, int pid) =>
        window!=IntPtr.Zero && GetWindowThreadProcessId(window, out uint owner)!=0 && owner==pid;
    static string Title(IntPtr window) {
        var text=new StringBuilder(1024);
        GetWindowTextW(window,text,text.Capacity);
        return text.ToString();
    }
    public static IntPtr Editor(int pid) {
        var result=IntPtr.Zero;
        EnumWindows((window,_)=>{
            if (!Owned(window,pid) || !Title(window).Contains("场景编辑器")) return true;
            result=window;
            return false;
        },IntPtr.Zero);
        return result;
    }
    public static void ShowWithoutActivation(IntPtr editor,int pid) {
        if (Owned(editor,pid) && !IsWindowVisible(editor)) ShowWindowAsync(editor,4); // SW_SHOWNOACTIVATE
    }
    public static bool Close(IntPtr editor,int pid) =>
        Owned(editor,pid) && PostMessageW(editor,0x0010,IntPtr.Zero,IntPtr.Zero); // WM_CLOSE
    public static void Activation(IntPtr editor,int pid,bool active) {
        if (!Owned(editor,pid) || !PostMessageW(editor,6,active ? 1 : 0,0))
            throw new InvalidOperationException("Window activation message failed");
    }

    // Target this editor only. Never inject input into the desktop.
    public static void Mouse(IntPtr editor, IntPtr view, int pid, uint message, bool held, int dx) {
        if (!Owned(editor,pid) || !Owned(view,pid) || !GetClientRect(view,out Rect r))
            throw new InvalidOperationException("Test viewport was lost");
        MapWindowPoints(view,editor,ref r,2);
        int point = (((r.Top+r.Bottom)/2)<<16) | ((r.Left+r.Right)/2+dx);
        if (!PostMessageW(editor,message,held ? 2 : 0,point)) throw new InvalidOperationException("Mouse input failed");
    }
    public static void Key(IntPtr editor, int pid, int key, bool down, bool repeat=false) {
        int flags = 1 | ((int)MapVirtualKeyW((uint)key,0)<<16);
        if (!down || repeat) flags |= 1<<30;
        if (!down) flags |= 1<<31;
        if (!Owned(editor,pid) || !PostMessageW(editor, down ? 0x100u : 0x101u, key,flags))
            throw new InvalidOperationException("Keyboard input failed");
    }

    public class Sample {
        public IntPtr Handle;
        public int Width, Height;
        public bool Shown, Visible;
        public string Caption;
    }
    public static Sample Read(IntPtr editor,int pid) {
        if (!Owned(editor,pid)) return null;
        IntPtr child=IntPtr.Zero;
        while ((child=FindWindowExW(editor,child,"STATIC",null))!=IntPtr.Zero) {
            if (!Owned(child,pid) || !GetClientRect(child,out Rect r)) continue;
            uint style=GetWindowLongW(child,-16); // GWL_STYLE
            if ((style & 0x48000000)!=0x48000000) continue; // WS_CHILD | WS_DISABLED
            // WS_VISIBLE is independent of the parent's own startup visibility.
            return new Sample {
                Handle=child, Width=r.Right-r.Left, Height=r.Bottom-r.Top,
                Shown=(style & 0x10000000)!=0, Visible=IsWindowVisible(child), Caption=Title(editor)
            };
        }
        return null;
    }
}
'@

function Save-ViewportWindow([string]$Name) {
    if (!$Screenshots) { return }
    $rect = [StudioViewportProbe+Rect]::new()
    if ($instance.HasExited -or ![StudioViewportProbe]::Owned($editor, $instance.Id) -or
        ![StudioViewportProbe]::GetClientRect($editor, [ref]$rect)) { throw 'Editor unavailable for capture.' }
    $bitmap = [Drawing.Bitmap]::new($rect.Right, $rect.Bottom)
    try {
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        try {
            $dc = $graphics.GetHdc()
            try {
                if (![StudioViewportProbe]::PrintWindow($editor, $dc, 3)) { throw "PrintWindow failed for $Name." }
            } finally { $graphics.ReleaseHdc($dc) }
        } finally { $graphics.Dispose() }
        $bitmap.Save((Join-Path $homeDir "$Name.png"), [Drawing.Imaging.ImageFormat]::Png)
    } finally { $bitmap.Dispose() }
}

$start = [Diagnostics.ProcessStartInfo]::new($Studio)
$start.UseShellExecute = $false
$start.WindowStyle = 'Hidden'
$start.WorkingDirectory = $homeDir
$start.Environment['CUIGUANG_HUB_HOME'] = $homeDir
if ($Flight) {
    $trace = Join-Path $homeDir 'flight.jsonl'
    $start.Environment['CUIGUANG_FLIGHT_TRACE'] = $trace
}
$localRuntime = Join-Path $env:USERPROFILE '.dotnet'
if ([IO.File]::Exists((Join-Path $localRuntime 'dotnet.exe'))) {
    $start.Environment['DOTNET_ROOT'] = $localRuntime
    $start.Environment['PATH'] = "$localRuntime;$env:PATH"
}
$start.ArgumentList.Add($Project)
$editor = $viewport = [IntPtr]::Zero
$hiddenAt = $loadedAt = $shownAt = $null
$clock = [Diagnostics.Stopwatch]::StartNew()
$instance = [Diagnostics.Process]::Start($start)
try {
    while ($true) {
        if ($instance.HasExited) { throw "Unexpected Studio exit $($instance.ExitCode)." }
        if ($clock.Elapsed.TotalSeconds -gt $TimeoutSeconds) {
            throw "Viewport timeout. Editor=$editor, STATIC=$viewport, hidden=$hiddenAt ms, loaded=$loadedAt ms, shown=$shownAt ms."
        }
        if ($editor -eq [IntPtr]::Zero) {
            $editor = [StudioViewportProbe]::Editor($instance.Id)
            if ($editor -ne [IntPtr]::Zero) { [StudioViewportProbe]::ShowWithoutActivation($editor, $instance.Id) }
        }
        $sample = [StudioViewportProbe]::Read($editor, $instance.Id)
        # The broken version also creates a hidden 1x1 STATIC. Only count a
        # hidden viewport after GPUI has given it the real layout dimensions.
        if ($sample -and $sample.Width -gt 1 -and $sample.Height -gt 1) {
            if ($viewport -eq [IntPtr]::Zero) { $viewport = $sample.Handle }
            if ($sample.Handle -ne $viewport) { throw 'The viewport HWND changed during startup.' }
            $loaded = $sample.Caption.EndsWith('淬光 Studio 场景编辑器') -and
                (!$projectName -or $sample.Caption.StartsWith("$projectName ", [StringComparison]::OrdinalIgnoreCase))
            if ($loaded -and $null -eq $loadedAt) { $loadedAt = $clock.ElapsedMilliseconds }
            if (!$sample.Shown) {
                if ($null -ne $shownAt) { throw 'Viewport disappeared immediately after becoming visible.' }
                if ($null -eq $hiddenAt) {
                    $hiddenAt = $clock.ElapsedMilliseconds
                    Save-ViewportWindow 'loading'
                }
            } else {
                if (!$loaded) { throw "Viewport revealed before project load. Title: $($sample.Caption)" }
                if ($null -eq $hiddenAt) { throw 'No hidden, laid-out viewport was observed before reveal.' }
                if ($sample.Visible) {
                    if ($null -eq $shownAt) { $shownAt = $clock.ElapsedMilliseconds }
                    if ($clock.ElapsedMilliseconds - $shownAt -ge 200) {
                        Save-ViewportWindow 'ready'
                        break
                    }
                }
            }
        } elseif ($null -ne $shownAt) {
            throw 'The disabled STATIC viewport was lost after reveal.'
        }
        [Threading.Thread]::Sleep(5)
    }
    if ($Flight) {
        # The test shows the window without activating it. Prime GPUI's focus
        # before sending the first right-button chord.
        [StudioViewportProbe]::Activation($editor,$instance.Id,$true)
        Start-Sleep -Milliseconds 120
        if ($ExpandScene) {
            [StudioViewportProbe]::Key($editor,$instance.Id,32,$true)
            [StudioViewportProbe]::Key($editor,$instance.Id,32,$false)
            Start-Sleep -Milliseconds 380
            $larger = [StudioViewportProbe]::Read($editor,$instance.Id)
            if ($larger.Width -le $sample.Width) { throw 'Viewport did not expand' }
            $sample = $larger
        }
        # No keyboard auto-repeat during the first three intervals.
        [StudioViewportProbe]::Mouse($editor,$viewport,$instance.Id,0x204,$true,0)
        [StudioViewportProbe]::Key($editor,$instance.Id,87,$true)
        Start-Sleep -Milliseconds 640
        [StudioViewportProbe]::Key($editor,$instance.Id,65,$true)
        Start-Sleep -Milliseconds 930
        [StudioViewportProbe]::Key($editor,$instance.Id,87,$false)
        Start-Sleep -Milliseconds 510
        [StudioViewportProbe]::Key($editor,$instance.Id,68,$true)
        Start-Sleep -Milliseconds 210
        [StudioViewportProbe]::Key($editor,$instance.Id,68,$false)
        [StudioViewportProbe]::Key($editor,$instance.Id,87,$true)
        for ($i=1;$i -le 120;$i++) {
            [StudioViewportProbe]::Mouse($editor,$viewport,$instance.Id,0x200,$true,$i)
            if (($i % 5) -eq 0) { [StudioViewportProbe]::Key($editor,$instance.Id,87,$true,$true) }
            [Threading.Thread]::Sleep(6)
        }
        [StudioViewportProbe]::Mouse($editor,$viewport,$instance.Id,0x205,$false,120)
        Start-Sleep -Milliseconds 240
        [StudioViewportProbe]::Key($editor,$instance.Id,87,$false)
        [StudioViewportProbe]::Key($editor,$instance.Id,65,$false)
        Start-Sleep -Milliseconds 120
        [StudioViewportProbe]::Mouse($editor,$viewport,$instance.Id,0x204,$true,0)
        [StudioViewportProbe]::Key($editor,$instance.Id,69,$true)
        Start-Sleep -Milliseconds 350
        # Simulate a lost mouse-up by sending a move with no buttons held.
        [StudioViewportProbe]::Mouse($editor,$viewport,$instance.Id,0x200,$false,4)
        Start-Sleep -Milliseconds 320
        [StudioViewportProbe]::Key($editor,$instance.Id,69,$false)
        [StudioViewportProbe]::Mouse($editor,$viewport,$instance.Id,0x205,$false,4)
        Start-Sleep -Milliseconds 100
        [StudioViewportProbe]::Activation($editor,$instance.Id,$true)
        Start-Sleep -Milliseconds 120
        [StudioViewportProbe]::Mouse($editor,$viewport,$instance.Id,0x204,$true,0)
        [StudioViewportProbe]::Key($editor,$instance.Id,83,$true)
        Start-Sleep -Milliseconds 340
        [StudioViewportProbe]::Activation($editor,$instance.Id,$false)
        Start-Sleep -Milliseconds 310
        [StudioViewportProbe]::Activation($editor,$instance.Id,$true)
        Start-Sleep -Milliseconds 200
        [StudioViewportProbe]::Key($editor,$instance.Id,83,$false)
        [StudioViewportProbe]::Mouse($editor,$viewport,$instance.Id,0x205,$false,0)
        Start-Sleep -Milliseconds 80
    }
} finally {
    try {
        if (!$instance.HasExited) {
            if (![StudioViewportProbe]::Owned($editor, $instance.Id)) { $editor = [StudioViewportProbe]::Editor($instance.Id) }
            [void][StudioViewportProbe]::Close($editor, $instance.Id)
            if (!$instance.WaitForExit(10000)) {
                # Only the process object created above, never an existing Studio.
                $instance.Kill()
                [void]$instance.WaitForExit(5000)
                throw "Test Studio did not close normally (PID $($instance.Id))."
            }
        }
        if ($instance.ExitCode -ne 0) { throw "Test Studio closed with code $($instance.ExitCode)." }
    } finally { $instance.Dispose() }
}
Write-Host "PASS hidden $hiddenAt ms, project $loadedAt ms, visible $shownAt ms ($($sample.Width)x$($sample.Height)), clean exit. Output: $homeDir"
if ($Flight) {
    $frames = @(Get-Content -LiteralPath $trace | ForEach-Object { $_ | ConvertFrom-Json })
    $runs = [Collections.Generic.List[object]]::new()
    foreach ($frame in $frames) {
        if (!$runs.Count -or $runs[-1][0].mask -ne $frame.mask) {
            $runs.Add([Collections.Generic.List[object]]::new())
        }
        $runs[-1].Add($frame)
    }
    $sequence = ($runs | ForEach-Object { $_[0].mask }) -join ','
    if ($sequence -notmatch '^0,1,5,4,12,(4,)?5,0,32,0,2,0$') { throw "Incorrect input sequence $sequence" }
    function Get-CameraPoint($frame) { [Numerics.Vector3]::new($frame.x,$frame.y,$frame.z) }
    $w = [Numerics.Vector3]::Normalize((Get-CameraPoint $runs[1][-1]) - (Get-CameraPoint $runs[1][0]))
    $a = [Numerics.Vector3]::Normalize((Get-CameraPoint $runs[3][-1]) - (Get-CameraPoint $runs[3][0]))
    $wa = [Numerics.Vector3]::Normalize((Get-CameraPoint $runs[2][-1]) - (Get-CameraPoint $runs[2][0]))
    if ([Math]::Abs([Numerics.Vector3]::Dot($w,$a)) -gt .01 -or
        [Numerics.Vector3]::Dot($wa,[Numerics.Vector3]::Normalize($w+$a)) -lt .999) { throw 'Incorrect diagonal direction' }
    $turn = $runs[-6]
    $turned = [Numerics.Vector3]::Normalize((Get-CameraPoint $turn[-1]) - (Get-CameraPoint $turn[-4]))
    if ([Numerics.Vector3]::Dot($wa,$turned) -gt .995) { throw 'Camera failed to turn during diagonal motion' }
    # Older captures can still be used as a frame timing baseline.
    $checkStats = $null -ne $frames[0].sendStats
    if ($checkStats) {
        foreach ($segment in $runs) {
            if ($segment[0].mask -in 0,12 -and !$segment[0].sendStats) {
                throw 'Missing hit-test update on initial frame or flight stop'
            }
        }
    }
    foreach ($index in @(1,2,3,($runs.Count-6),($runs.Count-4),($runs.Count-2))) {
        $segment = $runs[$index]
        if ($segment.Count -lt 5) { throw "Too few frames while holding mask $($segment[0].mask)" }
        $elapsed = $segment[-1].time - $segment[0].time
        if ($checkStats -and @($segment | Where-Object sendStats).Count -gt 1 + [math]::Floor($elapsed)) {
            throw "Redundant editor updates while flying with mask $($segment[0].mask)"
        }
        $intervals = for ($i=1;$i -lt $segment.Count;$i++) {
            $dt = $segment[$i].time - $segment[$i-1].time
            $distance = [Numerics.Vector3]::Distance((Get-CameraPoint $segment[$i]),(Get-CameraPoint $segment[$i-1]))
            if ($dt -le 0 -or [Math]::Abs($distance/[Math]::Min($dt,.1) - 4.8) -gt .08) {
                throw "Inconsistent speed at mask $($segment[0].mask), distance=$distance, dt=$dt"
            }
            $dt*1000
        }
        $sorted = @($intervals | Sort-Object)
        $p95 = $sorted[[math]::Ceiling($sorted.Count*.95)-1]
        $slow = @($intervals | Where-Object { $_ -gt 25 }).Count
        Write-Host ('mask {0}   {1} frames   {2:N1} FPS   p95 {3:N2} ms   peak {4:N2} ms   >25ms {5}/{6}' -f
            $segment[0].mask,$segment.Count,($intervals.Count/$elapsed),$p95,$sorted[-1],$slow,$intervals.Count)
    }
    if ($runs[4].Count -gt 2 -or $runs[-5].Count -gt 2 -or $runs[-3].Count -gt 2 -or $runs[-1].Count -gt 2) { throw 'Still rendering after release' }
    if ($runs[-2][-1].time - $runs[-2][0].time -gt .6) { throw 'Flight continued while the editor was inactive' }
    Write-Host "PASS W, W+A, A, A+D, turn with auto-repeat, release, E, lost button and focus loss. Masks $sequence"
}
