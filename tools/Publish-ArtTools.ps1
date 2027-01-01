[CmdletBinding()]
param(
    [string]$Destination = (Join-Path $PSScriptRoot '..\outputs\CuiGuang-ArtTools'),
    [switch]$DynamicShaders,
    [switch]$Check
)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$Destination=[IO.Path]::GetFullPath($Destination)
$dotnet=Join-Path $HOME '.dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet)) {$dotnet='dotnet'}
$precompile=if($DynamicShaders){'false'}else{'true'}
foreach($app in 'Editor','Material','VFX'){
    $project=Join-Path $root "src\CuiGuang.$app\CuiGuang.$app.csproj"
    & $dotnet publish $project -c ArtTools -r win-x64 --self-contained true -m:1 -v:minimal -o $Destination -p:Optimize=true -p:DebugType=None -p:NuGetAudit=false "-p:PrecompileShaders=$precompile"
    if($LASTEXITCODE -ne 0){throw "Publish failed for $app"}
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Register-ArtTools.ps1'),(Join-Path $PSScriptRoot 'Register-ArtTools.cmd') -Destination $Destination -Force
Copy-Item -LiteralPath (Join-Path $root 'docs\art-tools.md') -Destination (Join-Path $Destination 'README.md') -Force
$manual=Join-Path $Destination 'Manual'
[void][IO.Directory]::CreateDirectory($manual)
Copy-Item -LiteralPath (Join-Path $root 'docs\creative.md'),(Join-Path $root 'docs\particle-runtime.md') -Destination $manual -Force
Copy-Item -LiteralPath (Join-Path $root 'extensions\CuiGuang.PlayKit\Effects\README.md') -Destination (Join-Path $manual 'VFX.md') -Force
Copy-Item -LiteralPath (Join-Path $root 'LICENSE'),(Join-Path $root 'THIRD-PARTY-NOTICES.md'),(Join-Path $root 'RUST-NATIVE-MIT.txt') -Destination $Destination -Force
# The example project can contain saved edits after the first launch.
$examples=Join-Path $Destination 'Examples'
if(-not (Test-Path -LiteralPath $examples)){
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'ArtTools\Examples') -Destination $examples -Recurse
}
if($Check){
    foreach($app in 'Material','VFX'){
        $work=New-Item -ItemType Directory -Path (Join-Path $root ("work\art-$app-"+[Guid]::NewGuid().ToString('N')))
        $proc=Start-Process -FilePath (Join-Path $Destination "CuiGuang.$app.exe") -WorkingDirectory $work.FullName -WindowStyle Hidden -PassThru -ArgumentList '--check --warp'
        if(-not $proc.WaitForExit(120000)){throw "$app test timeout, PID $($proc.Id)"}
        if($proc.ExitCode -ne 0){throw "$app test failed, see $work\check-error.log"}
        foreach($name in 'home','edit','library'){
            Copy-Item -LiteralPath (Join-Path $work.FullName "$name.png") -Destination (Join-Path $Destination "$app-$name.png") -Force
        }
        Get-Content -LiteralPath (Join-Path $work.FullName 'art-host-check.txt') -Encoding UTF8
    }
}
