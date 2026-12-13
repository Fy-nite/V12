# Packs the current V12 Studio editor pak into a NovaV2 Android APK.
#
# The Android host project normally points at a game pak (PhysicsPlayground,
# SpaceFlight, ...). This stages the editor pak as the one the APK loads, patches
# the "Android" export preset for a flat, debug-signed build, exports, and then
# puts the host project back exactly as it was.
#
#   .\tools\pack-editor-android.ps1
#   .\tools\pack-editor-android.ps1 -Release
#   .\tools\pack-editor-android.ps1 -KeepHostSetup
#
# The editor pak must exist first:
#   vcsdk pack -r novav2 -c Release            # in the V12Studio-Editor repo

[CmdletBinding()]
param(
    [string]$Pak = "",
    [string]$Out = "",
    [string]$Godot = "",
    [string]$PackageId = "ovh.finite.v12studio",
    [switch]$Release,
    [switch]$KeepHostSetup,
    [switch]$InputDebug
)

$ErrorActionPreference = "Stop"

$repo = Split-Path -Parent $PSScriptRoot

# Defaults resolve against a sibling V12Studio-Editor checkout (override with
# $env:V12STUDIO_EDITOR_ROOT) and Godot from $env:GODOT/$env:GODOT_EXE or PATH.
$editorRoot = if ($env:V12STUDIO_EDITOR_ROOT) { $env:V12STUDIO_EDITOR_ROOT }
              else { Join-Path (Split-Path -Parent $repo) "V12Studio-Editor" }
if (-not $Pak) { $Pak = Join-Path $editorRoot "bin\V12Studio-Editor.v12pak" }
if (-not $Out) { $Out = Join-Path $editorRoot "build\V12Studio-Editor-android-debug.apk" }
if (-not $Godot) {
    $Godot = $env:GODOT
    if (-not $Godot) { $Godot = $env:GODOT_EXE }
    if (-not $Godot) {
        $Godot = (Get-Command godot -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -ErrorAction SilentlyContinue)
    }
    if (-not $Godot) {
        throw "Godot executable not found. Pass -Godot <path> or set GODOT/GODOT_EXE."
    }
}
$hostDir = Join-Path $repo "NovaV2\NovaV2.Host"
$gamepaks = Join-Path $hostDir "gamepaks"
$preset = Join-Path $hostDir "export_presets.cfg"

foreach ($path in @($Pak, $Godot, $preset)) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Not found: $path"
    }
}
if (-not (Test-Path -LiteralPath $gamepaks -PathType Container)) {
    throw "Not found: $gamepaks"
}

$outDir = Split-Path -Parent $Out
if ($outDir) { New-Item -ItemType Directory -Force $outDir | Out-Null }

$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$backup = Join-Path $env:TEMP "v12-editor-android-$stamp"
New-Item -ItemType Directory -Force $backup | Out-Null
Copy-Item -LiteralPath $gamepaks -Destination (Join-Path $backup "gamepaks") -Recurse
Copy-Item -LiteralPath $preset -Destination (Join-Path $backup "export_presets.cfg")

# Gradle keeps the previous run's raw gamepaks in these folders and the export
# step does not delete files that disappeared from res://. A stale pak there
# silently wins over the one in gamepaks/, so both the editor build and the
# restore clear them.
function Clear-StagedGamepaks {
    $androidBuild = Join-Path $hostDir "android\build"
    foreach ($stale in @(
        (Join-Path $androidBuild "dataLib\src\main\assets\gamepaks"),
        (Join-Path $androidBuild "build\intermediates\assets"),
        (Join-Path $androidBuild "dataLib\build\intermediates\assets"))) {
        if (Test-Path -LiteralPath $stale) {
            Remove-Item -LiteralPath $stale -Recurse -Force
        }
    }
}

