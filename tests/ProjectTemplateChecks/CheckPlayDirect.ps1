#Requires -Version 7.2
# Windows desktop regression for the Play button. No global keyboard/mouse input.
param(
    [string]$Studio = "$PSScriptRoot\..\..\src\CuiGuang.StudioRust\target\release\cuiguang-studio.exe",
    [string]$Bridge,
    [string]$Output = "$PSScriptRoot\..\..\work\play-direct-$([Guid]::NewGuid().ToString('N'))",
    [ValidateRange(5, 300)][int]$TimeoutSeconds = 45
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'An interactive Windows desktop is required.' }
$Studio = (Resolve-Path -LiteralPath $Studio).Path
if (![IO.File]::Exists($Studio) -or [IO.Path]::GetExtension($Studio) -ne '.exe') { throw 'Specify a Studio executable.' }
if (!$Bridge) {
    $Bridge = Join-Path (Split-Path -Parent $Studio) 'bridge\CuiGuang.StudioBridge.exe'
    if (![IO.File]::Exists($Bridge)) {
        $Bridge = "$PSScriptRoot\..\..\src\CuiGuang.StudioBridge\bin\Release\net10.0-windows\CuiGuang.StudioBridge.dll"
    }
}
$Bridge = (Resolve-Path -LiteralPath $Bridge).Path
$homeDir = (New-Item -ItemType Directory -Path $Output).FullName
$projectDir = Join-Path $homeDir 'DirectPlay'
$project = Join-Path $projectDir 'DirectPlay.cgproject'
$nonce = [Guid]::NewGuid().ToString('N')
$markers = (New-Item -ItemType Directory -Path (Join-Path $homeDir $nonce)).FullName

function New-PlayTestStartInfo([string]$Executable) {
    $info = [Diagnostics.ProcessStartInfo]::new($Executable)
    $info.UseShellExecute = $false
    $info.WindowStyle = 'Hidden'
    $info.WorkingDirectory = $homeDir
    $info.Environment['CUIGUANG_HUB_HOME'] = $homeDir
    $localRuntime = Join-Path $env:USERPROFILE '.dotnet'
    if ([IO.File]::Exists((Join-Path $localRuntime 'dotnet.exe'))) {
        $info.Environment['DOTNET_ROOT'] = $localRuntime
        $info.Environment['PATH'] = "$localRuntime;$env:PATH"
    }
    return $info
}

# Create a new stock 3D project, never open an existing user's project.
if ([IO.Path]::GetExtension($Bridge) -eq '.dll') {
    $hostPath = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
    if (![IO.File]::Exists($hostPath)) { $hostPath = (Get-Command dotnet.exe -CommandType Application).Source }
    $create = New-PlayTestStartInfo $hostPath
    $create.ArgumentList.Add($Bridge)
} else {
    $create = New-PlayTestStartInfo $Bridge
}
$create.CreateNoWindow = $true
$create.RedirectStandardOutput = $true
$create.StandardOutputEncoding = [Text.Encoding]::UTF8
foreach ($arg in '--create-project', $projectDir, '3d') { $create.ArgumentList.Add($arg) }
$creator = [Diagnostics.Process]::Start($create)
try {
    $reply = $creator.StandardOutput.ReadToEndAsync()
    if (!$creator.WaitForExit($TimeoutSeconds * 1000)) {
        $creator.Kill()
        throw 'Bridge project creation timed out.'
    }
    $result = $reply.Result | ConvertFrom-Json
    if ($creator.ExitCode -ne 0 -or !$result.ok -or $result.path -ne $project -or ![IO.File]::Exists($project)) {
        throw "Bridge could not create the isolated project. $($reply.Result)"
    }
} finally { $creator.Dispose() }

# The script attaches itself to a runtime-only object. No CGS patching, precompiled
# assembly or permanent scene change. Only this run's child inherits the marker path.
$source = @'
using CuiGuang;
using System.IO;

