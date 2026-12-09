#!/usr/bin/env pwsh
# Regenerates Docs/worldml.xsd from the built V12 assemblies.
# Extra arguments go to WorldMLSchemaGen, for example:
#   ./tools/gen-worldml-schema.ps1 --probe V12-Samples/MyGame/bin/Release/net10.0

$ErrorActionPreference = 'Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    dotnet run --project tools/WorldMLSchemaGen -- --out Docs/worldml.xsd @args
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
finally {
    Pop-Location
}
