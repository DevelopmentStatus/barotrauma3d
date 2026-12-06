#requires -Version 5.1
<#
.SYNOPSIS
Starts a Barotrauma window that runs without Steam, for hosting a local multiplayer test that a normal (Steam) window
can join.

.DESCRIPTION
Two windows on one Steam account can't play together the usual way: with Steam running, Host Server only opens a Steam
peer-to-peer server, and a second window on the same account can't connect to itself through Steam.

The game only starts Steam when steam_api64.dll sits in its folder (SteamManager.SteamworksLibExists). This script keeps
a mirror of the game folder without that one file, at build\nosteam-game by default:
  * top-level files are hard links to the real ones (no copy), except steam_api64.dll;
  * Content, Data, LocalMods and the other folders are junctions to the real ones, so mods (Barotrauma 3D included),
    saves and content are shared;
  * config_player.xml and serversettings.xml are separate copies, refreshed from the real ones on every launch.
The window started from the mirror has no Steam, so Host Server there opens a plain server on UDP port 27015. Its copy
of serversettings.xml has RequireAuthentication="False" (a server without Steam can't check Steam logins, and the
no-Steam window has none to offer); the real serversettings.xml is never touched.

Then, in a normal Steam window: Join Server > Direct Join > 127.0.0.1:27015.

Hosting from the menu needs Steam in release builds (MainMenuScreen.CanHostServer), so the no-Steam window can't use
Host Server. -Server starts the dedicated server from the mirror instead, in its own console window: no Steam, so it
listens on UDP 27015, reads the mirror's serversettings.xml and loads the same mods. Both windows join it with
Direct Join > 127.0.0.1:27015. It has no owner: start a round by typing "start" in its console, or give a player
admin rights there with "giveperm <name>".

The mirror writes its own logs (barotrauma3d-workshop.log and crash reports) into its folder, so the two windows' logs
stay apart.

.EXAMPLE
.\Start-NoSteamInstance.ps1
Refreshes the mirror and starts the no-Steam window as player "NoSteam".

.EXAMPLE
.\Start-NoSteamInstance.ps1 -Server -NoClient
Starts only the no-Steam dedicated server, for windows that are already open.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string] $BarotraumaDirectory = 'A:\SteamLibrary\steamapps\common\Barotrauma',
    # Where the mirror lives. Must be on the same drive as the game (hard links) and outside the game folder.
    [string] $Mirror = (Join-Path $PSScriptRoot 'build\nosteam-game'),
    # Player name in the no-Steam window. The server refuses a name too similar to one already connected.
    [ValidatePattern('^[^"<>&]{1,32}$')]
    [string] $PlayerName = 'NoSteam',
    # Also start the dedicated server from the mirror (no Steam, UDP 27015), in its own console window.
    [switch] $Server,
    # Don't start the no-Steam game window (for example with -Server, when the windows are already open).
    [switch] $NoClient,
    # Only build or refresh the mirror; don't start anything.
    [switch] $NoLaunch
)

