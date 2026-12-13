#requires -Version 5.1
<#
.SYNOPSIS
Builds the example Barotrauma 3D extension mod, and with -Install copies it to the game's LocalMods.

.DESCRIPTION
Copies Source\ to "Barotrauma 3D Example Extension\" and adds two stand-in GLBs taken from Barotrauma 3D's own
crates, so the example shows the attribute and folder-convention routes without committing duplicate models.
See docs/extending.md. Enable the mod alongside Barotrauma 3D in the Mods tab (either order works), then in a round:
  spawnitem b3dexample_attributecrate inventory
  b3d extensions
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [switch] $Install,
    [string] $BarotraumaDirectory = 'A:\SteamLibrary\steamapps\common\Barotrauma'
)

$ErrorActionPreference = 'Stop'
$packageName = 'Barotrauma 3D Example Extension'
$workspace = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))
$items = Join-Path $workspace 'ModFiles\Models\Items'
$output = Join-Path $PSScriptRoot $packageName

$models = @{
    # b3d_model="%ModDir%/Barotrauma3D/Models/ExampleCrate.glb" on b3dexample_attributecrate
    'Barotrauma3D\Models\ExampleCrate.glb' = (Join-Path $items 'explosivecrate\explosivecrate.glb')
    # Found by name: Items/<identifier>/<identifier>.glb
    'Barotrauma3D\Models\Items\b3dexample_conventioncrate\b3dexample_conventioncrate.glb' = (Join-Path $items 'metalcrate\metalcrate.glb')
}
foreach ($source in $models.Values) {
    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw "Missing stand-in model $source." }
}

if (Test-Path -LiteralPath $output) {
    if (-not (Test-Path -LiteralPath (Join-Path $output 'filelist.xml') -PathType Leaf)) { throw "$output is not an earlier build." }
    Remove-Item -LiteralPath $output -Recurse -Force
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Source') -Destination $output -Recurse
foreach ($entry in $models.GetEnumerator()) {
    $destination = Join-Path $output $entry.Key
    [IO.Directory]::CreateDirectory((Split-Path -Parent $destination)) | Out-Null
    Copy-Item -LiteralPath $entry.Value -Destination $destination
}
Write-Host "Built $packageName at $output"

if ($Install) {
    $localMods = Join-Path (Resolve-Path -LiteralPath $BarotraumaDirectory).ProviderPath 'LocalMods'
    $destination = Join-Path $localMods $packageName
    if (Test-Path -LiteralPath $destination) {
        $manifest = Join-Path $destination 'filelist.xml'
        if (-not (Test-Path -LiteralPath $manifest -PathType Leaf) -or -not (Select-String -LiteralPath $manifest -SimpleMatch $packageName -Quiet)) {
            throw "An unrelated item already exists at $destination."
        }
    }
    if ($PSCmdlet.ShouldProcess($destination, "Install $packageName")) {
        if (Test-Path -LiteralPath $destination) { Remove-Item -LiteralPath $destination -Recurse -Force }
        Copy-Item -LiteralPath $output -Destination $destination -Recurse
        Write-Host "Installed $packageName at $destination"
    }
}
