# Run against an unpacked release. Only play the generated copy of the framework.
param(
    [Parameter(Mandatory=$true)] [string] $UnityProject,
    [string] $Studio = (Join-Path $PSScriptRoot '..\..\build\CuiGuang-Rust-Studio-win-x64')
)
$ErrorActionPreference='Stop'
$base=(Resolve-Path -LiteralPath $Studio).Path
$old=(Resolve-Path -LiteralPath $UnityProject).Path
$destination=Join-Path $PSScriptRoot ("..\..\work\migration-checks\"+[guid]::NewGuid().ToString('N')+"\StudioProbe")
$destination=[IO.Path]::GetFullPath($destination)
& "$base\classic\CuiGuang.Editor.exe" --convert-unity $old $destination | Out-Host
if ($LASTEXITCODE -ne 0) { throw "Conversion failed. See $destination\UnityImport.json" }
$project=(Resolve-Path -LiteralPath "$destination\StudioProbe.cgproject").Path
$test=(Resolve-Path -LiteralPath "$destination\Assets\FrameWork\Scenes\Test.cgs").Path
$probe=New-Item -ItemType Directory -Path "$destination\Assets\ProbeData\Editor"
[IO.File]::WriteAllText("$destination\Assets\ProbeData\Level.json",'{"level":23}')
[IO.File]::WriteAllText("$($probe.FullName)\Local.txt",'editor only')
[IO.File]::WriteAllText("$destination\Assets\ProbeData\AssetProbe.cs",@'
using System.IO;
public sealed class AssetProbe : IGamePlugin
{
    public void OnLoad(Scene scene)
    {
        const string address = "Assets/ProbeData/Level.json";
        if (FrameWork.ABMrg.Load<string>(address) != "{\"level\":23}" ||
            UnityEngine.Resources.Load<string>("ProbeData/Level") != "{\"level\":23}" ||
            FrameWork.ABMrg.HasAsset<string>("ProbeData/Editor/Local")) return;
        FrameWork.ABMrg.ReleaseAsset<string>(address);
        Debug.Log("AssetProbe.OK");
        if (File.Exists(Path.Combine(AppContext.BaseDirectory,"Game.cgs")))
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"asset-check.txt"),"AssetProbe.OK");
    }
    public void OnFrame(float dt) {}
    public void OnUnload() {}
}
'@)
$psi=[System.Diagnostics.ProcessStartInfo]::new("$base\bridge\CuiGuang.StudioBridge.exe",'--viewport 0')
$psi.CreateNoWindow=$true
$psi.UseShellExecute=$false
$psi.RedirectStandardInput=$true
$psi.RedirectStandardOutput=$true
$psi.StandardOutputEncoding=[Text.UTF8Encoding]::new($false)
if ($psi.PSObject.Properties["StandardInputEncoding"]) { $psi.StandardInputEncoding=[Text.UTF8Encoding]::new($false) }
$child=[System.Diagnostics.Process]::Start($psi)
function Invoke-StudioProtocolCheck($data){
  $child.StandardInput.WriteLine(($data | ConvertTo-Json -Compress))
  $child.StandardInput.Flush()
  do {
    $reply=$child.StandardOutput.ReadLineAsync()
    if(!$reply.Wait(30000) -or !$reply.Result){ throw 'Timed out loading project' }
    $m=$reply.Result | ConvertFrom-Json
    if ($m.kind -eq 'error'){throw $m.message}
    if ($m.kind -eq 'workbooks' -and $m.error) {throw $m.error}
    if($m.kind -eq 'log'){Write-Host $m.message; $logs.Add($m.message)}
  }while ($m.kind -in 'log','workbooks')
  return $m
}
try{
 foreach ($path in @($project,$test)){
  $logs=[Collections.Generic.List[string]]::new()
  $open=Invoke-StudioProtocolCheck @{op="load";path=$path}
  if(!$open.projectExplicit){throw "Lost explicit project on scene change"}
  Write-Host $open.name $open.device
  $running=Invoke-StudioProtocolCheck @{op="play"}
  if (!$running.playing){throw 'failed to play'}
  # The ported GameEntry logs after checking the UI camera. Older adapters log UiRoot and Camera.
  # The exported player below independently checks framework and camera state.
  $expect=if($path -eq $test){'^Test$'}else{'^HotUpdate\.GameEntry\.Start\b|UiRoot.*Camera'}
  for($i=0;$i -lt 100 -and !(($logs -match $expect).Count);$i++) {
   $s=Invoke-StudioProtocolCheck @{op="step"}
   if (!$s.paused) {throw "step failed"}
   Start-Sleep -Milliseconds 5
  }
  if (!(($logs -match $expect).Count)) {throw 'project failed to boot'}
  if (!(($logs -match 'AssetProbe\.OK').Count)) {throw 'could not load ordinary project data in Studio'}
  $end=Invoke-StudioProtocolCheck @{op="stop"}
  if ($end.playing){throw 'failed to stop'}
  if($path -eq $project){
   $build=Invoke-StudioProtocolCheck @{op="build";path=$destination}
   if($build.kind -ne 'built' -or !(Test-Path -LiteralPath $build.path)){throw 'Missing exported player'}
   Push-Location $destination
   try {
    & $build.path --check --require-framework | Out-Host
    $report=Get-Content -LiteralPath player-check.txt -Raw
    if($LASTEXITCODE -or $report -notmatch "framework=ready  uiCamera=ready"){throw 'Exported game failed'}
    $game=Split-Path -Parent $build.path
    if ((Get-Content -LiteralPath "$game\asset-check.txt" -Raw) -ne 'AssetProbe.OK' -or
        (Test-Path -LiteralPath "$game\Assets\ProbeData\Editor\Local.txt") -or
        (Test-Path -LiteralPath "$game\Assets\ProbeData\AssetProbe.cs")) {throw 'incorrect standalone asset scope'}
    Write-Host "PASS ordinary Assets lookup in Studio and standalone player with editor data and source excluded"
    Write-Host "PASS direct Studio export and standalone game" $report
   } finally { Pop-Location }
  }
 }
} finally {
 $child.StandardInput.Close()
 if (!$child.WaitForExit(4000)) { $child.Kill(); throw "Studio bridge did not close after EOF" }
}
if($child.ExitCode){throw "Bridge exited incorrectly"}
Write-Host "PASS project startup and scene switch through shipped Studio bridge"
