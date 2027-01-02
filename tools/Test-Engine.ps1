#requires -Version 5.1
<#
.SYNOPSIS
Build the solution and run its non-benchmark checks and the Studio document checks.
.EXAMPLE
.\tools\Test-Engine.ps1
.EXAMPLE
.\tools\Test-Engine.ps1 -Rust -Player .\build\Player-template\CuiGuang.Player.exe
.EXAMPLE
.\tools\Test-Engine.ps1 -Rust -ReleaseStudioTests
#>
[CmdletBinding()]
param(
    [ValidateNotNullOrEmpty()][string]$Player,
    [switch]$Rust,
    [switch]$ReleaseStudioTests
)
$ErrorActionPreference = 'Stop'
if ($ReleaseStudioTests -and !$Rust) { throw '-ReleaseStudioTests requires -Rust.' }

function Invoke-EngineCheck {
    param([string]$Program, [string[]]$Arguments)
    Write-Host "`n> $Program $($Arguments -join ' ')"
    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Exit code $LASTEXITCODE from $Program $($Arguments -join ' ')"
    }
}

# Resolve relative player paths against the caller's directory before switching to the repo.
if ($Player) {
    if (!(Test-Path -LiteralPath $Player -PathType Leaf)) { throw "Player not found: $Player" }
    $Player = (Resolve-Path -LiteralPath $Player).ProviderPath
}

$root = Split-Path -Parent $PSScriptRoot
$originalPath = $env:PATH
$originalDotnet = $env:DOTNET_ROOT
$originalAudit = $env:NuGetAudit
Push-Location -LiteralPath $root
try {
    if (Test-Path -LiteralPath "$HOME\.dotnet\dotnet.exe") {
        $env:DOTNET_ROOT = "$HOME\.dotnet"
        $env:PATH = "$env:DOTNET_ROOT;$env:PATH"
    }

    $solution = 'CuiGuangEngine.sln'
    # Only projects registered in the solution belong to the routine suite.
    $checks = @(
        foreach ($line in Get-Content -LiteralPath $solution -Encoding UTF8) {
            if ($line -match '^\s*Project\("[^"]+"\)\s*=\s*"[^"]+",\s*"(tests[\\/][^"]+\.csproj)"') {
                if ($Matches[1] -notlike '*Bench.csproj') { $Matches[1] }
            }
        }
    )
    if (!$checks.Count) { throw "No check projects found in $solution" }

    if ($Rust) {
        $cargoHome = if ($env:CARGO_HOME) { $env:CARGO_HOME } else { "$HOME\.cargo" }
        $env:PATH = "$cargoHome\bin;$env:PATH"
        # Match the toolchain selected by CuiGuang.Native/Native.targets.
        $gnu = 'stable-x86_64-pc-windows-gnu'
        $cargoArgs = @()
        if (Test-Path -LiteralPath "$HOME\.rustup\toolchains\$gnu\bin\rustc.exe") {
            $cargoArgs += "+$gnu"
        }
        $cargoArgs += 'test', '--locked', '--release', '--manifest-path', 'src\CuiGuang.Native\Cargo.toml'
        Invoke-EngineCheck 'cargo.exe' $cargoArgs
        Write-Host "`n> CuiGuang.StudioRust\Build.ps1 -Test"
        # Use the same restore setting for the bridge build inside Build.ps1.
        $env:NuGetAudit = 'false'
        & '.\src\CuiGuang.StudioRust\Build.ps1' -Test -ReleaseStudioTests:$ReleaseStudioTests
        if ($LASTEXITCODE -ne 0) { throw "Studio Rust tests exited with $LASTEXITCODE" }
    }

    $native = $Rust.IsPresent.ToString().ToLowerInvariant()
    Invoke-EngineCheck 'dotnet.exe' @('build', $solution, '-c', 'Release', '-p:NuGetAudit=false', "-p:BuildRust=$native")
    foreach ($project in $checks) {
        $name = [IO.Path]::GetFileNameWithoutExtension($project)
        $run = @('run', '--project', $project, '-c', 'Release', '--no-build')
        if ($Rust -and $name -eq 'CuiGuang.Tests') {
            $run += '--', '--require-rust'
        }
        if ($Player -and $name -in 'NetworkCompilerChecks','UpdateChecks') {
            $run += '--', '--player', $Player
        }
        Invoke-EngineCheck 'dotnet.exe' $run
    }

    # --check-document includes --check-links (file watcher, model reimport and rollback).
    # --check-workspaces exercises prefab conflict review and viewport tile painting.
    $output = Join-Path $root "work\checks\document-$([guid]::NewGuid().ToString('N'))"
    Invoke-EngineCheck 'dotnet.exe' @('run', '--project', 'src\CuiGuang.StudioBridge', '-c', 'Release', '--no-build',
        '--', '--check-document', $output)
    Invoke-EngineCheck 'dotnet.exe' @('run', '--project', 'src\CuiGuang.StudioBridge', '-c', 'Release', '--no-build',
        '--', '--check-blueprints')
    Invoke-EngineCheck 'dotnet.exe' @('run', '--project', 'src\CuiGuang.StudioBridge', '-c', 'Release', '--no-build',
        '--', '--check-mcp-tools')
    $rigOutput = Join-Path $root "work\checks\rig2d-$([guid]::NewGuid().ToString('N'))"
    Invoke-EngineCheck 'dotnet.exe' @('run', '--project', 'src\CuiGuang.Editor', '-c', 'Release', '--no-build',
        '--', '--check', '--rig2d', $rigOutput)
    foreach ($mode in 'workspaces', 'organizer', 'model-studio') {
        $output = Join-Path $root "work\checks\$mode-$([guid]::NewGuid().ToString('N'))"
        Invoke-EngineCheck 'dotnet.exe' @('run', '--project', 'src\CuiGuang.StudioBridge', '-c', 'Release', '--no-build',
            '--', "--check-$mode", $output)
    }
    Write-Host "PASS  $($checks.Count) check projects, Studio document, model reimport, live blueprint, MCP, workspace, prefab, tile painting, asset organizer and modeling checks"
}
finally {
    $env:NuGetAudit = $originalAudit
    $env:DOTNET_ROOT = $originalDotnet
    $env:PATH = $originalPath
    Pop-Location
}
