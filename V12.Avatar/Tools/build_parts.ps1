# Build runtime avatar part GLBs from the per-part source blends.
#
#   .\build_parts.ps1                      # every part under Source\parts
#   .\build_parts.ps1 -Part top_shirt_01   # just one part (fast iteration)
#
# Each part runs headless Blender (export_one.py), which writes
# Samples\parts\<folder>\<id>.glb, upserts its entry (fresh hash) in
# Samples\parts.json, and warns if objects leaked into the export.
# Blender exits 0 even when a script fails, so success is matched on the
# V12_EXPORT_OK token instead of the exit code.

param(
    [string]$Blender = "",
    [string]$Part = "",
    [string]$SourceDir = "",
    [string]$OutDir = ""
)

$ErrorActionPreference = "Stop"

if (-not $Blender) {
    $cmd = Get-Command blender -ErrorAction SilentlyContinue
    if ($cmd) { $Blender = $cmd.Source }
    elseif (Test-Path "C:\Program Files (x86)\Steam\steamapps\common\Blender\blender.exe") {
        $Blender = "C:\Program Files (x86)\Steam\steamapps\common\Blender\blender.exe"
    } else {
        throw "blender.exe not found; pass -Blender <path>"
    }
}

$avatarRoot = Split-Path $PSScriptRoot -Parent
if (-not $SourceDir) { $SourceDir = Join-Path $avatarRoot "Source\parts" }
if (-not $OutDir) { $OutDir = Join-Path $avatarRoot "Samples" }
$manifest = Join-Path $OutDir "parts.json"
$exportOne = Join-Path $PSScriptRoot "export_one.py"

$blends = Get-ChildItem $SourceDir -Recurse -Filter *.blend | Sort-Object FullName
if ($Part) { $blends = $blends | Where-Object { $_.BaseName -eq $Part } }
if (-not $blends) { throw "no part blends found under $SourceDir (filter: '$Part')" }

$exportHand = Join-Path $PSScriptRoot "export_lowpoly_hand.py"

Write-Host "V12 avatar parts -> $OutDir (blender: $Blender)"
foreach ($blend in $blends) {
    # Blender writes progress to stderr; PowerShell would turn that into a
    # terminating error under $ErrorActionPreference=Stop. Success is the
    # V12_EXPORT_OK token below, not the exit code or stderr silence.
    $prevPreference = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    if ($blend.BaseName -eq "LowPolyHand") {
        # Rigged sculpted hand: baked to two static parts (left open / right
        # grip) by its own exporter; it has no v12_part scene metadata.
        $output = & $Blender -b $blend.FullName -P $exportHand -- $OutDir --manifest $manifest 2>&1
        $okToken = "V12_HAND_EXPORT_OK"
    } else {
        $output = & $Blender -b $blend.FullName -P $exportOne -- $OutDir --manifest $manifest 2>&1
        $okToken = "V12_EXPORT_OK"
    }
    $ErrorActionPreference = $prevPreference
    $text = ($output | Out-String)
    if ($text -notmatch $okToken) {
        Write-Host $text
        throw "export failed for $($blend.FullName)"
    }
    ($text -split "`n" | Where-Object { $_ -match "V12_EXPORT_OK|V12_HAND_EXPORT_OK|LEAKED|SKIP|hand/" }) | ForEach-Object { Write-Host "  $($_.Trim())" }
}
Write-Host "done: $($blends.Count) part(s), manifest -> $manifest"
