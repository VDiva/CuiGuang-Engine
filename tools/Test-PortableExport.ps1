#requires -Version 5.1
<#
.SYNOPSIS
Export the bundled LumenTrial project on all five platforms using a published Studio.
.DESCRIPTION
The source project is copied before opening. The check leaves each result in its own
folder for optional browser, Gradle and Xcode integration tests.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$StudioDirectory,
    [string]$Output,
    [string]$Python
)
$ErrorActionPreference = 'Stop'
$studio = (Resolve-Path -LiteralPath $StudioDirectory).Path
$bridge = Join-Path $studio 'bridge\CuiGuang.StudioBridge.exe'
$manifest = Join-Path $studio 'classic\WebPlayer\CuiGuang.WebPlayer.staticwebassets.endpoints.json'
$framework = @()
if (Test-Path -LiteralPath $manifest) {
    $framework = @((Get-Content -LiteralPath $manifest -Raw -Encoding UTF8 | ConvertFrom-Json).Endpoints.AssetFile |
        Where-Object { $_ -like '_framework/*' } | Sort-Object -Unique)
}
$example = Join-Path $studio 'classic\Samples\LumenTrial'
if (!$Output) { $Output = Join-Path $PSScriptRoot "..\work\checks\exports-$([guid]::NewGuid().ToString('N'))" }
$folder = (New-Item -Path $Output -ItemType Directory).FullName
$source = Join-Path $folder 'LumenTrial'
Copy-Item -LiteralPath $example -Destination $source -Recurse
$project = Join-Path $source 'LumenTrial.cgproject'
Add-Type -AssemblyName System.Drawing
$metadata = @{
    ProductName = 'Lumen & <Trial> "Player''s"'
    CompanyName = 'Trial Studio'
    ApplicationIdentifier = 'com.cuiguang.exporttest'
    Version = "2.3.4-beta'1"
    BuildNumber = 42
    DefaultIcon = 'Assets/Launcher.png'
}
$settings = New-Item -Path "$source/ProjectSettings" -ItemType Directory -Force
[IO.File]::WriteAllText((Join-Path $settings.FullName 'Player.json'), ($metadata | ConvertTo-Json))
$icon = New-Object System.Drawing.Bitmap 256,256
try {
    $graphics = [Drawing.Graphics]::FromImage($icon)
    try { $graphics.Clear([Drawing.Color]::Teal) } finally { $graphics.Dispose() }
    $icon.Save("$source/Assets/Launcher.png", [Drawing.Imaging.ImageFormat]::Png)
} finally { $icon.Dispose() }

function Assert-GameIcon([string]$Path, [int]$Size) {
    $image = [Drawing.Image]::FromFile($Path)
    try {
        if ($image.Width -ne $Size -or $image.Height -ne $Size -or
            $image.GetPixel($Size/2,$Size/2).ToArgb() -ne [Drawing.Color]::Teal.ToArgb()) {
            throw "Invalid game icon $Path"
        }
    } finally { $image.Dispose() }
}

