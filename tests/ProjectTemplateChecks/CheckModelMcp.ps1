#Requires -Version 7.2
# Windows desktop integration. The scratch project and captured PNG are kept for inspection.
param(
    [string]$Studio = "$PSScriptRoot\..\..\src\CuiGuang.StudioRust\target\release\cuiguang-studio.exe",
    [string]$Bridge = "$PSScriptRoot\..\..\src\CuiGuang.StudioBridge\bin\Release\net10.0-windows\CuiGuang.StudioBridge.exe",
    [string]$Server = $Studio,
    [switch]$Blender
)
$ErrorActionPreference = 'Stop'
$Studio = (Resolve-Path -LiteralPath $Studio).Path
$Bridge = (Resolve-Path -LiteralPath $Bridge).Path
$Server = (Resolve-Path -LiteralPath $Server).Path
$work = (New-Item -ItemType Directory -Path "$PSScriptRoot\..\..\work\model-mcp-$([Guid]::NewGuid().ToString('N'))").FullName
$project = Join-Path $work 'ModelProject'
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
    $message = @{jsonrpc='2.0'; method=$Method; params=$Parameters}
    if (!$Notification) { $message.id = ++$script:sequence }
    $client.StandardInput.WriteLine(($message | ConvertTo-Json -Depth 12 -Compress))
    $client.StandardInput.Flush()
    if ($Notification) { return }
    do {
        $line = $client.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(225)).GetAwaiter().GetResult()
        if (!$line) { throw "MCP closed while waiting for $Method" }
        $reply = ConvertFrom-Json -InputObject $line -Depth 60
        if ($reply.error) { throw "RPC error $line" }
    } while ($reply.id -ne $message.id)
    return $reply.result
}

function Invoke-StudioTool([string]$Name, [hashtable]$Fields = @{}, [switch]$Reject) {
    $reply = Invoke-McpRequest 'tools/call' @{name=$Name; arguments=$Fields}
    if ($Reject) {
        if (!$reply.isError) { throw "Expected $Name to reject $($Fields | ConvertTo-Json -Compress)" }
        return
    }
    if ($reply.isError) { throw "$Name failed. $($reply.content[0].text)" }
    if ($Name -eq 'model_capture') { return $reply.content[0] }
    return $reply.structuredContent
}

function Open-TestProject {
    $create = Start-TestProcess $Bridge @('--create-project', $project, '3d') -Stdio
    if (!$create.WaitForExit(30000)) { throw 'Project creation timed out' }
    if ($create.ExitCode) { throw "Project creation failed. $($create.StandardOutput.ReadToEnd())" }
    $null = [IO.Directory]::CreateDirectory("$project\Assets\Models")
    $file = (Get-ChildItem -LiteralPath $project -Filter '*.cgproject' -File | Select-Object -First 1).FullName
    $editor = Start-TestProcess $Studio @($file)
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($editor.HasExited) { throw "Studio exited with $($editor.ExitCode)" }
        Start-Sleep -Milliseconds 200
        $sessions = (Invoke-StudioTool 'session_list').sessions
        $match = @($sessions | Where-Object { $_.projectRoot -eq $project })
        if ($match.Count -eq 1) { return @{sessionId=$match[0].sessionId} }
    } while ($timer.Elapsed.TotalSeconds -lt 60)
    throw "Studio session not found. Check MCP preferences. Test folder $project"
}

function Open-TestModel([string]$Tool, [string]$Path, [string]$Template) {
    $source = if ($Template) { @{template=$Template} } else { @{path=$Path} }
    $opened = Invoke-StudioTool $Tool ($scene + $source)
    if ($opened.modelId -le 0) { throw "$Tool did not return a modelId" }
    $target = @{modelId=$opened.modelId}
    $state = Invoke-StudioTool 'model_get' $target
    if ($state.projectRoot -ne $project -or $state.modelId -ne $opened.modelId -or
        ($state.path -replace '\\','/') -ne $Path) { throw "$Tool returned the wrong workbench" }
    # Pin the process handle after matching our unique project. Never close a window from model_list.
    $process = [Diagnostics.Process]::GetProcessById($opened.modelId)
    $null = $process.Handle
    if ($process.StartTime -lt $client.StartTime -or $process.Id -eq $scene.sessionId) {
        $process.Dispose()
        throw 'Unexpected model process'
    }
    $instances.Add($process)
    return $target
}

