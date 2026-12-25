# Extending Barotrauma 3D

Other mods can add 3D models or replace this mod's models without touching its files. Your mod and Barotrauma 3D stay separate packages, and the player enables both. Barotrauma 3D finds your files when a round starts.

## Publish a companion mod

Use Barotrauma 3D 0.1.3 or later. Create your package in `LocalMods/<YourMod>/`, then add this required dependency to its `filelist.xml`:

```xml
<Dependency identifier="barotrauma3d" names="Barotrauma 3D" ids="3847199015" isoptional="false" />
```

List each GLB and any `Barotrauma3D/Barotrauma3D.xml` manifest as `Other` entries with paths starting with `%ModDir%/`. Enable both packages, test the result in a 3D round, then select your own package in **Mods → Publish**. Add Barotrauma 3D as a required item on your Steam Workshop listing. The [public Workshop guide](https://developmentstatus.github.io/barotrauma3d-docs/#workshop) has a downloadable filelist and a catalog of the stock GLB paths.

There are four ways to hook in. Most mods only need the first two.

| Way | Use it for | Where |
| --- | --- | --- |
| Folder convention | New or replacement models, found by file name | `<YourMod>/Barotrauma3D/Models/...` |
| `b3d_*` attributes | Your own items and creatures | On the `<Item>` / `<Character>` element in your XML |
| Manifest | Items you can't edit (vanilla or other mods), prop mappings, [texture overrides](#textures), setting defaults | `<YourMod>/Barotrauma3D/Barotrauma3D.xml` |
| C# API | Code mods that register models at run time | `Barotrauma3D.Workshop.ExtensionApi` |

A working example is in [`Extras/Examples/ExtensionTemplate`](../Extras/Examples/ExtensionTemplate). Run `Extras\Examples\ExtensionTemplate\Build-Example.ps1 -Install` to build it and copy it to LocalMods. [`Extras/Examples/BurgerPetFood`](../Extras/Examples/BurgerPetFood) is a ready-made mod that draws the vanilla pet food item as a burger with one manifest line; its `Build-Example.ps1` fits the model to the sprite in Blender, zips the mod and, with `-Install`, copies it to LocalMods. [`Extras/Examples/FingeredHuman`](../Extras/Examples/FingeredHuman) replaces both human bodies with ones that have finger bones that grip held items; it is built with the add-on's Custom Rig tool ([custom-rigs.md](custom-rigs.md)).

## Load order: who wins

- A mod higher in the Mods tab list wins over one below it, the same rule the game uses for content overrides.
- Barotrauma 3D's position in the list doesn't matter, because its own models always come last.
- Barotrauma 3D's own models come last, so any mod can replace them.
- Within a mod, a manifest entry wins over a `b3d_*` attribute, and API registrations win over both.
- Items with no 3D model still draw, as an extruded version of their sprite. Nothing goes missing.

## 1. Folder convention

Put your models in `Barotrauma3D/Models` inside your mod, laid out like `ModFiles/Models` in this repository:

```
YourMod/
  filelist.xml
  Barotrauma3D/
    Models/
      Items/<identifier>/<identifier>.glb      held and placed items
      Props/Storage/SteelCabinet.glb           individual prop piece, matched by exported node name
      Props/<AnyName>.glb                      one or more prop pieces per file
      Characters/Human_Male.glb                also Human_Female.glb
      Characters/Hair_Female/0_0.glb           one cosmetic sprite-sheet slot
      Characters/Outfits/Outfit_<item>_Male.glb   and _Female.glb: worn clothing
      Characters/Headgear/Headgear_<item>_Male.glb  and _Female.glb: helmets and hats
      Characters/Creatures/<Species>/<Species>.glb  plus optional <Species>_LOD1..3.glb
```

A matching model path replaces the stock model. For individual hair, beard or face attachment GLBs, use `Characters/<Type>_<Sex>/<x>_<y>.glb` and export the mesh node with matching `sheet_index` metadata, such as `[0,0]` for `0_0.glb`.

**Prop pieces** are mesh nodes in a GLB under `Props/`, including its subfolders. A piece from your mod is used for an item when:
- you map it with `b3d_prop`, a manifest `<Prop>` or the API, or
- the piece is named exactly after the item identifier (`mycabinet` for the item `mycabinet`), or
- it has the same name as a stock piece (`SteelCabinet`), which replaces that piece for every item that uses it.

## 2. `b3d_*` attributes

Add these to your own `<Item>` element. The game ignores attributes it doesn't know, so your mod still loads without Barotrauma 3D. Don't use a child element: the game treats unknown child elements as item components and logs an error.

```xml
<Item identifier="mycrate" ... b3d_model="%ModDir%/Barotrauma3D/Models/MyCrate.glb" b3d_scale="1.1" b3d_offset="0,0.02" />
```

| Attribute | Meaning |
| --- | --- |
| `b3d_model` | Path to the item's GLB. Use `%ModDir%/...` or a path relative to your mod folder. It can't point outside your mod. |
| `b3d_prop` | Draw the item with this prop piece instead (a mesh object name in any loaded Props GLB). |
| `b3d_scale` | Size multiplier about the item's centre, applied after the model is fitted to the sprite. Default 1. |
| `b3d_offset` | `x,y` or `x,y,z` in metres, applied after fitting: x right, y up, z toward the viewer. |
| `b3d_sprite` | `true` keeps the flat sprite (no model). `false` uses a model even for the tools that keep their sprite by default (wrench, screwdriver...). |

On a `<Character>` element, `b3d_model` names the creature's GLB.

## 3. Manifest: `Barotrauma3D/Barotrauma3D.xml`

```xml
<Barotrauma3D version="1">
  <Item identifier="crowbar" model="Barotrauma3D/Models/MyCrowbar.glb" scale="1" offset="0,0,0" sprite="false" />
  <Prop item="mycabinet" piece="MediumSteelCabinet" />
  <Creature species="Mycreature" model="Barotrauma3D/Models/Creatures/Mycreature.glb" />
  <Setting name="VolumetricAirDensity" value="0.12" />
</Barotrauma3D>
```

- `<Item>` takes the same attributes as above, without the `b3d_` prefix. It works for any identifier, including vanilla items and items from other mods.
- `<Setting>` gives a new default for one of the Mod Settings values (the names are the `...Name` constants in `Rendering/RenderSettings.cs`, such as `GlowLayerBrightness`, `UnderwaterBrightness`, `VolumetricAirDensity`). It applies while the player's own setting is still at Barotrauma 3D's default. Once the player changes the setting, their value wins.
- `version` is the manifest format. A manifest newer than the installed Barotrauma 3D is skipped with a message asking the player to update.
- Unknown elements, missing files and bad numbers are reported (see **Checking your mod** below) and skipped. They never stop the rest of the manifest from loading.

### Prop placement

Use manifest version 2 with Barotrauma 3D 0.1.4 or later for custom placement of fixed item props.

```xml
<Barotrauma3D version="2">
  <Prop item="op_cafeteriachair" piece="MyChair" mount="center" zoffset="0.15" spritebehindoverlay="true" />
</Barotrauma3D>
```

- `mount="auto"` uses stock placement. `backwall` anchors at the back wall. `frontwall` anchors at the invisible side in 2D and turns the prop to face into the room. `center` centers the GLB bounds in room depth, and `ceiling` centers in depth and snaps the top of the model to the nearby room ceiling where available.
- `zoffset` shifts along world Z in metres after mounting. Positive values move from the back wall toward the front wall. In Blender, the corresponding model direction is −Y. Apply transforms before export.
- `spritebehindoverlay="true"` draws the original sprite when foreground wall décor overlaps at least half its sprite bounds according to the game's sprite depth. The same prefab can show a model in an open area and a sprite behind a panel.

The [ZIP builder](https://developmentstatus.github.io/barotrauma3d-docs/builder/) generates a companion package for a vanilla or modded item identifier.

### Textures

You can repaint a model without shipping a new GLB. An override replaces the **base-colour image** of one material in any loaded GLB, whether it's a stock model or one from another mod. It works for items, prop pieces, bodies, outfits, cosmetics and creatures. `<Texture>` needs manifest version 3, which the first Barotrauma 3D release after 0.1.4 reads. Folder textures need that release too.

**Folder convention.** Put a PNG at `Barotrauma3D/Textures/<model key>/<material>.png` in your mod:

```
YourMod/Barotrauma3D/Textures/
  Items/crowbar/Crowbar.png                   material "Crowbar" of Items/crowbar/crowbar.glb
  Props/Bunks/BunkProjected/bunk_side.png     material "bunk_side" of Props/Bunks/BunkProjected.glb
  Characters/Human_Male/M_Male_Body.png       the male body
```

- The **model key** is the GLB's path under `Models/` with `/` separators and without `.glb`. A file named after its own folder drops the repeated name, so `Items/crowbar/crowbar.glb` becomes `Items/crowbar`.
- The **material** is the glTF material name with any `.png`/`.jpg` ending removed. A material with no name is `material<index>`.
- `.jpg` and `.jpeg` work as well as `.png`.
- Don't guess either name. Run `b3d textures <part of a key>` in a round to list the loaded models and their materials.

**Manifest.**

```xml
<Barotrauma3D version="3">
  <Texture model="Items/crowbar" material="Crowbar" file="Barotrauma3D/Art/RustyCrowbar.png" />
  <Texture model="Items/metalcrate" tint="0.3,1,0.3" />
</Barotrauma3D>
```

| Attribute | Meaning |
| --- | --- |
| `model` | The model key (required). |
| `material` | One material. Leave it out to cover every material of the model. |
| `file` | Replacement image, relative to your mod folder or starting with `%ModDir%/`. Leave it out to use the folder-convention PNG, or else the embedded image. |
| `tint` | `r,g,b` multipliers from 0 to 1, such as `1,0.4,0.4` for a red cast. `1,1,1` changes nothing. |

**Rules.**
- Paint on the original's UV layout. Any resolution works, but the model's UVs decide where each pixel lands.
- Only the base colour changes. The renderer doesn't read normal, roughness or emissive maps, so you can't add them this way.
- An explicit `<Texture>` or API entry for a material beats one for the whole model, and both beat a folder PNG. Across mods, the one higher in the Mods list wins, as for models.
- A texture that matches no material does nothing. `b3d textures` lists entries that no loaded model has used yet.

## 4. C# API for code mods

Like `ViewApi`, look the type up by name so you don't need a build reference:

```csharp
// The game's plugin loader can list an older copy after a reload, so take the newest.
Type? api = AppDomain.CurrentDomain.GetAssemblies().Reverse()
    .Where(a => a.GetName().Name == "Barotrauma3D.Workshop")
    .Select(a => a.GetType("Barotrauma3D.Workshop.ExtensionApi"))
    .FirstOrDefault(t => t is not null && (int)t.GetField("Version")!.GetRawConstantValue()! == 1);
api?.GetMethod("SetItemModel")?.Invoke(null, ["myitem", Path.Combine(modDir, "MyItem.glb"), 1f, 0f, 0f, 0f]);
```

Barotrauma 3D sets up its renderer once the game screen exists, but registrations made before that are kept, so you can call the API from your plugin's `Init`. `Extras/AutoPlay/Source/ThreeDView.cs` is a complete example of binding to `ViewApi` this way.

| Member | Does |
| --- | --- |
| `Version` | API version, currently 1. It goes up only when a member changes or is removed. |
| `AddModelFolder(name, folder)` | Adds a models folder laid out like the convention above. A `Textures` folder next to it is used for texture overrides. |
| `SetItemModel(id, glbPath, scale, offsetX, offsetY, offsetZ)` | Model for an item. |
| `SetItemUsesSprite(id, bool)` | Keep or drop the flat sprite. |
| `SetPropPiece(id, piece)` | Draw an item with a prop piece. |
| `SetCreatureModel(species, glbPath)` | Model for a creature. |
| `SetSettingDefault(name, value)` | Same as a manifest `<Setting>`. |
| `SetTexture(model, material, pngPath, tintR, tintG, tintB)` | Same as a manifest `<Texture>`. Pass a `null` material for every material, and a `null` path to tint only. |
| `HasItemModel(id)` | Whether any source gives the item a model. |
| `Reload()` | Rescan all mods and reload models on the next 3D frame. |
| `Reloaded` (event) | Raised after every reload. |
| `Describe()` | Lines describing every source and entry, for your own diagnostics. |

Registrations last until the game unloads Barotrauma 3D, and they survive reloads. Several in a row cost one reload.

Not in the API yet: custom draw code (your own shaders or meshes drawn each frame). That needs a stable rendering contract, so ask if you need it.

## Making the models

All models are binary glTF (`.glb`) with their textures embedded. In Blender: Z is up, the front faces −Y, and the glTF export converts to Y up. [`Tools/b3d_export.py`](../Extras/Examples/ExtensionTemplate/Tools/b3d_export.py) exports the selection in the right shape and checks for the mistakes the renderer would refuse. The Blender add-on in [`Tools/BlenderAddon`](../Tools/BlenderAddon/README.md) does the same from a sidebar, and also imports game sprites, stock models and creature rigs from a Barotrauma install.

- **Items**: one mesh, one material with an image texture. The renderer scales the model to the item's sprite, so only proportions matter. Blender X is the sprite's width, Z its height, and −Y is toward the viewer. More detail: [item-model-creation.md](item-model-creation.md).
- **Prop pieces**: build at the stock item scale of 0.5, using 0.005 metres per sprite pixel. Put the origin at the sprite pivot in X and Z. For a back-wall prop, set the rear face on Blender Y = 0 and extend along −Y. Blender custom properties become glTF extras. See [prop placement](#prop-placement) and [ship-props.md](ship-props.md).
- **Characters, outfits and creatures** must keep the stock rig bones (bone names). See [character-models.md](character-models.md) and [monster-gen](monster-gen/README.md).
- **Extra bones** (fingers, eyes, jaws, antennae) may be added under any stock bone. Each one holds the pose it was exported in, relative to its nearest stock ancestor. Export with **Use Rest Position** off to keep a posed hand. Outfits and cosmetics may weight to the body's extra bones by name. A bone with the custom property `b3d_driver = "spring"` (Bone tab, not pose bone) swings and droops; see [custom-rigs.md](custom-rigs.md#spring-bones) for its settings. `look` turns a bone toward where the character looks. `grip`, `blink` and `talk` blend a bone to a named pose (a Blender action such as `b3d_grip`, exported with the GLB) while holding an item, on a blink timer, or while a speech bubble shows; see [Pose drivers](custom-rigs.md#pose-drivers). Actions named for a game state (`b3d_idle`, `b3d_walk`, `b3d_swim`, `b3d_dead` and others) play as state clips on extra bones, cross-faded; walk and swim clips follow the stride. Export with **Always Sample Animations** off; see [Clips](custom-rigs.md#clips).

## Checking your mod

Open the console (F3) in a round:

| Command | Shows |
| --- | --- |
| `b3d extensions` | Every model source in search order, and how many entries mods added. |
| `b3d extensions list` | Writes every source and entry, with the mod it came from, to `barotrauma3d-workshop.log`. |
| `b3d extensions problems` | Missing files, bad values and unknown manifest elements. |
| `b3d reload` | Rescans the mods and reloads every model, without restarting. Use it while you iterate on a GLB. |
| `b3d missing` | Items from your enabled mods that have no model (they draw as extruded sprites), per mod, with the full list in the log. |
| `b3d models`, `b3d props` | What is loaded right now. |
| `b3d textures [filter]` | Model keys and material names of the loaded GLBs, with each override and the mod it came from. Without a filter it writes everything to the log. |

The log also records each model as it loads, with the file it came from.

Not covered yet: a variant of an item inherits its parent's `b3d_model`, but resolves `%ModDir%` against the variant's own mod.
