#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory, Position = 0)]
    [ValidateSet('Outposts', 'Mule', 'Encounters', 'Turrets', 'Farming', 'Engines', 'Fixtures')]
    [string] $Scenario,
    [ValidateSet('Plan', 'Launch', 'Prepare', 'Check')]
    [string] $Action = 'Plan',
    [string] $BarotraumaDirectory,
    [switch] $Capture
)

$ErrorActionPreference = 'Stop'
$workspace = Split-Path -Parent $PSScriptRoot
$game = Join-Path $workspace 'build\test-game'
$launcher = Join-Path $workspace 'Start-Barotrauma3DTest.ps1'
$send = Join-Path $workspace 'Send-Barotrauma3DDebugCommand.ps1'
$scenarios = @{
    Outposts = @{
        Launch = @{ Campaign = $true }
        Console = @('enablecheats', 'togglecampaignteleport')
        Diagnostics = @('rooms', 'exterior', 'target')
        Steps = @(
            'Start a fresh campaign at Meltwater. Walk through the dock in both directions, undock, and approach the checkpoint.',
            'Alt-double-click Uusi-Turcu and New Iapetus on the campaign map if available. Check farm and shipyard props, walls, hatches, and interaction hints.',
            'Repeat the docking walk with a large or offset-port sub that causes the game to add an extension. Check both joins for clipping, blocked movement, and flooding.'
        )
    }
    Mule = @{
        Launch = @{ Mule = $true }
        Diagnostics = @('rooms', 'exterior', 'props')
        Steps = @('Walk the Mule from bow to stern. Swim outside and re-enter through an open hatch. Check deck and wall collision, doors, target labels, and exterior alignment.')
    }
    Encounters = @{
        Launch = @{ Campaign = $true }
        Console = @('enablecheats', 'unlockmission coalitiontransportencounter1', 'unlockmission coalitioncaveencounter1')
        Diagnostics = @('rooms', 'exterior', 'target')
        Steps = @(
            'Select the unlocked transport or mining encounter on an adjacent route. Run transport and mining on separate departures.',
            'Approach the NPC sub and board it. Check geometry, collision, and target labels during entry, then return to your own sub. Run Check inside each sub to record its scene.'
        )
    }
    Turrets = @{
        Launch = @{ Campaign = $true }
        Console = @('enablecheats', 'spawnitem pulselaserammobox_emp inventory', 'spawnitem pulselaserammobox_overcharge inventory')
        Diagnostics = @('turret', 'vfx')
        Steps = @(
            'Use the upgrade vendor Customize tab to swap a turret for a Pulse Laser. Enter the linked periscope from 3D and check that the replacement model, barrel, and aim agree.',
            'Load and fire each ammo type separately. Check for blue EMP and orange Overcharged effects, including the beam and impact. Check while using the periscope.'
        )
    }
    Farming = @{
        Setup = @(
            'spawnitem largeplanter inventory', 'spawnitem tobaccovineseed inventory',
            'spawnitem plantergoggles inventory', 'spawnitem memorycomponent inventory',
            'spawnitem screwdriver inventory', 'spawnitem redwire inventory'
        )
        Diagnostics = @('target', 'wiring', 'models')
        Steps = @(
            'Prepare in an open interior room to attach and seed a large planter. Equip the goggles, inspect the plant, wire an output to the memory component, and empty the box.',
            'Attach a wall component twice in different spots, once with Alt and once without. Aim between grid points and compare the placement preview with the final position.'
        )
    }
    Engines = @{
        Launch = @{ Campaign = $true }
        Diagnostics = @('target', 'props', 'vfx')
        Steps = @(
            'Load a staged campaign save using a test sub with a powered item that combines Engine and Turret components, with RotationAffectsThrustDirection enabled.',
            'Apply thrust and aim the engine to at least two angles. Check the model against the actual thrust direction and the exhaust origin and angle.',
            'Repeat with engine particles disabled in the fixture and verify that no exhaust is rendered.'
        )
    }
    Fixtures = @{
        Console = @('enablecheats', 'spawnitem ethanolpowergenerator cursor', 'spawnitem intakevent cursor', 'spawnitem ethanol inventory', 'spawnitem growlight inventory')
        Diagnostics = @('target', 'props', 'lighting')
        Steps = @(
            'Use F8 to switch to 2D before entering the commands. Point at different clear spots inside the sub when spawning the generator and vent. Return to 3D, target the generator, and refuel it. Check the vent for wall alignment.',
            'Attach and power the grow light, then compare room lighting with the light on and off. Equip the planter goggles in the Farming scenario.'
        )
    }
}
$test = $scenarios[$Scenario]

