#Requires -Version 7.2
# Windows desktop integration. All mutations are addressed to a unique scratch project.
param(
    [string]$Studio = "$PSScriptRoot\..\..\src\CuiGuang.StudioRust\target\release\cuiguang-studio.exe",
    [string]$Bridge = "$PSScriptRoot\..\..\src\CuiGuang.StudioBridge\bin\Release\net10.0-windows\CuiGuang.StudioBridge.exe",
    [string]$Server = $Studio
)
$ErrorActionPreference = 'Stop'
$Studio = (Resolve-Path -LiteralPath $Studio).Path
$Bridge = (Resolve-Path -LiteralPath $Bridge).Path
$Server = (Resolve-Path -LiteralPath $Server).Path
$work = (New-Item -ItemType Directory -Path "$PSScriptRoot\..\..\work\mcp-$([Guid]::NewGuid().ToString('N'))").FullName
$instances = [Collections.Generic.List[Diagnostics.Process]]::new()
$sequence = 0

function Start-TestProcess([string]$Exe, [string[]]$Parameters, [switch]$Stdio) {
    $start = [Diagnostics.ProcessStartInfo]::new($Exe)
    $start.WindowStyle = 'Hidden'
    $start.CreateNoWindow = $true
    $start.UseShellExecute = $false
    $start.WorkingDirectory = $work
    $start.Environment['CUIGUANG_HUB_HOME'] = $work
    $runtime = "$env:USERPROFILE\.dotnet"
    if (Test-Path -LiteralPath "$runtime\dotnet.exe") {
        $start.Environment['DOTNET_ROOT'] = $runtime
        $start.Environment['PATH'] = "$runtime;$env:PATH"
    }
    if ($Stdio) {
        $start.RedirectStandardInput = $start.RedirectStandardOutput = $true
        $start.StandardInputEncoding = $start.StandardOutputEncoding = [Text.UTF8Encoding]::new($false)
    }
    foreach ($parameter in $Parameters) { $start.ArgumentList.Add($parameter) }
    $process = [Diagnostics.Process]::Start($start)
    $instances.Add($process)
    return $process
}

function Invoke-McpRequest([string]$Method, [hashtable]$Parameters, [switch]$Notification) {
    $message = @{jsonrpc = '2.0'; method = $Method; params = $Parameters}
    if (!$Notification) { $message.id = ++$script:sequence }
    $client.StandardInput.WriteLine(($message | ConvertTo-Json -Depth 12 -Compress))
    $client.StandardInput.Flush()
    if ($Notification) { return }
    do {
        $line = $client.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(70)).GetAwaiter().GetResult()
        if (!$line) { throw "MCP closed while waiting for $Method" }
        $reply = ConvertFrom-Json -InputObject $line -Depth 60
        if ($reply.error) { throw "RPC error $line" }
    } while ($reply.id -ne $message.id)
    return $reply.result
}

function Invoke-StudioTool([string]$Name, [hashtable]$Fields = @{}, [switch]$Reject) {
    $reply = Invoke-McpRequest 'tools/call' @{name = $Name; arguments = $Fields}
    if ($Reject) {
        if (!$reply.isError) { throw "Expected $Name to reject the request" }
        return
    }
    if ($reply.isError) { throw "$Name failed. $($reply.content[0].text)" }
    if ($Name -eq 'viewport_capture') { return $reply.content[0] }
    return $reply.structuredContent
}

function Open-TestProject([string]$Name) {
    $folder = Join-Path $work $Name
    $create = Start-TestProcess $Bridge @('--create-project', $folder, '3d') -Stdio
    if (!$create.WaitForExit(30000)) { throw 'Project creation timed out' }
    if ($create.ExitCode) { throw "Project creation failed. $($create.StandardOutput.ReadToEnd())" }
    $file = (Get-ChildItem -LiteralPath $folder -Filter '*.cgproject' -File | Select-Object -First 1).FullName
    $editor = Start-TestProcess $Studio @($file)
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($editor.HasExited) { throw "Studio exited with $($editor.ExitCode)" }
        Start-Sleep -Milliseconds 200
        $sessions = (Invoke-StudioTool 'session_list').sessions
        $match = @($sessions | Where-Object { $_.projectRoot -eq $folder })
        if ($match.Count -eq 1) { return $match[0].sessionId }
    } while ($timer.Elapsed.TotalSeconds -lt 45)
    throw "Studio session not found. Check MCP preferences. Test folder $folder"
}