function Assert-Fbx([string]$Path) {
    $data = [IO.File]::ReadAllBytes((Join-Path $project $Path))
    if ($data.Length -lt 128 -or [Text.Encoding]::ASCII.GetString($data,0,18) -ne 'Kaydara FBX Binary') {
        throw "Expected a binary FBX at $Path"
    }
}

# Find a workbench launched outside model_create/model_open. Build an animated
# four-blade rotor using only public tools, including bone and weight edits.
function Test-ManualWorkbench {
    $window = Start-TestProcess $Bridge @('--model-studio', $project) -Stdio
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        Start-Sleep -Milliseconds 150
        $entry = (Invoke-StudioTool 'model_list').models | Where-Object modelId -EQ $window.Id
        if ($window.HasExited -or $clock.Elapsed.TotalSeconds -gt 40) { throw 'Manual workbench not registered' }
    } while (!$entry)
    if ($entry.projectRoot -ne $project) { throw 'Incorrect project for manual workbench' }
    $target = @{modelId=$window.Id}
    function Invoke-RotorTool([string]$Tool, [hashtable]$Arguments) {
        Invoke-StudioTool $Tool ($target + $Arguments)
    }
    function Add-RotorPart([string]$Shape, [array]$Position, [array]$Scale, [array]$Degrees) {
        $selected = Invoke-RotorTool 'model_primitive' @{shape=$Shape; center=$Position; size=1}
        $null = Invoke-RotorTool 'model_transform' @{scale=$Scale; rotation=$Degrees; ifVersion=$selected.version}
        return $selected.selection.face
    }
    $null = Invoke-RotorTool 'model_select' @{mode='all'}
    $null = Invoke-RotorTool 'model_transform' @{scale=@(0.68,0.08,0.53); position=@(0,-1.4,0)}
    $null = Add-RotorPart 'cylinder' @(0,-1.22,0) @(0.92,0.2,0.92) @(0,0,0)
    $null = Add-RotorPart 'cylinder' @(0,-0.32,0) @(0.28,1.75,0.28) @(0,0,0)
    $null = Add-RotorPart 'cylinder' @(0,0.5,0) @(0.52,0.69,0.52) @(90,0,0)
    $hub = Add-RotorPart 'cylinder' @(0,0.5,0.44) @(0.4,0.26,0.4) @(90,0,0)
    $tip = Add-RotorPart 'sphere' @(0,0.5,0.57) @(0.24,0.24,0.16) @(0,0,0)
    $moving = @($hub,$tip)
    foreach ($angle in 0,90,180,270) {
        $t = $angle * [Math]::PI / 180
        $center = @((-0.71 * [Math]::Sin($t)),(0.5 + 0.71 * [Math]::Cos($t)),0.43)
        $moving += Add-RotorPart 'cube' $center @(0.21,1.14,0.08) @(0,0,$angle)
    }
    $deleted = Invoke-RotorTool 'model_delete' @{}
    $restored = Invoke-RotorTool 'model_undo' @{}
    if ($restored.faces -ne $deleted.faces + 12) { throw 'Delete or restore part failed' }
    $null = Invoke-RotorTool 'model_bone_add' @{parent=-1; name='底座'; head=@(0,-1.4,0); tail=@(0,0.5,0)}
    $null = Invoke-RotorTool 'model_bone_add' @{parent=0; head=@(0,0.5,0.43); tail=@(0,1.7,0.43)}
    $null = Invoke-RotorTool 'model_bone_edit' @{bone=1; name='叶轮'}
    $null = Invoke-RotorTool 'model_bind' @{mode='rigid'; bone=0}
    $vertices = Invoke-RotorTool 'model_geometry' @{kind='vertices';limit=1}
    $p = $vertices.items[0].position
    $null = Invoke-RotorTool 'model_weight' @{bone=1; center=$p; radius=0.1; strength=0.4}
    $painted = Invoke-RotorTool 'model_geometry' @{kind='vertices';limit=1}
    if ($painted.items[0].weights[0] -eq $vertices.items[0].weights[0]) { throw 'Weight painting failed' }
    $null = Invoke-RotorTool 'model_undo' @{}
    foreach ($face in $moving) { $null = Invoke-RotorTool 'model_bind' @{mode='part';bone=1;face=$face} }
    foreach ($n in 0,1,2,3,4) {
        $null = Invoke-RotorTool 'model_keyframe' @{action='set';frame=(12*$n);bone=1;rotation=@(0,0,(90*$n))}
    }
    $keys = Invoke-RotorTool 'model_geometry' @{kind='keys';bone=1;offset=1;limit=2}
    if ($keys.total -ne 5 -or $keys.items.Count -ne 2 -or $keys.items[0].frame -ne 12) { throw 'Key pagination failed' }
    $null = Invoke-RotorTool 'model_animation' @{action='play';frame=0}
    $null = Invoke-RotorTool 'model_animation' @{action='pause'}
    $null = Invoke-RotorTool 'model_animation' @{action='seek';frame=5}
    $bones = Invoke-RotorTool 'model_geometry' @{kind='bones'}
    if ($bones.items[1].name -ne '叶轮' -or $bones.items[1].rotationXYZW[2] -lt 0.1) { throw 'Bone interpolation failed' }
    $null = Invoke-RotorTool 'model_view' @{mode='pose';fit=$true;yaw=23;pitch=14;bone=1}
    $capture = Invoke-RotorTool 'model_capture' @{}
    [IO.File]::WriteAllBytes("$work\rotor.png", [Convert]::FromBase64String($capture.data))
    $null = Invoke-RotorTool 'model_save' @{path='Assets/Models/叶轮.glb'}
    Write-Host 'PASS Manual workbench, part transforms, skin weights, geometry pages and animated rotor'
}

