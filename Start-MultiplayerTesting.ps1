#requires -Version 5.1
<#
.SYNOPSIS
Starts a local multiplayer test: the no-Steam dedicated server (with Barotrauma 3D and its relay), a Steam game window
and a no-Steam game window.

.DESCRIPTION
Uses Start-NoSteamInstance.ps1 for the server and the no-Steam window (see that script for how the mirror works), then
starts the normal Steam window from the game folder. No window joins on its own: join each one by hand with
Join Server > Direct Join > 127.0.0.1:27015, then type "start" in the server's console window.

Windows or a server that are already running are left alone, unless -Restart closes them first.

.EXAMPLE
.\Start-MultiplayerTesting.ps1 -Restart
Closes every Barotrauma window and server, then starts all three again.
#>
[CmdletBinding()]
param(
    [string] $BarotraumaDirectory = 'A:\SteamLibrary\steamapps\common\Barotrauma',
    # Player name in the no-Steam window.
    [string] $PlayerName = 'NoSteam',
    # Close all running Barotrauma windows and dedicated servers first.
    [switch] $Restart
)

$ErrorActionPreference = 'Stop'
$game = (Resolve-Path -LiteralPath $BarotraumaDirectory).ProviderPath.TrimEnd('\')
$steamExe = Join-Path $game 'Barotrauma.exe'
if (-not (Test-Path -LiteralPath $steamExe -PathType Leaf)) { throw "Barotrauma.exe not found in $game." }

if ($Restart) {
    $running = @(Get-Process -Name 'Barotrauma', 'DedicatedServer' -ErrorAction SilentlyContinue)
    if ($running.Count -gt 0) {
        Write-Host "Closing $($running.Count) Barotrauma process(es): $($running.Id -join ', ')."
        $running | Stop-Process -Force
        $running | Wait-Process -Timeout 30 -ErrorAction SilentlyContinue
    }
}

# Server and no-Steam window (refreshes the mirror and re-enables Barotrauma 3D in its config first).
& (Join-Path $PSScriptRoot 'Start-NoSteamInstance.ps1') -BarotraumaDirectory $game -PlayerName $PlayerName -Server

# Steam window, from the real game folder.
$steamWindow = @(Get-Process -Name 'Barotrauma' -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path -ieq $steamExe })
if ($steamWindow.Count -gt 0) {
    Write-Host "The Steam window is already open (process $($steamWindow.Id -join ', '))."
} else {
    $process = Start-Process -FilePath $steamExe -WorkingDirectory $game -PassThru
    Write-Host "Started the Steam Barotrauma window (process $($process.Id))."
    Write-Host "Its log: $(Join-Path $game 'barotrauma3d-workshop.log')"
}

Write-Host ''
Write-Host 'Join from both windows: Join Server > Direct Join > 127.0.0.1:27015. Then type "start" in the server console.'
