# Independent JSON-RPC author in a temporary, empty project. No model, API key or Unity installation needed.
param([string]$Configuration = 'Release', [string]$Bin, [string]$Artifacts)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$shell = if ($Bin) { Join-Path $Bin 'airoom.exe' } else { Join-Path $repo "src/AIRoom.Shell/bin/$Configuration/net10.0-windows/airoom.exe" }
$mcp = if ($Bin) { Join-Path $Bin 'airoom-mcp.exe' } else { Join-Path $repo "src/AIRoom.Mcp/bin/$Configuration/net10.0/airoom-mcp.exe" }
if (!(Test-Path $shell) -or !(Test-Path $mcp)) { throw 'Build the shell and MCP server first.' }
$root = [IO.Directory]::CreateTempSubdirectory('airoom-author-').FullName
$project = Join-Path $root '空白 project'
$library = [IO.Directory]::CreateDirectory((Join-Path $root 'source')).FullName
$utf8 = [Text.UTF8Encoding]::new($false)
$script:ticket = 0
$script:revision = $null
$proc = $null
$done = $false

function Assert-Author([bool]$Value, [string]$Step) {
    if (!$Value) { throw "External author failed at $Step" }
}

function Invoke-Mcp([string]$Method, [hashtable]$Parameters, [switch]$Notify) {
    $message = @{jsonrpc='2.0';method=$Method;params=$Parameters}
    if (!$Notify) { $message.id = ++$script:ticket }
    $proc.StandardInput.WriteLine(($message | ConvertTo-Json -Depth 48 -Compress))
    if ($Notify) { return }
    $line = $proc.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(75)).GetAwaiter().GetResult()
    if (!$line) { throw "Server stopped during $Method" }
    $reply = $line | ConvertFrom-Json -Depth 64
    if ($reply.error -or $reply.id -ne $script:ticket) { throw "Unexpected reply to $Method $line" }
    return $reply.result
}

function Invoke-Author([string]$Tool, [hashtable]$Body = @{}, [string]$ErrorCode = '') {
    if ($Tool -in @('import','apply','credits','undo','redo','save','export','close') -or ($Tool -eq 'avatar' -and $Body.asset)) {
        if (!$Body.revision) { $Body.revision = $script:revision }
    }
    $reply = Invoke-Mcp 'tools/call' @{name="editor_$Tool";arguments=$Body}
    $data = $reply.content[0].text | ConvertFrom-Json -Depth 64
    if ($ErrorCode) {
        Assert-Author ($reply.isError -and $data.error -eq $ErrorCode) "$Tool expected $ErrorCode, got $($data.error)"
    } elseif ($reply.isError -or !$data.ok) {
        throw "$Tool failed with $($reply.content[0].text)"
    }
    if ($data.revision) { $script:revision = $data.revision }
    if ($Tool -in @('capture','asset') -and !$reply.isError) {
        $path = if ($Tool -eq 'capture') { $data.result.path } else { $data.result.thumbnail }
        Assert-Author ($path -and $reply.content[1].mimeType -eq 'image/png' -and
            $reply.content[1].data -ceq [Convert]::ToBase64String([IO.File]::ReadAllBytes($path))) "$Tool PNG attachment"
    }
    return $data.result
}

function Close-TestProject {
    $null = Invoke-Author 'close'
    $lock = Join-Path $project '.airoom-editor/session.lock'
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($timer.Elapsed.TotalSeconds -lt 12) {
        Start-Sleep -Milliseconds 100
        if (!(Test-Path -LiteralPath $lock)) { return }
        try {
            [IO.File]::Open($lock,'Open','ReadWrite','None').Dispose()
            return
        } catch [IO.IOException] { }
    }
    throw 'Project lock not released after close'
}

function New-TestAvatar([string]$Name, [bool]$Allow, [string]$Credit) {
    $info = @{
        asset=@{version='2.0'};nodes=@(@{},@{})
        extensions=@{VRMC_vrm=@{meta=@{name=$Name;authors=@("Author $Name");creditNotation=$Credit;allowRedistribution=$Allow;thumbnailImage=0}
            humanoid=@{humanBones=@{hips=@{node=0};head=@{node=1}}}}}
        buffers=@(@{byteLength=$png.Length});bufferViews=@(@{buffer=0;byteLength=$png.Length})
        images=@(@{mimeType='image/png';bufferView=0})
    }
    $json = $utf8.GetBytes(($info | ConvertTo-Json -Depth 20 -Compress))
    $padded = ($json.Length + 3) -band -4
    $binary = ($png.Length + 3) -band -4
    $writer = [IO.BinaryWriter]::new([IO.File]::Create((Join-Path $library "$Name.vrm")))
    try {
        foreach ($number in @(0x46546C67,2,(28+$padded+$binary),$padded,0x4E4F534A)) { $writer.Write([int]$number) }
        $writer.Write($json)
        for ($i=$json.Length; $i -lt $padded; $i++) { $writer.Write([byte]32) }
        $writer.Write([int]$binary)
        $writer.Write([int]0x004E4942)
        $writer.Write($png)
        for ($i=$png.Length; $i -lt $binary; $i++) { $writer.Write([byte]0) }
    } finally { $writer.Dispose() }
}

