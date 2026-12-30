$ErrorActionPreference = "Stop"
Push-Location $PSScriptRoot
try {
    $localCli = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
    $cli = if (Get-Command dotnet.exe -ErrorAction SilentlyContinue) { (Get-Command dotnet.exe).Source } else { $localCli }
    if (-not (Test-Path -LiteralPath $cli)) { throw "Install .NET 8 SDK to build CuiGuang Engine." }
    $release = Join-Path $PSScriptRoot 'build\CuiGuang-v0.1-win-x64'
    & $cli publish src/CuiGuang.Editor -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o $release
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }
    Copy-Item -LiteralPath "LICENSE","THIRD-PARTY-NOTICES.md","README.md" -Destination $release
    $runtime = Get-ChildItem -Directory -Path "$env:USERPROFILE\.nuget\packages\microsoft.netcore.app.runtime.win-x64\8.0.*" |
        Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    if (-not $runtime) {throw "Cannot find .NET runtime notices in local NuGet cache"}
    Copy-Item -LiteralPath (Join-Path $runtime.FullName 'LICENSE.TXT') -Destination "$release\DOTNET-LICENSE.txt"
    Copy-Item -LiteralPath (Join-Path $runtime.FullName 'THIRD-PARTY-NOTICES.TXT') -Destination "$release\DOTNET-THIRD-PARTY-NOTICES.txt"
    $desktop = Join-Path $runtime.Parent.Parent.FullName "microsoft.windowsdesktop.app.runtime.win-x64\$($runtime.Name)\LICENSE"
    Copy-Item -LiteralPath $desktop -Destination "$release\WINDOWSDESKTOP-LICENSE.txt"
    if(Test-Path -LiteralPath 'docs\editor.png') {
        New-Item -ItemType Directory -Force -Path "$release\docs" | Out-Null
        Copy-Item -LiteralPath 'docs\editor.png' -Destination "$release\docs"
    }
    Write-Output "Ready: $release\CuiGuang.Editor.exe"
}
finally { Pop-Location }