try {
    $client = Start-TestProcess $Server @('--mcp') -Stdio
    $hello = Invoke-McpRequest 'initialize' @{protocolVersion='2025-06-18'; capabilities=@{}; clientInfo=@{name='StudioChecks';version='1'}}
    if ($null -eq $hello.capabilities.tools) { throw 'Server did not advertise tools' }
    Invoke-McpRequest 'notifications/initialized' @{} -Notification
    $tools = (Invoke-McpRequest 'tools/list' @{}).tools
    if ($tools.Count -lt 22 -or $tools.name -notcontains 'viewport_capture') { throw 'Incomplete tool catalog' }
    $first = Open-TestProject 'First'
    $second = Open-TestProject 'Second'
    Invoke-StudioTool 'scene_get' @{} -Reject
    Invoke-StudioTool 'scene_get' @{sessionId=-5} -Reject
    $before = Invoke-StudioTool 'session_info' @{sessionId=$first}
    $other = Invoke-StudioTool 'session_info' @{sessionId=$second}
    $state = Invoke-StudioTool 'object_create' @{sessionId=$first;shape='cube';name='试验方块'}
    if (!$state.dirty -or $state.count -ne $before.count + 1) { throw 'Creation failed' }
    $target = @{sessionId=$first;id=$state.selected}
    $null = Invoke-StudioTool 'object_transform' ($target + @{position=@(1,2,3)})
    $node = Invoke-StudioTool 'object_get' $target
    if ($node.name -ne '试验方块' -or $node.position[1] -ne 2) { throw 'Inspector mismatch' }
    Invoke-StudioTool 'object_transform' ($target + @{position=@(1,2)}) -Reject
    Invoke-StudioTool 'asset_apply' @{sessionId=$first;path='Assets/../other.obj'} -Reject
    $null = Invoke-StudioTool 'history_undo' @{sessionId=$first}
    if ((Invoke-StudioTool 'object_get' $target).position[1] -eq 2) { throw 'Undo failed' }
    $null = Invoke-StudioTool 'history_redo' @{sessionId=$first}
    $null = Invoke-StudioTool 'object_select' ($target + @{focus=$true})
    $frame = Invoke-StudioTool 'viewport_capture' @{sessionId=$first}
    if ($frame.mimeType -ne 'image/png' -or !$frame.data.StartsWith('iVBORw0KGgo')) { throw 'Expected a PNG viewport image' }
    [IO.File]::WriteAllBytes("$work\viewport.png", [Convert]::FromBase64String($frame.data))
    $saved = Invoke-StudioTool 'scene_save' @{sessionId=$first}
    if ($saved.dirty -or !(Test-Path -LiteralPath $saved.path)) { throw 'Save failed' }
    foreach ($action in 'play','pause','step','resume','stop') {
        $mode = Invoke-StudioTool 'play_control' @{sessionId=$first;action=$action}
        if ($mode.playing -ne ($action -ne 'stop')) { throw "Unexpected mode after $action" }
        if ($action -eq 'play') { Invoke-StudioTool 'object_delete' $target -Reject }
    }
    $unchanged = Invoke-StudioTool 'session_info' @{sessionId=$second}
    if ($unchanged.count -ne $other.count -or $unchanged.dirty) { throw 'Second editor changed' }
    $client.StandardInput.Close()
    if (!$client.WaitForExit(10000) -or $client.ExitCode) { throw 'stdio server did not exit cleanly' }
    Write-Host "PASS MCP $($hello.protocolVersion), $($tools.Count) tools, two Studio windows, editing, undo, viewport, save and play. $work"
}
finally {
    foreach ($process in $instances) {
        if (!$process.HasExited) { $process.Kill($true); $null = $process.WaitForExit(10000) }
        $process.Dispose()
    }
}