try {
    Add-Type -AssemblyName System.Drawing
    $chart = [Drawing.Bitmap]::new(32,32)
    $memory = [IO.MemoryStream]::new()
    try {
        $colors = @([Drawing.Color]::Red, [Drawing.Color]::Lime, [Drawing.Color]::Blue, [Drawing.Color]::Yellow)
        for ($x=0; $x -lt 32; $x++) {
            for ($y=0; $y -lt 32; $y++) { $chart.SetPixel($x,$y,$colors[[int]($x -ge 16) + 2*[int]($y -ge 16)]) }
        }
        $chart.Save($memory, [Drawing.Imaging.ImageFormat]::Png)
        $png = $memory.ToArray()
    } finally { $chart.Dispose(); $memory.Dispose() }

    # Four corners in glTF coordinates, four UVs and two indexed triangles.
    $buffer = [IO.MemoryStream]::new()
    $writer = [IO.BinaryWriter]::new($buffer)
    try {
        foreach ($n in @(1,1,0, -1,1,0, -1,-1,0, 1,-1,0, 0,0, 1,0, 1,1, 0,1)) { $writer.Write([single]$n) }
        $writer.Write([byte[]]@(0,1,2,0,2,3))
        $binary = $buffer.ToArray()
    } finally { $writer.Dispose() }
    $model = @{
        asset=@{version='2.0'};scene=0;scenes=@(@{nodes=@(0)});nodes=@(@{mesh=0;name='Chart'})
        meshes=@(@{primitives=@(@{attributes=@{POSITION=0;TEXCOORD_0=1};indices=2;material=0})})
        accessors=@(@{bufferView=0;componentType=5126;count=4;type='VEC3';min=@(-1,-1,0);max=@(1,1,0)},
            @{bufferView=1;componentType=5126;count=4;type='VEC2'},@{bufferView=2;componentType=5121;count=6;type='SCALAR'})
        buffers=@(@{byteLength=$binary.Length;uri=('data:application/octet-stream;base64,'+[Convert]::ToBase64String($binary))})
        bufferViews=@(@{buffer=0;byteLength=48},@{buffer=0;byteOffset=48;byteLength=32},@{buffer=0;byteOffset=80;byteLength=6})
        materials=@(@{pbrMetallicRoughness=@{baseColorTexture=@{index=0}};extensions=@{KHR_materials_unlit=@{}};doubleSided=$true})
        extensionsUsed=@('KHR_materials_unlit');textures=@(@{source=0})
        images=@(@{uri=('data:image/png;base64,'+[Convert]::ToBase64String($png))})
    }
    [IO.File]::WriteAllText((Join-Path $library 'chart.gltf'), ($model | ConvertTo-Json -Depth 24 -Compress), $utf8)
    New-TestAvatar 'Alpha' $true 'unnecessary'
    New-TestAvatar 'Beta' $true 'required'
    New-TestAvatar 'Local' $false 'unnecessary'
    $start = [Diagnostics.ProcessStartInfo]::new($mcp)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.StandardInputEncoding = $utf8
    $start.StandardOutputEncoding = $utf8
    foreach ($arg in @('--editor',$project,'--shell',$shell,'--asset-root',$library,'--offscreen')) { $start.ArgumentList.Add($arg) }
    $proc = [Diagnostics.Process]::Start($start)
    $null = Invoke-Mcp 'initialize' @{protocolVersion='2025-11-25';capabilities=@{};clientInfo=@{name='author-test';version='1'}}
    Invoke-Mcp 'notifications/initialized' @{} -Notify
    $catalog = Invoke-Mcp 'tools/list' @{}
    Assert-Author ($catalog.tools.name -contains 'editor_sources') 'source discovery'
    $null = Invoke-Author 'create' @{id='test-chart';title='外部导入'}
    $initial = Invoke-Author 'inspect'
    Assert-Author ($initial.scene.instances.Count -eq 0) 'empty project'
    Assert-Author ((Invoke-Author 'sources').entries.Count -eq 4) 'source files'
    $asset = (Invoke-Author 'import' @{source='chart.gltf'}).asset
    $plan = @{schema='airoom.edit-plan/0.1';operations=@(
        @{op='set_camera';camera=@{id='main';primary=$true;pos=@(2,1.25,3.5);look_at=@(2,1.25,1.5);fov_deg=60}}
        @{op='add_instance';instance=@{id='chart';asset=$asset;pos=@(2,1.25,1.5)}}
    )}
    $null = Invoke-Author 'apply' @{plan=$plan}
    $shot = Invoke-Author 'capture'
    Assert-Author ($shot.mesh_instances -contains 'chart' -and $shot.proxy_instances.Count -eq 0) 'textured mesh'
    if ($Artifacts) {
        $null = [IO.Directory]::CreateDirectory($Artifacts)
        Copy-Item -LiteralPath $shot.path -Destination (Join-Path $Artifacts 'chart.png')
    }
    $image = [Drawing.Bitmap]::new($shot.path)
    try {
        for ($i=0; $i -lt 4; $i++) {
            $c = $image.GetPixel((370 + ($i%2)*220), (160 + [int]($i -ge 2)*220))
            $expected = $colors[$i]
            Assert-Author ([Math]::Abs([int]$c.R-$expected.R) -lt 10 -and [Math]::Abs([int]$c.G-$expected.G) -lt 10 -and
                [Math]::Abs([int]$c.B-$expected.B) -lt 10) "texture quadrant $i expected $expected got $c"
        }
    } finally { $image.Dispose() }

    $large = Invoke-Author 'capture' @{width=1920}
    Assert-Author ($large.width -eq 1920 -and $large.height -eq 1080) 'larger camera output'
    $image = [Drawing.Bitmap]::new($large.path)
    try {
        $pixel = $image.GetPixel(1180,760)
        Assert-Author ($pixel.A -eq 255 -and $pixel.R -gt 240 -and $pixel.G -gt 240 -and $pixel.B -lt 16) 'full capture surface'
    } finally { $image.Dispose() }

    $null = Invoke-Author 'import' @{source='Alpha.vrm'}
    $second = (Invoke-Author 'import' @{source='Beta.vrm'}).asset
    $item = Invoke-Author 'asset' @{asset=$second}
    Assert-Author ($item.header.format -eq '1.0' -and $item.header.bones.head -eq 1) 'VRM header'
    Assert-Author ((Invoke-Author 'avatar').active -eq 'assets/Alpha.vrm') 'first model'
    $chosen = Invoke-Author 'avatar' @{asset=$second}
    Assert-Author ($chosen.active -eq $second -and $chosen.has_issues) 'switch and preflight'
    $blocked = Invoke-Author 'export' @{} 'export_blocked'
    Assert-Author ($blocked.issues.code -contains 'credits_missing') 'missing credit'
    $null = Invoke-Author 'credits' @{asset=$second}
    Assert-Author (!(Invoke-Author 'validate').avatars.has_issues) 'credited'
    $null = Invoke-Author 'save'
    $output = Invoke-Author 'export'
    $zip = [IO.Compression.ZipFile]::OpenRead($output.path)
    try {
        $reader = [IO.StreamReader]::new($zip.GetEntry('manifest.airoom.json').Open())
        try { $manifest = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
        Assert-Author ($manifest.models[0].path -eq $second -and $manifest.models.Count -eq 2) 'playback order'
        Assert-Author ($null -ne $zip.GetEntry('CREDITS.md') -and !($zip.Entries.FullName -match '^\.airoom-editor/')) 'package boundary'
        $inputFile = $zip.GetEntry($second).Open()
        try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($inputFile)) } finally { $inputFile.Dispose() }
        Assert-Author ($hash -eq (Get-FileHash -LiteralPath (Join-Path $library 'Beta.vrm')).Hash) 'identical model bytes'
    } finally { $zip.Dispose() }
    Close-TestProject
    $state = Invoke-Author 'inspect'
    Assert-Author ($state.avatars.active -eq $second -and $state.scene.instances.Count -eq 1) 'reopen'
    $null = Invoke-Author 'import' @{source='Local.vrm'}
    $blocked = Invoke-Author 'export' @{} 'export_blocked'
    Assert-Author ($blocked.issues.code -contains 'redistribution_forbidden') 'inactive restricted model'
    Close-TestProject
    $done = $true
    Write-Host 'MCP author passed with blank project, textured mesh, VRMs, credits, export and reopen.'
} finally {
    if ($proc) {
        if (!$proc.HasExited) {
            if ($done) { $proc.StandardInput.Close() }
            else { $proc.Kill($true) }
            if (!$proc.WaitForExit(3000)) { $proc.Kill($true); $proc.WaitForExit() }
        }
        $proc.Dispose()
    }
    $fullRoot = [IO.Path]::GetFullPath($root)
    if ([IO.Path]::GetDirectoryName($fullRoot) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
        [IO.Path]::GetFileName($fullRoot).StartsWith('airoom-author-')) {
        Remove-Item -LiteralPath $fullRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
