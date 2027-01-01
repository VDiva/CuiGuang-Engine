# Optional, current user only. Do not override existing applications or UserChoice.
$ErrorActionPreference = 'Stop'
$base = "HKCU:\Software\Classes"
foreach($name in 'Material','VFX'){
    $exe = Join-Path $PSScriptRoot "CuiGuang.$name.exe"
    if (!(Test-Path -LiteralPath $exe -PathType Leaf)) {throw "Missing $exe"}
}
foreach($entry in @(@('cgmat','Material'),@('cgmi','Material'),@('cgfx','VFX'))){
    $ext = $entry[0]
    $id = "CuiGuang.ArtTools.$ext"
    $exe = Join-Path $PSScriptRoot ("CuiGuang."+$entry[1]+".exe")
    $class = "$base\$id"
    foreach ($key in @("$class\shell\open\command","$class\DefaultIcon","$base\.$ext\OpenWithProgids")){
        if (!(Test-Path -LiteralPath $key)) {New-Item -Path $key -Force | Out-Null}
    }
    Set-Item -LiteralPath $class -Value ("CuiGuang "+$entry[1])
    Set-Item -LiteralPath "$class\shell\open\command" -Value ('"'+$exe+'" "%1"')
    Set-Item -LiteralPath "$class\DefaultIcon" -Value ('"'+$exe+'",0')
    New-ItemProperty -LiteralPath "$base\.$ext\OpenWithProgids" -Name $id -Value '' -PropertyType String -Force | Out-Null
    $existing=Get-Item -LiteralPath "Registry::HKEY_CLASSES_ROOT\.$ext" -ErrorAction SilentlyContinue
    if (!$existing -or !$existing.GetValue('')) { Set-Item -LiteralPath "$base\.$ext" -Value $id }
    Write-Output ".$ext  ->  $exe"
}
Write-Output 'Registered for this user. For previously associated files, select Open with in Explorer.'
