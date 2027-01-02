param([switch]$Publish, [switch]$Test, [string]$Distribution, [switch]$ReleaseStudioTests)
$ErrorActionPreference = 'Stop'
if ($ReleaseStudioTests -and !$Test) { throw '-ReleaseStudioTests requires -Test.' }
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$bridge = Join-Path $root 'src\CuiGuang.StudioBridge'
if (!$Distribution) { $Distribution = Join-Path $root 'build\CuiGuang-Studio-win-x64' }
$distribution = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Distribution)
$originalEnv = @{}
foreach ($variable in 'PATH','DOTNET_ROOT','CARGO_BUILD_JOBS','RUSTUP_TOOLCHAIN','RUSTFLAGS','GPUI_SHADERS_DIR') {
    $originalEnv[$variable] = [Environment]::GetEnvironmentVariable($variable)
}
if (!(Get-Command dotnet.exe -ErrorAction SilentlyContinue) -and (Test-Path "$env:USERPROFILE\.dotnet\dotnet.exe")) {
    $env:DOTNET_ROOT = "$env:USERPROFILE\.dotnet"
    $env:PATH = "$env:DOTNET_ROOT;$env:PATH"
}
$homeDir = if ($env:CARGO_HOME) { $env:CARGO_HOME } else { "$env:USERPROFILE\.cargo" }
$env:PATH = "$homeDir\bin;$env:PATH"
if (!$env:CARGO_BUILD_JOBS) { $env:CARGO_BUILD_JOBS = 4 }
function Assert-CommandResult {
    if ($LASTEXITCODE -ne 0) { throw "Command failed with exit code $LASTEXITCODE." }
}
Push-Location $PSScriptRoot
try {
    if ($Publish) {
        dotnet publish $bridge -c Release -r win-x64 --self-contained true -o "$distribution\bridge"
    } else {
        dotnet build $bridge -c Release
    }
    Assert-CommandResult

    $link = @()
    $gnu = 'stable-x86_64-pc-windows-gnu'
    $target = 'x86_64-pc-windows-msvc'
    $portable = Get-ChildItem "$root\work\rust-studio\llvm-mingw-*-ucrt-x86_64\bin\windres.exe" -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if ($portable) { $env:PATH = "$($portable.DirectoryName);$env:PATH" }
    if ((Test-Path "$env:USERPROFILE\.rustup\toolchains\$gnu\bin\rustc.exe") -and
        (Get-Command windres.exe -ErrorAction SilentlyContinue)) {
        $target = 'x86_64-pc-windows-gnu'
        $env:RUSTUP_TOOLCHAIN = $gnu
        $env:RUSTFLAGS = '-C link-self-contained=yes'
        # GNU ld can produce a broken import table when linking overlapping Win32 bindings.
        $link = @('-C', 'linker=rust-lld', '-C', 'linker-flavor=ld.lld')
        $env:GPUI_SHADERS_DIR = "$root\work\rust-studio\shaders"
        if (!(Test-Path "$env:GPUI_SHADERS_DIR\polychrome_sprite_ps.cso")) {
            cargo fetch --locked --target $target
            Assert-CommandResult
            $source = (Get-ChildItem "$homeDir\registry\src\*\gpui_renderer_d3d11-0.3.0\src\shaders.hlsl" |
                Select-Object -First 1).FullName
            if (!$source) { throw 'GPUI shader source not found.' }
            $builder = if ($Publish) { "$distribution\bridge" } else { "$bridge\bin\Release\net10.0-windows" }
            dotnet "$builder\CuiGuang.StudioBridge.dll" --gpui-shaders $source $env:GPUI_SHADERS_DIR
            Assert-CommandResult
        }
    }
    cargo rustc --locked --release --target-dir target -- @link
    Assert-CommandResult
    if ($Test) {
        # Release tests reuse the dependency graph just built for Studio. Keep Cargo's
        # normal test profile by default for debug assertions and overflow checks.
        $profileName = if ($ReleaseStudioTests) { 'release' } else { 'test' }
        Write-Host "Studio test profile = $profileName"
        $json = cargo rustc --locked --profile $profileName --tests --target-dir target --message-format=json -- @link
        Assert-CommandResult
        $tests = $json | ConvertFrom-Json | Where-Object executable
        if (!$tests) { throw 'Missing test executable.' }
        foreach ($testProgram in $tests) {
            # The release binary uses the Windows GUI subsystem. A downstream
            # pipeline makes PowerShell wait for it and capture its exit code.
            & $testProgram.executable | ForEach-Object { $_ }
            Assert-CommandResult
        }
    }
    if ($Publish) {
        Copy-Item -LiteralPath 'target\release\cuiguang-studio.exe','README.md',"$root\LICENSE","$root\THIRD-PARTY-NOTICES.md" -Destination $distribution
        $notices = Join-Path $distribution 'licenses'
        New-Item -ItemType Directory -Force -Path $notices | Out-Null
        $deps = cargo tree --locked --target $target --edges normal --prefix none --format '{p}|{l}|{r}'
        Assert-CommandResult
        $deps = $deps | Where-Object { $_ -notmatch ' \(\*\)$' -and $_ -notlike 'cuiguang-studio *' } | Sort-Object -Unique
        $deps | Set-Content "$notices\Rust-packages.txt" -Encoding utf8
        foreach ($item in $deps) {
            $package = ($item.Split('|')[0] -replace ' v', '-')
            $files = Get-ChildItem "$homeDir\registry\src\*\$package\*" -File -ErrorAction SilentlyContinue |
                Where-Object Name -Match '^(LICENSE|LICENCE|COPYING|NOTICE)'
            foreach ($file in $files) {
                Copy-Item -LiteralPath $file.FullName -Destination "$notices\$package-$($file.Name)"
            }
        }
        $sysroot = rustc --print sysroot
        Get-ChildItem "$sysroot\share\doc\rust\licenses" -File -ErrorAction SilentlyContinue |
            ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination "$notices\rust-$($_.Name)" }
        if (Test-Path "$sysroot\share\doc\rust\COPYRIGHT-library.html") {
            Copy-Item -LiteralPath "$sysroot\share\doc\rust\COPYRIGHT-library.html" -Destination $notices
        }
        $config = Get-Content "$distribution\bridge\CuiGuang.StudioBridge.runtimeconfig.json" -Raw | ConvertFrom-Json
        $version = ($config.runtimeOptions.includedFrameworks | Where-Object name -EQ 'Microsoft.NETCore.App').version
        $nuget = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { "$env:USERPROFILE\.nuget\packages" }
        foreach ($file in 'LICENSE.TXT','THIRD-PARTY-NOTICES.TXT') {
            Copy-Item -LiteralPath "$nuget\microsoft.netcore.app.runtime.win-x64\$version\$file" -Destination "$notices\dotnet-$file"
        }
        $desktopVersion = ($config.runtimeOptions.includedFrameworks | Where-Object name -EQ 'Microsoft.WindowsDesktop.App').version
        Copy-Item -LiteralPath "$nuget\microsoft.windowsdesktop.app.runtime.win-x64\$desktopVersion\LICENSE" -Destination "$notices\WINDOWSDESKTOP-LICENSE.txt"
        Write-Host "Studio published to $distribution"
    }
} finally {
    Pop-Location
    # The calling script may still need to build the engine with its own Cargo settings.
    foreach ($variable in $originalEnv.Keys) {
        # PowerShell can coerce $null to an empty string, which Cargo rejects for its job count.
        if ($null -eq $originalEnv[$variable]) {
            [Environment]::SetEnvironmentVariable($variable, [NullString]::Value)
        } else {
            [Environment]::SetEnvironmentVariable($variable, $originalEnv[$variable])
        }
    }
}