public sealed class DirectPlayProbe : Behaviour
{
    private const string Token = "__TOKEN__";
    private int frames;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        var probe = new GameObject("Direct Play Probe");
        PlaySession.Current.Scene.Objects.Add(probe);
        probe.AddComponent<DirectPlayProbe>();
    }

    private static void Mark(string stage)
    {
        var folder = System.Environment.GetEnvironmentVariable("CUIGUANG_PLAY_TEST_MARKERS");
        if (!string.IsNullOrEmpty(folder) && Path.GetFileName(folder) == Token)
            File.WriteAllText(Path.Combine(folder, stage + ".txt"), Token);
    }

    private void Start() { if (PlaySession.Current != null) Mark("start"); }
    private void Update() { if (++frames == 3) Mark("running"); }
    private void OnDestroy() { Mark("stopped"); }
}
'@
$scriptFile = Join-Path $projectDir 'Assets\Scripts\DirectPlayProbe.cs'
if (Test-Path -LiteralPath $scriptFile) { throw 'The new project unexpectedly contains the test script.' }
[IO.File]::WriteAllText($scriptFile, $source.Replace('__TOKEN__', $nonce))

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class DirectPlayWindows {
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left,Top,Right,Bottom; }
    delegate bool Callback(IntPtr window,IntPtr state);
    [DllImport("user32.dll")] static extern bool EnumWindows(Callback callback,IntPtr context);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out uint id);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int GetWindowTextW(IntPtr window,StringBuilder text,int count);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int GetClassNameW(IntPtr window,StringBuilder text,int count);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern IntPtr FindWindowExW(IntPtr parent,IntPtr after,string name,string title);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr window,int command);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr window,out Rect rect);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr window,uint message,IntPtr w,IntPtr l);

    static bool Own(IntPtr window,int pid) =>
        window!=IntPtr.Zero && GetWindowThreadProcessId(window,out uint owner)!=0 && owner==pid;
    static string Title(IntPtr window) {
        var caption=new StringBuilder(512);
        GetWindowTextW(window,caption,caption.Capacity);
        return caption.ToString();
    }
    public static IntPtr Find(int pid,bool dialog) {
        var result=IntPtr.Zero;
        EnumWindows((window,_)=>{
            if (!Own(window,pid)) return true;
            if (dialog) {
                var name=new StringBuilder(128);
                GetClassNameW(window,name,name.Capacity);
                if (name.ToString()!="#32770") return true;
            } else if (!Title(window).Contains("场景编辑器")) return true;
            result=window;
            return false;
        },IntPtr.Zero);
        return result;
    }
    public static void Show(int pid,IntPtr editor) {
        if (Own(editor,pid) && !IsWindowVisible(editor)) ShowWindowAsync(editor,4);
    }
    public static bool Ready(int pid,IntPtr editor) {
        if (!Own(editor,pid) || !Title(editor).StartsWith("DirectPlay ")) return false;
        var child=FindWindowExW(editor,IntPtr.Zero,"STATIC",null);
        return Own(child,pid) && !IsWindowEnabled(child) && IsWindowVisible(child) &&
            GetClientRect(child,out Rect area) && area.Right>1 && area.Bottom>1;
    }
    public static void Close(int pid,IntPtr window) {
        if (Own(window,pid)) PostMessageW(window,0x0010,IntPtr.Zero,IntPtr.Zero);
    }
    public static void PlayOrStop(int pid,IntPtr editor) {
        if (!Own(editor,pid) || !IsWindowEnabled(editor)) throw new InvalidOperationException("Editor unavailable.");
        var previous=SetThreadDpiAwarenessContext(new IntPtr(-4));
        try {
            if (!GetClientRect(editor,out Rect area)) throw new InvalidOperationException("Missing editor layout.");
            // ui.rs: 29 DIP menu, 38 DIP toolbar, four centered controls at 32 DIP spacing.
            double scale=GetDpiForWindow(editor)/96.0;
            int x=(int)Math.Round(area.Right/2.0-48*scale), y=(int)Math.Round((29+38/2.0)*scale);
            var point=new IntPtr((y<<16)|(x&65535));
            foreach (uint msg in new uint[]{0x200,0x201,0x202}) {
                if (!Own(editor,pid) || !PostMessageW(editor,msg,new IntPtr(msg==0x201?1:0),point))
                    throw new InvalidOperationException("Cannot post Play button input.");
                System.Threading.Thread.Sleep(45);
            }
        } finally { if (previous!=IntPtr.Zero) SetThreadDpiAwarenessContext(previous); }
    }
}
'@

