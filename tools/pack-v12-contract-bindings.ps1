# Packs the V12 script bindings (V12.Bindings + the engine assemblies it needs)
# into a bindings-only Contract package (.coi), and optionally installs it into a
# gamepak project so `ccl` / the language server / `vcsdk build` resolve the
# V12.* binding modules with no --bind flag.
#
# Why this exists: V12.Bindings.dll declares the [ClassBinding] modules game
# scripts call (V12.World, V12.Components, V12.Assets, V12.Registry, V12.Script,
# V12.Log), but nothing shipped them as a package, so any Contract project had to
# pass --bind by hand. See Docs/CONTRACT_BINDINGS_PACKAGE.md.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools/pack-v12-contract-bindings.ps1
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools/pack-v12-contract-bindings.ps1 -Install -Project ..\MyGame
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools/pack-v12-contract-bindings.ps1 -DryRun
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools/pack-v12-contract-bindings.ps1 -Facades -Install -Project ..\MyGame
#
# -Facades additionally runs `ccl bindgen` over every assembly in the
# Finite.V12.All closure (the project list in V12.All.csproj, so new modules
# flow in automatically) and packs the generated CLR facades as
# V12.Facades.coi. Installing it next to the bindings package makes the
# `import V12.Core; new Element(...)` style compile with no --bind/--link.
[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$Output = "",
    [string]$Project = "",
    [string]$FacadeOutput = "",
    [switch]$Install,
    [switch]$NoBuild,
    [switch]$DryRun,
    [switch]$Facades
)

$ErrorActionPreference = "Stop"

$root = Resolve-Path (Join-Path $PSScriptRoot "..")
$bindingsProject = Join-Path $root "V12.Bindings\V12.Bindings.csproj"
$packageName = "V12.Bindings"

function Write-Step([string]$text) { Write-Host $text -ForegroundColor Cyan }
function Write-Note([string]$text) { Write-Host "  $text" -ForegroundColor DarkGray }

if (-not (Get-Command ccl -ErrorAction SilentlyContinue)) {
    Write-Host "ccl is not on PATH. Install the Contract CLI first (Contract/install.ps1)." -ForegroundColor Red
    exit 1
}

# ── 1. Build the bindings assembly (and, through its references, the engine) ──
if (-not $NoBuild) {
    Write-Step "Building $packageName ($Configuration)"
    & dotnet build $bindingsProject -c $Configuration --nologo -v minimal
    if ($LASTEXITCODE -ne 0) {
        Write-Host "dotnet build failed." -ForegroundColor Red
        exit 1
    }
}
else {
    Write-Note "Skipping build (-NoBuild)."
}

# ── 2. Locate the build output that holds the engine assemblies ──────────────
$binRoot = Join-Path (Split-Path $bindingsProject -Parent) "bin\$Configuration"
if (-not (Test-Path -LiteralPath $binRoot -PathType Container)) {
    Write-Host "No build output at $binRoot. Run without -NoBuild." -ForegroundColor Red
    exit 1
}

$tfmDir = Get-ChildItem -LiteralPath $binRoot -Directory -Filter "net*" |
    Sort-Object Name -Descending |
    Select-Object -First 1
if (-not $tfmDir) {
    Write-Host "No target-framework folder under $binRoot." -ForegroundColor Red
    exit 1
}

$outDir = $tfmDir.FullName
Write-Note "output: $outDir"

# Ship the engine + binding assemblies only. Contract/ObjektRT runtime assemblies
# are deliberately excluded: the compiler and the host already provide them, and
# a duplicate identity in bindings/ only creates load-order surprises.
$exclude = @(
    "^V12\.Editor",
    "^V12\.MCP",
    "^V12\.Studio",
    "^V12\.Sdk",
    "Tests?\.dll$"
)

$engineDlls = @(Get-ChildItem -LiteralPath $outDir -File -Filter "V12*.dll" |
    Where-Object {
        $name = $_.Name
        -not ($exclude | Where-Object { $name -match $_ })
    } |
    Sort-Object Name)

$primary = $engineDlls | Where-Object { $_.Name -eq "$packageName.dll" } | Select-Object -First 1
if (-not $primary) {
    Write-Host "$packageName.dll not found in $outDir. The project did not build." -ForegroundColor Red
    exit 1
}

# Put the bindings assembly first so the manifest reads naturally.
$bindDlls = @($primary) + @($engineDlls | Where-Object { $_.FullName -ne $primary.FullName })

if ($bindDlls.Count -le 1) {
    Write-Host "Only $packageName.dll was found. The engine assemblies are missing from $outDir." -ForegroundColor Yellow
    Write-Host "V12.Bindings references V12.dll; build the solution (or drop -NoBuild)." -ForegroundColor Yellow
    exit 1
}

