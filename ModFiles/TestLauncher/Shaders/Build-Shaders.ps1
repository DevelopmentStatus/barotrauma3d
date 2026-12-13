# Recompiles the HLSL shaders into the bytecode embedded in the launcher:
#   ItemLights.hlsl -> vs.bin, ps.bin
#   Terrain.hlsl    -> terrain.vs.bin, terrain.ps.bin
#   HullDamage.hlsl -> hulldamage.surface.vs.bin, hulldamage.model.vs.bin,
#                      hulldamage.surface.ps.bin, hulldamage.lights.ps.bin, hulldamage.model.ps.bin
#   Skinned.hlsl    -> skinned.vs.bin, skinned.ps.bin, skinned.lights.ps.bin, skinned.shadowed.ps.bin
#   PropInstanced.hlsl -> propinstanced.vs.bin, propinstanced.ps.bin, propinstanced.mask.ps.bin, propinstanced.mapped.vs.bin
#   WireLighting.hlsl -> wirelighting.vs.bin, wirelighting.ps.bin
#   ShadowCaster.hlsl -> shadowcaster.mesh.vs.bin, shadowcaster.instanced.vs.bin, shadowcaster.skinned.vs.bin, shadowcaster.rock.vs.bin, shadowcaster.ps.bin
#   VolumetricBeams.hlsl -> volumetricbeams.vs.bin, volumetricbeams.ps.bin, volumetricbeams.point.ps.bin
# Needs fxc.exe from the Windows 10/11 SDK. The game's device runs at D3D feature level 9_3.
$ErrorActionPreference = 'Stop'
$fxc = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\fxc.exe" | Sort-Object FullName | Select-Object -Last 1
if (-not $fxc) { throw 'fxc.exe was not found. Install the Windows SDK.' }
$outputs = @(
    @{ Source = 'ItemLights.hlsl'; Profile = 'vs_4_0_level_9_3'; Entry = 'MainVS'; Output = 'vs.bin' },
    @{ Source = 'ItemLights.hlsl'; Profile = 'vs_4_0_level_9_3'; Entry = 'QuadVS'; Output = 'itemlights.quad.vs.bin' },
    @{ Source = 'ItemLights.hlsl'; Profile = 'ps_4_0_level_9_3'; Entry = 'MainPS'; Output = 'ps.bin' },
    @{ Source = 'ItemLights.hlsl'; Profile = 'ps_4_0_level_9_3'; Entry = 'ShadowedPS'; Output = 'itemlights.shadowed.ps.bin' },
    @{ Source = 'Terrain.hlsl'; Profile = 'vs_4_0_level_9_3'; Entry = 'MainVS'; Output = 'terrain.vs.bin' },
    @{ Source = 'Terrain.hlsl'; Profile = 'ps_4_0_level_9_3'; Entry = 'MainPS'; Output = 'terrain.ps.bin' },
    @{ Source = 'HullDamage.hlsl'; Profile = 'vs_4_0_level_9_3'; Entry = 'SurfaceVS'; Output = 'hulldamage.surface.vs.bin' },
    @{ Source = 'HullDamage.hlsl'; Profile = 'vs_4_0_level_9_3'; Entry = 'ModelVS'; Output = 'hulldamage.model.vs.bin' },
    @{ Source = 'HullDamage.hlsl'; Profile = 'ps_4_0_level_9_3'; Entry = 'SurfacePS'; Output = 'hulldamage.surface.ps.bin' },
    @{ Source = 'HullDamage.hlsl'; Profile = 'ps_4_0_level_9_3'; Entry = 'SurfaceLightsPS'; Output = 'hulldamage.lights.ps.bin' },
    @{ Source = 'HullDamage.hlsl'; Profile = 'ps_4_0_level_9_3'; Entry = 'ShadowedLightsPS'; Output = 'hulldamage.shadowed.ps.bin' },
    @{ Source = 'HullDamage.hlsl'; Profile = 'ps_4_0_level_9_3'; Entry = 'ShadowDepthPS'; Output = 'hulldamage.shadow.ps.bin' },
    @{ Source = 'HullDamage.hlsl'; Profile = 'ps_4_0_level_9_3'; Entry = 'ModelPS'; Output = 'hulldamage.model.ps.bin' },
    @{ Source = 'Skinned.hlsl'; Profile = 'vs_4_0_level_9_3'; Entry = 'MainVS'; Output = 'skinned.vs.bin' },
    @{ Source = 'Skinned.hlsl'; Profile = 'ps_4_0_level_9_3'; Entry = 'MainPS'; Output = 'skinned.ps.bin' },
    @{ Source = 'Skinned.hlsl'; Profile = 'ps_4_0_level_9_3'; Entry = 'LightsPS'; Output = 'skinned.lights.ps.bin' },
    @{ Source = 'Skinned.hlsl'; Profile = 'ps_4_0_level_9_3'; Entry = 'ShadowedLightsPS'; Output = 'skinned.shadowed.ps.bin' },
    @{ Source = 'PropInstanced.hlsl'; Profile = 'vs_4_0_level_9_3'; Entry = 'MainVS'; Output = 'propinstanced.vs.bin' },
    @{ Source = 'PropInstanced.hlsl'; Profile = 'ps_4_0_level_9_3'; Entry = 'MainPS'; Output = 'propinstanced.ps.bin' },
    @{ Source = 'PropInstanced.hlsl'; Profile = 'ps_4_0_level_9_3'; Entry = 'MaskPS'; Output = 'propinstanced.mask.ps.bin' },
    @{ Source = 'PropInstanced.hlsl'; Profile = 'vs_4_0_level_9_3'; Entry = 'MappedVS'; Output = 'propinstanced.mapped.vs.bin' },
    @{ Source = 'WireLighting.hlsl'; Profile = 'vs_4_0_level_9_3'; Entry = 'MainVS'; Output = 'wirelighting.vs.bin' },
    @{ Source = 'WireLighting.hlsl'; Profile = 'ps_4_0_level_9_3'; Entry = 'MainPS'; Output = 'wirelighting.ps.bin' },
    @{ Source = 'ShadowCaster.hlsl'; Profile = 'vs_4_0_level_9_3'; Entry = 'MeshVS'; Output = 'shadowcaster.mesh.vs.bin' },
    @{ Source = 'ShadowCaster.hlsl'; Profile = 'vs_4_0_level_9_3'; Entry = 'InstancedVS'; Output = 'shadowcaster.instanced.vs.bin' },
    @{ Source = 'ShadowCaster.hlsl'; Profile = 'vs_4_0_level_9_3'; Entry = 'SkinnedVS'; Output = 'shadowcaster.skinned.vs.bin' },
    @{ Source = 'ShadowCaster.hlsl'; Profile = 'vs_4_0_level_9_3'; Entry = 'RockVS'; Output = 'shadowcaster.rock.vs.bin' },
    @{ Source = 'ShadowCaster.hlsl'; Profile = 'ps_4_0_level_9_3'; Entry = 'DepthPS'; Output = 'shadowcaster.ps.bin' },
    @{ Source = 'VolumetricBeams.hlsl'; Profile = 'vs_4_0_level_9_3'; Entry = 'MainVS'; Output = 'volumetricbeams.vs.bin' },
    @{ Source = 'VolumetricBeams.hlsl'; Profile = 'ps_4_0_level_9_3'; Entry = 'MarchPS'; Output = 'volumetricbeams.ps.bin' },
    @{ Source = 'VolumetricBeams.hlsl'; Profile = 'ps_4_0_level_9_3'; Entry = 'PointPS'; Output = 'volumetricbeams.point.ps.bin' }
)
Push-Location $PSScriptRoot
try {
    foreach ($shader in $outputs) {
        & $fxc.FullName /nologo /O3 /T $shader.Profile /E $shader.Entry /Fo $shader.Output $shader.Source
        if ($LASTEXITCODE) { throw "Compilation of $($shader.Entry) in $($shader.Source) failed." }
    }
}
finally { Pop-Location }
