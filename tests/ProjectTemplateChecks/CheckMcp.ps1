#Requires -Version 7.2
# Windows desktop integration. All mutations are addressed to a unique scratch project.
param(
    [string]$Studio = "$PSScriptRoot\..\..\src\CuiGuang.StudioRust\target\release\cuiguang-studio.exe",
    [string]$Bridge = "$PSScriptRoot\..\..\src\CuiGuang.StudioBridge\bin\Release\net10.0-windows\CuiGuang.StudioBridge.exe",
    [string]$Server = $Studio,
    [switch]$CheckSpineProject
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
    if ($Name -in 'viewport_capture','rig2d_capture') { return $reply.content[0] }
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
    foreach ($name in 'rig2d_create','rig2d_update','rig2d_get','rig2d_pose','rig2d_capture','rig2d_recognize','rig2d_from_image',
        'rig2d_bind','rig2d_weight','rig2d_weights','rig2d_ik','rig2d_animate','rig2d_spine_import','rig2d_spine_export') {
        if ($tools.name -notcontains $name) { throw "Missing $name" }
    }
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
    $rig = @{sessionId=$first;path='Assets/星灯.cgrig2d'}
    $demo = Invoke-StudioTool 'rig2d_create' $rig
    if ($demo.clips.name -notcontains '挥手') { throw 'Expected a sample rig with a wave clip' }
    $edit = $rig + @{ifVersion=$demo.version;clip=@{name='点头';duration=1;keys=@(
        @{bone='head';time=0;curve='smooth'}, @{bone='head';time=0.5;rotation=-14;curve='smooth'}
    )}}
    $animated = Invoke-StudioTool 'rig2d_update' $edit
    Invoke-StudioTool 'rig2d_update' $edit -Reject
    $savedRig = Invoke-StudioTool 'rig2d_get' $rig
    if ($savedRig.version -ne $animated.version -or $savedRig.rig.clips.name -notcontains '点头') { throw 'Rig write failed' }
    $pose = $rig + @{clip='点头';time=0.5}
    $sample = Invoke-StudioTool 'rig2d_pose' $pose
    if ($sample.bones.name -notcontains 'head') { throw 'Expected a sampled head bone' }
    $png = Invoke-StudioTool 'rig2d_capture' ($pose + @{showBones=$true})
    if ($png.mimeType -ne 'image/png' -or !$png.data.StartsWith('iVBORw0KGgo')) { throw 'Expected a PNG rig image' }
    [IO.File]::WriteAllBytes("$work\rig2d.png", [Convert]::FromBase64String($png.data))
    # Treat the rendered character as a flat PNG. No bone data is passed into recognition.
    $art = Invoke-StudioTool 'rig2d_capture' ($rig + @{setup=$true})
    $photo = @{sessionId=$first;image='Assets/立绘.png';background='remove'}
    [IO.File]::WriteAllBytes((Join-Path $before.projectRoot $photo.image), [Convert]::FromBase64String($art.data))
    $recognize = Invoke-McpRequest 'tools/call' @{name='rig2d_recognize';arguments=$photo}
    if ($recognize.isError) { throw $recognize.content[0].text }
    $analysis = $recognize.structuredContent
    $overlay = $recognize.content | Where-Object type -eq 'image'
    if (!$analysis.imageVersion -or !$analysis.method -or !$analysis.joints.'wrist.L' -or !$analysis.previewWidth -or !$analysis.previewHeight -or
        !$overlay.data -or $overlay.mimeType -ne 'image/png' -or $analysis.png) { throw 'Missing joint report or preview' }
    [IO.File]::WriteAllBytes("$work\portrait-joints.png", [Convert]::FromBase64String($overlay.data))
    # This stylized demo has an oversized head, an antenna and a long scarf. Use
    # hand-checked landmarks from the overlay and keep the detected knees and ankles.
    $points = @{
        head=@(433,267); neck=@(432,373); pelvis=@(431,501)
        'shoulder.L'=@(507,424); 'elbow.L'=@(522,470); 'wrist.L'=@(538,526); 'hand.L'=@(549,561)
        'shoulder.R'=@(358,424); 'elbow.R'=@(341,470); 'wrist.R'=@(329,526); 'hand.R'=@(318,561)
        'hip.L'=@(477,513); 'foot.L'=@(520,667); 'hip.R'=@(390,513); 'foot.R'=@(367,667)
    }
    $correction = $photo + @{ifImageVersion=$analysis.imageVersion;joints=$points}
    $adjusted = Invoke-McpRequest 'tools/call' @{name='rig2d_recognize';arguments=$correction}
    if ($adjusted.structuredContent.joints.head[1] -ne $points.head[1]) { throw 'Expected a corrected joint' }
    $marked = $adjusted.content | Where-Object type -eq 'image'
    [IO.File]::WriteAllBytes("$work\portrait-adjusted.png", [Convert]::FromBase64String($marked.data))
    $portrait = @{sessionId=$first;path='Assets/立绘角色.cgrig2d'}
    Invoke-StudioTool 'rig2d_from_image' ($photo + @{path=$portrait.path;ifImageVersion='stale'}) -Reject
    $generate = $correction + @{path=$portrait.path;fill=$true}
    $character = Invoke-StudioTool 'rig2d_from_image' $generate
    Invoke-StudioTool 'rig2d_from_image' $generate -Reject
    if ($character.joints.head[1] -ne $points.head[1] -or !$character.meshes.Count -or !$character.ik.Count -or
        $character.clips.Count -lt 2 -or $character.textures.Count -lt 2) { throw 'Incomplete native portrait' }
    if ((Invoke-StudioTool 'rig2d_get' ($portrait + @{summary=$true})).version -ne $character.version) { throw 'Portrait revision mismatch' }
    $still = Invoke-StudioTool 'rig2d_capture' ($portrait + @{clip='挥手';time=0.8})
    [IO.File]::WriteAllBytes("$work\portrait-result.png", [Convert]::FromBase64String($still.data))
    $scarf = $rig + @{slot='scarf.ribbon'}
    $bound = Invoke-StudioTool 'rig2d_bind' ($scarf + @{ifVersion=$animated.version;prefix='cloth';count=3;columns=8;rows=4})
    if ($bound.generatedBones.Count -ne 3) { throw 'Expected a three-bone chain' }
    $page = Invoke-StudioTool 'rig2d_weights' ($scarf + @{limit=1})
    $v = $page.vertices[0]
    if ($v.weights.Count -lt 2 -or $page.total -ne 45) { throw 'Expected multi-bone skinning' }
    $stroke = @{bone=$bound.generatedBones[2];x=$v.x;y=$v.y;radius=4;strength=1}
    $painted = Invoke-StudioTool 'rig2d_weight' ($scarf + @{ifVersion=$bound.version;strokes=@($stroke)})
    if ($painted.painted[0] -lt 1) { throw 'Expected a painted vertex' }
    $check = Invoke-StudioTool 'rig2d_weights' ($scarf + @{limit=1})
    if ($check.vertices[0].weights[0].weight -ne 1) { throw 'Expected a full-weight stroke' }
    $ik = Invoke-StudioTool 'rig2d_ik' ($rig + @{ifVersion=$painted.version;action='add';tip=$bound.generatedBones[2]})
    $motion = Invoke-StudioTool 'rig2d_animate' ($rig + @{ifVersion=$ik.version;name='飘动';preset='bounce';bones=@($ik.ik[-1].target);amplitude=5})
    if ($motion.clips.name -notcontains '飘动') { throw 'Missing auto-animation' }
    $spine = 'Assets/星灯.json'
    $null = Invoke-StudioTool 'rig2d_spine_export' ($rig + @{ifVersion=$motion.version;spine=$spine})
    $import = Invoke-StudioTool 'rig2d_spine_import' @{sessionId=$first;path='Assets/交换.cgrig2d';spine=$spine}
    if (!$import.ik.Count -or !$import.meshes.Count -or $import.clips.name -notcontains '飘动') { throw 'Spine interchange failed' }
    if ($CheckSpineProject) {
        $native = 'Assets/原生工程.spine'
        $null = Invoke-StudioTool 'rig2d_spine_export' ($rig + @{ifVersion=$motion.version;spine=$native})
        $project = Invoke-StudioTool 'rig2d_spine_import' @{sessionId=$first;path='Assets/工程回读.cgrig2d';spine=$native}
        if (!$project.ik.Count -or !$project.meshes.Count -or $project.clips.name -notcontains '飘动') { throw 'Spine project loopback failed' }
    }
    $actor = Invoke-StudioTool 'object_create' @{sessionId=$first;shape='empty';name='星灯'}
    $null = Invoke-StudioTool 'asset_apply' ($rig + @{id=$actor.selected})
    $actorTarget = @{sessionId=$first;id=$actor.selected}
    $skeleton = (Invoke-StudioTool 'object_get' $actorTarget).components | Where-Object type -eq 'Skeleton2DComponent'
    if ($null -eq $skeleton) { throw 'Expected a Skeleton2DComponent' }
    $null = Invoke-StudioTool 'component_set' ($actorTarget + @{index=$skeleton.index;name='Clip';value='点头'})
    $null = Invoke-StudioTool 'object_select' ($actorTarget + @{focus=$true})
    $scenePng = Invoke-StudioTool 'viewport_capture' @{sessionId=$first}
    [IO.File]::WriteAllBytes("$work\rig2d-scene.png", [Convert]::FromBase64String($scenePng.data))
    Invoke-StudioTool 'rig2d_get' @{sessionId=$second;path=$rig.path} -Reject
    $saved = Invoke-StudioTool 'scene_save' @{sessionId=$first}
    if ($saved.dirty -or !(Test-Path -LiteralPath $saved.path)) { throw 'Save failed' }
    foreach ($action in 'play','pause','step','resume','stop') {
        $mode = Invoke-StudioTool 'play_control' @{sessionId=$first;action=$action}
        if ($mode.playing -ne ($action -ne 'stop')) { throw "Unexpected mode after $action" }
        if ($action -eq 'play') {
            Invoke-StudioTool 'object_delete' $target -Reject
            Invoke-StudioTool 'rig2d_bind' ($scarf + @{ifVersion=$motion.version}) -Reject
            Invoke-StudioTool 'rig2d_from_image' ($photo + @{path='Assets/播放中.cgrig2d'}) -Reject
            $null = Invoke-StudioTool 'rig2d_weights' ($scarf + @{limit=1})
        }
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
