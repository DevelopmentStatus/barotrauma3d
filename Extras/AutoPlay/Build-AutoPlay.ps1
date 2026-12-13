#requires -Version 5.1
[CmdletBinding()]
param(
    [string] $BarotraumaDirectory = 'A:\SteamLibrary\steamapps\common\Barotrauma',
    [ValidateNotNullOrEmpty()]
    [string] $ModVersion = '0.1.0'
)

$ErrorActionPreference = 'Stop'
$game = (Resolve-Path -LiteralPath $BarotraumaDirectory).ProviderPath
foreach ($path in @(
    (Join-Path $game 'Barotrauma.dll'),
    (Join-Path $game 'BarotraumaCore.dll'),
    (Join-Path $game '0Harmony.dll'),
    (Join-Path $game 'MonoGame.Framework.Windows.NetStandard.dll'),
    (Join-Path $game 'XNATypes.dll')
)) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing build reference $path" }
}
# The game's own plugin loader runs the mod (Barotrauma 1.15+); it compiles against publicized copies of the game.
$publicized = & (Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'Tools\Publicize-GameAssemblies.ps1') -BarotraumaDirectory $game | Select-Object -Last 1

$project = Join-Path $PSScriptRoot 'Source\BarotraumaAutoPlay.csproj'
$packageFiles = Join-Path $PSScriptRoot 'Package'
$packageName = 'Barotrauma Auto-Play'
$output = Join-Path $PSScriptRoot $packageName
$stage = Join-Path $PSScriptRoot ('.build-' + [guid]::NewGuid().ToString('N'))
$package = Join-Path $stage $packageName
$previous = Join-Path $stage 'previous'
$binary = 'bin/Client/Windows/BarotraumaAutoPlay.dll'
$gameVersion = (Get-Item -LiteralPath (Join-Path $game 'Barotrauma.dll')).VersionInfo.FileVersion
$files = [System.Collections.Generic.List[string]]::new()

$keepStage = $false
try {
    $assemblyDirectory = Split-Path -Parent (Join-Path $package $binary)
    [IO.Directory]::CreateDirectory($assemblyDirectory) | Out-Null
    $artifacts = Join-Path $stage 'artifacts'
    dotnet build $project --configuration Release --artifacts-path $artifacts --output $assemblyDirectory `
        "-p:BarotraumaDirectory=$game" "-p:PublicizedDirectory=$publicized" `
        "-p:GameVersion=$gameVersion" "-p:ModVersion=$ModVersion" `
        '-p:DebugType=None' '-p:GenerateDependencyFile=false'
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $package $binary) -PathType Leaf)) {
        throw 'The Auto-Play plugin build failed.'
    }
    $files.Add($binary)

    foreach ($path in @('PluginInfo.xml', 'Texts/English.xml', 'Textures/AutoPlayStatus.png')) {
        $destination = Join-Path $package $path
        [IO.Directory]::CreateDirectory((Split-Path -Parent $destination)) | Out-Null
        Copy-Item -LiteralPath (Join-Path $packageFiles $path) -Destination $destination
        $files.Add($path)
    }

    $manifest = [System.Xml.XmlDocument]::new()
    $manifest.AppendChild($manifest.CreateXmlDeclaration('1.0', 'utf-8', $null)) | Out-Null
    $root = $manifest.CreateElement('contentpackage')
    $root.SetAttribute('name', $packageName)
    $root.SetAttribute('corepackage', 'false')
    $root.SetAttribute('gameversion', $gameVersion)
    $root.SetAttribute('modversion', $ModVersion)
    $manifest.AppendChild($root) | Out-Null
    foreach ($path in ($files | Sort-Object)) {
        $entryType = if ($path.StartsWith('Texts/')) { 'Text' } elseif ($path -eq 'PluginInfo.xml') { 'PluginInfo' } else { 'Other' }
        $entry = $manifest.CreateElement($entryType)
        $entry.SetAttribute('file', "%ModDir%/$path")
        $root.AppendChild($entry) | Out-Null
    }
    $manifest.Save((Join-Path $package 'filelist.xml'))

    if (Test-Path -LiteralPath $output) {
        $existing = Get-Item -LiteralPath $output -Force
        if (-not $existing.PSIsContainer -or ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "The Auto-Play output must be a regular directory at $output."
        }
        [IO.Directory]::Move($output, $previous)
    }
    try {
        [IO.Directory]::Move($package, $output)
    } catch {
        if ([IO.Directory]::Exists($previous)) {
            $keepStage = $true
            [IO.Directory]::Move($previous, $output)
            $keepStage = $false
        }
        throw
    }
    Write-Host "Built $packageName $ModVersion for Barotrauma $gameVersion at $output"
} finally {
    if (-not $keepStage -and (Test-Path -LiteralPath $stage -PathType Container)) {
        $resolvedStage = (Resolve-Path -LiteralPath $stage).ProviderPath
        $resolvedRoot = (Resolve-Path -LiteralPath $PSScriptRoot).ProviderPath.TrimEnd('\')
        if ((Split-Path -Parent $resolvedStage) -eq $resolvedRoot -and
            (Split-Path -Leaf $resolvedStage) -match '^\.build-[0-9a-f]{32}$') {
            Remove-Item -LiteralPath $resolvedStage -Recurse -Force
        }
    }
}
