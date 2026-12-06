# Barotrauma 3D Tools (Blender add-on)

A sidebar in Blender's 3D Viewport (**Barotrauma** tab) for making Barotrauma 3D mods. Point it at an installed
Barotrauma and it:

- lists every item, structure and creature (vanilla, plus LocalMods when enabled) by display name or identifier;
- adds a sprite as a reference plane at its in-game size, origin at the sprite pivot, front facing −Y;
- imports the current Barotrauma 3D model of an item, or any stock/LocalMods model by key (`Props/Bunks`,
  `Characters/Human_Male`, ...), tagging the objects with their model key;
- builds a creature armature with the `L<id>_<Name>` bones from the default ragdoll, limb sprites on their bones;
- exports item models, prop models (with mount and Z offset), textures and creature models into
  `LocalMods/<mod name>/`, keeping `filelist.xml` and `Barotrauma3D/Barotrauma3D.xml` up to date.

The game folder is only read. Needs Blender 4.2 or later.

## Files

- `barotrauma3d_tools/__init__.py` — UI, importers and exporters (bpy).
- `barotrauma3d_tools/gamedata.py` — reads the game's content packages, sprites and ragdolls; no bpy, testable on
  its own (`python -c "from barotrauma3d_tools import gamedata; gamedata.Catalog(r'<game folder>')"`).
- `barotrauma3d_tools/blender_manifest.toml` — extension manifest for Blender 4.2+.

`site/Publish-Site.ps1` zips the package as `files/barotrauma3d_tools.zip` on the modding site.

## Install for development

Link or copy `barotrauma3d_tools` into Blender's `scripts/addons` folder (or set `BLENDER_USER_SCRIPTS` to a folder
with `addons/barotrauma3d_tools`) and enable **Barotrauma 3D Tools** in Preferences > Add-ons.

## Conventions it follows

- Sprite size: pixels × the prefab's `scale` × 0.01 m (stock props: 0.005 m/px at scale 0.5).
- Model keys and material file names match the renderer's texture overrides (`ModelSources.ModelKey` and
  `MaterialFileName`): `Items/crowbar/crowbar.glb` is `Items/crowbar`; a material's `.png` suffix and Blender's
  `.001` duplicate suffix are dropped.
- Creature limb layout matches the site's Character Builder (`Tools/Build-ModelReferences.py`): joints from the
  default ragdoll, `texturescale / 100` metres per pixel.
