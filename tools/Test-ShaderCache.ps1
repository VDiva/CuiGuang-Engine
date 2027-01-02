# Exercise two concurrent shader builds in private output directories. Seed
# with a warm cache when available. The seed is only read, never modified.
[CmdletBinding()]
param(
    [string]$RenderingProject = "$PSScriptRoot/../src/CuiGuang.Rendering/CuiGuang.Rendering.csproj",
    [string]$CacheDirectory,
    [string]$OutputDirectory = "$PSScriptRoot/../work/shader-check-$([guid]::NewGuid().ToString('N'))",
    [string[]]$Variant = @('Scene.Standard.1.PSGBuffer.bin'),
    [ValidateRange(0,8)][int]$ShaderCompilerSlots = 6,
    [switch]$CheckHistory,
    [switch]$MeasureOnly
)
$ErrorActionPreference = 'Stop'
$dotnet = if (Test-Path "$HOME/.dotnet/dotnet.exe") { "$HOME/.dotnet/dotnet.exe" } else { 'dotnet' }
$project = (Resolve-Path -LiteralPath $RenderingProject).ProviderPath
$root = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (!$Variant.Count -or @($Variant -notmatch '^[a-zA-Z0-9_.-]+\.bin$').Count -or
    @($Variant | Sort-Object -Unique).Count -ne $Variant.Count) { throw 'Specify distinct variant file names.' }
New-Item -ItemType Directory -Path $root | Out-Null
$cache = New-Item -ItemType Directory -Path "$root/cache"
if ($CacheDirectory) {
    Get-ChildItem -LiteralPath $CacheDirectory -File -Filter '*.bin' | Copy-Item -Destination $cache.FullName
}
if ($CheckHistory) {
    # Keep the seed, concurrent repairs and history checks on one snapshot,
    # even when an editor saves a shader during the run.
    $source = Split-Path -Parent $project
    $copy = New-Item -ItemType Directory -Path "$root/source"
    Copy-Item -LiteralPath $project,"$source/ShaderLibrary.cs","$source/Shaders" -Destination $copy.FullName -Recurse
    $project = Join-Path $copy.FullName (Split-Path $project -Leaf)
}

function Start-ShaderCheck([string]$Name) {
    $directory = New-Item -ItemType Directory -Path "$root/$Name"
    $msbuild = @('msbuild', ('"' + $project + '"'), '-t:CompileShaderLibrary', '-p:Configuration=Release',
        ('"-p:IntermediateOutputPath=' + $directory.FullName + '/"'),
        ('"-p:ShaderCacheDirectory=' + $cache.FullName + '"'), "-p:ShaderCompilerSlots=$ShaderCompilerSlots", '-verbosity:minimal')
    Start-Process -FilePath $dotnet -ArgumentList $msbuild -PassThru -WindowStyle Hidden -RedirectStandardOutput "$root/$Name.log" -RedirectStandardError "$root/$Name.err"
}
function Complete-ShaderCheck($Process,[string]$Name) {
    $Process.WaitForExit()
    $log = Get-Content "$root/$Name.log" -Raw
    if ($Process.ExitCode -or $log -notmatch 'Shader library: (\d+) reused, (\d+) compiled') {
        throw "Shader build failed. See $root/$Name.log and $root/$Name.err"
    }
    $reused = [int]$Matches[1]
    $compiled = [int]$Matches[2]
    $deferred = if ($log -match '(\d+) deferred') { [int]$Matches[1] } else { 0 }
    [pscustomobject]@{
        name=$Name; reused=$reused; compiled=$compiled; deferred=$deferred
        sha256=(Get-FileHash -LiteralPath "$root/$Name/shaders.bin").Hash
    }
}
$seed = Complete-ShaderCheck (Start-ShaderCheck 'seed') 'seed'
# Simulate incomplete writes. Both processes must produce the same library.
foreach ($name in $Variant) {
    $entry = Join-Path $cache.FullName $name
    if ((Get-Item -LiteralPath $entry).Length -le 64) { throw "Invalid seed for $name." }
    [IO.File]::WriteAllBytes($entry,[byte[]](1,2,3))
}
$timer = [Diagnostics.Stopwatch]::StartNew()
$a = Start-ShaderCheck 'first'
$b = Start-ShaderCheck 'second'
$cpu = @(0.0,0.0)
do {
    $running = $false
    $i = 0
    foreach ($job in $a,$b) {
        if (!$job.HasExited) {
            $running = $true
            try { $cpu[$i] = $job.TotalProcessorTime.TotalSeconds } catch [InvalidOperationException] {}
        }
        $i++
    }
    if ($running) { Start-Sleep -Milliseconds 50 }
} while ($running)
$one = Complete-ShaderCheck $a 'first'
$two = Complete-ShaderCheck $b 'second'
$timer.Stop()
$warm = Complete-ShaderCheck (Start-ShaderCheck 'warm') 'warm'
$results = @($seed,$one,$two,$warm)
$results | Export-Csv "$root/summary.csv"
$results | Format-Table
$total = $one.compiled + $two.compiled
"Concurrent builds $total compiled, $($timer.Elapsed.TotalSeconds) s"
"Sampled MSBuild CPU seconds $($cpu[0]) + $($cpu[1]) = $($cpu[0]+$cpu[1])"
if (($results | Where-Object sha256 -ne $seed.sha256) -or $warm.compiled -ne 0) {
    throw 'Concurrent or warm output disagrees with the seed.'
}
if (!$MeasureOnly -and $total -ne $Variant.Count) { throw "Expected $($Variant.Count) repairs, got $total." }

if ($CheckHistory) {
    # Work only on a private source copy. A single-entry shader makes it
    # possible to assert the exact number of compiles at each step.
    $shader = Join-Path $copy.FullName 'Shaders/Spatial.hlsl'
    $original = [IO.File]::ReadAllText($shader)
    $edited = $original.Replace('-.055,.055','-.025,.025')
    if ($edited -eq $original) { throw 'Spatial test edit did not apply.' }
    [IO.File]::WriteAllText($shader,$edited)
    $edit = Complete-ShaderCheck (Start-ShaderCheck 'edit') 'edit'
    if ($edit.compiled -ne 1 -or $edit.sha256 -eq $seed.sha256) { throw 'Edit reused stale bytecode.' }
    [IO.File]::WriteAllText($shader,$original)
    $undo = Complete-ShaderCheck (Start-ShaderCheck 'undo') 'undo'
    [IO.File]::WriteAllText($shader,$edited)
    $redo = Complete-ShaderCheck (Start-ShaderCheck 'redo') 'redo'
    if ($undo.compiled -or $redo.compiled -or $undo.sha256 -ne $seed.sha256 -or $redo.sha256 -ne $edit.sha256) {
        throw 'Undo or redo failed to restore the exact shader library from cache.'
    }
    $previous = Join-Path $cache.FullName 'Spatial.Standard.1.PSScale.bin.previous'
    $bytes = [IO.File]::ReadAllBytes($previous)
    $bytes[-1] = $bytes[-1] -bxor 1
    [IO.File]::WriteAllBytes($previous,$bytes)
    [IO.File]::WriteAllText($shader,$original)
    $repair = Complete-ShaderCheck (Start-ShaderCheck 'repair') 'repair'
    if ($repair.compiled -ne 1 -or $repair.sha256 -ne $seed.sha256) { throw 'Corrupt history was not repaired.' }
    @($edit,$undo,$redo,$repair) | Export-Csv "$root/history.csv"
    'PASS shader edit, undo, redo and damaged history'
}
