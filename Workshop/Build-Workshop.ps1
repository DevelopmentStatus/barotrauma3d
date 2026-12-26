#requires -Version 5.1
[CmdletBinding()]
param(
    [string] $BarotraumaDirectory = 'A:\SteamLibrary\steamapps\common\Barotrauma',
    [ValidateNotNullOrEmpty()]
    [string] $ModVersion = '0.1.6',
    # Your own published Workshop item, if you have one. Defaults to the ID in Workshop/workshop-id.txt, which git
    # ignores. Without an ID the game treats the package as a new, unpublished mod.
    [ValidatePattern('^\d*$')]
    [string] $SteamWorkshopId,
    [string] $OutputDirectory
)

$ErrorActionPreference = 'Stop'
$idFile = Join-Path $PSScriptRoot 'workshop-id.txt'
if (-not $PSBoundParameters.ContainsKey('SteamWorkshopId') -and (Test-Path -LiteralPath $idFile -PathType Leaf)) {
    $SteamWorkshopId = ([string](Get-Content -LiteralPath $idFile -Raw)).Trim()
}
$game = (Resolve-Path -LiteralPath $BarotraumaDirectory).ProviderPath
foreach ($path in @(
    (Join-Path $game 'Barotrauma.dll'),
    (Join-Path $game 'BarotraumaCore.dll'),
    (Join-Path $game 'DedicatedServer.dll'),
    (Join-Path $game '0Harmony.dll'),
    (Join-Path $game 'MonoGame.Framework.Windows.NetStandard.dll'),
    (Join-Path $game 'XNATypes.dll')
)) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing build reference $path" }
}

$workspace = Split-Path -Parent $PSScriptRoot
# The game's own plugin loader runs the mod (Barotrauma 1.15+); it compiles against publicized copies of the game.
$publicized = & (Join-Path $workspace 'Tools\Publicize-GameAssemblies.ps1') -BarotraumaDirectory $game | Select-Object -Last 1
$project = Join-Path $workspace 'ModFiles\TestLauncher\Barotrauma3D.TestLauncher.csproj'
$models = Join-Path $workspace 'ModFiles\Models'
$packageName = 'Barotrauma 3D'
$output = if ($OutputDirectory) {
    $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
} else {
    Join-Path $PSScriptRoot $packageName
}
[IO.Directory]::CreateDirectory((Split-Path -Parent $output)) | Out-Null
$stage = Join-Path $PSScriptRoot ('.build-' + [guid]::NewGuid().ToString('N'))
$package = Join-Path $stage $packageName
$previous = Join-Path $stage 'previous'
$binary = 'bin/Client/Windows/Barotrauma3D.Workshop.dll'
# Optional dedicated-server half (docs/multiplayer-support.md, "Optional 3D relay").
$relayProject = Join-Path $workspace 'Relay\Barotrauma3D.Relay.csproj'
$relayBinary = 'bin/Server/Barotrauma3D.Relay.dll'
$gameVersion = (Get-Item -LiteralPath (Join-Path $game 'Barotrauma.dll')).VersionInfo.FileVersion
$files = [System.Collections.Generic.List[string]]::new()

