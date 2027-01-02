# Compare two ABI-compatible Studio releases using one instrumented RenderBench.
# All output goes to a new directory. Neither installed Studio is modified.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PreviousStudio,
    [Parameter(Mandatory)][string]$CurrentStudio,
    [Parameter(Mandatory)][string]$BenchDirectory,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot "../work/instances-$([guid]::NewGuid().ToString('N'))"),
    [ValidateRange(1,50)][int]$Rounds = 5
)
$ErrorActionPreference = 'Stop'
$dotnet = if (Test-Path "$HOME/.dotnet/dotnet.exe") { "$HOME/.dotnet/dotnet.exe" } else { 'dotnet' }
$bench = (Resolve-Path -LiteralPath $BenchDirectory).ProviderPath
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (!(Test-Path -LiteralPath "$bench/RenderBench.dll" -PathType Leaf)) { throw "Missing RenderBench.dll in $bench" }
if ($output.StartsWith($bench + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) {
    throw 'Choose an output directory outside the RenderBench directory.'
}

function Get-InstanceMedian([double[]]$Values) {
    [array]::Sort($Values)
    $n = $Values.Length
    return ($Values[($n - 1) -shr 1] + $Values[$n -shr 1]) / 2
}

$studios = [ordered]@{ previous=$PreviousStudio; current=$CurrentStudio }
$libraries = 'CuiGuang.Rendering.dll','CuiGuang.Core.dll','cuiguang_native.dll'
foreach ($studio in $studios.Values) {
    foreach ($name in $libraries) {
        if (!(Test-Path -LiteralPath "$studio/bridge/$name" -PathType Leaf)) { throw "Missing $studio/bridge/$name" }
    }
}
New-Item -ItemType Directory -Path $output | Out-Null
$bins = Join-Path $output 'bench'
New-Item -ItemType Directory -Path $bins | Out-Null
$manifest = foreach ($version in $studios.Keys) {
    $folder = Join-Path $bins $version
    Copy-Item -LiteralPath $bench -Destination $folder -Recurse
    foreach ($name in $libraries) {
        $source = Join-Path $studios[$version] "bridge/$name"
        Copy-Item -LiteralPath $source -Destination $folder -Force
        $hash = (Get-FileHash -LiteralPath "$folder/$name").Hash
        if ($hash -ne (Get-FileHash -LiteralPath $source).Hash) { throw "Copy failed for $source" }
        [pscustomobject]@{version=$version; file=$name; sha256=$hash}
    }
}
$manifest | Export-Csv "$output/libraries.csv"

$metrics = 'syncMs','visibilityMs','candidatesMs','sortMs','uploadMs','submitMs','gpuMs',
           'geometryMs','postMs','waitMs','mapCopyMs','totalMs','bytesUploaded','draws'
$images = @{}
$points = foreach ($round in 1..$Rounds) {
    # Swap the order on alternate rounds to reduce bias from temperature and background load.
    $order = if ($round % 2) { 'previous','current' } else { 'current','previous' }
    foreach ($version in $order) {
        $folder = Join-Path $output "$round-$version"
        Write-Host "Round $round/$Rounds $version"
        & $dotnet "$bins/$version/RenderBench.dll" --require-rust --instance-timings --dump $folder *> "$folder.log"
        if ($LASTEXITCODE) { throw "RenderBench failed. See $folder.log" }
        foreach ($scene in 'StaticInstances','Instances') {
            $frames = @(Import-Csv -LiteralPath "$folder/$scene-timings.csv")
            if ($frames.Count -ne 120) { throw "Expected 120 frames in $folder/$scene" }
            $pixels = (Get-FileHash -LiteralPath "$folder/$scene-1280x720.bgra").Hash
            if (!$images.ContainsKey($scene)) { $images[$scene] = $pixels }
            if ($images[$scene] -ne $pixels) { Write-Warning "Last frame differs for $scene in $folder" }
            foreach ($key in $metrics) {
                # A missing GPU timestamp is not a zero-duration frame.
                $samples = [double[]]@($frames.$key | Where-Object { $_ -ne '' -and $null -ne $_ })
                $n = $samples.Length
                if (!$n) { throw "No samples for $key in $folder/$scene" }
                [array]::Sort($samples)
                [pscustomobject]@{
                    round=$round; version=$version; scene=$scene; stage=$key; samples=$n
                    p50=$samples[[Math]::Ceiling(.5*$n)-1]; p95=$samples[[Math]::Ceiling(.95*$n)-1]
                    lastFrameMatches=($images[$scene] -eq $pixels); lastFrameSha256=$pixels
                }
            }
        }
    }
}
$points | Export-Csv "$output/stages.csv"
$results = foreach ($group in $points | Group-Object scene,stage) {
    $before = @($group.Group | Where-Object version -eq previous)
    $after = @($group.Group | Where-Object version -eq current)
    [pscustomobject]@{
        scene=$before[0].scene; stage=$before[0].stage
        old50=Get-InstanceMedian $before.p50; new50=Get-InstanceMedian $after.p50
        old95=Get-InstanceMedian $before.p95; new95=Get-InstanceMedian $after.p95
    }
}
$results | Export-Csv "$output/medians.csv"
$results | Format-Table
Write-Host "Results saved to $output"
