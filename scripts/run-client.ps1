[CmdletBinding()]
param(
    [string]$Demo = 'MultiplayerDemo',
    [Alias('Server')][string]$HostAddress = '127.0.0.1',
    [int]$Port = 7777,
    [ValidateSet('auto', 'on', 'off')][string]$Xr = 'auto',
    [switch]$UseGame,
    [string]$Exe,
    [string]$Pak,
    [string]$LogDir,
    [switch]$DebugInput,
    [switch]$Headless,
    [switch]$HotReload,
    [switch]$NoWait,
    [switch]$NoLog,
    [switch]$DryRun,
    [string[]]$Arguments = @()
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'v12-common.ps1')

$launch = Resolve-V12DemoLaunch -Demo $Demo -UseGame:$UseGame -Exe $Exe -Pak $Pak -Xr $Xr -Headless:$Headless -HotReload:$HotReload
$logPrefix = if ($NoLog) { $null } else { New-V12LogPrefix -LogDir $LogDir -Name "client-$Demo" }

# App-specific switches go after the engine args; see GameRoot.LaunchArguments.
$launchArgs = @($launch.Arguments) + @(Expand-V12ArgumentList $Arguments)
$launch.Arguments = $launchArgs

Show-V12Launch -Launch $launch -Mode 'client' -Port $Port -LogPrefix $logPrefix
Show-V12FreshnessWarning -Launch $launch
Write-Host ("  server:  {0}:{1}" -f $HostAddress, $Port)
Write-Host ''
if ($DryRun) { return }

$process = Start-V12Process `
    -Exe $launch.Exe `
    -Arguments $launchArgs `
    -WorkingDirectory $launch.WorkingDirectory `
    -Mode 'client' `
    -HostAddress $HostAddress `
    -Port $Port `
    -DebugInput:$DebugInput `
    -LogPrefix $logPrefix

Write-Host ("  pid:     {0}" -f $process.Id)
Write-Host ''

if ($NoWait) {
    Write-Host 'Started in the background. Close the game window or stop the PID when done.'
    return
}

try {
    Wait-V12Process $process
}
finally {
    Stop-V12Process $process
}
if ($logPrefix) { Show-V12LogTail "$logPrefix.out" }