Write-Step "Bindings to pack: $($bindDlls.Count)"
foreach ($dll in $bindDlls) { Write-Note $dll.Name }

# ── 3. Pack ──────────────────────────────────────────────────────────────────
if (-not $Output) {
    $Output = Join-Path $root "build\contract\$packageName.coi"
}
$outputDir = Split-Path $Output -Parent
if ($outputDir -and -not (Test-Path -LiteralPath $outputDir -PathType Container)) {
    New-Item -ItemType Directory -Path $outputDir -Force | Out-Null
}

$packArgs = @("pack", $packageName, "-o", $Output)
foreach ($dll in $bindDlls) { $packArgs += @("--bind", $dll.FullName) }

if ($DryRun) {
    Write-Step "Dry run: ccl $($packArgs -join ' ')"
}
else {
    Write-Step "Packing $packageName.coi"
    & ccl @packArgs
    if ($LASTEXITCODE -ne 0) {
        Write-Host "ccl pack failed." -ForegroundColor Red
        exit 1
    }
}

# ── 4. Verify the archive actually carries what we expect ────────────────────
if (-not $DryRun) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::OpenRead($Output)
    try {
        $manifestEntry = $zip.Entries | Where-Object { $_.FullName -eq "manifest.json" } | Select-Object -First 1
        if (-not $manifestEntry) {
            Write-Host "Archive has no manifest.json." -ForegroundColor Red
            exit 1
        }

        $reader = New-Object System.IO.StreamReader($manifestEntry.Open())
        try { $manifest = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }

        $bindingEntries = @($zip.Entries | Where-Object { $_.FullName -like "bindings/*.dll" })
        $moduleEntries = @($zip.Entries | Where-Object { $_.FullName -like "lib/*" })

        Write-Step "Package contents"
        Write-Note "name:     $($manifest.name) $($manifest.version)"
        Write-Note "modules:  $($moduleEntries.Count) (expected 0 for a bindings-only package)"
        Write-Note "bindings: $($bindingEntries.Count)"
        foreach ($entry in $bindingEntries) { Write-Note $entry.FullName }

        if ($bindingEntries.Count -ne $bindDlls.Count) {
            Write-Host "Expected $($bindDlls.Count) binding assemblies, archive has $($bindingEntries.Count)." -ForegroundColor Red
            exit 1
        }
    }
    finally {
        $zip.Dispose()
    }

    Write-Host ""
    Write-Host "Verified $(Resolve-Path $Output)" -ForegroundColor Green
}

