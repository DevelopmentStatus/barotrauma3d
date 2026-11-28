# Runtime integration

Creatures are drawn by the same `CharacterModels` instance as the humans, in the 3D ship view of the test launcher (`ModFiles/TestLauncher`).

## Files

| File | Change |
|---|---|
| `Rendering/CharacterModels.Creatures.cs` | New. `CreatureLimbPose`, `CreatureRequest`, model cache, loading, `AddCreature` skinning |
| `Rendering/CharacterModels.cs` | Class made `partial`; `Clear` resets `CreatureCount`; `Describe` appends creature status; `Dispose` frees creature models |
| `Rendering/EntitySprites.cs` | New bindings `Character.SpeciesName` and `LimbParams.ID`; `CreatureModelsEnabled`; per-limb pose capture; submission |
| `Rendering/SmokeRenderer.cs` | `:3d creatures` reports model status; `:3d creatures models` / `:3d creatures sprites` |

## Model lookup

`CharacterModels.FindRoot()` finds `ModFiles/Models/Characters` (or `BAROTRAUMA3D_MODELS`, or the packaged mod's `Characters`). A creature model is `<root>/Creatures/<SpeciesName>/<SpeciesName>.glb`, matched without regard to case.

On first sight of a species, `CreatureOf` loads it with `GlbModel.Load` and builds:
- `JointLimb`: the limb id parsed from each joint name (`L<id>_`);
- `JointCentre`: `centre_m` from each mesh, or the bone head as a fallback;
- `MeshJoint`: the skin joint of each mesh (from `rig_limb`);
- `LimbIds`, `PixelsToModel` (`px_to_m`).

A missing file or a failed load caches `null`, writes the error to `LastError` and the test log, and the species keeps sprites.

Variants: when a species has no file, `VariantParent` checks the `<Charactervariant>` XMLs under `Content/Characters/Variants` (read once from the game folder). If the variant keeps its parent's look (no `texture`, or a texture in the parent's own folder), the parent's model is used, recursively (Fractalguardian3 uses Fractalguardian2's). The ragdoll `scalemultiplier` needs nothing extra: it is already in the limb scale that `MetresPerPixel` is computed from. Variants with a texture of their own get no fallback; they need their own GLB, which `creature_extract.py` builds from the parent's ragdoll and the variant's texture.

## Per frame (`EntitySprites`, character loop)

1. `creatureModelled` = not human, `CreatureModelsEnabled`, `ModelsEnabled`, models loaded, and `HasCreature(species)`. When true, the old extruded "solid creature" path is off for that character.
2. `creatureRequest.Reset()`, then species, depth and turn.
3. For each limb that passes the usual checks (not removed or hidden, body enabled, opacity above 0.08), the sprite quad is still computed: it feeds hover and ray-pick surfaces (`characterLimbs`).
   - If the model has this `limbId`, the pose (draw position, `DrawRotation`, body `Dir`, `IsSevered`) goes into `creatureRequest.Limbs[id]` and the sprite is skipped.
   - `MetresPerPixel` is taken from the first such limb.
   - Limbs the model lacks still draw as sprites.
4. After the limb loop: `models.AddCreature(creatureRequest, batch.Lighting)`.

## `AddCreature`

- Builds one matrix per joint with the [pose formula](04-rigging.md#pose-formula-runtime) and samples the ship lightmap at each limb.
- Skins every vertex on the CPU over up to 4 weights, with the [severing rule](04-rigging.md#severing). Weights are renormalised if any were dropped.
- Shades with the human `LightDirection` term (0.72 + 0.28 × facing) and the sampled light.
- Appends to the shared opaque queue keyed by texture. `CharacterModels.Draw` renders it with the human cut-out effect. Creatures have no glass or blend materials.

## Debug commands

```powershell
.\Send-Barotrauma3DDebugCommand.ps1 ':3d creatures'
```

Reports the model mode, the fallback mode, and `3D characters: … Creatures: N drawn; models for Crawler`.

```powershell
.\Send-Barotrauma3DDebugCommand.ps1 ':3d creatures sprites'
```

```powershell
.\Send-Barotrauma3DDebugCommand.ps1 ':3d creatures models'
```

`:3d models off` turns off both human and creature models.

## Not touched

Physics, AI, attacks, latching, movement, health and severing logic. The model only reads the ragdoll.

## Not yet handled

- Sprite deformations (`SpriteDeformation`: inflate, custom, bendjoint).
- Opacity fades for severed limbs and invisibility.
- Decorative sprites, light sources and conditional sprites on creature limbs. The Crawler's head carries a Watcher-gaze light that is off by default.
- Exterior view: creatures outside the hull go through the same character loop when in the scene. Interior was verified; exterior was not checked separately.
- Packaging: `Workshop/Build-Workshop.ps1` copies only top-level `Characters`, `Outfits`, `Headgear` and `Props` GLBs. Add `Characters/Creatures/<Species>` when shipping.
