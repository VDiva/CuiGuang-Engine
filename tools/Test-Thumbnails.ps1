#requires -Version 5.1
<#
.SYNOPSIS
Exercises the Studio thumbnail protocol headlessly using a built bridge.
.EXAMPLE
.\tools\Test-Thumbnails.ps1 -Bridge .\build\Studio\bridge\CuiGuang.StudioBridge.dll
#>
[CmdletBinding()]
param([string]$Bridge = "$PSScriptRoot\..\src\CuiGuang.StudioBridge\bin\Release\net10.0-windows\CuiGuang.StudioBridge.dll")
$ErrorActionPreference = 'Stop'
$bridgePath = (Resolve-Path -LiteralPath $Bridge).ProviderPath
$assets = (Resolve-Path -LiteralPath "$PSScriptRoot\..\Samples\AssetStudio\Assets").ProviderPath
$fixtures = (New-Item -ItemType Directory -Path "$env:TEMP\CuiGuang-Thumbnails-$([guid]::NewGuid())").FullName
Add-Type -AssemblyName System.Drawing

function Request-Thumbnail {
    param([string]$File, [switch]$ExpectFailure, [string]$Measure)
    $request = @{ root = $fixtures; source = $File } | ConvertTo-Json -Compress
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $writer.WriteLine($request)
    $reply = $process.StandardOutput.ReadLineAsync()
    if (!$reply.Wait(30000)) { throw "Thumbnail timeout for $File" }
    $timer.Stop()
    if ($Measure) { Write-Host ("{0} worker round trip: {1:N2} ms" -f $Measure,$timer.Elapsed.TotalMilliseconds) }
    $result = $reply.Result | ConvertFrom-Json
    if ($ExpectFailure) {
        if (!$result.error) { throw "Expected a recoverable error for $File" }
        return
    }
    if (!$result.path) { throw "No preview for $File ($($result.error))" }
    $png = [System.Drawing.Bitmap]::new($result.path)
    try {
        if ($png.Width -ne 176 -or $png.Height -ne 176) { throw "Wrong image size for $File" }
        $colors = [System.Collections.Generic.HashSet[int]]::new()
        for ($x = 3; $x -lt $png.Width; $x += 5) {
            for ($y = 3; $y -lt $png.Height; $y += 5) {
                [void]$colors.Add($png.GetPixel($x, $y).ToArgb())
            }
        }
        if ($colors.Count -lt 2) { throw "Blank image for $File" }
    }
    finally { $png.Dispose() }
    return Get-Item -LiteralPath $result.path
}

function Write-Triangle {
    param([single]$TopX)
    $positions = [single[]]@(-1, -1, 0, 1, -1, 0, $TopX, 1, 0)
    $bytes = [byte[]]::new(36)
    [Buffer]::BlockCopy($positions, 0, $bytes, 0, 36)
    [IO.File]::WriteAllBytes("$fixtures\triangle.bin", $bytes)
}