# ── 4b. Optionally generate the CLR facade package (Finite.V12.All set) ─────
$facadeCoi = ""
if ($Facades) {
    if (-not $FacadeOutput) {
        $facadeDir = Split-Path $Output -Parent
        if (-not $facadeDir) { $facadeDir = Join-Path $root "build\contract" }
        $facadeCoi = Join-Path $facadeDir "V12.Facades.coi"
    }
    else {
        $facadeCoi = $FacadeOutput
    }
    $facadeOutDir = Split-Path $facadeCoi -Parent
    if ($facadeOutDir -and -not (Test-Path -LiteralPath $facadeOutDir -PathType Container)) {
        New-Item -ItemType Directory -Path $facadeOutDir -Force | Out-Null
    }

    Write-Step "Generating CLR facades for the Finite.V12.All assembly set"
    $allProject = Join-Path $root "V12.All\V12.All.csproj"
    if (-not $NoBuild) {
        & dotnet build $allProject -c $Configuration --nologo -v minimal
        if ($LASTEXITCODE -ne 0) {
            Write-Host "dotnet build of V12.All failed." -ForegroundColor Red
            exit 1
        }
    }

    # Stage every V12.All module assembly flat, with its .deps.json beside it
    # so bindgen resolves packaged dependencies (Origami, Serilog, ...) from
    # the NuGet cache instead of failing on the first missing reference.
    # The assembly list comes from V12.All.csproj itself: adding a module to
    # Finite.V12.All adds its facades here automatically.
    $stage = Join-Path ([IO.Path]::GetTempPath()) ("v12-bindgen-stage-" + [Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Path $stage -Force | Out-Null
    try {
        $allRefs = Select-String -LiteralPath $allProject -Pattern 'ProjectReference Include="([^"]+)"' |
            ForEach-Object { $_.Matches[0].Groups[1].Value }
        $targetDlls = @()
        foreach ($ref in $allRefs) {
            $projPath = [IO.Path]::GetFullPath((Join-Path (Split-Path $allProject -Parent) $ref))
            $projDir = Split-Path $projPath -Parent
            $base = [IO.Path]::GetFileNameWithoutExtension($projPath)
            $dll = Join-Path $projDir "bin\$Configuration\net10.0\$base.dll"
            if (-not (Test-Path -LiteralPath $dll -PathType Leaf)) {
                Write-Host "Missing built assembly $dll (build V12.All first, or drop -NoBuild)." -ForegroundColor Red
                exit 1
            }
            Copy-Item -LiteralPath $dll -Destination $stage -Force
            $deps = Join-Path $projDir "bin\$Configuration\net10.0\$base.deps.json"
            if (Test-Path -LiteralPath $deps -PathType Leaf) {
                Copy-Item -LiteralPath $deps -Destination $stage -Force
            }
            $targetDlls += Join-Path $stage "$base.dll"
        }
        $bindDll = Join-Path $stage "V12.Bindings.dll"
        $targetDlls = @($targetDlls | Where-Object { $_ -ne $bindDll })
        Write-Note "targets: $($targetDlls.Count) assemblies + V12.Bindings.dll as --bind"

        $bindgenArgs = @("bindgen") + $targetDlls + @("--bind", $bindDll, "-o", $stage, "--coi", $facadeCoi)
        if ($DryRun) {
            Write-Step "Dry run: ccl $($bindgenArgs -join ' ')"
        }
        else {
            & ccl @bindgenArgs
            if ($LASTEXITCODE -ne 0) {
                Write-Host "ccl bindgen failed." -ForegroundColor Red
                exit 1
            }
            if (-not (Test-Path -LiteralPath $facadeCoi -PathType Leaf)) {
                Write-Host "bindgen did not write $facadeCoi" -ForegroundColor Red
                exit 1
            }
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            $zip2 = [System.IO.Compression.ZipFile]::OpenRead($facadeCoi)
            try {
                $mods = @($zip2.Entries | Where-Object { $_.FullName -like "lib/*" })
                $facadeBinds = @($zip2.Entries | Where-Object { $_.FullName -like "bindings/*.dll" })
                Write-Note "facade modules: $($mods.Count), binding assemblies: $($facadeBinds.Count)"
            }
            finally {
                $zip2.Dispose()
            }
            Write-Host ""
            Write-Host "Verified facade package $(Resolve-Path $facadeCoi)" -ForegroundColor Green
        }
    }
    finally {
        if (-not $DryRun) {
            Remove-Item -Recurse -Force $stage -ErrorAction SilentlyContinue
        }
    }
}

# ── 5. Optionally install into a project ─────────────────────────────────────
if (-not $Install) {
    Write-Host ""
    Write-Host "Install into a project with:" -ForegroundColor DarkGray
    Write-Host "  ccl install `"$Output`"" -ForegroundColor DarkGray
    if ($Facades -and $facadeCoi -and -not $DryRun) {
        Write-Host "  ccl install `"$facadeCoi`"" -ForegroundColor DarkGray
    }
    exit 0
}

$projectRoot = $Project
if (-not $projectRoot) {
    # Walk up from the current directory looking for the project file.
    $cursor = (Get-Location).Path
    while ($cursor) {
        if (Test-Path -LiteralPath (Join-Path $cursor "contract.ctproj") -PathType Leaf) {
            $projectRoot = $cursor
            break
        }
        $parent = Split-Path $cursor -Parent
        if ($parent -eq $cursor -or -not $parent) { break }
        $cursor = $parent
    }
}

if (-not $projectRoot) {
    Write-Host "-Install needs a project. Pass -Project <dir> or run from inside a folder with contract.ctproj." -ForegroundColor Red
    exit 1
}

$projectRoot = (Resolve-Path $projectRoot).Path
if (-not (Test-Path -LiteralPath (Join-Path $projectRoot "contract.ctproj") -PathType Leaf)) {
    Write-Host "No contract.ctproj at $projectRoot." -ForegroundColor Red
    exit 1
}

if ($DryRun) {
    Write-Step "Dry run: install $Output into $projectRoot"
    if ($Facades -and $facadeCoi) {
        Write-Step "Dry run: install $facadeCoi into $projectRoot"
    }
    exit 0
}

Write-Step "Installing into $projectRoot"
Push-Location $projectRoot
try {
    & ccl install $Output
    if ($LASTEXITCODE -ne 0) {
        Write-Host "ccl install failed." -ForegroundColor Red
        exit 1
    }
    if ($Facades -and $facadeCoi) {
        & ccl install $facadeCoi
        if ($LASTEXITCODE -ne 0) {
            Write-Host "ccl install (facades) failed." -ForegroundColor Red
            exit 1
        }
    }
}
finally {
    Pop-Location
}

$installed = Join-Path $projectRoot ".purr\packages\$packageName"
if (Test-Path -LiteralPath $installed -PathType Container) {
    Write-Host ""
    Write-Host "Installed to $installed" -ForegroundColor Green
    Write-Host "Scripts can now call V12.World / V12.Components / V12.Assets / V12.Registry / V12.Script / V12.Log with no --bind." -ForegroundColor Green
}