function Assert-GameFile([string]$Path) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf) -or !(Get-Item -LiteralPath $Path).Length) {
        throw "Missing or empty file $Path"
    }
}
function Assert-GamePackage([string]$Root, [string]$Relative, [string]$Magic) {
    foreach ($loose in 'Assets','ProjectSettings','Game.cgs','Game.scene','Scripts.dll','game.zip') {
        if (Test-Path -LiteralPath (Join-Path $Root $loose)) { throw "Found loose game data $Root/$loose" }
    }
    $path = Join-Path $Root $Relative
    Assert-GameFile $path
    $content = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($path))
    if (!$content.StartsWith($Magic) -or $content.Contains('Assets/') -or $content.Contains('Game.cgs') -or
        $content.Contains('Scripts.dll') -or $content.Contains('Player.json')) { throw "Invalid game package $path" }
}
$compiledScript = $null
foreach ($platform in 'Web','Linux','Android','iOS','Windows') {
    $json = & $bridge --export-game $project $platform $folder
    if ($LASTEXITCODE -ne 0) { throw "$platform build failed $json" }
    $result = $json | ConvertFrom-Json
    if (!$result.ok) { throw $result.message }
    $game = $result.path
    # Each export should produce the same obfuscated script without shipping the local map.
    $maps = @(Get-ChildItem -LiteralPath "$source/Library/BuildReports/ScriptSymbols" -Filter '*.json' -File)
    if ($maps.Count -ne 1 -or !(Select-String -LiteralPath $maps[0].FullName -SimpleMatch 'F:Spark.original' -Quiet)) {
        throw "$platform failed to obfuscate the private Spark field"
    }
    if ($compiledScript -and $compiledScript -ne $maps[0].Name) { throw "$platform changed the script binary" }
    $compiledScript = $maps[0].Name
    if (Get-ChildItem -LiteralPath $game -Recurse -File -Filter $compiledScript) { throw "$platform exposed a script symbol map" }
    # Archive this test copy so the next platform has to generate its own map.
    Rename-Item -LiteralPath $maps[0].FullName -NewName "$platform.symbols"
    if ($platform -eq 'Windows') {
        Assert-GameFile (Join-Path $game 'Game.exe')
        Assert-GamePackage $game 'Game_Data/resources.cgdata' 'CGDATA01'
        $info = [Diagnostics.FileVersionInfo]::GetVersionInfo("$game\Game.exe")
        if ($info.ProductName -ne $metadata.ProductName -or $info.CompanyName -ne $metadata.CompanyName -or
            $info.ProductVersion -ne $metadata.Version) { throw 'Invalid Windows version resources' }
        $launcher = [Drawing.Icon]::ExtractAssociatedIcon("$game\Game.exe")
        try {
            $image = $launcher.ToBitmap()
            try {
                if ($image.GetPixel($image.Width/2,$image.Height/2).ToArgb() -ne [Drawing.Color]::Teal.ToArgb()) {
                    throw 'Invalid Windows game icon'
                }
            } finally { $image.Dispose() }
        } finally { $launcher.Dispose() }
    } else {
        $web = if ($platform -eq 'Web') { $game } else { Join-Path $game 'wwwroot' }
        foreach ($file in 'index.html','player.js','controls.js','saves.js','game-data.js','_framework/dotnet.js') { Assert-GameFile (Join-Path $web $file) }
        Assert-GamePackage $web 'game.cgdata' 'CGWEB001'
        $html = Get-Content -LiteralPath "$web/index.html" -Raw -Encoding UTF8
        $title = [Net.WebUtility]::HtmlEncode($metadata.ProductName)
        if (!$html.Contains("<title>$title</title>") -or !$html.Contains('href="icon.png"')) { throw "Invalid $platform title or favicon" }
        Assert-GameIcon "$web/icon.png" 256
        if ($platform -in 'Linux','Android') {
            $hostSettings = Get-Content -LiteralPath "$game/game.json" -Raw -Encoding UTF8 | ConvertFrom-Json
            if ($hostSettings.title -ne $metadata.ProductName -or $hostSettings.applicationId -ne $metadata.ApplicationIdentifier -or
                $hostSettings.versionCode -ne $metadata.BuildNumber -or $hostSettings.versionName -ne $metadata.Version) {
                throw "Invalid $platform metadata"
            }
        }
        if (!(Get-ChildItem -LiteralPath "$web/_framework" -Filter 'dotnet.native*.wasm')) { throw "Missing WebAssembly runtime" }
        if ($framework.Count -gt 0) {
            $actual = @(Get-ChildItem -LiteralPath "$web/_framework" -File -Recurse | ForEach-Object {
                $_.FullName.Substring($web.Length+1).Replace('\','/')
            })
            $delta = @(Compare-Object -ReferenceObject $framework -DifferenceObject $actual -CaseSensitive)
            if ($delta.Count) { throw "Unexpected or missing $platform runtime file: $($delta[0].InputObject)" }
        }
        switch ($platform) {
            'Linux' {
                Assert-GameFile "$game/Game.py"
                if ($Python) {
                    & $Python "$game/Game.py" --check
                    if ($LASTEXITCODE -ne 0) { throw 'Linux service self-test failed' }
                    $previousDataHome = $env:XDG_DATA_HOME
                    try {
                        $env:XDG_DATA_HOME = Join-Path $folder 'test-desktop'
                        & $Python "$game/Game.py" --install-shortcut
                        if ($LASTEXITCODE -ne 0) { throw 'Linux desktop entry creation failed' }
                        $entry = Get-Content -LiteralPath "$env:XDG_DATA_HOME/applications/com.cuiguang.exporttest.desktop" -Raw -Encoding UTF8
                        if (!$entry.Contains("Name=$($metadata.ProductName)") -or $entry -notmatch 'Icon=.*icon\.png') {
                            throw 'Invalid desktop entry'
                        }
                    } finally { $env:XDG_DATA_HOME = $previousDataHome }
                }
            }
            'Android' {
                $main = "$game/app/src/main"
                $gradle = Get-Content -LiteralPath "$game/app/build.gradle" -Raw -Encoding UTF8
                $manifest = [xml](Get-Content -LiteralPath "$main/AndroidManifest.xml" -Raw -Encoding UTF8)
                $labels = [xml](Get-Content -LiteralPath "$main/res/values/game.xml" -Raw -Encoding UTF8)
                if (!$gradle.Contains("rootProject.file('game.json')") -or
                    $manifest.manifest.application.icon -ne '@mipmap/game_icon' -or
                    $manifest.manifest.application.label -ne '@string/game_title' -or
                    $labels.resources.string.InnerText -ne ('"' + $metadata.ProductName.Replace('"','\"') + '"')) {
                    throw 'Invalid Android application resources'
                }
                $sizes = @{ mdpi = 48; hdpi = 72; xhdpi = 96; xxhdpi = 144; xxxhdpi = 192 }
                foreach ($density in $sizes.Keys) { Assert-GameIcon "$main/res/mipmap-$density/game_icon.png" $sizes[$density] }
            }
            'iOS' {
                Assert-GameFile "$game/Game/App.swift"
                $pbx = Get-Content -LiteralPath "$game/CuiGuangGame.xcodeproj/project.pbxproj" -Raw -Encoding UTF8
                foreach ($field in 'PRODUCT_BUNDLE_IDENTIFIER = com.cuiguang.exporttest;', 'MARKETING_VERSION = 2.3.4;',
                                    'CURRENT_PROJECT_VERSION = 42;', 'ASSETCATALOG_COMPILER_APPICON_NAME = AppIcon;') {
                    if ([regex]::Matches($pbx,[regex]::Escape($field)).Count -ne 2) { throw "Missing iOS setting $field" }
                }
                $plist = [xml](Get-Content -LiteralPath "$game/Game/Info.plist" -Raw -Encoding UTF8)
                if ($plist.SelectSingleNode("//key[.='CFBundleDisplayName']/following-sibling::*[1]").InnerText -ne $metadata.ProductName) {
                    throw 'Invalid iOS display name'
                }
                $catalog = "$game/Game/Assets.xcassets/AppIcon.appiconset"
                Assert-GameFile "$catalog/Contents.json"
                Assert-GameIcon "$catalog/AppIcon.png" 1024
                if ([IO.File]::ReadAllBytes("$catalog/AppIcon.png")[25] -ne 2) { throw 'iOS icon must be RGB without alpha' }
            }
        }
    }
    Write-Output "PASS $platform $game"
}
