#requires -Version 5.1
<#
.SYNOPSIS
Collect Release benchmarks and optionally compare their medians to an earlier summary.
.EXAMPLE
.\tools\Measure-Performance.ps1 -Rounds 3 -OutputDirectory work\perf-before
.EXAMPLE
.\tools\Measure-Performance.ps1 -Baseline work\perf-before\summary.json -FailOnRegression
#>
[CmdletBinding()]
param(
    [ValidateRange(1, 50)][int]$Rounds = 3,
    [string]$OutputDirectory,
    [string]$ArtifactsPath,
    [string]$Baseline,
    [ValidateRange(0, 1000)][double]$RegressionPercent = 20,
    [ValidateRange(0, 10000)][double]$SlackMs = 0.25,
    [switch]$IncludeGpu,
    [switch]$NoBuild,
    [switch]$FailOnRegression
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ($FailOnRegression -and !$Baseline) { throw '-FailOnRegression requires -Baseline.' }
if ($Baseline) {
    $previous = Get-Content -LiteralPath $Baseline -Encoding UTF8 -Raw | ConvertFrom-Json
    if ($previous.schema -ne 1 -or !$previous.metrics) { throw 'Invalid baseline.' }
}
if (!$OutputDirectory) {
    $OutputDirectory = Join-Path $root "work\perf-$(Get-Date -Format yyyyMMdd-HHmmss-fff)"
}
$OutputDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if ($ArtifactsPath) {
    $ArtifactsPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ArtifactsPath)
}
if ((Test-Path -LiteralPath $OutputDirectory) -and (Get-ChildItem -LiteralPath $OutputDirectory -Force)) {
    throw "Choose an empty output directory to preserve previous measurements. $OutputDirectory"
}
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$jobs = [ordered]@{
    'SimulationBench' = 'tests\SimulationBench'
    'CuiGuang.StudioBridge' = 'src\CuiGuang.StudioBridge'
}
if ($IncludeGpu) { $jobs['RenderBench'] = 'tests\RenderBench' }
$bins = @{}
$samples = @{}
$system = [ordered]@{
    cpu = $env:PROCESSOR_IDENTIFIER
    cores = [Environment]::ProcessorCount
    backend = $null
    gpu = $null
    runtime = $null
}
function Add-Measurement([string]$Case, [string]$Metric, [string]$Value) {
    $key = "$Case/$Metric"
    if (!$samples.ContainsKey($key)) { $samples[$key] = [Collections.Generic.List[double]]::new() }
    $samples[$key].Add([double]::Parse($Value.Replace(',', '.'), [Globalization.CultureInfo]::InvariantCulture))
}
function Invoke-Benchmark([string]$Name, [string]$Program, [string[]]$Options, [int]$Count) {
    $log = Join-Path $OutputDirectory "$round-$Name.txt"
    Write-Host "[$round/$Rounds] $Name"
    $lines = & dotnet.exe $bins[$Program] @Options
    $status = $LASTEXITCODE
    $lines | Set-Content -LiteralPath $log -Encoding UTF8
    if ($status) { throw "$Program failed with $status. See $log" }
    $found = 0
    foreach ($line in $lines) {
        if ($line -match '^Simulation backend = (.+)$') {
            $system.backend = $Matches[1]
        } elseif ($line -match '^(.+) \| (.+x MSAA) \| Rust \| (.+)$') {
            $system.gpu = "$($Matches[1]) $($Matches[2])"
            $system.runtime = $Matches[3]
        } elseif ($line -match '^(.+?) n=\d+ (?:p50|median)=[\d.,]+ms p95=([\d.,]+)ms (?:p99=([\d.,]+)ms .*? )?alloc=(\d+)B/step') {
            $case = $Matches[1]
            Add-Measurement $case p95_ms $Matches[2]
            if ($Matches[3]) { Add-Measurement $case p99_ms $Matches[3] }
            Add-Measurement $case bytes $Matches[4]
            if ($case -like 'Crowd *' -and $line -match 'activeMedian=([\d.,]+)ms') {
                Add-Measurement $case replan_ms $Matches[1]
            }
            $found++
        } elseif ($line -match '^(Undo \d+) p50=[\d.,]+ p95=([\d.,]+) ms B/op=(\d+) utf8=(\d+)') {
            Add-Measurement $Matches[1] p95_ms $Matches[2]
            Add-Measurement $Matches[1] bytes $Matches[3]
            Add-Measurement $Matches[1] utf8 $Matches[4]
            $found++
        } elseif ($line -match '^(\S+)\s+(\d+x\d+) mean=\S+ p50=\S+ p95=([\d.,]+) submitP50=\S+ submitP95=([\d.,]+) ms .*? B/frame=(\d+)') {
            $case = "$($Matches[1]) $($Matches[2])"
            Add-Measurement $case readback_p95_ms $Matches[3]
            Add-Measurement $case submit_p95_ms $Matches[4]
            Add-Measurement $case bytes $Matches[5]
            $found++
        }
    }
    if ($found -ne $Count) { throw "Expected $Count cases, found $found. Check $log" }
}

