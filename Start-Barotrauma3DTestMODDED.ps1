# Starts the Barotrauma 3D test sandbox with Studio-exported mods loaded.
# The sandbox copy of the game does not include LocalMods, so this passes the mod folders through
# BAROTRAUMA3D_EXTENSIONS (later folders win). Every other argument goes to Start-Barotrauma3DTest.ps1,
# for example: .\Start-Barotrauma3DTestMODDED.ps1 -Corridor
# Extra folders: .\Start-Barotrauma3DTestMODDED.ps1 -Mods 'A:\path\to\Mod One','A:\path\to\Mod Two' -Corridor

param(
    [string[]] $Mods = @('A:\SteamLibrary\steamapps\common\Barotrauma\LocalMods\My 3D Models'),
    [Parameter(ValueFromRemainingArguments = $true)]
    [object[]] $TestArguments
)

$ErrorActionPreference = 'Stop'
$folders = foreach ($mod in $Mods) {
    if (-not (Test-Path -LiteralPath $mod -PathType Container)) { throw "Mod folder not found: $mod" }
    (Resolve-Path -LiteralPath $mod).ProviderPath
}
$previous = $env:BAROTRAUMA3D_EXTENSIONS
$env:BAROTRAUMA3D_EXTENSIONS = $folders -join ';'
Write-Host "Loading Barotrauma 3D extensions: $env:BAROTRAUMA3D_EXTENSIONS"
# Turn the remaining "-Name [value]" tokens into named parameters (a bare -Name is a switch).
$named = @{}
for ($i = 0; $i -lt $TestArguments.Count; $i++) {
    $token = [string]$TestArguments[$i]
    if (-not $token.StartsWith('-')) { throw "Unexpected argument '$token'. Pass test options by name, for example -Submarine Orca." }
    $name = $token.TrimStart('-').TrimEnd(':')
    $next = if ($i + 1 -lt $TestArguments.Count) { $TestArguments[$i + 1] } else { $null }
    if ($null -ne $next -and -not ([string]$next).StartsWith('-')) {
        $named[$name] = $next
        $i++
    } else {
        $named[$name] = $true
    }
}
try {
    & (Join-Path $PSScriptRoot 'Start-Barotrauma3DTest.ps1') @named
}
finally {
    $env:BAROTRAUMA3D_EXTENSIONS = $previous
}
