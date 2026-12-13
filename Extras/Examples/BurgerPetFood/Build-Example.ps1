#requires -Version 5.1
<#
.SYNOPSIS
Builds the Burger Pet Food example mod and its zip, and with -Install copies it to the game's LocalMods.

.DESCRIPTION
Runs Tools\fit_burger.py in Blender to turn the downloaded burger GLB into Barotrauma3D\Models\Burger.glb, sized
for the pet food item's sprite. Then copies Source\ next to it into "Barotrauma 3D Burger Pet Food\" and zips that
folder as "Barotrauma 3D Burger Pet Food.zip" (unzip it into LocalMods). See docs/extending.md.

Enable the mod alongside Barotrauma 3D in the Mods tab, then in a round (F3):
  spawnitem food cursor

.PARAMETER Model
The downloaded burger GLB (https://sketchfab.com/3d-models/burger-1c74878aba264d42b74fc047c85a2d30).

.PARAMETER Blender
blender.exe. Defaults to the newest install under Program Files\Blender Foundation.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [switch] $Install,
    [string] $Model,
    [string] $Blender,
    [string] $BarotraumaDirectory = 'A:\SteamLibrary\steamapps\common\Barotrauma'
)

$ErrorActionPreference = 'Stop'
$packageName = 'Barotrauma 3D Burger Pet Food'
$workspace = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))
$output = Join-Path $PSScriptRoot $packageName
$zip = Join-Path $PSScriptRoot "$packageName.zip"
# The opaque area of the pet food sprite (pets.png 206,390,34,53): the model's bounds get this aspect.
$spriteWidth = 32
$spriteHeight = 51

if (-not $Model) { $Model = Join-Path $workspace 'resources\downloadedmodels\burger.glb' }
if (-not (Test-Path -LiteralPath $Model -PathType Leaf)) { throw "Missing the burger model $Model. Download it from Sketchfab (glTF) or pass -Model." }
if (-not $Blender) {
    $Blender = Get-ChildItem -Path (Join-Path $env:ProgramFiles 'Blender Foundation\*\blender.exe') -ErrorAction SilentlyContinue |
        Sort-Object { [version]($_.Directory.Name -replace '[^\d.]', '') } | Select-Object -Last 1 -ExpandProperty FullName
}
if (-not $Blender -or -not (Test-Path -LiteralPath $Blender -PathType Leaf)) { throw 'Blender not found. Pass -Blender <path to blender.exe>.' }

if (Test-Path -LiteralPath $output) {
    if (-not (Test-Path -LiteralPath (Join-Path $output 'filelist.xml') -PathType Leaf)) { throw "$output is not an earlier build." }
    Remove-Item -LiteralPath $output -Recurse -Force
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Source') -Destination $output -Recurse
$glb = Join-Path $output 'Barotrauma3D\Models\Burger.glb'
[IO.Directory]::CreateDirectory((Split-Path -Parent $glb)) | Out-Null

# Windows PowerShell turns a native program's stderr into errors, which 'Stop' would throw on: check the exit code instead.
$ErrorActionPreference = 'Continue'
$log = & $Blender --background --factory-startup --python (Join-Path $PSScriptRoot 'Tools\fit_burger.py') -- $Model $glb $spriteWidth $spriteHeight 2>&1
$ErrorActionPreference = 'Stop'
$log | Where-Object { "$_" -like 'fit_burger:*' } | ForEach-Object { Write-Host $_ }
if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $glb -PathType Leaf)) {
    $log | Select-Object -Last 20 | ForEach-Object { Write-Host $_ }
    throw 'Blender did not write Burger.glb.'
}

if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
# The zip holds the mod folder, so it unzips straight into LocalMods. Entries are added one by one because
# Windows PowerShell's ZipFile writes '\' separators, which other unzip tools don't treat as folders.
$archive = [IO.Compression.ZipFile]::Open($zip, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in Get-ChildItem -LiteralPath $output -Recurse -File) {
        $entry = $packageName + '/' + $file.FullName.Substring($output.Length + 1).Replace('\', '/')
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $entry, [IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
}
finally { $archive.Dispose() }
Write-Host "Built $packageName at $output"
Write-Host "Zipped it to $zip"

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
