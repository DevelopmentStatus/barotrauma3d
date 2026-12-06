#requires -Version 5.1
[CmdletBinding()]
param(
    [string] $BarotraumaDirectory = 'A:\SteamLibrary\steamapps\common\Barotrauma',
    [ValidateNotNullOrEmpty()]
    [string] $ModVersion = '0.1.3',
    [string] $OpenXrLoaderPath
)

$ErrorActionPreference = 'Stop'
$game = (Resolve-Path -LiteralPath $BarotraumaDirectory).ProviderPath
$gameVersion = (Get-Item -LiteralPath (Join-Path $game 'Barotrauma.dll')).VersionInfo.FileVersion
$loader = if ($OpenXrLoaderPath) {
    $file = Get-Item -LiteralPath $OpenXrLoaderPath
    if ($file.PSIsContainer -or $file.Name -ne 'openxr_loader.dll') {
        throw '-OpenXrLoaderPath must point to an existing openxr_loader.dll file.'
    }
    $file.FullName
}

$project = Join-Path $PSScriptRoot 'Source/Barotrauma3D.VR.csproj'
$template = Join-Path $PSScriptRoot 'Package'
$root = Join-Path $PSScriptRoot 'build'
[IO.Directory]::CreateDirectory($root) | Out-Null
if ((Get-Item -LiteralPath $root -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
    throw "The build output must be a regular directory at $root."
}
$stage = Join-Path $root ('.stage-' + [guid]::NewGuid().ToString('N'))
$package = Join-Path $stage 'package'
$assemblyDirectory = Join-Path $package 'bin/Client/Windows'
$output = Join-Path $root 'Barotrauma 3D VR'
$previous = Join-Path $stage 'previous'
[IO.Directory]::CreateDirectory($assemblyDirectory) | Out-Null

try {
    # The client has no NuGet dependencies. Restrict restore to a local source.
    dotnet build $project --configuration Release --artifacts-path (Join-Path $stage 'artifacts') `
        --output $assemblyDirectory --source $template '-p:NuGetAudit=false' `
        "-p:BarotraumaDirectory=$game" "-p:GameVersion=$gameVersion" "-p:ModVersion=$ModVersion" '-p:DebugType=None'
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $assemblyDirectory 'Barotrauma3D.VR.dll') -PathType Leaf)) {
        throw 'The VR plugin build failed.'
    }

    Copy-Item -LiteralPath (Join-Path $template 'PluginInfo.xml') -Destination $package
    [xml] $manifest = Get-Content -LiteralPath (Join-Path $template 'filelist.xml') -Raw
    $manifest.DocumentElement.SetAttribute('gameversion', $gameVersion)
    $manifest.DocumentElement.SetAttribute('modversion', $ModVersion)
    if ($loader) {
        Copy-Item -LiteralPath $loader -Destination $assemblyDirectory
        $entry = $manifest.CreateElement('Other')
        $entry.SetAttribute('file', '%ModDir%/bin/Client/Windows/openxr_loader.dll')
        $manifest.DocumentElement.AppendChild($entry) | Out-Null
    }
    $manifest.Save((Join-Path $package 'filelist.xml'))

    if (Test-Path -LiteralPath $output) {
        $existing = Get-Item -LiteralPath $output -Force
        if (-not $existing.PSIsContainer -or ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "The package output must be a regular directory at $output."
        }
        [IO.Directory]::Move($output, $previous)
    }
    try {
        [IO.Directory]::Move($package, $output)
    } catch {
        if ([IO.Directory]::Exists($previous)) { [IO.Directory]::Move($previous, $output) }
        throw
    }

    Write-Host "Built Barotrauma 3D VR $ModVersion for Barotrauma $gameVersion at $output"
} finally {
    if (Test-Path -LiteralPath $stage -PathType Container) {
        $resolvedStage = (Resolve-Path -LiteralPath $stage).ProviderPath
        $resolvedRoot = (Resolve-Path -LiteralPath $root).ProviderPath
        $canRemovePrevious = [IO.Directory]::Exists($output) -or -not [IO.Directory]::Exists($previous)
        if ($canRemovePrevious -and (Split-Path -Parent $resolvedStage) -eq $resolvedRoot -and
            (Split-Path -Leaf $resolvedStage) -match '^\.stage-[0-9a-f]{32}$') {
            Remove-Item -LiteralPath $resolvedStage -Recurse -Force
        }
    }
}
