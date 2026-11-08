<#
.SYNOPSIS
    Assembles the Windows desktop app: the WPF shell, an out-of-process host and the Unity player.

.DESCRIPTION
    End users run playback from the player bundled in this folder; they never install Unity.
    Unity 6000.3.28f1 is only needed by contributors who rebuild the Unity slice
    (Unity menu: AIRoom > Build Playback Player).

    Layout produced:
        airoom.exe                 WPF shell (self-contained)
        airoom-host.exe            room host started by the shell
        AIRoomPlayer\              standalone Unity player (exe + data)

.PARAMETER OutputDirectory
    Staging folder. Default: dist\AIRoom-win-x64 under the repository root. It is recreated.

.PARAMETER SkipZip
    Do not create a zip next to the staging folder.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\package-windows.ps1
#>
param(
    [string]$OutputDirectory = "",
    [switch]$SkipZip
)

$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path $repo "dist\AIRoom-win-x64"
}
$output = [System.IO.Path]::GetFullPath($OutputDirectory)

$playerSource = Join-Path $repo "unity\AIRoom.Unity\Builds\Windows"
$playerExe = Join-Path $playerSource "AIRoomPlayer.exe"
if (-not (Test-Path $playerExe)) {
    throw "Unity player build not found at $playerSource. Open unity/AIRoom.Unity in Unity 6000.3.28f1 and run AIRoom > Build Playback Player first."
}

Write-Host "Staging into $output"
if (Test-Path $output) { Remove-Item -Recurse -Force $output }
New-Item -ItemType Directory -Path $output -Force | Out-Null

Write-Host "Publishing the shell (self-contained win-x64)..."
dotnet publish (Join-Path $repo "src\AIRoom.Shell\AIRoom.Shell.csproj") `
    -c Release -r win-x64 --self-contained true `
    -p:DebugType=None -p:DebugSymbols=false `
    -o $output
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for AIRoom.Shell" }

Write-Host "Publishing the host..."
$hostStage = Join-Path ([System.IO.Path]::GetTempPath()) ("airoom-host-" + [guid]::NewGuid().ToString("N"))
try {
    dotnet publish (Join-Path $repo "src\AIRoom.Host\AIRoom.Host.csproj") `
        -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:DebugType=None -p:DebugSymbols=false `
        -o $hostStage
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for AIRoom.Host" }
    Copy-Item (Join-Path $hostStage "airoom-host.exe") (Join-Path $output "airoom-host.exe")
}
finally {
    Remove-Item -Recurse -Force $hostStage -ErrorAction SilentlyContinue
}

Write-Host "Copying the Unity player..."
$playerTarget = Join-Path $output "AIRoomPlayer"
New-Item -ItemType Directory -Path $playerTarget -Force | Out-Null
foreach ($file in @("AIRoomPlayer.exe", "UnityPlayer.dll", "UnityCrashHandler64.exe")) {
    $source = Join-Path $playerSource $file
    if (Test-Path $source) { Copy-Item $source $playerTarget }
}
# Data folder plus the graphics/scripting runtimes the player build refers to.
foreach ($dir in @("AIRoomPlayer_Data", "D3D12", "MonoBleedingEdge")) {
    $source = Join-Path $playerSource $dir
    if (-not (Test-Path $source)) { throw "Unity player file missing: $source" }
    Copy-Item $source $playerTarget -Recurse
}

$size = (Get-ChildItem $output -Recurse -File | Measure-Object -Property Length -Sum).Sum
Write-Host ("Staged {0:N1} MB in {1}" -f ($size / 1MB), $output)

if (-not $SkipZip) {
    $zip = $output + ".zip"
    if (Test-Path $zip) { Remove-Item -Force $zip }
    Write-Host "Creating $zip"
    Compress-Archive -Path (Join-Path $output "*") -DestinationPath $zip
    Write-Host ("Zip: {0:N1} MB" -f ((Get-Item $zip).Length / 1MB))
}
