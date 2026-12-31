param([string]$OutputDir, [switch]$Verify)
$ErrorActionPreference = 'Stop'
$root = (Get-Item -LiteralPath "$PSScriptRoot\..\..").FullName
if (-not $OutputDir) { $OutputDir = Join-Path $root 'build\CuiGuang-PlayKit-win-x64' }
$dest = [IO.Path]::GetFullPath($OutputDir)
$sdk = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $sdk)) { $sdk = (Get-Command dotnet).Source }
$artifacts = Join-Path $root 'work\playkit-publish'
& $sdk publish (Join-Path $PSScriptRoot 'CuiGuang.PlayKit.csproj') -c Release -r win-x64 --self-contained true --artifacts-path $artifacts -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o $dest
if ($LASTEXITCODE) { throw 'PlayKit publish failed.' }
$cache = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
$runtime = Get-ChildItem -Directory -Path "$cache\microsoft.netcore.app.runtime.win-x64\10.0.*" | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
Copy-Item -LiteralPath "$($runtime.FullName)\LICENSE.TXT" -Destination "$dest\Licenses\DOTNET-LICENSE.txt"
Copy-Item -LiteralPath "$($runtime.FullName)\THIRD-PARTY-NOTICES.TXT" -Destination "$dest\Licenses\DOTNET-THIRD-PARTY-NOTICES.txt"
Copy-Item -LiteralPath "$cache\microsoft.windowsdesktop.app.runtime.win-x64\$($runtime.Name)\LICENSE" -Destination "$dest\Licenses\WINDOWSDESKTOP-LICENSE.txt"
if (Test-Path -LiteralPath "$PSScriptRoot\README.md") { Copy-Item -LiteralPath "$PSScriptRoot\README.md" -Destination $dest }
$exe = Join-Path $dest 'CuiGuang.PlayKit.exe'
if ($Verify) {
    $test = Join-Path $root 'work\playkit-standalone'
    & $exe --check --output $test | Out-Host
    if ($LASTEXITCODE) { throw "PlayKit checks failed. See $test." }
    & $exe --smoke --output $test | Out-Host
    if ($LASTEXITCODE) { throw "PlayKit UI checks failed. See $test." }
    Get-Content -LiteralPath "$test\checks.txt","$test\window.txt"
}
Write-Output $exe
