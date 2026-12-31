[CmdletBinding()]
param([switch] $SkipSvn,[switch] $Check,[switch] $Zip,[string] $Trial)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$dotnet=(Get-Command dotnet.exe -ErrorAction SilentlyContinue).Source
if (!$dotnet) { $dotnet=Join-Path $env:USERPROFILE '.dotnet\dotnet.exe' }
if (!(Test-Path -LiteralPath $dotnet)) { throw 'Install .NET SDK 8 or later.' }
$target=Join-Path $root 'build\CuiGuang-Toolbox-win-x64'
$work=Join-Path $root 'work\toolbox-publish'
New-Item -ItemType Directory -Force -Path $work | Out-Null
Push-Location $root
try {
    if (!$SkipSvn) {
        $archive=Join-Path $work 'Apache-Subversion-1.15.0-x64.zip'
        $hash='98BB798DD6C70CC875B9BDACD600594351CF88F0A39A831A5055DF061C871BB5'
        if (!(Test-Path -LiteralPath $archive) -or (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $hash) {
            $ProgressPreference='SilentlyContinue'
            Invoke-WebRequest -UseBasicParsing -Uri 'https://www.visualsvn.com/files/Apache-Subversion-1.15.0-x64.zip' -OutFile $archive
        }
        if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $hash) { throw 'Subversion package checksum mismatch.' }
        Expand-Archive -LiteralPath $archive -DestinationPath (Join-Path $target 'Subversion') -Force
    }
    & $dotnet publish "$PSScriptRoot\CuiGuang.Toolbox.csproj" -c Release -r win-x64 --self-contained true --artifacts-path "$work\obj" -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o $target
    if ($LASTEXITCODE -ne 0) { throw 'Toolbox publish failed.' }
    Copy-Item -LiteralPath 'LICENSE','THIRD-PARTY-NOTICES.md' -Destination $target
    $cache=if($env:NUGET_PACKAGES){$env:NUGET_PACKAGES}else{Join-Path $env:USERPROFILE '.nuget\packages'}
    $runtime=Get-ChildItem -Directory -Path "$cache\microsoft.netcore.app.runtime.win-x64\8.0.*" | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    if (!$runtime) { throw 'Could not find .NET runtime notices.' }
    Copy-Item -LiteralPath "$($runtime.FullName)\LICENSE.TXT" -Destination "$target\DOTNET-LICENSE.txt"
    Copy-Item -LiteralPath "$($runtime.FullName)\THIRD-PARTY-NOTICES.TXT" -Destination "$target\DOTNET-THIRD-PARTY-NOTICES.txt"
    Copy-Item -LiteralPath "$cache\microsoft.windowsdesktop.app.runtime.win-x64\$($runtime.Name)\LICENSE" -Destination "$target\WINDOWSDESKTOP-LICENSE.txt"
    $manual=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'README.md')).Replace('../CuiGuang.', 'CuiGuang.')
    [IO.File]::WriteAllText((Join-Path $target 'README.md'),$manual)
    foreach($name in 'CuiGuang.Tables','CuiGuang.Art','CuiGuang.Studio2D') {
        $doc=New-Item -ItemType Directory -Force -Path "$target\$name"
        Copy-Item -LiteralPath "tools\$name\README.md" -Destination $doc.FullName
    }
    Copy-Item -LiteralPath 'tools\CuiGuang.Tables\Examples' -Recurse -Force -Destination "$target\CuiGuang.Tables"
    if ($Check) {
        $arguments=@('--check','work\toolbox-publish\check')
        if ($Trial) { $arguments+=@('--trial',('"'+(Resolve-Path -LiteralPath $Trial).Path+'"')) }
        $run=Start-Process -FilePath "$target\CuiGuang.Toolbox.exe" -ArgumentList $arguments -WorkingDirectory $root -WindowStyle Hidden -Wait -PassThru
        Get-Content -LiteralPath "$work\check\checks.txt" -Encoding UTF8
        if ($run.ExitCode -ne 0) { throw 'Toolbox tests failed.' }
    }
    if ($Zip) { Compress-Archive -Path "$target\*" -DestinationPath "$target.zip" -Force -CompressionLevel Fastest }
    Write-Output "Ready: $target\CuiGuang.Toolbox.exe"
} finally { Pop-Location }
