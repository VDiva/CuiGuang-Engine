# Summarize one or more --check-motion CSV recordings, or capture a fresh recording.
[CmdletBinding(DefaultParameterSetName="Capture")]
param(
    [Parameter(ParameterSetName="Files",Mandatory=$true)][string[]]$Frames,
    [Parameter(ParameterSetName="Capture")][string]$Studio = "$PSScriptRoot\..\build\CuiGuang-Rust-Studio-win-x64\cuiguang-studio.exe",
    [Parameter(ParameterSetName="Capture")][string]$Scene,
    [ValidateRange(0.01,10000)][double]$BudgetMs = 25,
    [switch]$FailOnBudget
)
$ErrorActionPreference="Stop"
if ($PSCmdlet.ParameterSetName -eq "Capture") {
    $destination = [IO.Path]::GetFullPath("$PSScriptRoot\..\work\motion\$([guid]::NewGuid().ToString('N'))")
    $options = @("--check-motion",$destination)
    if($Scene){$options += (Resolve-Path -LiteralPath $Scene).Path}
    & (Resolve-Path -LiteralPath $Studio).Path @options | Out-Host
    if($LASTEXITCODE){throw "Motion capture failed. See $destination"}
    $Frames=@("$destination\frames.csv")
}
$violations=0
foreach($csv in $Frames) {
    $file=(Resolve-Path -LiteralPath $csv).Path
    $rows=@(Import-Csv -LiteralPath $file)
    if(!$rows.Count){throw "Empty capture: $file"}
    foreach($group in ($rows | Group-Object phase)){
        $times=@(foreach($row in $group.Group) {
            $value=[double]::Parse($row.ms,[Globalization.NumberStyles]::Float,[Globalization.CultureInfo]::InvariantCulture)
            if(!($value -gt 0) -or [double]::IsInfinity($value) -or [double]::IsNaN($value)){throw "Invalid frame in $file"}
            [pscustomobject]@{Duration=$value;Frame=[int]$row.frame}
        }) | Sort-Object Duration
        $times=@($times)
        $n=$times.Count
        $slow=@($times | Where-Object Duration -GT $BudgetMs).Count
        $violations+=$slow
        [pscustomobject]@{
            Capture=Split-Path -Leaf (Split-Path -Parent $file)
            Phase=$group.Name
            Frames=$n
            FPS=[math]::Round(1000/($times|Measure-Object -Property Duration -Average).Average,2)
            MedianMs=[math]::Round($times[[math]::Ceiling(.5*$n)-1].Duration,3)
            P95Ms=[math]::Round($times[[math]::Ceiling(.95*$n)-1].Duration,3)
            P99Ms=[math]::Round($times[[math]::Ceiling(.99*$n)-1].Duration,3)
            PeakMs=[math]::Round($times[-1].Duration,3)
            PeakFrame=$times[-1].Frame
            AboveBudget=$slow
            BudgetMs=$BudgetMs
        }
    }
}
if($FailOnBudget -and $violations){throw "$violations frames exceeded $BudgetMs ms."}
