#requires -Version 5.1
<#
.SYNOPSIS
Test the renderer's actual MSBuild shader target in an isolated copy under work.
.EXAMPLE
.\tools\Test-ShaderCache.ps1
.EXAMPLE
.\tools\Test-ShaderCache.ps1 -SeedCache .\work\opt-main\obj\CuiGuang.Rendering\shader-cache
#>
[CmdletBinding()]
param([string]$SeedCache, [string]$ExpectedLibrary, [switch]$Keep)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$source = Join-Path $root 'src\CuiGuang.Rendering'
$dotnet = Join-Path $HOME '.dotnet\dotnet.exe'
if (!(Test-Path -LiteralPath $dotnet -PathType Leaf)) {
    $dotnet = (Get-Command dotnet.exe -CommandType Application).Source
}
if ($SeedCache) {
    $SeedCache = (Resolve-Path -LiteralPath $SeedCache).ProviderPath
} elseif (Test-Path -LiteralPath "$source\obj\shader-cache" -PathType Container) {
    $SeedCache = "$source\obj\shader-cache"
}
if ($ExpectedLibrary) {
    $expectedHash = (Get-FileHash -LiteralPath $ExpectedLibrary -Algorithm SHA256).Hash
}

function Invoke-ShaderCacheCheck {
    param([string]$Stage, [string]$OutputName, [int]$ExpectedCompiles = -1, [string]$Base = 'obj')
    # Vary the output folder to force execution without touching the cache. Use
    # the same folder for edits to exercise the project's own input timestamps.
    $output = Join-Path $fixture "$Base\$OutputName\shaders.bin"
    $log = & $dotnet msbuild "$fixture\CuiGuang.Rendering.csproj" -nologo -v:minimal -t:CompileShaderLibrary @(
        '-p:Configuration=Release', '-p:AppendTargetFrameworkToOutputPath=false',
        "-p:IntermediateOutputPath=$Base/$OutputName/", "-p:BaseIntermediateOutputPath=$Base/",
        "-p:ShaderCacheDirectory=$cache"
    )
    $code = $LASTEXITCODE
    $report = $log -join [Environment]::NewLine
    if ($code -ne 0 -or $report -notmatch 'Shader library: (\d+) reused, (\d+) compiled in ([\d.,]+)s') {
        throw "Shader task failed or did not run in $Stage (exit $code). $report"
    }
    $hits = [int]$Matches[1]
    $compiled = [int]$Matches[2]
    Write-Host ("{0,-18} {1,3} reused   {2,3} compiled   {3}s" -f $Stage,$hits,$compiled,$Matches[3])
    if ($ExpectedCompiles -ge 0 -and ($compiled -ne $ExpectedCompiles -or $hits + $compiled -ne $count)) {
        throw "Expected $ExpectedCompiles compilations among $count shader variants during $Stage."
    }
    return [pscustomobject]@{
        Count = $hits + $compiled
        Compiled = $compiled
        Hash = (Get-FileHash -LiteralPath $output -Algorithm SHA256).Hash
    }
}

function Get-BytecodeDigest([string]$Key) {
    # The input fingerprint may change even when the optimized bytecode is identical.
    [BitConverter]::ToString([IO.File]::ReadAllBytes((Join-Path $cache "$Key.bin")),32,32)
}