try {
    $client = Start-TestProcess $Server @('--mcp') -Stdio
    $hello = Invoke-McpRequest 'initialize' @{protocolVersion='2025-06-18'; capabilities=@{}; clientInfo=@{name='ModelChecks';version='1'}}
    if ($null -eq $hello.capabilities.tools) { throw 'Server did not advertise tools' }
    Invoke-McpRequest 'notifications/initialized' @{} -Notification
    $tools = (Invoke-McpRequest 'tools/list' @{}).tools
    foreach ($tool in 'model_list','model_create','model_open','model_get','model_primitive','model_select',
        'model_extrude','model_undo','model_redo','model_subdivide','model_sculpt','model_bind','model_keyframe',
        'model_animation','model_capture','model_save','model_export','asset_apply',
        'model_material','model_round_box','model_copy_part') {
        if ($tools.name -notcontains $tool) { throw "Missing MCP tool $tool" }
    }

    $scene = Open-TestProject
    $before = Invoke-StudioTool 'session_info' $scene
    $fbx = 'Assets/Models/机械零件.fbx'
    $glb = 'Assets/Models/测试.glb'
    $obj = 'Assets/Models/测试.obj'
    Invoke-StudioTool 'model_create' ($scene + @{path='Assets/../越界.fbx'}) -Reject
    $first = Open-TestModel 'model_create' $fbx
    Assert-Fbx $fbx
    $starter = (Get-FileHash -LiteralPath "$project\$fbx").Hash
    Invoke-StudioTool 'model_create' ($scene + @{path=$fbx}) -Reject
    if ((Get-FileHash -LiteralPath "$project\$fbx").Hash -ne $starter) { throw 'Duplicate creation replaced the FBX' }
    Copy-Item -LiteralPath "$project\$fbx" -Destination "$work\outside.fbx"
    Invoke-StudioTool 'model_open' ($scene + @{path="$work\outside.fbx"}) -Reject
    Invoke-StudioTool 'model_save' ($first + @{path='Assets/../越界.glb'}) -Reject
    Invoke-StudioTool 'model_export' ($first + @{path="$work\outside.obj"}) -Reject
    if ([IO.File]::Exists("$project\越界.fbx") -or [IO.File]::Exists("$project\越界.glb") -or
        [IO.File]::Exists("$work\outside.obj")) { throw 'Unexpected write outside Assets' }

    $initial = Invoke-StudioTool 'model_get' $first
    if ($initial.dirty -or $initial.vertices -le 0 -or $initial.faces -le 0) { throw 'Expected a clean starter mesh' }
    $sphere = @{shape='sphere'; center=@(3,0,0); size=2}
    $null = Invoke-StudioTool 'model_primitive' ($first + $sphere)
    $added = Invoke-StudioTool 'model_get' $first
    if (!$added.dirty -or $added.faces -le $initial.faces -or $added.vertices -le $initial.vertices) { throw 'Sphere was not added' }
    if ($null -ne $initial.version) {
        Invoke-StudioTool 'model_primitive' ($first + $sphere + @{ifVersion=$initial.version}) -Reject
    }
    $null = Invoke-StudioTool 'model_select' ($first + @{mode='face'; index=0})
    $null = Invoke-StudioTool 'model_extrude' ($first + @{distance=0.2})
    $extruded = Invoke-StudioTool 'model_get' $first
    if ($extruded.faces -le $added.faces -or $extruded.vertices -le $added.vertices) { throw 'Extrude failed' }
    $null = Invoke-StudioTool 'model_undo' $first
    $undo = Invoke-StudioTool 'model_get' $first
    if ($undo.faces -ne $added.faces -or $undo.vertices -ne $added.vertices) { throw 'Undo failed' }
    $null = Invoke-StudioTool 'model_redo' $first
    if ((Invoke-StudioTool 'model_get' $first).faces -ne $extruded.faces) { throw 'Redo failed' }
    $null = Invoke-StudioTool 'model_subdivide' $first
    $subdivided = Invoke-StudioTool 'model_get' $first
    if ($subdivided.faces -ne 4 * $extruded.faces) { throw 'Subdivision failed' }
    $reference = 'Assets/Models/雕刻前.obj'
    $null = Invoke-StudioTool 'model_export' ($first + @{path=$reference})
    $null = Invoke-StudioTool 'model_sculpt' ($first + @{brush='inflate'; center=@(3,0,0); radius=2.5; strength=0.25})
    $null = Invoke-StudioTool 'model_bind' ($first + @{mode='quick'})
    $null = Invoke-StudioTool 'model_keyframe' ($first + @{action='set'; frame=0; bone=1; rotation=@(0,0,0)})
    $null = Invoke-StudioTool 'model_keyframe' ($first + @{action='set'; frame=24; bone=1; rotation=@(0,0,45)})
    $null = Invoke-StudioTool 'model_animation' ($first + @{action='seek'; frame=12})
    $animated = Invoke-StudioTool 'model_get' $first
    if ($animated.bones -ne 2 -or $animated.keys -ne 2 -or !$animated.dirty) { throw 'Expected a rig with two keyed poses' }
    if ($null -ne $animated.frame -and $animated.frame -ne 12) { throw 'Animation seek failed' }
    $image = Invoke-StudioTool 'model_capture' $first
    if ($image.mimeType -ne 'image/png' -or !$image.data.StartsWith('iVBORw0KGgo')) { throw 'Expected a PNG workbench image' }
    [IO.File]::WriteAllBytes("$work\model.png", [Convert]::FromBase64String($image.data))

    if ($Blender) {
        $null = Invoke-StudioTool 'model_save' $first
        Assert-Fbx $fbx
        if ((Get-FileHash -LiteralPath "$project\$fbx").Hash -eq $starter -or (Invoke-StudioTool 'model_get' $first).dirty) {
            throw 'FBX save did not commit the edited mesh'
        }
        $copy = 'Assets/Models/导出.fbx'
        $null = Invoke-StudioTool 'model_export' ($first + @{path=$copy})
        Assert-Fbx $copy
    }
    $null = Invoke-StudioTool 'model_save' ($first + @{path=$glb})
    $saved = Invoke-StudioTool 'model_get' $first
    if ($saved.dirty -or ($saved.path -replace '\\','/') -ne $glb) { throw 'GLB save failed' }
    $glbHash = (Get-FileHash -LiteralPath "$project\$glb").Hash
    $bytes = [IO.File]::ReadAllBytes("$project\$glb")
    if ([Text.Encoding]::ASCII.GetString($bytes,0,4) -ne 'glTF') { throw 'Missing GLB signature' }
    $data = ConvertFrom-Json -InputObject ([Text.Encoding]::UTF8.GetString($bytes,20,[BitConverter]::ToInt32($bytes,12))) -Depth 60
    if ($data.skins[0].joints.Count -ne 2 -or !$data.animations[0].channels.Count) { throw 'GLB lost the rig or animation' }
    $null = Invoke-StudioTool 'model_export' ($first + @{path=$obj})
    $objHash = (Get-FileHash -LiteralPath "$project\$obj").Hash
    if ($objHash -eq (Get-FileHash -LiteralPath "$project\$reference").Hash -or
        @(Select-String -LiteralPath "$project\$obj" -Pattern '^f ').Count -ne $subdivided.faces) { throw 'Sculpt or OBJ export failed' }
    Invoke-StudioTool 'model_export' ($first + @{path=$obj}) -Reject
    if ((Get-FileHash -LiteralPath "$project\$obj").Hash -ne $objHash) { throw 'Repeated export replaced the OBJ' }

    $after = Invoke-StudioTool 'session_info' $scene
    if ($after.count -ne $before.count -or $after.dirty -ne $before.dirty) { throw 'Workbench changed the scene' }
    $placed = Invoke-StudioTool 'asset_apply' ($scene + @{path=$glb})
    if (!$placed.dirty -or $placed.count -ne $before.count + 1) { throw 'GLB was not placed in the scene' }
    $null = Invoke-StudioTool 'scene_save' $scene
    $second = Open-TestModel 'model_open' $glb
    $models = (Invoke-StudioTool 'model_list').models
    if ($first.modelId -eq $second.modelId -or $models.modelId -notcontains $first.modelId -or
        $models.modelId -notcontains $second.modelId) { throw 'Expected two distinct model windows' }
    Invoke-StudioTool 'model_get' @{} -Reject
    Invoke-StudioTool 'model_get' @{modelId=-1} -Reject
    $loaded = Invoke-StudioTool 'model_get' $second
    if ($loaded.dirty -or $loaded.faces -ne $saved.faces -or $loaded.bones -ne 2 -or $loaded.keys -ne 2) {
        throw 'Reopened GLB differs from the saved mesh or animation'
    }
    $null = Invoke-StudioTool 'model_primitive' ($second + $sphere)
    $changed = Invoke-StudioTool 'model_get' $second
    $unchanged = Invoke-StudioTool 'model_get' $first
    if (!$changed.dirty -or $changed.faces -le $loaded.faces -or $unchanged.dirty -or $unchanged.faces -ne $saved.faces) {
        throw 'The second edit was not isolated to its target'
    }
    Invoke-StudioTool 'model_save' $second -Reject
    Invoke-StudioTool 'model_save' ($second + @{path=$glb}) -Reject
    if ((Get-FileHash -LiteralPath "$project\$glb").Hash -ne $glbHash) { throw 'Imported GLB was overwritten' }
    $null = Invoke-StudioTool 'model_undo' $second
    Invoke-StudioTool 'model_create' ($scene + @{template='robot'; empty=$true}) -Reject
    $robot = Open-TestModel 'model_create' -Template 'robot'
    $lit = Invoke-StudioTool 'model_view' ($robot + @{mode='material';shading='lit';shadows=$true;exposure=-0.2;fit=$true})
    $preview = Invoke-StudioTool 'model_capture' $robot
    $current = Invoke-StudioTool 'model_get' $robot
    if ($lit.camera.exposure -ne -0.2 -or $current.camera.shading -ne 'lit' -or !$current.camera.pipeline -or !$preview.data) {
        throw 'Engine material preview or capture failed'
    }
    $parts = Invoke-StudioTool 'model_geometry' ($robot + @{kind='parts'; limit=4})
    $surfaces = Invoke-StudioTool 'model_geometry' ($robot + @{kind='materials'})
    if ($parts.total -lt 50 -or $surfaces.total -lt 8 -or !$surfaces.items[0].albedo) {
        throw 'Missing robot parts or paint texture'
    }
    $null = Invoke-StudioTool 'model_material' ($robot + @{action='add'; name='紫铜'; color='#B56A50'; metallic=0.8})
    $null = Invoke-StudioTool 'model_material' ($robot + @{action='assign'; mode='part'; face=$parts.items[0].face; slot=$surfaces.total})
    $head = Invoke-StudioTool 'model_geometry' ($robot + @{kind='parts'; limit=1})
    if ($head.items[0].slots[0] -ne $surfaces.total) { throw 'Material not assigned to head' }
    $null = Invoke-StudioTool 'model_save' ($robot + @{path='Assets/Models/修理工.glb'})
    Write-Host "PASS Robot template, $($parts.total) editable parts, material assignment and GLB"
    Test-ManualWorkbench
    $client.StandardInput.Close()
    if (!$client.WaitForExit(10000) -or $client.ExitCode) { throw 'stdio server did not exit cleanly' }
    Write-Host "PASS Model MCP $($hello.protocolVersion), two workbenches, mesh, rig, keys, PNG, GLB, OBJ, scene placement. Blender=$Blender. $work"
}
finally {
    # Reverse launch order. Every process was started here or tied to a verified workbench in this project.
    for ($i = $instances.Count - 1; $i -ge 0; $i--) {
        $process = $instances[$i]
        try {
            if (!$process.HasExited) { $process.Kill($true); $null = $process.WaitForExit(10000) }
        }
        catch [InvalidOperationException] { } # A child may already be exiting with its parent.
        finally { $process.Dispose() }
    }
}
