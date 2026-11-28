#requires -Version 5.1
[CmdletBinding()]
param(
    [string] $PackageDirectory = (Join-Path $PSScriptRoot '..\Workshop\Barotrauma 3D')
)

$ErrorActionPreference = 'Stop'
$package = (Resolve-Path -LiteralPath $PackageDirectory).ProviderPath
$manifest = [xml](Get-Content -Raw -LiteralPath (Join-Path $package 'filelist.xml'))
$registered = $manifest.contentpackage.ChildNodes | ForEach-Object { $_.GetAttribute('file') }
$assets = @{
    'Props/Power.glb' = 'EthanolPowerGenerator'
    'Props/Lights.glb' = 'GrowLight'
    'Props/OutpostFixtures.glb' = 'IntakeVent'
    'Props/Garden.glb' = 'LargePlanter'
    'Characters/Headgear/Headgear_plantergoggles_Male.glb' = ''
    'Characters/Headgear/Headgear_plantergoggles_Female.glb' = ''
}

foreach ($relative in ($assets.Keys | Sort-Object)) {
    $path = "ModFiles/Models/$relative"
    if ($registered -cnotcontains "%ModDir%/$path") { throw "Missing manifest entry for $path." }
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead((Join-Path $package $path)))
    try {
        if ($reader.ReadUInt32() -ne 0x46546C67 -or $reader.ReadUInt32() -ne 2 -or
            $reader.ReadUInt32() -ne $reader.BaseStream.Length) { throw "Invalid GLB header in $path." }
        $length = $reader.ReadUInt32()
        if ($reader.ReadUInt32() -ne 0x4E4F534A -or $length -gt ($reader.BaseStream.Length - 20)) {
            throw "Invalid GLB JSON chunk in $path."
        }
        $model = [Text.Encoding]::UTF8.GetString($reader.ReadBytes($length)) | ConvertFrom-Json
        $meshNodes = @($model.nodes | Where-Object { $null -ne $_.mesh })
        $piece = $assets[$relative]
        if ($meshNodes.Count -eq 0 -or ($piece -and $meshNodes.name -cnotcontains $piece)) {
            throw "Missing expected mesh node '$piece' in $path."
        }
    } finally {
        $reader.Dispose()
    }
    Write-Output "PASS $relative"
}
