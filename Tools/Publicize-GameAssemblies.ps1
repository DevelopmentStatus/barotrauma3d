#requires -Version 5.1
# Writes publicized compile references for Barotrauma.dll, BarotraumaCore.dll and DedicatedServer.dll and prints their directory.
# They are cached per game version under build\publicized, so a game update produces a fresh set.
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $BarotraumaDirectory
)

$ErrorActionPreference = 'Stop'
$game = (Resolve-Path -LiteralPath $BarotraumaDirectory).ProviderPath
$workspace = Split-Path -Parent $PSScriptRoot
$inputs = @('Barotrauma.dll', 'BarotraumaCore.dll', 'DedicatedServer.dll') | ForEach-Object { Join-Path $game $_ }
foreach ($path in $inputs) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing $path" }
}
$version = (Get-Item -LiteralPath $inputs[0]).VersionInfo.FileVersion
$stamp = ((Get-Item -LiteralPath $inputs[0]).LastWriteTimeUtc.Ticks).ToString()
$output = Join-Path $workspace "build\publicized\$version-$stamp"

$complete = $true
foreach ($path in $inputs) {
    if (-not (Test-Path -LiteralPath (Join-Path $output (Split-Path -Leaf $path)) -PathType Leaf)) { $complete = $false }
}
if (-not $complete) {
    $project = Join-Path $PSScriptRoot 'Publicize\Publicize.csproj'
    $toolOutput = Join-Path $workspace 'build\publicize-tool'
    dotnet build $project --configuration Release --output $toolOutput --nologo -v quiet | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "The publicizer build failed (exit code $LASTEXITCODE)." }
    dotnet (Join-Path $toolOutput 'Publicize.dll') $output @inputs | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Publicizing the game assemblies failed (exit code $LASTEXITCODE)." }
}
Write-Output $output
