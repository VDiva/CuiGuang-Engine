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
    $StudioDirectory = Join-Path $PSScriptRoot 'build\CuiGuang-Studio-win-x64'
}
$StudioDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($StudioDirectory)
Push-Location $PSScriptRoot
try {
    $localCli = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
    $cli = if (Get-Command dotnet.exe -ErrorAction SilentlyContinue) { (Get-Command dotnet.exe).Source } else { $localCli }
    if (-not (Test-Path -LiteralPath $cli)) { throw "Install .NET 10 SDK to build CuiGuang Engine." }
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
    # WebCIL conversion writes intermediate files for every framework assembly.
    # Isolate each invocation from concurrent exports and earlier SDK builds.
    $webArtifacts = New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot "work\web-publish-$([guid]::NewGuid().ToString('N'))")
    try {
        & $cli publish src/CuiGuang.WebPlayer -c Release -p:BuildRust=false -p:DebugType=None --artifacts-path $webArtifacts.FullName -o "$release\WebPlayer"
        if ($LASTEXITCODE -ne 0) { throw "Web player publish failed" }
    } finally {
        if ($webArtifacts.Parent.FullName -eq (Join-Path $PSScriptRoot 'work') -and $webArtifacts.Name -match '^web-publish-[a-f0-9]{32}$') {
            Remove-Item -LiteralPath $webArtifacts.FullName -Recurse -Force
        }
    }
    New-Item -ItemType Directory -Force -Path "$release\WebPlayer\Hosts" | Out-Null
    Copy-Item -Path "src\CuiGuang.WebPlayer\Hosts\*" -Destination "$release\WebPlayer\Hosts" -Recurse -Force
    if ($Rust) {
        $backend = (Get-FileHash -LiteralPath 'src\CuiGuang.Native\target\release\cuiguang_native.dll').Hash
        foreach ($file in @("$release\cuiguang_native.dll","$release\Player\cuiguang_native.dll","$release\..\bridge\cuiguang_native.dll")) {
            if (!(Test-Path -LiteralPath $file)) { throw "Missing Rust backend in $file" }
            if ((Get-FileHash -LiteralPath $file).Hash -ne $backend) { throw "Inconsistent Rust backend in $file" }
        }
    }
    $editorBin = 'src\CuiGuang.Editor\bin\Release\net10.0-windows\win-x64'
    Copy-Item -LiteralPath "$editorBin\CuiGuang.Core.dll","$editorBin\CuiGuang.Gameplay.dll" -Destination $release
    Copy-Item -LiteralPath "LICENSE","THIRD-PARTY-NOTICES.md","RUST-NATIVE-MIT.txt","README.md" -Destination $release
    New-Item -ItemType Directory -Force -Path "$release\src\CuiGuang.StudioRust" | Out-Null
    Copy-Item -LiteralPath 'src\CuiGuang.StudioRust\README.md' -Destination "$release\src\CuiGuang.StudioRust"
    $config = Get-Content -LiteralPath "$editorBin\CuiGuang.Editor.runtimeconfig.json" -Raw | ConvertFrom-Json
    $version = ($config.runtimeOptions.includedFrameworks | Where-Object name -EQ 'Microsoft.NETCore.App').version
    $desktopVersion = ($config.runtimeOptions.includedFrameworks | Where-Object name -EQ 'Microsoft.WindowsDesktop.App').version
    $cache = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { "$env:USERPROFILE\.nuget\packages" }
    $runtime = "$cache\microsoft.netcore.app.runtime.win-x64\$version"
    Copy-Item -LiteralPath "$runtime\LICENSE.TXT" -Destination "$release\DOTNET-LICENSE.txt"
    Copy-Item -LiteralPath "$runtime\THIRD-PARTY-NOTICES.TXT" -Destination "$release\DOTNET-THIRD-PARTY-NOTICES.txt"
    Copy-Item -LiteralPath "$cache\microsoft.windowsdesktop.app.runtime.win-x64\$desktopVersion\LICENSE" -Destination "$release\WINDOWSDESKTOP-LICENSE.txt"
    New-Item -ItemType Directory -Force -Path "$release\tools\CuiGuang.Studio2D" | Out-Null
    Copy-Item -LiteralPath 'tools\CuiGuang.Studio2D\README.md' -Destination "$release\tools\CuiGuang.Studio2D"
    if(Test-Path -LiteralPath 'docs\editor.png') {
        New-Item -ItemType Directory -Force -Path "$release\docs" | Out-Null
        Copy-Item -LiteralPath 'docs\editor.png','docs\water-bay.png','docs\water-bay-editor.jpg' -Destination "$release\docs"
        $screenshots = New-Item -ItemType Directory -Force -Path "$release\docs\screenshots"
        Get-ChildItem -LiteralPath 'docs\screenshots' -File | Where-Object { $_.Extension -in '.jpg', '.png' } | Copy-Item -Destination $screenshots.FullName
        if (Test-Path -LiteralPath 'docs\model-studio.png') { Copy-Item -LiteralPath 'docs\model-studio.png' -Destination "$release\docs" }
        if (Test-Path -LiteralPath 'docs\model-materials.png') { Copy-Item -LiteralPath 'docs\model-materials.png' -Destination "$release\docs" }
        if (Test-Path -LiteralPath 'docs\model-project-fbx.png') { Copy-Item -LiteralPath 'docs\model-project-fbx.png' -Destination "$release\docs" }
        Copy-Item -LiteralPath 'docs\level-editor.jpg','docs\animation-controller.png','docs\event-graph.png','docs\material-graph.png','docs\particle-graph.png' -Destination "$release\docs"
        Copy-Item -LiteralPath 'docs\asset-references.png','docs\animation-blend-space.png' -Destination "$release\docs"
        if (Test-Path -LiteralPath 'docs\animation-2d.png') { Copy-Item -LiteralPath 'docs\animation-2d.png' -Destination "$release\docs" }
        Copy-Item -LiteralPath 'docs\multitrack.png' -Destination "$release\docs"
        if (Test-Path -LiteralPath 'docs\blueprint-debug.png') { Copy-Item -LiteralPath 'docs\blueprint-debug.png' -Destination "$release\docs" }
        Copy-Item -LiteralPath 'docs\motion-tracks.png','docs\blueprint-flow.png' -Destination "$release\docs"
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
        Copy-Item -LiteralPath 'examples\StudioPlugin' -Destination "$release\examples" -Recurse -Force
        Copy-Item -LiteralPath 'examples\Multiplayer\LanAvatar.cs','examples\Multiplayer\NetworkArena.cgproject','examples\Multiplayer\LocalPair.cmd' -Destination "$release\examples\Multiplayer"
        Copy-Item -LiteralPath 'examples\Multiplayer\WebSocketPair.cmd','examples\Multiplayer\WebLobby.cmd' -Destination "$release\examples\Multiplayer"
        New-Item -ItemType Directory -Force -Path "$release\examples\Multiplayer\Web" | Out-Null
        Copy-Item -LiteralPath 'examples\Multiplayer\Web\index.html' -Destination "$release\examples\Multiplayer\Web"
        foreach ($example in 'Entities','Backpack','Multiplayer\Standalone') {
            $examplePath = Join-Path "$release\examples" $example
            New-Item -ItemType Directory -Force -Path $examplePath | Out-Null
            Get-ChildItem -LiteralPath (Join-Path 'examples' $example) | Copy-Item -Destination $examplePath -Recurse -Force
        }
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
    if (Test-Path -LiteralPath 'Samples\SwingLab\SwingLab.cgproject') {
        $sample = Join-Path $release 'Samples\SwingLab'
        if (-not (Test-Path -LiteralPath $sample)) {
            New-Item -ItemType Directory -Force -Path $sample | Out-Null
            Copy-Item -LiteralPath 'Samples\SwingLab\SwingLab.cgproject','Samples\SwingLab\README.md','Samples\SwingLab\preview.png','Samples\SwingLab\.gitignore' -Destination $sample
            Copy-Item -LiteralPath 'Samples\SwingLab\Assets','Samples\SwingLab\ProjectSettings' -Destination $sample -Recurse
        }
    }
    if(Test-Path -LiteralPath 'Samples\LumenTrial') {
        $sample = Join-Path $release 'Samples\LumenTrial'
        if (-not (Test-Path -LiteralPath $sample)) {
            New-Item -ItemType Directory -Force -Path $sample | Out-Null
            Copy-Item -LiteralPath 'Samples\LumenTrial\LumenTrial.cgproject','Samples\LumenTrial\.gitignore' -Destination $sample
            Copy-Item -LiteralPath 'Samples\LumenTrial\Assets' -Destination $sample -Recurse
        }
    }
    $patina = Join-Path $release 'Samples\PatinaHelix'
    if ((Test-Path -LiteralPath 'Samples\PatinaHelix') -and !(Test-Path -LiteralPath $patina)) {
        New-Item -ItemType Directory -Force -Path $patina | Out-Null
        Copy-Item -LiteralPath 'Samples\PatinaHelix\PatinaHelix.cgproject','Samples\PatinaHelix\.gitignore','Samples\PatinaHelix\Open.cmd','Samples\PatinaHelix\README.md','Samples\PatinaHelix\preview.png' -Destination $patina
        Copy-Item -LiteralPath 'Samples\PatinaHelix\Assets' -Destination $patina -Recurse
    }
    $studio = Join-Path $release 'Samples\AssetStudio'
    if ((Test-Path -LiteralPath 'Samples\AssetStudio') -and !(Test-Path -LiteralPath $studio)) {
        New-Item -ItemType Directory -Force -Path $studio | Out-Null
        Copy-Item -LiteralPath 'Samples\AssetStudio\AssetStudio.cgproject','Samples\AssetStudio\.gitignore' -Destination $studio
        Copy-Item -LiteralPath 'Samples\AssetStudio\Assets' -Destination $studio -Recurse
    }
    if (Test-Path -LiteralPath $studio) {
        # Add new controller samples on upgrade, preserving locally edited files and IDs.
        $sourceAssets = Join-Path $PSScriptRoot 'Samples\AssetStudio\Assets'
        foreach ($controller in Get-ChildItem -LiteralPath $sourceAssets -Filter '*.cgstate' -File -Recurse) {
            foreach ($file in $controller.FullName, [IO.Path]::ChangeExtension($controller.FullName, '.glb')) {
                if (!(Test-Path -LiteralPath $file) -or !(Test-Path -LiteralPath "$file.meta")) { continue }
                $dest = Join-Path "$studio\Assets" $file.Substring($sourceAssets.Length + 1)
                if ((Test-Path -LiteralPath $dest) -or (Test-Path -LiteralPath "$dest.meta")) { continue }
                New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dest) | Out-Null
                Copy-Item -LiteralPath $file -Destination $dest
                Copy-Item -LiteralPath "$file.meta" -Destination "$dest.meta"
            }
        }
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