$oldPath = $env:PATH
$oldRoot = $env:DOTNET_ROOT
Push-Location -LiteralPath $root
try {
    if (Test-Path "$HOME\.dotnet\dotnet.exe") {
        $env:DOTNET_ROOT = "$HOME\.dotnet"
        $env:PATH = "$env:DOTNET_ROOT;$env:PATH"
    }
    $commit = if (Get-Command git.exe -ErrorAction SilentlyContinue) { git.exe rev-parse --short HEAD }
    foreach ($program in $jobs.Keys) {
        $project = $jobs[$program]
        $buildArgs = @('build', $project, '-c', 'Release', '-p:BuildRust=true', '-p:NuGetAudit=false', '-v:q')
        if ($ArtifactsPath) {
            $buildArgs += '--artifacts-path', $ArtifactsPath
            $bins[$program] = "$ArtifactsPath\bin\$program\release\$program.dll"
        } else {
            $tfm = if ($program -eq 'CuiGuang.StudioBridge') { 'net10.0-windows' } else { 'net10.0' }
            $bins[$program] = "$root\$project\bin\Release\$tfm\$program.dll"
        }
        if (!$NoBuild) {
            & dotnet.exe @buildArgs
            if ($LASTEXITCODE) { throw "Failed to build $program." }
        }
        if (!(Test-Path -LiteralPath $bins[$program])) { throw "Missing $($bins[$program])" }
    }
    foreach ($round in 1..$Rounds) {
        Invoke-Benchmark crowd SimulationBench @('--require-native','--crowd-long') 4
        Invoke-Benchmark ui SimulationBench @('--require-native','--ui-list') 3
        Invoke-Benchmark frame SimulationBench @('--require-native','--frame') 5
        Invoke-Benchmark edit CuiGuang.StudioBridge @('--edit-bench') 4
        if ($IncludeGpu) { Invoke-Benchmark render RenderBench @('--require-rust') 5 }
    }
    if (!$system.backend -or ($IncludeGpu -and !$system.gpu)) { throw 'Missing device or simulation backend.' }
    if ($Baseline) {
        foreach ($key in $system.Keys) {
            if ($previous.system.$key -ne $system[$key]) { throw "Baseline configuration differs for $key." }
        }
        if ($previous.metrics.Count -ne $samples.Count) { throw 'Baseline case count differs.' }
    }
    $metrics = foreach ($key in ($samples.Keys | Sort-Object)) {
        $values = $samples[$key].ToArray()
        if ($values.Length -ne $Rounds) { throw "Missing or duplicate measurements for $key." }
        [Array]::Sort($values)
        $value = ($values[[int][math]::Floor(($Rounds-1)/2)] + $values[[int][math]::Floor($Rounds/2)]) / 2
        $reference = $null
        $worse = $false
        if ($Baseline) {
            $match = @($previous.metrics | Where-Object key -EQ $key)
            if ($match.Count -ne 1 -or $null -eq $match[0].median) { throw "No unique baseline for $key." }
            $reference = [double]$match[0].median
            $slack = if ($key.EndsWith('_ms')) { $SlackMs } else { 256 }
            $worse = $value -gt ($reference * (1 + $RegressionPercent / 100) + $slack)
        }
        [pscustomobject]@{key=$key; median=$value; baseline=$reference; regression=$worse; samples=$values}
    }
    $path = Join-Path $OutputDirectory 'summary.json'
    [ordered]@{
        schema=1; utc=[DateTime]::UtcNow.ToString('o'); commit=$commit; system=$system; rounds=$Rounds
        regressionPercent=$RegressionPercent; slackMs=$SlackMs; slackBytes=256; metrics=$metrics
    } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $path -Encoding UTF8
    $metrics | Format-Table key, median, baseline, regression -AutoSize
    $failed = @($metrics | Where-Object regression)
    Write-Host "$($failed.Count) regressions. Results saved to $path"
    if ($FailOnRegression -and $failed.Count) { throw 'Performance regression detected.' }
} finally {
    Pop-Location
    $env:PATH = $oldPath
    $env:DOTNET_ROOT = $oldRoot
}
