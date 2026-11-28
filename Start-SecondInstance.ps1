#requires -Version 5.1
<#
.SYNOPSIS
Starts a second Barotrauma window that joins a server on this PC, for multiplayer testing with two players.

.DESCRIPTION
Host a server from the first window first (Host Server, default port 27015). This script then starts another copy of
Barotrauma straight from the game folder and connects it to localhost under a different player name. Both windows use
the same LocalMods and settings, so both have Barotrauma 3D (and the optional server relay sees two 3D players).

Both windows log in to Steam with the same account. The server's Steam check is expected to refuse the second login,
which shows up as "authentication failed". -ServerAuthentication Off turns that check off in serversettings.xml so the
second window joins under its name alone; it only takes effect the next time a server starts. Turn it back on with
-ServerAuthentication On -NoLaunch when you are done: with it off, anyone who can reach that server can join without a
Steam check.

.EXAMPLE
.\Start-SecondInstance.ps1
Joins the server hosted on this PC as "client2".

.EXAMPLE
.\Start-SecondInstance.ps1 -ServerAuthentication Off
Turns the server's Steam check off (host the server after this), then joins.

.EXAMPLE
.\Start-SecondInstance.ps1 -ServerAuthentication On -NoLaunch
Turns the server's Steam check back on without starting anything.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string] $BarotraumaDirectory = 'A:\SteamLibrary\steamapps\common\Barotrauma',
    # Server to join: a host name or address, optionally with :port (default port 27015).
    [ValidateNotNullOrEmpty()]
    # An IP address is safest: the game's -connect parser doesn't look up host names.
    [string] $Server = '127.0.0.1:27015',
    # Player name for the second window. The server refuses a name too similar to one already connected.
    [ValidatePattern('^[^"]{1,32}$')]
    [string] $Username = 'client2',
    # Keep: leave serversettings.xml alone. Off/On: set RequireAuthentication before launching.
    [ValidateSet('Keep', 'Off', 'On')]
    [string] $ServerAuthentication = 'Keep',
    # Only change the setting; don't start a window.
    [switch] $NoLaunch
)

$ErrorActionPreference = 'Stop'
$game = (Resolve-Path -LiteralPath $BarotraumaDirectory).ProviderPath
$exe = Join-Path $game 'Barotrauma.exe'
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw "Barotrauma.exe not found in $game." }
if ($NoLaunch -and $ServerAuthentication -eq 'Keep') { throw 'Nothing to do: -NoLaunch needs -ServerAuthentication On or Off.' }

$serverRunning = @(Get-Process -Name 'DedicatedServer' -ErrorAction SilentlyContinue).Count -gt 0

if ($ServerAuthentication -ne 'Keep') {
    $settingsPath = Join-Path $game 'serversettings.xml'
    if (-not (Test-Path -LiteralPath $settingsPath -PathType Leaf)) {
        throw "No serversettings.xml in $game yet. Host a server once from the menu so the game creates it."
    }
    $wanted = if ($ServerAuthentication -eq 'On') { 'True' } else { 'False' }
    $text = [IO.File]::ReadAllText($settingsPath)
    $pattern = 'RequireAuthentication="(True|False)"'
    $match = [regex]::Match($text, $pattern, [Text.RegularExpressions.RegexOptions]::IgnoreCase)
    if (-not $match.Success) { throw "serversettings.xml has no RequireAuthentication attribute; not changing it." }
    if ($match.Groups[1].Value -eq $wanted) {
        Write-Host "Server authentication is already $ServerAuthentication (RequireAuthentication=`"$wanted`")."
    } elseif ($PSCmdlet.ShouldProcess($settingsPath, "Set RequireAuthentication to $wanted")) {
        # One backup of the original, kept across runs so the first state is never lost.
        $backup = "$settingsPath.before-second-instance"
        if (-not (Test-Path -LiteralPath $backup)) { Copy-Item -LiteralPath $settingsPath -Destination $backup }
        # Only this attribute changes; the rest of the file stays byte for byte as the game wrote it.
        $updated = $text.Substring(0, $match.Index) + "RequireAuthentication=`"$wanted`"" + $text.Substring($match.Index + $match.Length)
        $bytes = [IO.File]::ReadAllBytes($settingsPath)
        $hadBom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
        [IO.File]::WriteAllText($settingsPath, $updated, [Text.UTF8Encoding]::new($hadBom))
        Write-Host "Set RequireAuthentication=`"$wanted`" in $settingsPath (original kept at $backup)."
        if ($ServerAuthentication -eq 'Off') {
            Write-Warning 'While this is off, players can join that server without a Steam check. Turn it back on with -ServerAuthentication On -NoLaunch.'
        }
        if ($serverRunning) {
            Write-Warning 'A server is already running and read the old value when it started. Close it and host again for the change to apply. (It may also write its settings back when it closes; run this again after that if so.)'
        }
    }
}
if ($NoLaunch) { return }

if (-not $serverRunning -and $Server -match '^(localhost|127\.0\.0\.1)(:\d+)?$') {
    Write-Warning 'No DedicatedServer process is running on this PC. Host a server from the first window (Host Server) first, or the second window has nothing to join.'
}

# Barotrauma reads "-connect <server name> <endpoint>" only as the first arguments.
$arguments = "-connect local $Server -username `"$Username`" -skipintro"
if ($PSCmdlet.ShouldProcess($exe, "Start with $arguments")) {
    $process = Start-Process -FilePath $exe -WorkingDirectory $game -ArgumentList $arguments -PassThru
    Write-Host "Started the second Barotrauma window (process $($process.Id)) joining $Server as `"$Username`"."
    Write-Host 'Run both windows in windowed mode; each only takes mouse and keyboard input while it has focus.'
    Write-Host "Both windows write to the same $(Join-Path $game 'barotrauma3d-workshop.log')."
}
