#requires -Version 5.1
<#
.SYNOPSIS
Builds the public modding site (site\ plus the example files) into site\_build, and with -Push publishes it.

.DESCRIPTION
The site lives in its own public repository so this repository can stay private. -Push clones that repository
into site\_publish (once), replaces its contents with the build, commits and pushes. GitHub Pages serves the
repository's main branch root.
#>
[CmdletBinding()]
param(
    [switch] $Push,
    [string] $Repository = 'DevelopmentStatus/barotrauma3d-docs'
)

$ErrorActionPreference = 'Stop'
$workspace = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$build = Join-Path $PSScriptRoot '_build'
$example = Join-Path $workspace 'Extras\Examples\ExtensionTemplate'

if (Test-Path -LiteralPath $build) {
    $existing = Get-Item -LiteralPath $build -Force
    if ($existing.FullName -ne $build -or -not $existing.PSIsContainer -or
        ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Expected a regular build directory at $build."
    }
    Remove-Item -LiteralPath $existing.FullName -Recurse -Force
}
New-Item -ItemType Directory -Path $build | Out-Null
foreach ($name in 'index.html', 'api.html', 'style.css', 'files', 'builder', 'vendor') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination $build -Recurse
}
$downloads = @{
    'b3d_export.py'      = 'Tools\b3d_export.py'
    'filelist.xml'       = 'Source\filelist.xml'
    'ExampleItems.xml'   = 'Source\Items\ExampleItems.xml'
    'Barotrauma3D.xml'   = 'Source\Barotrauma3D\Barotrauma3D.xml'
}
foreach ($entry in $downloads.GetEnumerator()) {
    Copy-Item -LiteralPath (Join-Path $example $entry.Value) -Destination (Join-Path $build "files\$($entry.Key)")
}

# These are the locations supported by the packaged renderer.
$models = Join-Path $workspace 'ModFiles\Models'
$paths = foreach ($file in (Get-ChildItem -LiteralPath $models -Recurse -File -Filter '*.glb')) {
    $path = $file.FullName.Substring($models.Length + 1).Replace('\', '/')
    if ($path -match '^Props/(?!Refs/)(?:[^/]+/)?[^/]+\.glb$' -or
        $path -match '^Characters/(?:[^/]+|(?:Outfits|Headgear)/[^/]+)\.glb$' -or
        $path -match '^Characters/(?:Hair|Beard|FaceAttachment)_(?:Male|Female)/\d+_\d+\.glb$' -or
        $path -match '^Items/([^/]+)/\1\.glb$' -or
        $path -match '^Characters/Creatures/([^/]+)/\1(?:_LOD[1-3])?\.glb$') {
        $path
    }
}
@(
    'Barotrauma 3D stock model paths'
    'Paths are relative to Barotrauma3D/Models/ inside your companion mod.'
    'Prop replacement uses the exported node name. A cosmetic needs matching sheet_index metadata.'
    ''
    $paths | Sort-Object
) | Set-Content -LiteralPath (Join-Path $build 'files\ModelPaths.txt') -Encoding UTF8

# The ready-made burger mod. Its zip is built by Extras\Examples\BurgerPetFood\Build-Example.ps1 (it needs Blender).
$burger = Join-Path $workspace 'Extras\Examples\BurgerPetFood\Barotrauma 3D Burger Pet Food.zip'
if (-not (Test-Path -LiteralPath $burger -PathType Leaf)) { throw "Missing $burger. Run Extras\Examples\BurgerPetFood\Build-Example.ps1 first." }
Copy-Item -LiteralPath $burger -Destination (Join-Path $build 'files\BurgerPetFood.zip')

# The XML-only grip and pose examples, each zipped with its package folder at the root.
# Entries are written with forward slashes (Compress-Archive on PowerShell 5.1 writes backslashes).
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
foreach ($name in 'StockCrateGrip', 'StockGuitarStrum', 'StockHatchPose') {
    $source = (Resolve-Path -LiteralPath (Join-Path $workspace "Extras\Examples\$name\Source")).Path
    $package = ([xml](Get-Content -LiteralPath (Join-Path $source 'filelist.xml') -Raw)).contentpackage.name
    $zip = [IO.Compression.ZipFile]::Open((Join-Path $build "files\$name.zip"), [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in (Get-ChildItem -LiteralPath $source -Recurse -File)) {
            $entry = "$package/" + $file.FullName.Substring($source.Length + 1).Replace('\', '/')
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file.FullName, $entry)
        }
    }
    finally { $zip.Dispose() }
}

# The Blender add-on, zipped with its package folder at the root (installs on Blender 4.2 and later).
$previewHost = Join-Path $workspace 'build\studio-release-preview'
dotnet publish (Join-Path $workspace 'Tools\StudioPreviewHost') -c Release -o $previewHost
if ($LASTEXITCODE -ne 0) { throw 'Could not build the Blender character preview host.' }
python (Join-Path $workspace 'Tools\BlenderAddon\Build-Addon.py') (Join-Path $build 'files\barotrauma3d_tools.zip') --preview-host $previewHost
if ($LASTEXITCODE -ne 0) { throw 'Could not build the Blender add-on ZIP.' }

python (Join-Path $workspace 'Extras\Examples\ModelStarter\Build-Example.py') (Join-Path $build 'files\ModelStarter.zip')
if ($LASTEXITCODE -ne 0) { throw 'Could not build the model starter ZIP.' }

# Serve the files as they are; no Jekyll processing.
New-Item -ItemType File -Path (Join-Path $build '.nojekyll') | Out-Null
Write-Host "Built the site at $build"

if (-not $Push) { return }

$clone = Join-Path $PSScriptRoot '_publish'
if (-not (Test-Path -LiteralPath (Join-Path $clone '.git'))) {
    git clone "https://github.com/$Repository.git" $clone
    if ($LASTEXITCODE -ne 0) { throw "Could not clone $Repository." }
    # Commit as the same identity as this repository (its GitHub noreply address).
    git -C $clone config user.name (git -C $workspace config user.name)
    git -C $clone config user.email (git -C $workspace config user.email)
    git -C $clone config core.autocrlf false
}
Get-ChildItem -LiteralPath $clone -Force | Where-Object Name -ne '.git' | Remove-Item -Recurse -Force
Get-ChildItem -LiteralPath $build -Force | Copy-Item -Destination $clone -Recurse
git -C $clone add -A
if (-not (git -C $clone status --porcelain)) { Write-Host 'The site is already up to date.'; return }
git -C $clone commit -m 'Update the modding site' | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Commit failed.' }
git -C $clone push origin HEAD:main
if ($LASTEXITCODE -ne 0) { throw 'Push failed.' }
Write-Host "Pushed the site to $Repository"