function Send-Command([string] $Command) {
    $response = (& $send $Command | Out-String).Trim()
    if ($response -match '(?im)^(Rejected|Failed|Command failed|Error|Unknown command|Could not find|Item .* not found|Use the in-game console|The 3D .*unavailable)') {
        throw "$Command returned $response"
    }
    Write-Output "$Command -> $response"
}

function Show-Steps {
    for ($index = 0; $index -lt $test.Steps.Count; $index++) {
        Write-Output "$($index + 1). $($test.Steps[$index])"
    }
}

if ($Action -eq 'Plan') {
    Show-Steps
    return
}

if ($Action -eq 'Launch') {
    $options = @{}
    foreach ($key in $test.Launch.Keys) { $options[$key] = $test.Launch[$key] }
    if ($BarotraumaDirectory) { $options.BarotraumaDirectory = $BarotraumaDirectory }
    & $launcher @options
    Show-Steps
    return
}

if (-not (Get-Process -Name Barotrauma -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -eq (Join-Path $game 'Barotrauma.exe') })) {
    throw 'Launch this scenario and enter an offline round before using Prepare or Check.'
}

if ($Action -eq 'Prepare') {
    $round = Send-Command ':status'
    if ($round -notmatch 'Player controlled: True') { throw "Take control of a character first. $round" }
    Write-Output $round
    Send-Command ':3d ship'
    if ($test.Setup) {
        Send-Command 'enablecheats'
        foreach ($command in $test.Setup) { Send-Command $command }
        if ($Scenario -eq 'Farming') {
            $garden = Send-Command ':3d garden'
            Write-Output $garden
            if ($garden -notmatch 'seed planted') { throw 'The garden fixture was not planted. Check the console and inventory.' }
        }
    }
    if ($test.Console) {
        Write-Output 'Enter these commands in the in-game console (F3) in the listed order.'
        $test.Console | Write-Output
    }
    Show-Steps
    return
}

$output = Join-Path $workspace 'build\update115-playtests'
New-Item -ItemType Directory -Path $output -Force | Out-Null
$prefix = "$($Scenario.ToLowerInvariant())-$(Get-Date -Format 'yyyyMMdd-HHmmss-fff')"
$report = Join-Path $output "$prefix.txt"
$status = Send-Command ':3d status'
if ($status -notmatch 'View: Ship\. 3D frames: [1-9]\d*' -or $status -match 'Last error:') {
    throw "Enable the 3D ship view or run Prepare before checking. $status"
}
$status | Tee-Object -FilePath $report
$scene = Send-Command ':3d shipinfo'
if ($scene -notmatch ': [1-9]\d* hulls,' -or ($Scenario -eq 'Mule' -and $scene -notmatch 'shipinfo -> Mule:')) {
    throw "The expected interior is not loaded. $scene"
}
$scene | Tee-Object -FilePath $report -Append
foreach ($command in $test.Diagnostics) {
    Send-Command ":3d $command" | Tee-Object -FilePath $report -Append
}

if ($Capture) {
    $files = @('humpback-ship.png', 'outpost-3d.png', 'r29-ship.png') |
        ForEach-Object { Join-Path $game $_ }
    $before = @{}
    foreach ($path in $files) { $before[$path] = [IO.File]::GetLastWriteTimeUtc($path) }
    Send-Command ':3d capture'
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    do {
        foreach ($path in $files) {
            if ([IO.File]::GetLastWriteTimeUtc($path) -le $before[$path]) { continue }
            try { $source = [IO.File]::OpenRead($path) } catch [IO.IOException] { continue }
            try {
                $imagePath = Join-Path $output "$prefix.png"
                $image = [IO.File]::Create($imagePath)
                try { $source.CopyTo($image) } finally { $image.Dispose() }
                Write-Output "Saved screenshot to $imagePath"
            } finally { $source.Dispose() }
            break
        }
        if ($imagePath) { break }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    if (-not $imagePath) { throw 'The renderer did not save a new screenshot within 10 seconds.' }
}

Write-Output "Saved diagnostics to $report"
Show-Steps
