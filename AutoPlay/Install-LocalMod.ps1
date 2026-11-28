#requires -Version 5.1
[CmdletBinding(SupportsShouldProcess)]
param(
    [string] $BarotraumaDirectory = 'A:\SteamLibrary\steamapps\common\Barotrauma'
)

$ErrorActionPreference = 'Stop'
$packageName = 'Barotrauma Auto-Play'
$source = Join-Path $PSScriptRoot $packageName
$manifest = Join-Path $source 'filelist.xml'
$pluginPath = 'bin\Client\Windows\BarotraumaAutoPlay.dll'
foreach ($path in @($manifest, (Join-Path $source 'PluginInfo.xml'), (Join-Path $source $pluginPath))) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw 'Run Build-AutoPlay.ps1 before installing the LocalMods package.'
    }
}

$game = (Resolve-Path -LiteralPath $BarotraumaDirectory).ProviderPath
if (-not (Test-Path -LiteralPath (Join-Path $game 'Barotrauma.exe') -PathType Leaf)) {
    throw "Barotrauma.exe is missing from $game."
}

$localMods = Join-Path $game 'LocalMods'
$destination = Join-Path $localMods $packageName
if (Test-Path -LiteralPath $destination) {
    $existing = Get-Item -LiteralPath $destination -Force
    if (-not $existing.PSIsContainer -or ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        -not (Test-Path -LiteralPath (Join-Path $destination $pluginPath) -PathType Leaf)) {
        throw "An unrelated item already exists at $destination."
    }
}
if (-not $PSCmdlet.ShouldProcess($destination, 'Install Barotrauma Auto-Play')) { return }

$stage = Join-Path $localMods ('.barotrauma-autoplay-install-' + [guid]::NewGuid().ToString('N'))
$incoming = Join-Path $stage 'incoming'
$previous = Join-Path $stage 'previous'
$keepStage = $false
try {
    [IO.Directory]::CreateDirectory($stage) | Out-Null
    Copy-Item -LiteralPath $source -Destination $incoming -Recurse
    if ([IO.Directory]::Exists($destination)) { [IO.Directory]::Move($destination, $previous) }
    try {
        [IO.Directory]::Move($incoming, $destination)
    } catch {
        if ([IO.Directory]::Exists($previous)) {
            $keepStage = $true
            [IO.Directory]::Move($previous, $destination)
            $keepStage = $false
        }
        throw
    }
    Write-Host "Installed $packageName at $destination"
} finally {
    if (-not $keepStage -and (Test-Path -LiteralPath $stage -PathType Container)) {
        $resolvedStage = (Resolve-Path -LiteralPath $stage).ProviderPath
        $resolvedLocalMods = (Resolve-Path -LiteralPath $localMods).ProviderPath.TrimEnd('\')
        if ((Split-Path -Parent $resolvedStage) -eq $resolvedLocalMods -and
            (Split-Path -Leaf $resolvedStage) -match '^\.barotrauma-autoplay-install-[0-9a-f]{32}$') {
            Remove-Item -LiteralPath $resolvedStage -Recurse -Force
        }
    }
}
