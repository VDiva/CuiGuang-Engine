#Requires -Version 7.2
# Interactive Windows smoke test. Only send messages to the test instance and
# keep its history and created projects in a new, isolated working directory.
param(
    [string]$Studio = "$PSScriptRoot\..\..\src\CuiGuang.StudioRust\target\release\cuiguang-studio.exe",
    [string]$Output = "$PSScriptRoot\..\..\work\hub-test-$([Guid]::NewGuid().ToString('N'))",
    [switch]$Screenshots
)
$ErrorActionPreference = 'Stop'
$Studio = (Resolve-Path -LiteralPath $Studio).Path
$homeDir = (New-Item -ItemType Directory -Path $Output).FullName
$history = Join-Path $homeDir 'projects.json'
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class StudioHubTest {
    delegate bool Callback(IntPtr hwnd,IntPtr state);
    [DllImport("user32.dll")] static extern bool EnumWindows(Callback callback, IntPtr state);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    [DllImport("user32.dll")] static extern int GetWindowTextW(IntPtr hwnd, [MarshalAs(UnmanagedType.LPWStr)] StringBuilder title, int length);
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr hwnd, uint message, nint w, nint l);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll", ExactSpelling=true)] public static extern IntPtr GetClassLongPtrW(IntPtr hwnd, int index);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hwnd, int command);
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
    public static IntPtr Find(int id, string title) {
        IntPtr result = IntPtr.Zero;
        EnumWindows((h, state) => {
            GetWindowThreadProcessId(h, out uint pid);
            if (id != pid) return true;
            var caption = new StringBuilder(512);
            GetWindowTextW(h, caption, caption.Capacity);
            if (!caption.ToString().Contains(title)) return true;
            result = h;
            return false;
        }, IntPtr.Zero);
        return result;
    }
}
'@
function Wait-StudioWindow([string]$Title) {
    $until = [DateTime]::UtcNow.AddSeconds(20)
    do {
        if ($instance.HasExited) { throw "Unexpected Studio exit $($instance.ExitCode)" }
        $found = [StudioHubTest]::Find($instance.Id, $Title)
        if ($found -ne [IntPtr]::Zero) {
            # GPUI registers the Studio icon on the window class (GCLP_HICON).
            if ([StudioHubTest]::GetClassLongPtrW($found, -14) -eq [IntPtr]::Zero) { throw "Missing Studio window icon on $Title" }
            [void][StudioHubTest]::ShowWindow($found, 8)
            Start-Sleep -Milliseconds 450
            return $found
        }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $until)
    throw "Missing window $Title"
}
function Send-HubClick([int]$X, [int]$Y) {
    $scale = [StudioHubTest]::GetDpiForWindow($hub) / 96
    $point = ([int]($Y * $scale) -shl 16) -bor [int]($X * $scale)
    foreach ($message in 512,513,514) {
        [void][StudioHubTest]::PostMessageW($hub, $message, [int]($message -eq 513), $point)
        Start-Sleep -Milliseconds 60
    }
    Start-Sleep -Milliseconds 160
}
function Send-HubKey([int]$Key) {
    [void][StudioHubTest]::PostMessageW($hub, 256, $Key, 1)
    [void][StudioHubTest]::PostMessageW($hub, 257, $Key, 1)
    Start-Sleep -Milliseconds 180
}
function Save-HubWindow([string]$File) {
    if (!$Screenshots) { return }
    $rect = [StudioHubTest+Rect]::new()
    if (![StudioHubTest]::GetClientRect($hub, [ref]$rect)) { throw 'Project Hub unavailable for capture.' }
    $bitmap = [Drawing.Bitmap]::new($rect.Right, $rect.Bottom)
    try {
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        try {
            $dc = $graphics.GetHdc()
            try {
                if (![StudioHubTest]::PrintWindow($hub, $dc, 3)) { throw "PrintWindow failed for $File." }
            } finally { $graphics.ReleaseHdc($dc) }
        } finally { $graphics.Dispose() }
        $bitmap.Save((Join-Path $homeDir "$File.png"), [Drawing.Imaging.ImageFormat]::Png)
    } finally { $bitmap.Dispose() }
}
function Invoke-StudioCase([string]$Name, [string]$Template, [string]$Mode, [string]$Pipeline = 'BuiltIn') {
    $start = [Diagnostics.ProcessStartInfo]::new($Studio)
    $start.UseShellExecute = $false
    $start.WindowStyle = 'Hidden'
    $start.WorkingDirectory = $homeDir
    $start.Environment['CUIGUANG_HUB_HOME'] = $homeDir
    if ($Mode -eq 'form') { $start.ArgumentList.Add('--new-project') }
    if ($Mode -eq 'direct') { $start.ArgumentList.Add((Join-Path $homeDir "Projects\$Name")) }
    $instance = [Diagnostics.Process]::Start($start)
    try {
        if ($Mode -ne 'direct') {
            $hub = Wait-StudioWindow '项目中心'
            if ($Mode -eq 'recent') {
                Send-HubClick 200 452
            } else {
                if ($Mode -eq 'home') {
                    Send-HubClick 200 210
                    Send-HubKey 27
                    Send-HubClick 200 210
                }
                foreach ($c in $Name.ToCharArray()) {
                    [void][StudioHubTest]::PostMessageW($hub, 258, [int]$c, 1)
                }
                if ($Mode -eq 'form') {
                    # Tab from name to location to pipeline. Escape abandons the highlighted option.
                    Send-HubKey 9
                    Send-HubKey 9
                    Save-HubWindow 'BuiltIn'
                    Send-HubKey 13
                    Save-HubWindow 'Pipelines'
                    Send-HubKey 40
                    Send-HubKey 27
                    Send-HubKey 13
                    Send-HubKey 40
                    Send-HubKey 40
                    Send-HubKey 13
                    Save-HubWindow 'Selected'
                }
                Send-HubKey 13
            }
        }
        $editor = Wait-StudioWindow $Name
        if ([StudioHubTest]::Find($instance.Id,'项目中心') -ne [IntPtr]::Zero) { throw 'Hub did not close' }
        $records = @(Get-Content -LiteralPath $history -Raw | ConvertFrom-Json)
        $record = $records[0]
        $manifest = Get-Content -LiteralPath $record.path -Raw | ConvertFrom-Json
        if ($record.name -ne $Name -or $record.kind -ne $Template -or $manifest.Template -ne $Template -or
            $manifest.Name -ne $Name -or !(Test-Path -LiteralPath "$homeDir\Projects\$Name\Assets\Scenes\Main.cgs")) {
            throw "Incorrect template or history for $Name"
        }
        $settings = Join-Path $homeDir "Projects\$Name\ProjectSettings\Player.json"
        $actual = if (Test-Path -LiteralPath $settings) {
            (Get-Content -LiteralPath $settings -Raw | ConvertFrom-Json).RenderPipeline.Preset ?? 'BuiltIn'
        } else { 'BuiltIn' }
        if ($actual -ne $Pipeline) { throw "Expected $Pipeline for $Name, got $actual" }
    } finally {
        foreach ($title in '项目中心','场景编辑器') {
            $window = [StudioHubTest]::Find($instance.Id, $title)
            if ($window -ne [IntPtr]::Zero) { [void][StudioHubTest]::PostMessageW($window, 16, 0, 0) }
        }
        if (!$instance.WaitForExit(5000) -or $instance.ExitCode -ne 0) { throw "Studio close failed, process $($instance.Id)" }
        $instance.Dispose()
    }
    Write-Host "PASS $Mode $Template $Pipeline $Name"
}
Invoke-StudioCase '星光 森林' '2d' 'home'
Invoke-StudioCase '浮岛' '3d' 'form' 'HDRP'
Invoke-StudioCase '浮岛' '3d' 'recent' 'HDRP'
Invoke-StudioCase '星光 森林' '2d' 'direct'
if (@(Get-Content -LiteralPath $history -Raw | ConvertFrom-Json).Count -ne 2) { throw 'History deduplication failed' }
if (@(Get-ChildItem -LiteralPath "$homeDir\Projects" -Directory).Count -ne 2) { throw 'Cancelled creation left files' }
Write-Host "Verified isolated projects at $homeDir"