function Test-PlayMarker([string]$Stage) {
    $path = Join-Path $markers "$Stage.txt"
    if (![IO.File]::Exists($path)) { return $false }
    try { return [IO.File]::ReadAllText($path) -ceq $nonce }
    catch [IO.IOException] { return $false }
}

function Assert-PlayWindow {
    if ($instance.HasExited) { throw "Unexpected Studio exit $($instance.ExitCode)." }
    if ([DirectPlayWindows]::Find($instance.Id, $true) -ne [IntPtr]::Zero) {
        throw 'Unexpected modal dialog in the test Studio. No confirmation was sent.'
    }
}

function Wait-PlayCondition([string]$Description, [scriptblock]$Check) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        Assert-PlayWindow
        if (& $Check) { return }
        [Threading.Thread]::Sleep(15)
    } while ($watch.Elapsed.TotalSeconds -lt $TimeoutSeconds)
    throw "Timed out waiting for $Description. Inspect $homeDir"
}

$start = New-PlayTestStartInfo $Studio
$start.Environment['CUIGUANG_PLAY_TEST_MARKERS'] = $markers
$start.ArgumentList.Add($project)
$instance = [Diagnostics.Process]::Start($start)
try {
    Wait-PlayCondition 'editor window' { [DirectPlayWindows]::Find($instance.Id, $false) -ne [IntPtr]::Zero }
    $editor = [DirectPlayWindows]::Find($instance.Id, $false)
    [DirectPlayWindows]::Show($instance.Id, $editor)
    Wait-PlayCondition 'first visible scene frame' { [DirectPlayWindows]::Ready($instance.Id, $editor) }
    if (Get-ChildItem -LiteralPath $markers -File) { throw 'The test script ran before Play.' }

    [DirectPlayWindows]::PlayOrStop($instance.Id, $editor)
    Wait-PlayCondition 'script compilation and Start' { Test-PlayMarker 'start' }
    Wait-PlayCondition 'three Update calls' { Test-PlayMarker 'running' }
    if (Test-PlayMarker 'stopped') { throw 'Play ended before Stop was requested.' }
    Assert-PlayWindow
    [DirectPlayWindows]::PlayOrStop($instance.Id, $editor)
    # Observe OnDestroy before WM_CLOSE so application shutdown cannot fake Stop.
    Wait-PlayCondition 'Stop and OnDestroy' { Test-PlayMarker 'stopped' }
    Wait-PlayCondition 'editor after Stop' { [DirectPlayWindows]::Ready($instance.Id, $editor) }
    Assert-PlayWindow
} finally {
    try {
        if (!$instance.HasExited) {
            # Dismiss an unexpected modal by closing it, never by pressing OK.
            foreach ($dialog in $true, $false) {
                $window = [DirectPlayWindows]::Find($instance.Id, $dialog)
                if ($window -ne [IntPtr]::Zero) {
                    [DirectPlayWindows]::Close($instance.Id, $window)
                    if ($dialog) { [Threading.Thread]::Sleep(100) }
                }
            }
            if (!$instance.WaitForExit(10000)) {
                $instance.Kill()
                [void]$instance.WaitForExit(5000)
                throw "Test Studio did not close normally (PID $($instance.Id))."
            }
        }
        if ($instance.ExitCode -ne 0) { throw "Studio exited with code $($instance.ExitCode)." }
    } finally { $instance.Dispose() }
}
Write-Host "PASS Play without dialog, compiled probe, Start, Update, Stop, OnDestroy and clean exit. Output: $homeDir"
