#requires -Version 5.1
<#
.SYNOPSIS
Builds the Fingered Human example mod and its zip, and with -Install copies it to the game's LocalMods.

.DESCRIPTION
Runs Tools\build_fingered_human.py in Blender. It drives the Blender add-on's Custom Rig tool
(Tools\BlenderAddon) the way a modder would by hand:
- imports each stock human body;
- adds the Fingers preset (15 grip bones a hand) and a finger mesh per hand;
- records the b3d_grip pose, checks the rig, and exports Human_Male.glb and Human_Female.glb.

Source\ is copied into build\LocalMods\<mod name>\ first, and the bodies are exported there. That folder is then
zipped as "Barotrauma 3D Fingered Human.zip" (unzip it into LocalMods). See docs/custom-rigs.md.

.PARAMETER Blender
blender.exe (4.2 or later). Defaults to the newest install under Program Files\Blender Foundation.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [switch] $Install,
    [string] $Blender,
    [string] $BarotraumaDirectory = 'A:\SteamLibrary\steamapps\common\Barotrauma'
)

$ErrorActionPreference = 'Stop'
$packageName = 'Barotrauma 3D Fingered Human'
$workspace = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))
$staging = Join-Path $PSScriptRoot 'build'
$output = Join-Path $staging "LocalMods\$packageName"
$zip = Join-Path $PSScriptRoot "$packageName.zip"

if (-not $Blender) {
    $Blender = Get-ChildItem -Path (Join-Path $env:ProgramFiles 'Blender Foundation\*\blender.exe') -ErrorAction SilentlyContinue |
        Sort-Object { [version]($_.Directory.Name -replace '[^\d.]', '') } | Select-Object -Last 1 -ExpandProperty FullName
}
if (-not $Blender -or -not (Test-Path -LiteralPath $Blender -PathType Leaf)) { throw 'Blender not found. Pass -Blender <path to blender.exe>.' }

if (Test-Path -LiteralPath $output) {
    if (-not (Test-Path -LiteralPath (Join-Path $output 'filelist.xml') -PathType Leaf)) { throw "$output is not an earlier build." }
    Remove-Item -LiteralPath $output -Recurse -Force
}
[IO.Directory]::CreateDirectory((Split-Path -Parent $output)) | Out-Null
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Source') -Destination $output -Recurse

# Windows PowerShell turns a native program's stderr into errors, which 'Stop' would throw on: check the exit code instead.
$ErrorActionPreference = 'Continue'
$log = & $Blender --background --factory-startup --python-exit-code 1 --python (Join-Path $PSScriptRoot 'Tools\build_fingered_human.py') -- `
    (Join-Path $workspace 'Tools\BlenderAddon') $workspace $staging $packageName 2>&1
$ErrorActionPreference = 'Stop'
$log | Where-Object { "$_" -like 'build_fingered_human:*' } | ForEach-Object { Write-Host $_ }
$bodies = 'Male', 'Female' | ForEach-Object { Join-Path $output "Barotrauma3D\Models\Characters\Human_$_.glb" }
if ($LASTEXITCODE -ne 0 -or ($bodies | Where-Object { -not (Test-Path -LiteralPath $_ -PathType Leaf) })) {
    $log | Select-Object -Last 20 | ForEach-Object { Write-Host $_ }
    throw 'Blender did not write both bodies.'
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