$process = [System.Diagnostics.Process]::new()
try {
    $start = $process.StartInfo
    $start.FileName = if (Test-Path -LiteralPath "$HOME\.dotnet\dotnet.exe") { "$HOME\.dotnet\dotnet.exe" } else { 'dotnet' }
    $start.Arguments = '"' + $bridgePath + '" --thumbnail-worker'
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    # Write UTF-8 directly, including non-ASCII Windows account paths.
    $started = $process.Start()
    $writer = [IO.StreamWriter]::new($process.StandardInput.BaseStream, [Text.UTF8Encoding]::new($false))
    $writer.AutoFlush = $true
    $files = @{}
    foreach ($ext in 'cgmat','cgmi','cgfx','prefab','cganim','cgstate') {
        $asset = Get-ChildItem -LiteralPath $assets -Filter "*.$ext" -Recurse -File | Sort-Object FullName | Select-Object -First 1
        $files[$ext] = "$fixtures\sample.$ext"
        Copy-Item -LiteralPath $asset.FullName -Destination $files[$ext]
        if ($ext -eq 'cgmat') {
            Copy-Item -LiteralPath "$($asset.FullName).meta" -Destination "$($files[$ext]).meta"
        }
    }
    $files.obj = "$fixtures\diamond.obj"
    @('v -1 0 1', 'v 1 0 1', 'v 0 0 -1', 'v 0 1 0', 'f 1 2 4', 'f 2 3 4', 'f 3 1 4', 'f 3 2 1') |
        Set-Content -LiteralPath $files.obj -Encoding Ascii
    $files.gltf = "$fixtures\triangle.gltf"
    @'
{
  "asset":{"version":"2.0"}, "scene":0, "scenes":[{"nodes":[0]}], "nodes":[{"mesh":0}],
  "meshes":[{"primitives":[{"attributes":{"POSITION":0}}]}],
  "buffers":[{"uri":"triangle.bin","byteLength":36}],
  "bufferViews":[{"buffer":0,"byteLength":36}],
  "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3","min":[-1,-1,0],"max":[1,1,0]}]
}
'@ | Set-Content -LiteralPath $files.gltf -Encoding Ascii
    Write-Triangle -0.8
    $files.png = "$fixtures\panorama.png"
    $texture = [System.Drawing.Bitmap]::new(4096, 1024)
    $surface = [System.Drawing.Graphics]::FromImage($texture)
    try {
        $surface.Clear([System.Drawing.Color]::DarkCyan)
        $surface.FillRectangle([System.Drawing.Brushes]::Gold, 2048, 0, 2048, 1024)
        $texture.Save($files.png, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally { $surface.Dispose(); $texture.Dispose() }
    $before = (Get-ChildItem -LiteralPath $fixtures -File).Count
    Request-Thumbnail "$fixtures\missing.obj" -ExpectFailure
    Request-Thumbnail $asset.FullName -ExpectFailure
    $images = @{}
    foreach ($key in $files.Keys) {
        $images[$key] = Request-Thumbnail $files[$key]
    }
    $preview = [System.Drawing.Bitmap]::new($images.png.FullName)
    try {
        if ($preview.GetPixel(15,88).G -lt 100 -or $preview.GetPixel(160,88).R -lt 200 -or
            $preview.GetPixel(160,5).R -gt 80) { throw 'Texture aspect ratio or color mismatch' }
    }
    finally { $preview.Dispose() }
    # Exercise a cold cache key even if this fixture was run previously.
    $large = "$fixtures\atlas.png"
    $texture = [System.Drawing.Bitmap]::new(4096,4096)
    $surface = [System.Drawing.Graphics]::FromImage($texture)
    try {
        $surface.Clear([System.Drawing.Color]::DarkCyan)
        $surface.FillRectangle([System.Drawing.Brushes]::Gold, 0, 2048, 4096, 2048)
        $surface.Dispose()
        $texture.SetPixel(0, 0, [System.Drawing.Color]::FromArgb((Get-Random)))
        $texture.Save($large,[System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally { $surface.Dispose(); $texture.Dispose() }
    $cold = Request-Thumbnail $large -Measure '4096 x 4096 cold'
    $warm = Request-Thumbnail $large -Measure '4096 x 4096 warm'
    if ($cold.FullName -ne $warm.FullName -or $cold.LastWriteTimeUtc -ne $warm.LastWriteTimeUtc) {
        throw 'Did not reuse the 4K preview'
    }
    $first = (Get-FileHash $images.gltf.FullName).Hash
    Write-Triangle 0.8
    $second = Request-Thumbnail $files.gltf
    if ((Get-FileHash $second.FullName).Hash -eq $first) { throw 'Stale external glTF buffer' }
    $cached = Request-Thumbnail $files.cgmi
    if ($cached.FullName -ne $images.cgmi.FullName -or $cached.LastWriteTimeUtc -ne $images.cgmi.LastWriteTimeUtc) {
        throw 'Re-rendered an unchanged material instance'
    }

    # Replace only the copied parent without changing its GUID or modified time.
    $time = [IO.File]::GetLastWriteTimeUtc($files.cgmat)
    $stream = [IO.Compression.GzipStream]::new([IO.File]::Create($files.cgmat), [IO.Compression.CompressionMode]::Compress)
    try {
        $data = [Text.Encoding]::UTF8.GetBytes('{"Tint":{"X":1,"Y":1,"Z":1,"W":1},"Metallic":0,"Roughness":0.12,"Slots":{}}')
        $stream.Write($data, 0, $data.Length)
    }
    finally { $stream.Dispose() }
    [IO.File]::SetLastWriteTimeUtc($files.cgmat, $time)
    $changed = Request-Thumbnail $files.cgmi
    if ($changed.FullName -eq $cached.FullName -or (Get-FileHash $changed.FullName).Hash -eq (Get-FileHash $cached.FullName).Hash) {
        throw 'A parent change did not invalidate the rendered material instance'
    }
    if ((Get-ChildItem -LiteralPath $fixtures -File).Count -ne ($before + 1)) { throw 'Unexpected files in project' }
    Write-Host "Passed $($files.Count) thumbnail formats, cache reuse, parent invalidation and error recovery."
}
finally {
    if ($started) {
        $process.StandardInput.Close()
        if (!$process.WaitForExit(5000)) { $process.Kill() }
    }
    $process.Dispose()
    Get-ChildItem -LiteralPath $fixtures -File | Remove-Item
    Remove-Item -LiteralPath $fixtures
}
