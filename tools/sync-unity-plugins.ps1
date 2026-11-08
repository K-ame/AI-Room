# Rebuilds the engine-independent assemblies and copies them into the Unity project.
# The Unity runtime consumes the DLLs only; it never compiles AIRoom.Core / Editing / Packaging / Presentation sources.
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$projects = @("AIRoom.Core", "AIRoom.Editing", "AIRoom.Packaging", "AIRoom.Presentation")
$target = Join-Path $root "unity\AIRoom.Unity\Assets\Plugins\AIRoom"

foreach ($project in $projects) {
    $csproj = Join-Path $root "src\$project\$project.csproj"
    & dotnet build $csproj -c $Configuration --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed for $project" }
}

New-Item -ItemType Directory -Force -Path $target | Out-Null
foreach ($project in $projects) {
    $dll = Join-Path $root "src\$project\bin\$Configuration\netstandard2.1\$project.dll"
    if (-not (Test-Path $dll)) { throw "missing build output: $dll" }
    Copy-Item $dll (Join-Path $target "$project.dll") -Force
}

Get-ChildItem $target -Filter *.dll | Select-Object Name, Length, LastWriteTime
