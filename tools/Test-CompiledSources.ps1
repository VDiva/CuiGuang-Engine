#requires -Version 7.0
<#
.SYNOPSIS
Check portable PDBs against local assemblies and the C# and XAML sources used by a benchmark.
.DESCRIPTION
Run before timing an incremental build or reusing binaries with -NoBuild.
SourceRoot must be the checkout used to build the assemblies. Generated files in obj
are excluded. Only recorded C# and XAML documents are checked.
.EXAMPLE
.\tools\Test-CompiledSources.ps1 -AssemblyPath .\work\perf\bin\RenderBench\release\CuiGuang.Core.dll
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string[]]$AssemblyPath,
    [string]$SourceRoot = "$PSScriptRoot/.."
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $SourceRoot).ProviderPath
$sha256 = [guid]'8829d00f-11b8-4213-878b-770e8597ac16'
$errors = [Collections.Generic.List[string]]::new()
foreach ($path in $AssemblyPath) {
    $dll = (Resolve-Path -LiteralPath $path).ProviderPath
    $pdb = [IO.Path]::ChangeExtension($dll,'.pdb')
    $count = 0
    $start = $errors.Count
    $pe = $provider = $binary = $symbols = $null
    try {
        $binary = [IO.File]::OpenRead($dll)
        $pe = [System.Reflection.PortableExecutable.PEReader]::new($binary)
        $symbols = [IO.File]::OpenRead($pdb)
        $provider = [System.Reflection.Metadata.MetadataReaderProvider]::FromPortablePdbStream($symbols)
        $reader = $provider.GetMetadataReader()
        $id = [byte[]]$reader.DebugMetadataHeader.Id
        $guid = [Guid]::new([byte[]]$id[0..15])
        $stamp = [BitConverter]::ToUInt32($id,16)
        $match = $false
        foreach ($header in $pe.ReadDebugDirectory()) {
            if ($header.Type -eq 'CodeView' -and $header.Stamp -eq $stamp -and
                $pe.ReadCodeViewDebugDirectoryData($header).Guid -eq $guid) {
                $match = $true
                break
            }
        }
        if (!$match) { throw "Symbols do not match the assembly $dll" }
        foreach ($handle in $reader.Documents) {
            $doc = $reader.GetDocument($handle)
            $name = $reader.GetString($doc.Name)
            if ($name -notmatch '\.(cs|xaml)$' -or $name -match '[/\\]obj[/\\]') { continue }
            $relative = [IO.Path]::GetRelativePath($root,$name)
            if ([IO.Path]::IsPathRooted($relative) -or $relative -match '^\.\.([/\\]|$)') {
                throw "Document outside SourceRoot. Check the build directory and path mapping for $name"
            }
            if ($reader.GetGuid($doc.HashAlgorithm) -ne $sha256) { throw "Expected SHA-256 for $relative" }
            $expected = [BitConverter]::ToString($reader.GetBlobBytes($doc.Hash)).Replace('-','')
            $file = Join-Path $root $relative
            $count++
            if (!(Test-Path -LiteralPath $file -PathType Leaf) -or
                (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $expected) {
                $errors.Add("$([IO.Path]::GetFileName($dll))  $relative")
            }
        }
        if (!$count) { throw "No C# or XAML sources recorded for $dll" }
        [pscustomobject]@{assembly=$dll; documents=$count; mismatches=$errors.Count-$start}
    }
    finally {
        if ($provider) { $provider.Dispose() }
        if ($pe) { $pe.Dispose() }
        if ($symbols) { $symbols.Dispose() }
        if ($binary) { $binary.Dispose() }
    }
}
if ($errors.Count) {
    throw ("Stale compiled sources. Rebuild before measuring." + [Environment]::NewLine + ($errors -join [Environment]::NewLine))
}
