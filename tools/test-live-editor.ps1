param(
    [string] $Configuration = 'Release',
    [string] $Artifacts
)
# Exercise a real WPF document from independent CLI processes. Run after building both projects.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$repo = Split-Path -Parent $PSScriptRoot
$shell = Join-Path $repo "src/AIRoom.Shell/bin/$Configuration/net10.0-windows/airoom.exe"
$cli = Join-Path $repo "src/AIRoom.Edit/bin/$Configuration/net10.0/airoom-edit.exe"
if (!(Test-Path $shell) -or !(Test-Path $cli)) { throw 'Build AIRoom.Shell and AIRoom.Edit before running this test.' }
$root = [IO.Directory]::CreateTempSubdirectory('airoom-live-').FullName
$project = Join-Path $root 'test project'
$script:editor = $null
$script:revision = $null
$utf8 = [Text.UTF8Encoding]::new($false)

function Assert-EditorResult([bool] $Value, [string] $Label) {
    if (!$Value) { throw "Editor check failed at $Label" }
}
function Invoke-EditorCommand([string] $Action, [hashtable] $Body = @{}, [string] $Expect = '') {
    $inputPath = Join-Path $root 'request.json'
    [IO.File]::WriteAllText($inputPath, ($Body | ConvertTo-Json -Depth 30 -Compress), $utf8)
    $argsList = @('live', '--project', $project, $Action, '--request', $inputPath)
    if ($Action -in @('apply', 'undo', 'redo', 'save', 'close', 'import', 'model', 'export') -and !$Body.ContainsKey('revision')) {
        $argsList += @('--revision', $script:revision)
    }
    $json = & $cli @argsList
    $code = $LASTEXITCODE
    $response = $json | ConvertFrom-Json
    if ($Expect) {
        Assert-EditorResult ($code -eq 1 -and $response.error -eq $Expect) "$Action expected $Expect, got $json"
    } elseif ($code -ne 0 -or !$response.ok) {
        throw "$Action failed ($code) $json"
    }
    if ($response.revision) { $script:revision = $response.revision }
    return $response
}
function Start-TestEditor {
    $config = Join-Path $root 'session'
    $script:editor = Start-Process -FilePath $shell -WindowStyle Hidden -PassThru -ArgumentList @(
        '--ai-project', ('"' + $project + '"'), '--offscreen', '--data-dir', ('"' + $config + '"')
    )
    for ($attempt = 0; $attempt -lt 6; $attempt++) {
        if ($script:editor.HasExited) { throw "WPF closed on startup ($($script:editor.ExitCode))" }
        $reply = & $cli live --project $project inspect | ConvertFrom-Json
        if ($reply.ok) { $script:revision = $reply.revision; return $reply }
        if ($reply.error -ne 'editor_offline') { throw $reply.message }
    }
    throw 'Editor pipe did not become ready'
}
function Stop-TestEditor {
    $null = Invoke-EditorCommand close
    Assert-EditorResult ($script:editor.WaitForExit(8000)) 'editor shutdown'
    Assert-EditorResult ($script:editor.ExitCode -eq 0) 'editor exit code'
    $script:editor.Dispose()
    $script:editor = $null
}
try {
    Copy-Item -LiteralPath (Join-Path $repo 'samples/projects/studio_01') -Destination $project -Recurse
    $info = Start-TestEditor
    Assert-EditorResult ($info.result.room.id -eq 'studio_01' -and !$info.dirty) 'initial document'
    $kit = Invoke-EditorCommand asset @{asset = 'assets/studio_kit.gltf'; node = 'StudioKit/Desk'}
    Assert-EditorResult (($kit.result.nodes.path -contains 'StudioKit/Desk') -and !$kit.result.bounds -and
        $kit.revision -eq $info.revision) 'placeholder geometry, no revision change'
    $null = Invoke-EditorCommand asset @{asset = '../studio_kit.gltf'} 'invalid_argument'
    $null = Invoke-EditorCommand select @{selection = 'inst:cup_01'; focus = $true}
    $initial = $script:revision
    $test = Invoke-EditorCommand rehearse @{verb = 'drink'}
    Assert-EditorResult ($test.result.after.fill -eq 'empty') 'contact'
    $plan = @{ schema = 'airoom.edit-plan/0.1'; operations = @(
        @{op = 'set_visible'; id = 'mouse_01'; visible = $false},
        @{op = 'set_initial_state'; object_id = 'cup_01'; key = 'fill'; value = 'empty'}
    )}
    $reply = Invoke-EditorCommand apply @{plan = $plan}
    Assert-EditorResult ($reply.dirty -and $reply.selection -eq 'inst:cup_01') 'unsaved selection'
    $null = Invoke-EditorCommand apply @{plan = $plan; revision = $initial} 'stale_revision'
    $null = Invoke-EditorCommand close @{} 'unsaved_changes'
    $null = Invoke-EditorCommand undo
    Assert-EditorResult ((Invoke-EditorCommand rehearse).result.before.fill -eq 'half') 'undo'
    $null = Invoke-EditorCommand redo
    $shot = Invoke-EditorCommand capture @{camera = 'cam_main'}
    Assert-EditorResult ((Get-Item -LiteralPath $shot.result.path).Length -gt 1024) 'viewport capture'
    if ($Artifacts) {
        $null = New-Item -ItemType Directory -Force -Path $Artifacts
        Copy-Item -LiteralPath $shot.result.path -Destination (Join-Path $Artifacts 'viewport.png')
    }
    $inbox = Join-Path $project '.airoom-editor/inbox'
    $null = New-Item -ItemType Directory -Force -Path $inbox
    Copy-Item -LiteralPath (Join-Path $project 'assets/studio_kit.gltf') -Destination (Join-Path $inbox 'alternate.gltf')
    $null = Invoke-EditorCommand import @{asset = '../alternate.gltf'} 'invalid_argument'
    $import = Invoke-EditorCommand import @{asset = 'alternate.gltf'}
    Assert-EditorResult ($import.result.asset -eq 'assets/alternate.gltf') 'asset import'
    $solid = @{name='part'; shape='box'; size=@(1,2,3); color='#53dbbc'}
    $null = Invoke-EditorCommand model @{asset='../outside.glb'; parts=@($solid)} 'invalid_argument'
    $null = Invoke-EditorCommand model @{asset='shape.glb'; parts=@($solid); revision=$initial} 'stale_revision'
    $priorRevision = $script:revision
    $created = Invoke-EditorCommand model @{asset='shape.glb'; parts=@($solid)}
    Assert-EditorResult ($created.result.asset -eq 'assets/shape.glb' -and $priorRevision -ne $created.revision) 'new model'
    $null = Invoke-EditorCommand model @{asset='shape.glb'; parts=@($solid)} 'io_error'
    $libraryFile = Join-Path $root 'external model.glb'
    Copy-Item -LiteralPath (Join-Path $project 'assets/shape.glb') -Destination $libraryFile
    $imported = & $cli live --project $project import --source $libraryFile --revision $script:revision | ConvertFrom-Json
    Assert-EditorResult ($imported.ok -and $imported.result.asset -eq 'assets/external model.glb') 'import directly from disk'
    $script:revision = $imported.revision
    Assert-EditorResult ((Get-FileHash -LiteralPath $libraryFile).Hash -eq
        (Get-FileHash -LiteralPath (Join-Path $project $imported.result.asset)).Hash) 'import kept exact bytes'
    Assert-EditorResult (@(Get-ChildItem -LiteralPath $inbox -File).Count -eq 1) 'cleaned only temporary inbox copy'
    $built = Invoke-EditorCommand asset @{asset='assets/shape.glb'; node='part'}
    Assert-EditorResult ($built.result.nodes[0].triangles -eq 12 -and $built.result.bounds.max[1] -eq 1) 'GLB geometry'
    if ($Artifacts) { Copy-Item -LiteralPath (Join-Path $project 'assets/shape.glb') -Destination (Join-Path $Artifacts 'shape.glb') }
    # Put one real mesh at the camera target in this disposable copy. Verify geometry, not just PNG encoding.
    $positions = [single[]]@(0,0,0, 0.5,0,0, 0,0.5,0)
    $bytes = [byte[]]::new(36)
    [Buffer]::BlockCopy($positions, 0, $bytes, 0, 36)
    $probe = @'
{"asset":{"version":"2.0"},"scene":0,"scenes":[{"nodes":[0]}],"nodes":[{"name":"Probe","mesh":0}],
"meshes":[{"primitives":[{"attributes":{"POSITION":0}}]}],
"buffers":[{"uri":"data:application/octet-stream;base64,BYTES","byteLength":36}],
"bufferViews":[{"buffer":0,"byteLength":36}],
"accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3","min":[0,0,0],"max":[0.5,0.5,0]}]}
'@
    [IO.File]::WriteAllText((Join-Path $inbox 'probe.gltf'), $probe.Replace('BYTES', [Convert]::ToBase64String($bytes)), $utf8)
    $null = Invoke-EditorCommand import @{asset = 'probe.gltf'}
    $mesh = Invoke-EditorCommand asset @{asset = 'assets/probe.gltf'; node = 'Probe'}
    Assert-EditorResult ($mesh.result.bounds.min[0] -eq -0.5 -and $mesh.result.nodes[0].triangles -eq 1) 'mesh bounds'
    $null = Invoke-EditorCommand apply @{plan = @{schema = 'airoom.edit-plan/0.1'; operations = @(
        @{op = 'add_instance'; instance = @{id = 'preview_probe'; asset = 'assets/probe.gltf'; node = 'Probe'; pos = @(1.45,0.75,0.9)}}
    )}}
    $measured = Invoke-EditorCommand capture @{camera = 'cam_main'}
    Assert-EditorResult (($measured.result.mesh_instances -contains 'preview_probe') -and
        ($measured.result.proxy_instances -contains 'desk_main') -and
        ($measured.result.proxy_instances -notcontains 'mouse_01')) 'rendering inventory'
    Assert-EditorResult ((Get-FileHash -LiteralPath $measured.result.path).Hash -ne
        (Get-FileHash -LiteralPath $shot.result.path).Hash) 'visible mesh changed the frame'
    $null = Invoke-EditorCommand undo
    # The sample declares demonstration clips without the corresponding files.
    # Repair the disposable copy through the same API an author uses.
    $validation = Invoke-EditorCommand validate
    if ($validation.result.has_errors -and ($validation.result.room_problems -match 'desk_work_loop')) {
        $null = Invoke-EditorCommand apply @{plan = @{schema = 'airoom.edit-plan/0.1'; operations = @(
            @{op = 'remove_performance'; id = 'desk_work_loop'}
        )}}
    }
    $null = Invoke-EditorCommand save
    $validation = Invoke-EditorCommand validate
    if ($validation.result.has_errors) { throw ($validation.result | ConvertTo-Json -Depth 10) }
    $export = Invoke-EditorCommand export
    Assert-EditorResult ((Test-Path -LiteralPath $export.result.path) -and !$export.dirty) 'export'
    Stop-TestEditor
    $reopened = Start-TestEditor
    $mouse = $reopened.result.scene.instances | Where-Object id -eq 'mouse_01'
    Assert-EditorResult (!$mouse.visible -and (Invoke-EditorCommand rehearse).result.before.fill -eq 'empty') 'reopen'
    Stop-TestEditor
    Write-Host 'Live editor passed: WPF, inspect, select, rehearse, apply, conflict, undo, redo, capture, import, save, export and reopen.'
}
finally {
    if ($script:editor -and !$script:editor.HasExited) { $script:editor.Kill(); $script:editor.WaitForExit() }
    if ([IO.Path]::GetDirectoryName($root) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
        [IO.Path]::GetFileName($root).StartsWith('airoom-live-')) {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}

& (Join-Path $PSScriptRoot 'test-editor-authoring.ps1') -Configuration $Configuration -Artifacts $Artifacts
