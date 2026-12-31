param([switch]$Extensions, [switch]$Assets, [switch]$Rust, [string]$StudioDirectory, [switch]$SingleFile)
$ErrorActionPreference = "Stop"
$stage = $null
if ($SingleFile) {
    if ($StudioDirectory -or $Extensions -or $Assets) { throw "Use -SingleFile on its own to package Studio." }
    # A clean staging directory keeps local projects and stale files out of the EXE.
    $Rust = $true
    $stage = New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot "build\single-file-$([guid]::NewGuid().ToString('N'))")
    $StudioDirectory = Join-Path $stage.FullName 'Studio'
} elseif (!$StudioDirectory) {
    $StudioDirectory = Join-Path $PSScriptRoot 'build\CuiGuang-Rust-Studio-win-x64'
}
$StudioDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($StudioDirectory)
Push-Location $PSScriptRoot
try {
    $localCli = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
    $cli = if (Get-Command dotnet.exe -ErrorAction SilentlyContinue) { (Get-Command dotnet.exe).Source } else { $localCli }
    if (-not (Test-Path -LiteralPath $cli)) { throw "Install .NET 8 SDK to build CuiGuang Engine." }
    $release = Join-Path $PSScriptRoot 'build\CuiGuang-v1.0-preview-win-x64'
    if ($Extensions) { $release = Join-Path $PSScriptRoot 'build\CuiGuang-Extensions-win-x64' }
    if ($Assets) { $release = Join-Path $PSScriptRoot 'build\CuiGuang-Assets-win-x64' }
    if ($Rust) {
        & "$PSScriptRoot\src\CuiGuang.StudioRust\Build.ps1" -Publish -Distribution $StudioDirectory
        $release = Join-Path $StudioDirectory 'classic'
    }
    & $cli publish src/CuiGuang.Editor -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o $release
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }
    & $cli publish src/CuiGuang.Player -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o "$release\Player"
    if ($LASTEXITCODE -ne 0) { throw "Player publish failed" }
    if ($Rust) {
        $backend = (Get-FileHash -LiteralPath 'src\CuiGuang.Native\target\release\cuiguang_native.dll').Hash
        New-Item -ItemType Directory -Force -Path "$release\examples\FrameWork" | Out-Null
        Copy-Item -LiteralPath "examples\FrameWork\Assets" -Destination "$release\examples\FrameWork" -Recurse -Force
        foreach ($file in @("$release\cuiguang_native.dll","$release\Player\cuiguang_native.dll","$release\..\bridge\cuiguang_native.dll")) {
            if (!(Test-Path -LiteralPath $file)) { throw "Missing Rust backend in $file" }
            if ((Get-FileHash -LiteralPath $file).Hash -ne $backend) { throw "Inconsistent Rust backend in $file" }
        }
    }
    Copy-Item -LiteralPath 'src\CuiGuang.Editor\bin\Release\net8.0-windows\win-x64\CuiGuang.Core.dll' -Destination $release
    Copy-Item -LiteralPath "LICENSE","THIRD-PARTY-NOTICES.md","RUST-NATIVE-MIT.txt","README.md" -Destination $release
    New-Item -ItemType Directory -Force -Path "$release\src\CuiGuang.StudioRust" | Out-Null
    Copy-Item -LiteralPath 'src\CuiGuang.StudioRust\README.md' -Destination "$release\src\CuiGuang.StudioRust"
    $runtime = Get-ChildItem -Directory -Path "$env:USERPROFILE\.nuget\packages\microsoft.netcore.app.runtime.win-x64\8.0.*" |
        Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    if (-not $runtime) {throw "Cannot find .NET runtime notices in local NuGet cache"}
    Copy-Item -LiteralPath (Join-Path $runtime.FullName 'LICENSE.TXT') -Destination "$release\DOTNET-LICENSE.txt"
    Copy-Item -LiteralPath (Join-Path $runtime.FullName 'THIRD-PARTY-NOTICES.TXT') -Destination "$release\DOTNET-THIRD-PARTY-NOTICES.txt"
    $desktop = Join-Path $runtime.Parent.Parent.FullName "microsoft.windowsdesktop.app.runtime.win-x64\$($runtime.Name)\LICENSE"
    Copy-Item -LiteralPath $desktop -Destination "$release\WINDOWSDESKTOP-LICENSE.txt"
    $aspnet = Join-Path $runtime.Parent.Parent.FullName "microsoft.aspnetcore.app.runtime.win-x64\$($runtime.Name)\THIRD-PARTY-NOTICES.TXT"
    Copy-Item -LiteralPath $aspnet -Destination "$release\ASPNETCORE-THIRD-PARTY-NOTICES.txt"
    if(Test-Path -LiteralPath 'docs\editor.png') {
        New-Item -ItemType Directory -Force -Path "$release\docs" | Out-Null
        Copy-Item -LiteralPath 'docs\editor.png' -Destination "$release\docs"
        Copy-Item -LiteralPath 'docs\project-hub.png' -Destination "$release\docs"
        Copy-Item -LiteralPath 'docs\inspector-components.png' -Destination "$release\docs"
        Copy-Item -LiteralPath 'docs\studio-profiler.png' -Destination "$release\docs"
        Copy-Item -LiteralPath 'docs\network-arena.png' -Destination "$release\docs"
        Copy-Item -LiteralPath 'docs\websocket-lobby.png' -Destination "$release\docs"
        Copy-Item -LiteralPath 'docs\rust-studio.png','docs\render-benchmark.csv','docs\viewport-benchmark.csv','docs\studio-workflow.csv' -Destination "$release\docs"
        Copy-Item -LiteralPath 'docs\asset-editors.png','docs\material-editor.png','docs\effect-editor.png' -Destination "$release\docs"
        Copy-Item -LiteralPath 'extensions\CuiGuang.PlayKit\README.md' -Destination "$release\docs\play-assets.md"
        Get-ChildItem -Path 'docs' -Filter '*.md' -File | Copy-Item -Destination "$release\docs"
        New-Item -ItemType Directory -Force -Path "$release\examples\Multiplayer" | Out-Null
        Copy-Item -LiteralPath 'examples\Multiplayer\LanAvatar.cs','examples\Multiplayer\NetworkArena.cgproject','examples\Multiplayer\LocalPair.cmd' -Destination "$release\examples\Multiplayer"
        Copy-Item -LiteralPath 'examples\Multiplayer\WebSocketPair.cmd','examples\Multiplayer\WebLobby.cmd' -Destination "$release\examples\Multiplayer"
        New-Item -ItemType Directory -Force -Path "$release\examples\Multiplayer\Web" | Out-Null
        Copy-Item -LiteralPath 'examples\Multiplayer\Web\index.html' -Destination "$release\examples\Multiplayer\Web"
        foreach ($part in 'Assets','ProjectSettings') {
            $destination = Join-Path "$release\examples\Multiplayer" $part
            if (!(Test-Path -LiteralPath $destination)) {
                Copy-Item -LiteralPath "examples\Multiplayer\$part" -Destination $destination -Recurse
            }
        }
        New-Item -ItemType Directory -Force -Path "$release\examples\Orbit" | Out-Null
        Copy-Item -LiteralPath 'examples\Orbit\README.md','examples\Orbit\OrbitFollower.cs','examples\Orbit\OrbitSwitch.cs' -Destination "$release\examples\Orbit"
        Copy-Item -LiteralPath 'examples\Orbit\SceneGate.cs','examples\Orbit\TravelPlan.cs','examples\Orbit\Travel.asset' -Destination "$release\examples\Orbit"
    }
    if(Test-Path -LiteralPath 'Samples\LumenTrial') {
        $sample = Join-Path $release 'Samples\LumenTrial'
        if (-not (Test-Path -LiteralPath $sample)) {
            New-Item -ItemType Directory -Force -Path $sample | Out-Null
            Copy-Item -LiteralPath 'Samples\LumenTrial\LumenTrial.cgproject','Samples\LumenTrial\.gitignore' -Destination $sample
            Copy-Item -LiteralPath 'Samples\LumenTrial\Assets' -Destination $sample -Recurse
        }
    }
    $studio = Join-Path $release 'Samples\AssetStudio'
    if ((Test-Path -LiteralPath 'Samples\AssetStudio') -and !(Test-Path -LiteralPath $studio)) {
        New-Item -ItemType Directory -Force -Path $studio | Out-Null
        Copy-Item -LiteralPath 'Samples\AssetStudio\AssetStudio.cgproject','Samples\AssetStudio\.gitignore' -Destination $studio
        Copy-Item -LiteralPath 'Samples\AssetStudio\Assets' -Destination $studio -Recurse
    }
    if (Test-Path -LiteralPath $studio) {
        Copy-Item -LiteralPath 'tools\AssetStudio.cmd' -Destination $release
    }
    if ($SingleFile) {
        $bundle = Join-Path $stage.FullName 'bundle'
        & $cli publish src/CuiGuang.Launcher -c Release "-p:StudioDirectory=$StudioDirectory" -o $bundle
        if ($LASTEXITCODE -ne 0) { throw "Single-file publish failed" }
        Move-Item -LiteralPath "$bundle\CuiGuang.exe" -Destination "$PSScriptRoot\CuiGuang.exe" -Force
        Write-Output "Ready: $PSScriptRoot\CuiGuang.exe"
    } else {
        Write-Output "Ready: $release\CuiGuang.Editor.exe"
        if ($Rust) { Write-Output "Studio: $StudioDirectory\cuiguang-studio.exe" }
    }
}
finally {
    Pop-Location
    if ($stage -and $stage.Parent.FullName -eq (Join-Path $PSScriptRoot 'build') -and $stage.Name -match '^single-file-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $stage.FullName -Recurse -Force
    }
}