function Add-Model([System.IO.FileInfo] $Model) {
    $relative = $Model.FullName.Substring($models.Length + 1).Replace('\', '/')
    $path = "ModFiles/Models/$relative"
    $destination = Join-Path $package $path
    [IO.Directory]::CreateDirectory((Split-Path -Parent $destination)) | Out-Null
    Copy-Item -LiteralPath $Model.FullName -Destination $destination
    $files.Add($path)
}

$keepStage = $false
try {
    $assemblyDirectory = Split-Path -Parent (Join-Path $package $binary)
    [IO.Directory]::CreateDirectory($assemblyDirectory) | Out-Null
    $artifacts = Join-Path $stage 'artifacts'
    dotnet build $project --configuration Release --artifacts-path $artifacts --output $assemblyDirectory `
        '-p:WorkshopBuild=true' "-p:BarotraumaDirectory=$game" "-p:PublicizedDirectory=$publicized" `
        "-p:GameVersion=$gameVersion" "-p:ModVersion=$ModVersion" `
        '-p:DebugType=None' '-p:GenerateDependencyFile=false'
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $package $binary) -PathType Leaf)) {
        throw 'The Workshop plugin build failed.'
    }
    $files.Add($binary)

    $relayDirectory = Split-Path -Parent (Join-Path $package $relayBinary)
    [IO.Directory]::CreateDirectory($relayDirectory) | Out-Null
    dotnet build $relayProject --configuration Release --artifacts-path (Join-Path $stage 'relay-artifacts') --output $relayDirectory `
        "-p:BarotraumaDirectory=$game" "-p:PublicizedDirectory=$publicized" `
        "-p:GameVersion=$gameVersion" "-p:ModVersion=$ModVersion" `
        '-p:DebugType=None' '-p:GenerateDependencyFile=false'
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $package $relayBinary) -PathType Leaf)) {
        throw 'The server relay build failed.'
    }
    $files.Add($relayBinary)

    foreach ($path in @('PluginInfo.xml', 'Texts/English.xml')) {
        $destination = Join-Path $package $path
        [IO.Directory]::CreateDirectory((Split-Path -Parent $destination)) | Out-Null
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $path) -Destination $destination
        $files.Add($path)
    }

    # Ship the exported model locations used by the renderer. The GLBs contain their textures.
    foreach ($folder in @('Characters', 'Characters/Outfits', 'Characters/Headgear', 'Props')) {
        $exports = @(Get-ChildItem -LiteralPath (Join-Path $models $folder) -File -Filter '*.glb')
        # The prop builders write only the per-item folders (Props/<Group>/<Item>.glb), no batch GLB.
        $propGroups = @()
        if ($folder -eq 'Props') {
            $propGroups = @(Get-ChildItem -LiteralPath (Join-Path $models $folder) -Directory |
                Where-Object { $_.Name -ne 'Refs' -and @(Get-ChildItem -LiteralPath $_.FullName -File -Filter '*.glb').Count -gt 0 })
        }
        if ($exports.Count -eq 0 -and $propGroups.Count -eq 0) { throw "No exported models found in $folder." }
        foreach ($model in $exports) {
            # PropModels loads a group's pieces instead of its batch GLB, so the batch is dead weight once
            # pieces exist. Characters keep theirs: cosmetics fall back to the batch for a missing sheet.
            $pieces = Join-Path $model.DirectoryName $model.BaseName
            if ($folder -eq 'Props' -and (Test-Path -LiteralPath $pieces -PathType Container) -and
                @(Get-ChildItem -LiteralPath $pieces -File -Filter '*.glb').Count -gt 0) { continue }
            Add-Model $model
        }

        # Split exports live in a directory with the same name as the original batch.
        if ($folder -eq 'Props') {
            foreach ($group in $propGroups) {
                foreach ($model in (Get-ChildItem -LiteralPath $group.FullName -File -Filter '*.glb')) { Add-Model $model }
            }
        } elseif ($folder -eq 'Characters') {
            foreach ($batch in $exports) {
                $pieces = Join-Path $batch.DirectoryName $batch.BaseName
                if (Test-Path -LiteralPath $pieces -PathType Container) {
                    foreach ($model in (Get-ChildItem -LiteralPath $pieces -File -Filter '*.glb')) { Add-Model $model }
                }
            }
        }
    }
    # The renderer looks up items and creatures by the name of their model directory.
    foreach ($folder in @('Items', 'Characters/Creatures')) {
        foreach ($directory in (Get-ChildItem -LiteralPath (Join-Path $models $folder) -Directory)) {
            $model = Get-Item -LiteralPath (Join-Path $directory.FullName ($directory.Name + '.glb')) -ErrorAction SilentlyContinue
            if ($null -eq $model -or $model.PSIsContainer) { continue }
            Add-Model $model

            if ($folder -eq 'Characters/Creatures') {
                foreach ($level in 1..3) {
                    $lod = Get-Item -LiteralPath (Join-Path $directory.FullName ($directory.Name + "_LOD$level.glb")) -ErrorAction SilentlyContinue
                    if ($null -ne $lod -and -not $lod.PSIsContainer) { Add-Model $lod }
                }
            }
        }
    }

    $manifest = [System.Xml.XmlDocument]::new()
    $manifest.AppendChild($manifest.CreateXmlDeclaration('1.0', 'utf-8', $null)) | Out-Null
    $root = $manifest.CreateElement('contentpackage')
    $root.SetAttribute('name', $packageName)
    $root.SetAttribute('corepackage', 'false')
    $root.SetAttribute('gameversion', $gameVersion)
    $root.SetAttribute('modversion', $ModVersion)
    if ($SteamWorkshopId) { $root.SetAttribute('steamworkshopid', $SteamWorkshopId) }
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
            throw "The Workshop output must be a regular directory at $output."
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
    Write-Host $(if ($SteamWorkshopId) { "Workshop item: $SteamWorkshopId" } else { 'Workshop item: none (the game will publish this as a new item)' })
} finally {
    if (-not $keepStage -and (Test-Path -LiteralPath $stage -PathType Container)) {
        $resolvedStage = (Resolve-Path -LiteralPath $stage).ProviderPath
        $resolvedWorkshop = (Resolve-Path -LiteralPath $PSScriptRoot).ProviderPath.TrimEnd('\')
        if ((Split-Path -Parent $resolvedStage) -eq $resolvedWorkshop -and
            (Split-Path -Leaf $resolvedStage) -match '^\.build-[0-9a-f]{32}$') {
            Remove-Item -LiteralPath $resolvedStage -Recurse -Force
        }
    }
}
