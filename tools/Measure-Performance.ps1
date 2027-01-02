#requires -Version 5.1
<#
.SYNOPSIS
Collect Release benchmarks and optionally compare their medians to an earlier summary.
.EXAMPLE
.\tools\Measure-Performance.ps1 -Rounds 3 -OutputDirectory work\perf-before
.EXAMPLE
.\tools\Measure-Performance.ps1 -Baseline work\perf-before\summary.json -FailOnRegression
.EXAMPLE
.\tools\Measure-Performance.ps1 -IncludeGpu -CheckGpuOnce -Rounds 3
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
    [switch]$FailOnRegression,
    [switch]$CheckGpuOnce
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ($FailOnRegression -and !$Baseline) { throw '-FailOnRegression requires -Baseline.' }
if ($CheckGpuOnce -and !$IncludeGpu) { throw '-CheckGpuOnce requires -IncludeGpu.' }
$references = @{}
if ($Baseline) {
    $previous = Get-Content -LiteralPath $Baseline -Encoding UTF8 -Raw | ConvertFrom-Json
    if ($previous.schema -notin 1,2,3,4,5 -or !$previous.metrics) { throw 'Invalid baseline.' }
    if ($previous.system.cpu -ne $env:PROCESSOR_IDENTIFIER -or $previous.system.cores -ne [Environment]::ProcessorCount) {
        throw 'Baseline CPU or processor count differs.'
    }
    if ([bool]$previous.system.gpu -ne $IncludeGpu.IsPresent) { throw 'Baseline configuration differs for -IncludeGpu.' }
    foreach ($metric in $previous.metrics) {
        if (!$metric.key -or $null -eq $metric.median -or $references.ContainsKey($metric.key)) {
            throw "Invalid or duplicate baseline metric: $($metric.key)."
        }
        $references[$metric.key] = [double]$metric.median
    }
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
$hashes = [ordered]@{}
$samples = @{}
$runs = [Collections.Generic.List[object]]::new()
$system = [ordered]@{
    cpu = $env:PROCESSOR_IDENTIFIER
    cores = [Environment]::ProcessorCount
    backend = $null
    gpu = $null
    runtime = $null
}
function Set-BenchmarkEnvironment([string]$Key, [string]$Value) {
    if ($system[$Key] -and $system[$Key] -ne $Value) { throw "Benchmark configuration changed for $Key." }
    if ($Baseline -and $previous.system.$Key -ne $Value -and
        !($Key -eq 'runtime' -and $previous.schema -eq 1 -and !$previous.system.runtime)) {
        throw "Baseline configuration differs for $Key."
    }
    $system[$Key] = $Value
}
function Add-Measurement([string]$Case, [string]$Metric, [string]$Value) {
    $key = "$Case/$Metric"
    if (!$samples.ContainsKey($key)) { $samples[$key] = [Collections.Generic.List[double]]::new() }
    if ($samples[$key].Count -ne $round - 1) { throw "Missing or duplicate measurement for $key in round $round." }
    $samples[$key].Add([double]::Parse($Value.Replace(',', '.'), [Globalization.CultureInfo]::InvariantCulture))
}
function Invoke-Benchmark([string]$Name, [string]$Program, [string[]]$Options, [int]$Count) {
    $log = Join-Path $OutputDirectory "$round-$Name.txt"
    Write-Host "[$round/$Rounds] $Name"
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $lines = & dotnet.exe $bins[$Program] @Options
    $status = $LASTEXITCODE
    $timer.Stop()
    $lines | Set-Content -LiteralPath $log -Encoding UTF8
    if ($status) { throw "$Program failed with $status. See $log" }
    $found = 0
    foreach ($line in $lines) {
        if ($line -match '^Simulation backend = (.+)$') {
            Set-BenchmarkEnvironment backend $Matches[1]
        } elseif ($line -match '^Simulation runtime = (.+)$') {
            Set-BenchmarkEnvironment runtime $Matches[1]
        } elseif ($line -match '^(.+) \| (.+x MSAA) \| Rust \| (.+)$') {
            Set-BenchmarkEnvironment gpu "$($Matches[1]) $($Matches[2])"
            Set-BenchmarkEnvironment runtime $Matches[3]
        } elseif ($line -match '^Reference \d+ rows n=') {
            # The full projection is timed alongside the HUD only as a control.
            continue
        } elseif ($line -match '^atlas offscreenBytes=(\d+) visibleBytes=(\d+) hotReloadRetained=(\d+) deletedBytes=(\d+)$') {
            Add-Measurement Atlas offscreen_bytes $Matches[1]
            Add-Measurement Atlas visible_bytes $Matches[2]
            Add-Measurement Atlas reload_failures (1-[int]$Matches[3])
            Add-Measurement Atlas deleted_bytes $Matches[4]
            $found++
        } elseif ($line -match '^instances staticUploadedBytes=(\d+) staticReuses=(\d+) movedUploadedBytes=(\d+) movedReuses=(\d+)$') {
            Add-Measurement Instances static_bytes $Matches[1]
            Add-Measurement Instances static_misses (4096-[int]$Matches[2])
            Add-Measurement Instances moved_bytes $Matches[3]
            Add-Measurement Instances moved_misses (4095-[int]$Matches[4])
            $found++
        } elseif ($line -match '^shadow staticBytes=(\d+) movedBytes=(\d+)$') {
            Add-Measurement Shadows static_bytes $Matches[1]
            Add-Measurement Shadows moved_bytes $Matches[2]
            $found++
        } elseif ($line -match '^mixed selectedBytes=(\d+) materialBytes=(\d+) sortReused8193=(\d+)$') {
            Add-Measurement Mixed selected_bytes $Matches[1]
            Add-Measurement Mixed material_bytes $Matches[2]
            Add-Measurement Mixed sort_misses (1-[int]$Matches[3])
            $found++
        } elseif ($line -match '^Refresh (\w+) maxDelay=(\d+) steps minPlans=(\d+)$') {
            Add-Measurement "Refresh $($Matches[1])" max_delay_steps $Matches[2]
            $found++
        } elseif ($line -match '^(.+?) n=\d+ (?:p50|median)=[\d.,]+ms p95=([\d.,]+)ms (?:p99=([\d.,]+)ms .*? )?alloc=(\d+)B/step') {
            $case = $Matches[1]
            Add-Measurement $case p95_ms $Matches[2]
            if ($Matches[3]) { Add-Measurement $case p99_ms $Matches[3] }
            Add-Measurement $case bytes $Matches[4]
            if ($case -like 'Crowd *' -and $line -match 'activeMedian=([\d.,]+)ms') {
                Add-Measurement $case replan_ms $Matches[1]
            } elseif ($case -like 'Projection *' -and $line -match 'projected=(\d+)') {
                Add-Measurement $case projected_rows $Matches[1]
            } elseif ($case -like 'Tiles *' -and $line -match 'calls=(\d+)') {
                Add-Measurement $case rebuilds $Matches[1]
            }
            $found++
        } elseif ($line -match '^((?:Undo(?:2|100)?|Reset100|Enable100|Flag100) \d+) p50=[\d.,]+ p95=([\d.,]+) ms B/op=(\d+) utf8=(\d+)') {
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
    $runs.Add([pscustomobject]@{round=$round; job=$Name; log=[IO.Path]::GetFileName($log); elapsedMs=$timer.ElapsedMilliseconds})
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
    $dirty = if ($commit) { [bool](git.exe status --porcelain) }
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
        $folder = Split-Path -Parent $bins[$program]
        foreach ($file in "$program.dll",'CuiGuang.Core.dll','CuiGuang.Rendering.dll','cuiguang_native.dll') {
            $binary = Join-Path $folder $file
            if (Test-Path -LiteralPath $binary) {
                $hashes["$program/$file"] = (Get-FileHash -LiteralPath $binary -Algorithm SHA256).Hash
            }
        }
    }
    foreach ($round in 1..$Rounds) {
        Invoke-Benchmark crowd SimulationBench @('--require-native','--crowd-long') 4
        Invoke-Benchmark replans SimulationBench @('--require-native','--replan') 8
        Invoke-Benchmark ui SimulationBench @('--require-native','--ui-list') 3
        Invoke-Benchmark projection SimulationBench @('--require-native','--ui-projection') 2
        Invoke-Benchmark obstacles SimulationBench @('--require-native','--obstacles') 2
        Invoke-Benchmark tiles SimulationBench @('--require-native','--tiles-long') 7
        Invoke-Benchmark frame SimulationBench @('--require-native','--frame') 5
        Invoke-Benchmark edit CuiGuang.StudioBridge @('--edit-bench') 9
        if ($IncludeGpu) {
            Invoke-Benchmark render RenderBench @('--require-rust') 5
            # Only these two correctness jobs emit counters without frame timings.
            if (!$CheckGpuOnce -or $round -eq 1) {
                Invoke-Benchmark sprites RenderBench @('--sprites','--require-rust') 1
                Invoke-Benchmark instances RenderBench @('--instances','--require-rust') 3
            }
        }
    }
    if (!$system.runtime -or !$system.backend -or ($IncludeGpu -and !$system.gpu)) { throw 'Missing runtime, device or simulation backend.' }
    if ($Baseline) {
        foreach ($key in $references.Keys) {
            if (!$samples.ContainsKey($key)) { throw "Missing case $key." }
        }
    }
    $metrics = foreach ($key in ($samples.Keys | Sort-Object)) {
        $values = $samples[$key].ToArray()
        $expected = if ($CheckGpuOnce -and $key -match '^(Atlas|Instances|Shadows|Mixed)/') { 1 } else { $Rounds }
        if ($values.Length -ne $expected) { throw "Missing or duplicate measurements for $key." }
        $sorted = $values.Clone()
        [Array]::Sort($sorted)
        $value = ($sorted[($expected-1) -shr 1] + $sorted[$expected -shr 1]) / 2
        $reference = $null
        $worse = $false
        $newCase = $Baseline -and $previous.schema -eq 1 -and $key -match '^(Undo2 |Undo100 |Projection |Obstacles |Tiles |Instances/|Atlas/)'
        if ($Baseline -and $previous.schema -lt 3 -and
            $key -match '^(Crowd \d+ (emptyAnimator|narrow|distantX|noRoute)/|Refresh |Tiles runs=32768 bodies=\d+ (mixed|repaint|toggle|substeps)/|Shadows/|Mixed/)') {
            $newCase = $true
        }
        if ($Baseline -and $previous.schema -lt 4 -and $key -match '^(Reset100|Enable100) 5000/') {
            $newCase = $true
        }
        if ($Baseline -and $previous.schema -lt 5 -and $key -match '^Flag100 5000/') {
            $newCase = $true
        }
        if ($Baseline -and !$newCase) {
            if (!$references.ContainsKey($key)) { throw "No baseline for $key." }
            $reference = $references[$key]
            $slack = if ($key.EndsWith('_ms')) { $SlackMs } elseif ($key -match '/(bytes|utf8)$') { 256 } else { 0 }
            $worse = $value -gt ($reference * (1 + $RegressionPercent / 100) + $slack)
        }
        [pscustomobject]@{key=$key; median=$value; baseline=$reference; regression=$worse; samples=$values; sampleCount=$values.Length}
    }
    $path = Join-Path $OutputDirectory 'summary.json'
    [ordered]@{
        schema=5; utc=[DateTime]::UtcNow.ToString('o'); commit=$commit; dirty=$dirty; sha256=$hashes; system=$system; rounds=$Rounds
        checkGpuOnce=$CheckGpuOnce.IsPresent; runs=$runs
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