$work = [IO.Directory]::CreateDirectory((Join-Path $root 'work')).FullName
$name = 'shader-cache-test-' + [guid]::NewGuid().ToString('N')
$fixture = (New-Item -ItemType Directory -Path (Join-Path $work $name)).FullName
try {
    Copy-Item -LiteralPath "$source\CuiGuang.Rendering.csproj","$source\ShaderLibrary.cs" -Destination $fixture
    Copy-Item -LiteralPath "$source\Shaders" -Destination $fixture -Recurse
    $cache = [IO.Directory]::CreateDirectory((Join-Path $fixture 'obj\shader-cache')).FullName
    if ($SeedCache) {
        Get-ChildItem -LiteralPath $SeedCache -Filter '*.bin' -File | Copy-Item -Destination $cache
    }

    $baseline = Invoke-ShaderCacheCheck 'Baseline' 'baseline'
    $count = $baseline.Count
    if ($count -lt 2) { throw 'Expected more than one shader variant.' }
    if ($ExpectedLibrary -and $baseline.Hash -ne $expectedHash) { throw 'Baseline differs from the supplied library.' }
    $warm = Invoke-ShaderCacheCheck 'Full hits' 'live' 0
    if ($warm.Hash -ne $baseline.Hash) { throw 'Cache hits changed the shader library.' }
    $shared = Invoke-ShaderCacheCheck 'Shared cache' 'second' 0 'other'
    if ($shared.Hash -ne $baseline.Hash) { throw 'Changing build directories changed the library.' }

    $shader = Join-Path $fixture 'Shaders\Deferred.hlsl'
    $original = [IO.File]::ReadAllText($shader)
    $bounce = Get-BytecodeDigest 'Scene.Standard.1.PSHalfBounce'
    $shadow = Get-BytecodeDigest 'Scene.Standard.1.VSSkinShadow'
    [IO.File]::WriteAllText($shader,$original.Replace('min(length(p-CameraTime.xyz),65504)','min(length(p-CameraTime.xyz),4096)'))
    $edit = Invoke-ShaderCacheCheck 'Scene leaf' 'live'
    if ($edit.Count -ne $count -or $edit.Compiled -gt 16 -or $edit.Hash -eq $baseline.Hash -or
        (Get-BytecodeDigest 'Scene.Standard.1.PSHalfBounce') -eq $bounce -or
        (Get-BytecodeDigest 'Scene.Standard.1.VSSkinShadow') -ne $shadow) { throw 'Incorrect scene leaf invalidation.' }
    [IO.File]::WriteAllText($shader,$original)
    $restore = Invoke-ShaderCacheCheck 'Restore leaf' 'live' $edit.Compiled
    if ($restore.Hash -ne $baseline.Hash) { throw 'Restoring the scene leaf changed the library.' }

    # VSSkinShadow -> VSShadow -> shadowVertex. A direct-calls-only key is stale here.
    $shader = Join-Path $fixture 'Shaders\Scene.hlsl'
    $original = [IO.File]::ReadAllText($shader)
    [IO.File]::WriteAllText($shader,$original.Replace('o.Position = mul(p, light);','o.Position = mul(p, light) * .9;'))
    $edit = Invoke-ShaderCacheCheck 'Indirect caller' 'live'
    if ($edit.Count -ne $count -or $edit.Compiled -gt 40 -or $edit.Hash -eq $baseline.Hash -or
        (Get-BytecodeDigest 'Scene.Standard.1.VSSkinShadow') -eq $shadow -or
        (Get-BytecodeDigest 'Scene.Standard.1.PSHalfBounce') -ne $bounce) { throw 'Incorrect transitive invalidation.' }
    [IO.File]::WriteAllText($shader,$original)
    $restore = Invoke-ShaderCacheCheck 'Restore helper' 'live' $edit.Compiled
    if ($restore.Hash -ne $baseline.Hash) { throw 'Restoring the scene helper changed the library.' }

    # Spatial has one entry point. Make an actual bytecode change in the copy.
    $shader = Join-Path $fixture 'Shaders\Spatial.hlsl'
    $record = Join-Path $cache 'Spatial.Standard.1.PSScale.bin'
    $original = [IO.File]::ReadAllBytes($shader)
    $recordHash = (Get-FileHash -LiteralPath $record -Algorithm SHA256).Hash
    [IO.File]::WriteAllText($shader, 'float4 PSScale(float4 p : SV_POSITION) : SV_Target { return float4(.125,.25,.375,1); }')
    $edited = Invoke-ShaderCacheCheck 'One changed entry' 'live' 1
    if ($edited.Hash -eq $baseline.Hash -or (Get-FileHash -LiteralPath $record).Hash -eq $recordHash) {
        throw 'Edited PSScale still returned stale bytecode.'
    }
    [IO.File]::WriteAllBytes($shader, $original)
    $restored = Invoke-ShaderCacheCheck 'Restore source' 'live' 1
    if ($restored.Hash -ne $baseline.Hash) { throw 'Restoring the shader did not restore the library.' }

    # Leave the input fingerprint and length intact, damaging one byte of payload.
    $damaged = [IO.File]::ReadAllBytes($record)
    $damaged[-1] = $damaged[-1] -bxor 1
    [IO.File]::WriteAllBytes($record, $damaged)
    $repaired = Invoke-ShaderCacheCheck 'Repair corruption' 'repair' 1
    if ($repaired.Hash -ne $baseline.Hash -or (Get-FileHash -LiteralPath $record).Hash -ne $recordHash) {
        throw 'Repair did not recover the original library and cache entry.'
    }
    $again = Invoke-ShaderCacheCheck 'After repair' 'verify' 0
    if ($again.Hash -ne $baseline.Hash) { throw 'Repaired cache did not round-trip.' }
    Write-Host "PASS $count shader variants, identical restored output. SHA256 $($baseline.Hash)"
}
finally {
    if ($Keep) {
        Write-Host "Test copy retained in $fixture"
    } else {
        $target = (Resolve-Path -LiteralPath $fixture).ProviderPath
        if ((Split-Path -Parent $target) -ne $work -or (Split-Path -Leaf $target) -ne $name -or
            ((Get-Item -LiteralPath $target).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Refusing to remove unexpected test directory $target"
        }
        Remove-Item -LiteralPath $target -Recurse -Force
    }
}