$ErrorActionPreference = 'Stop'
$game = (Resolve-Path -LiteralPath $BarotraumaDirectory).ProviderPath.TrimEnd('\')
if (-not (Test-Path -LiteralPath (Join-Path $game 'Barotrauma.exe') -PathType Leaf)) { throw "Barotrauma.exe not found in $game." }
$mirrorPath = [IO.Path]::GetFullPath($Mirror).TrimEnd('\')
$gamePrefix = $game + '\'
$mirrorPrefix = $mirrorPath + '\'
if ($mirrorPrefix.StartsWith($gamePrefix, [StringComparison]::OrdinalIgnoreCase) -or
    $gamePrefix.StartsWith($mirrorPrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'The mirror must be outside the game folder, and the game folder outside the mirror.'
}
if ([IO.Path]::GetPathRoot($mirrorPath) -ne [IO.Path]::GetPathRoot($game)) {
    throw "The mirror must be on the same drive as the game ($([IO.Path]::GetPathRoot($game))) so its files can be hard links."
}

# The mirror's exe and DLLs are replaced below; that fails while a window or server from the mirror is running.
# Then the existing mirror is used as it is.
$fromMirror = @(Get-Process -Name 'Barotrauma', 'DedicatedServer' -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($mirrorPrefix, [StringComparison]::OrdinalIgnoreCase) })
$refresh = $true
if ($fromMirror.Count -gt 0) {
    if (-not (Test-Path -LiteralPath (Join-Path $mirrorPath 'Barotrauma.exe') -PathType Leaf)) {
        throw "Something from $mirrorPath is running (process $($fromMirror.Id -join ', ')) but the mirror is incomplete. Close it first."
    }
    Write-Warning "Something from the mirror is running (process $($fromMirror.Id -join ', ')); using the mirror as it is, without refreshing it."
    $refresh = $false
}
$serverFromMirror = @($fromMirror | Where-Object { $_.ProcessName -eq 'DedicatedServer' })
$clientFromMirror = @($fromMirror | Where-Object { $_.ProcessName -eq 'Barotrauma' })

# Files the mirror keeps as its own copies (or leaves out entirely) instead of linking.
$ownCopies = @('config_player.xml', 'serversettings.xml')
$leftOut = @('steam_api64.dll')
function Test-OwnFile([string] $Name) {
    ($ownCopies -contains $Name) -or ($leftOut -contains $Name) -or $Name -like '*.log' -or $Name -like 'crashreport*'
}

if ($refresh -and $PSCmdlet.ShouldProcess($mirrorPath, 'Refresh the no-Steam mirror of the game folder')) {
    New-Item -ItemType Directory -Path $mirrorPath -Force | Out-Null

    # Top-level files: fresh hard links every time, so a game update is picked up.
    $linked = 0
    foreach ($file in Get-ChildItem -LiteralPath $game -File) {
        if (Test-OwnFile $file.Name) { continue }
        $target = Join-Path $mirrorPath $file.Name
        if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Force }
        New-Item -ItemType HardLink -Path $target -Target $file.FullName | Out-Null
        $linked++
    }
    foreach ($name in $leftOut) {
        $stray = Join-Path $mirrorPath $name
        if (Test-Path -LiteralPath $stray) { Remove-Item -LiteralPath $stray -Force }
    }
    # Links to files the game no longer has.
    foreach ($file in Get-ChildItem -LiteralPath $mirrorPath -File) {
        if (-not (Test-OwnFile $file.Name) -and -not (Test-Path -LiteralPath (Join-Path $game $file.Name))) {
            Remove-Item -LiteralPath $file.FullName -Force
        }
    }

    # Folders: junctions to the real ones. ServerLogs stays the mirror's own.
    foreach ($directory in Get-ChildItem -LiteralPath $game -Directory) {
        if ($directory.Name -eq 'ServerLogs') { continue }
        $target = Join-Path $mirrorPath $directory.Name
        if (Test-Path -LiteralPath $target) {
            $existing = Get-Item -LiteralPath $target -Force
            if (-not ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "$target is a real folder, not a junction to the game's. Move it away and run this again."
            }
            continue
        }
        New-Item -ItemType Junction -Path $target -Target $directory.FullName | Out-Null
    }

    # config_player.xml: the player's own, windowed and under another name.
    $config = [System.Xml.XmlDocument]::new()
    $config.PreserveWhitespace = $true
    $config.Load((Join-Path $game 'config_player.xml'))
    $graphics = $config.SelectSingleNode('/config/graphicssettings')
    if ($null -ne $graphics) {
        $graphics.SetAttribute('displaymode', 'Windowed')
        $graphics.SetAttribute('width', '1280')
        $graphics.SetAttribute('height', '720')
    }
    $config.DocumentElement.SetAttribute('pauseonfocuslost', 'false')
    $player = $config.SelectSingleNode('/config/player')
    if ($null -eq $player) {
        $player = $config.CreateElement('player')
        $config.DocumentElement.AppendChild($player) | Out-Null
    }
    $player.SetAttribute('name', $PlayerName)
    # Barotrauma 3D is always enabled here, even when the real config has dropped it (leaving a server switches the
    # client back to that server's package list, and the game saves it): the dedicated server only runs the 3D relay
    # when the package is enabled.
    $modPath = 'LocalMods/Barotrauma 3D/filelist.xml'
    if (Test-Path -LiteralPath (Join-Path $game $modPath) -PathType Leaf) {
        $packages = $config.SelectSingleNode('/config/contentpackages')
        if ($null -eq $packages) {
            $packages = $config.CreateElement('contentpackages')
            $config.DocumentElement.AppendChild($packages) | Out-Null
        }
        $regular = $packages.SelectSingleNode('regularpackages')
        if ($null -eq $regular) {
            $regular = $config.CreateElement('regularpackages')
            $packages.AppendChild($regular) | Out-Null
        }
        if ($null -eq $regular.SelectSingleNode("package[@path='$modPath']")) {
            $package = $config.CreateElement('package')
            $package.SetAttribute('path', $modPath)
            $regular.AppendChild($package) | Out-Null
        }
    }
    $config.Save((Join-Path $mirrorPath 'config_player.xml'))

    # serversettings.xml: the player's own, with the Steam login check off for this mirror only.
    $serverSettings = Join-Path $game 'serversettings.xml'
    if (Test-Path -LiteralPath $serverSettings -PathType Leaf) {
        $text = [IO.File]::ReadAllText($serverSettings)
        $text = [regex]::Replace($text, 'RequireAuthentication="(True|False)"', 'RequireAuthentication="False"',
            [Text.RegularExpressions.RegexOptions]::IgnoreCase)
        if ($text -notmatch 'RequireAuthentication="False"') {
            # No attribute yet: add it to the root element.
            $text = [regex]::Replace($text, '<serversettings\b', '<serversettings RequireAuthentication="False"', 'IgnoreCase')
        }
        [IO.File]::WriteAllText((Join-Path $mirrorPath 'serversettings.xml'), $text, [Text.UTF8Encoding]::new($true))
    }
    Write-Host "Mirror ready at $mirrorPath ($linked files linked, no steam_api64.dll)."
}
if ($NoLaunch) { return }

if ($Server) {
    $busy = @(Get-NetUDPEndpoint -LocalPort 27015 -ErrorAction SilentlyContinue)
    if ($serverFromMirror.Count -gt 0) {
        Write-Host "The no-Steam server is already running (process $($serverFromMirror.Id -join ', '))."
    } elseif ($busy.Count -gt 0) {
        throw "UDP port 27015 is already in use (process $(($busy.OwningProcess | Select-Object -Unique) -join ', ')). Close that server first."
    } else {
        $serverExe = Join-Path $mirrorPath 'DedicatedServer.exe'
        if (-not (Test-Path -LiteralPath $serverExe -PathType Leaf)) { throw "DedicatedServer.exe is missing from $mirrorPath." }
        $serverArgs = '-name "Barotrauma 3D test" -public False -nopassword -port 27015'
        if ($PSCmdlet.ShouldProcess($serverExe, "Start the no-Steam server with $serverArgs")) {
            $serverProcess = Start-Process -FilePath $serverExe -WorkingDirectory $mirrorPath -ArgumentList $serverArgs -PassThru
            # Wait for it to open the port, so the windows can join straight away.
            $deadline = (Get-Date).AddSeconds(60)
            while ((Get-Date) -lt $deadline -and -not $serverProcess.HasExited -and
                @(Get-NetUDPEndpoint -LocalPort 27015 -ErrorAction SilentlyContinue).Count -eq 0) {
                Start-Sleep -Milliseconds 500
            }
            if ($serverProcess.HasExited) { throw "The no-Steam server exited straight away (exit code $($serverProcess.ExitCode)). Check $mirrorPath\ServerLogs." }
            if (@(Get-NetUDPEndpoint -LocalPort 27015 -ErrorAction SilentlyContinue).Count -eq 0) {
                Write-Warning "The no-Steam server (process $($serverProcess.Id)) is running but hasn't opened UDP 27015 after a minute. Check its console window."
            } else {
                Write-Host "No-Steam server running (process $($serverProcess.Id)) on UDP 27015."
            }
            Write-Host 'Join it from any window: Join Server > Direct Join > 127.0.0.1:27015.'
            Write-Host 'It has no owner: type "start" in its console window to start a round, or "giveperm <name>" to make a player admin.'
        }
    }
}

if (-not $NoClient) {
    if ($clientFromMirror.Count -gt 0) {
        Write-Host "The no-Steam window is already open (process $($clientFromMirror.Id -join ', '))."
    } else {
        $exe = Join-Path $mirrorPath 'Barotrauma.exe'
        if ($PSCmdlet.ShouldProcess($exe, 'Start the no-Steam window')) {
            $process = Start-Process -FilePath $exe -WorkingDirectory $mirrorPath -PassThru
            Write-Host "Started the no-Steam Barotrauma window (process $($process.Id)) as `"$PlayerName`"."
            if (-not $Server) {
                Write-Host 'It can''t use Host Server (that needs Steam). Run this again with -Server -NoClient to start a server both windows can join.'
            }
            Write-Host "Its log: $(Join-Path $mirrorPath 'barotrauma3d-workshop.log')"
        }
    }
}
