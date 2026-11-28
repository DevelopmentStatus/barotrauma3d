# Runs the whole creature pipeline for one species:
#   .\Build-Creature.ps1 Crawler
# extract (Python) -> geometry (Python) -> build + export (Blender) -> LODs (Blender) -> renders (Blender) -> metrics (Python)
param([string]$Species = 'Crawler', [int]$Triangles = 9000,
      [string]$Blender = 'C:\Program Files\Blender Foundation\Blender 5.2\blender.exe')
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
function Invoke-Step([string]$Name, [scriptblock]$Body) {
    Write-Host "== $Name"
    # Windows PowerShell 5.1 turns any native stderr line (Blender deprecation warnings) into a terminating
    # error under 'Stop'; failures are detected from the exit code instead.
    $ErrorActionPreference = 'Continue'
    & $Body 2>&1 | ForEach-Object { if ($_ -is [System.Management.Automation.ErrorRecord]) { "$_" } else { $_ } } | Where-Object { $_ -notmatch 'DeprecationWarning|^\s*$|At .*Build-Creature|CategoryInfo|FullyQualifiedErrorId|^\+' }
    if ($LASTEXITCODE -ne 0) { throw "$Name failed ($LASTEXITCODE)" }
}
Invoke-Step 'extract'  { python -I (Join-Path $here 'creature_extract.py') $Species }
Invoke-Step 'geometry' { python -I (Join-Path $here 'creature_geometry.py') $Species }
Invoke-Step 'build'    { & $Blender --background --factory-startup --python-exit-code 1 --python (Join-Path $here 'creature_build.py') -- $Species $Triangles | Select-String '^BUILD' }
Invoke-Step 'lods'     { & $Blender --background --factory-startup --python-exit-code 1 --python (Join-Path $here 'creature_lods.py') -- $Species | Select-String '^LODS' }
Invoke-Step 'render'   { & $Blender --background --factory-startup --python-exit-code 1 --python (Join-Path $here 'creature_render.py') -- $Species | Select-String '^RENDERED' }
Invoke-Step 'metrics'  { python -I (Join-Path $here 'creature_metrics.py') $Species }