function Restore-Host {
    if ($KeepHostSetup) {
        Write-Host "Host project left staged for the editor (-KeepHostSetup)." -ForegroundColor Yellow
        return
    }

    Get-ChildItem -LiteralPath $gamepaks -Force | Remove-Item -Recurse -Force
    Copy-Item -Path (Join-Path $backup "gamepaks\*") -Destination $gamepaks -Recurse -Force
    Copy-Item -LiteralPath (Join-Path $backup "export_presets.cfg") -Destination $preset -Force
    Clear-StagedGamepaks
    Remove-Item -LiteralPath $backup -Recurse -Force
    Write-Host "Restored the host project's original gamepaks and preset." -ForegroundColor DarkGray
}

try {
    Get-ChildItem -LiteralPath $gamepaks -Force | Remove-Item -Recurse -Force
    Copy-Item -LiteralPath $Pak -Destination (Join-Path $gamepaks "V12Studio-Editor.v12pak") -Force
    @'
{
  "pak": "V12Studio-Editor.v12pak",
  "world": "Editor",
  "engine": "v12",
  "xr": false
}
'@ | Set-Content -LiteralPath (Join-Path $gamepaks "game.json") -NoNewline

    # Both Android presets carry the same settings. Godot's "Android" runnable
    # target resolves to the Quest preset, so a split that only patches preset 3
    # still exports OpenXR. Patch the whole file; it is restored afterwards.
    $text = Get-Content -LiteralPath $preset -Raw
    $text = $text.Replace(
        'package/unique_name="ovh.finite.$genname"',
        "package/unique_name=`"$PackageId`"")
    $text = $text.Replace('package/name="NovaV2"', 'package/name="V12 Studio"')
    $text = $text.Replace('xr_features/xr_mode=1', 'xr_features/xr_mode=0')
    $extraArgs = if ($InputDebug) { "--xr-mode off --input-debug" } else { "--xr-mode off" }
    $text = $text.Replace('command_line/extra_args=""', "command_line/extra_args=`"$extraArgs`"")
    $text = $text.Replace('architectures/x86_64=false', 'architectures/x86_64=true')
    $text = $text.Replace('version/name=""', 'version/name="0.1.0"')
    Set-Content -LiteralPath $preset -Value $text -NoNewline

    Clear-StagedGamepaks

    if (Test-Path -LiteralPath $Out) { Remove-Item -LiteralPath $Out -Force }

    $exportFlag = if ($Release) { "--export-release" } else { "--export-debug" }
    Write-Host "Exporting to $Out ..." -ForegroundColor Cyan
    & $Godot --headless --path $hostDir $exportFlag "Android" $Out

    # The Gradle copy lands several seconds after Godot's process returns and
    # Godot may report a non-zero exit for a headless-only editor setting. The
    # APK is the source of truth, so poll for it rather than trusting the code.
    $deadline = (Get-Date).AddMinutes(5)
    while (-not (Test-Path -LiteralPath $Out -PathType Leaf) -and (Get-Date) -lt $deadline) {
        Start-Sleep -Seconds 2
    }
    if (-not (Test-Path -LiteralPath $Out -PathType Leaf)) {
        throw "Godot export did not produce an APK within five minutes."
    }

    # Godot sometimes reports a non-zero exit after a successful build because
    # a headless-only editor setting is missing. The APK is the source of truth.
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::OpenRead($Out)
    try {
        $hasEditorPak = $null -ne ($zip.Entries | Where-Object {
            $_.FullName -eq "assets/gamepaks/V12Studio-Editor.v12pak" })
        $jsonEntry = $zip.Entries | Where-Object {
            $_.FullName -eq "assets/gamepaks/game.json" } | Select-Object -First 1
        $json = ""
        if ($jsonEntry) {
            $reader = New-Object System.IO.StreamReader($jsonEntry.Open())
            $json = $reader.ReadToEnd()
            $reader.Dispose()
        }
    }
    finally { $zip.Dispose() }

    if (-not $hasEditorPak -or $json -notmatch "V12Studio-Editor.v12pak") {
        throw "APK does not contain the editor pak / matching game.json."
    }

    Get-Item -LiteralPath $Out | Select-Object FullName, Length, LastWriteTime
}
finally {
    Restore-Host
}

# Godot can leave a non-zero LASTEXITCODE after a successful headless export.
# The script has already verified the APK, so report success explicitly.
exit 0
