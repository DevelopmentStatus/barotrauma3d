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

The add-on reads installed game assets and writes exports under LocalMods. It needs Blender 4.2 or later.

## Install and set up

In Blender, open **Edit → Preferences → Get Extensions → Install from Disk**, then select
`barotrauma3d_tools.zip`. In the 3D Viewport, press **N** to open the sidebar, choose **Barotrauma**,
and open **Setup**. Select the Barotrauma installation folder and click **Load Game Data**.
Use **Asset Options** to include LocalMods content, control facing guides, or point to a different model folder.

## Studio workspaces

Open **Barotrauma → Barotrauma 3D Studio** in the 3D Viewport sidebar. Choose a workspace from the top menu.

| Workspace | Use it to |
| --- | --- |
| **Assets** | Browse installed game content and 3D models. Use **Open Item** to start or resume one item project. |
| **Properties** | Inspect the item’s attachments, adjust hold placement, or edit the active object or pose bone. |
| **Rigging** | Build a creature armature from the game catalog, or use **Custom Rig** to add fingers, eyes, jaws, tails and other bones to a body (see below). |
| **Constraints** | Edit game constraints for the current item. Author hatch Slider, Follow and Clip Box profiles, or the hand grips of any held item: one grip per hand, optional elbow poles and one looping grip clip. |
| **Animation** | Find companion clips and embedded GLB animations. Open a clip or keyframe the active object or bone. |
| **Export** | Write a supported item pose, item or prop model, texture override, or creature model. |
| **Setup** | Load a game installation and configure asset options. |

### Custom objects and bones

Select an object in Object Mode or a bone in Pose Mode. In **Properties**, use **Create Attachment** to put
a named Empty at the selection pivot or 3D Cursor. Use Blender’s Properties editor for transforms and for its
native Object or Bone Constraints.
In **Animation**, choose Location, Rotation or Scale and insert a key at the current frame.

These tools work on arbitrary Blender objects and rigs. Blender stores their constraints and keyframes in the
`.blend` file. Classic runtime behavior uses separate companion profiles.

Imported sprites and models get a wireframe **Facing Guide** at their pivot. Sprite faces and prop fronts
use Blender local −Y. Held-item and character models use local +X as forward. To add or redirect a guide
on an existing object, select it and press **F3 → Set Facing Guide**. Toggle **Show Facing Guides** in Setup.
The arrows are viewport aids and are excluded from model exports.

### Custom Rig

**Rigging → Tool: Custom Rig** adds bones to a human body or creature rig. You choose what moves each bone in game and export the body the game loads ([custom-rigs.md](../../docs/custom-rigs.md)).

1. **Body.** Click **Male Body** or **Female Body** to import the stock human, or select a creature armature from **Creature Rig**.
2. **Add Bones.** Pick a preset and click **Add Bones**:
   - **Fingers:** 5 × 3 grip bones on each hand, inside the lower half of the hand mesh.
   - **Eyes:** look bones.
   - **Eyelids:** blink bones.
   - **Jaw:** a talk bone.
   - **Chain:** a tail, antenna, ear or hair strand, starting at the 3D cursor, set to spring, clip or static.

   Then weight your meshes to the new bones with Weight Paint.
3. **Bone Driver.** Select extra bones in Pose Mode, pick a driver (Static, Spring, Look, Blink, Grip, Talk, Clip), and adjust its settings. Settings are bone custom properties, which is where the game reads them.
4. **Named Poses.** **Edit** a pose (grip, blink, talk), pose the highlighted bones, then **Save Pose**. Use **Blend** to preview a pose against the exported one.
5. **State Clips.** Pick a state (idle, walk, swim, dead, …) and click **New** or **Edit**, key the extra bones on the timeline, then click **Done**.
6. **Check and Export.** **Check Rig** lists problems:
   - poses with missing keys;
   - bones with no driven parent;
   - unknown drivers;
   - clips that key limb bones;
   - unweighted bones and meshes not parented to the armature;
   - bone count.

   **Export Custom Body** writes `Human_<Sex>.glb` or `Creatures/<Species>/<Species>.glb` into the mod, with the right glTF settings.

**How poses are kept.** The armature's current pose is the pose the extra bones are exported in. Editing a pose or clip sets that pose aside on the armature and puts it back when you save, cancel or press Done.

## Reopen an item or import a saved animation

1. In **Assets**, pick an item and click **Open Item**. Studio restores its saved `.blend` from **Studio Projects** when it finds an exact match. Set that folder in **Setup**. The default is **Documents/Barotrauma 3D Studio**.
2. For a new project, Studio looks for compatible companion profiles in LocalMods and Steam Workshop. It imports a sole match. With several matches, open **Animation** and choose the mod by name. **Import from Mod Folder** picks up an existing companion package outside those folders.
3. In **Properties**, select an attachment by name or in the viewport. Authored XML, named GLB attachments, and vanilla handle guides have source labels. Use **Create Attachment** to add an Empty of your own.
4. Every held item opens with its vanilla Holdable handles as editable **Hand Grips** (handle 1 for the right hand, handle 2 for the left). In **Constraints**, move, remove (trash icon) or add a grip per hand, add an **Elbow Pole**, or add one **Looping Clip** that moves a grip while the item is played. **Reset to Vanilla Handles** restores the game's grips. Items with a ready-made starting pose, such as the guitar, offer **Apply … Preset**. Nothing is applied automatically. **Preview Character** (in Constraints, or **Animation → Hold Placement**) shows the item on the stock character. **Hands** picks **As in Game** (from the item's Holdable slots), **Right Hand**, **Left Hand** or **Both Hands**. One-handed holds leave the other arm free. **Hold Placement** exposes Right, Up and Forward offsets for **First Person** and **Full Body**. The preview host uses .NET 8 and the installed stock human models.
5. In **Animation**, select a listed Action to edit it in Blender. A looping grip clip reopens as editable local Z keys on its grip. Embedded GLB animations can be edited and saved in the project. Classic pose export supports every held item. The two stock crates take static grips only.

Click the save icon beside the item name to save its project. When switching with unsaved edits, **Discard and Switch** is preselected in the confirmation dialog. You can also choose **Save and Switch** or **Cancel**. To bring forward a guitar from an earlier development `.blend`, open it in Blender, select the guitar or one of its hand targets, and click **Assets → Adopt Existing Guitar Project**. Save it as a Studio project to include it in future automatic searches.

An exported elbow pole requires a Classic build with elbow-pole support. Older profiles without poles use Classic’s default elbow directions. The **Constraints** workspace exposes the game formats available for the current item. The remaining catalog is tracked in the [implementation roadmap](../../docs/Barotrauma3D_Studio_Constraint_System.html#roadmap).

For a hatch, use **Assets → Open Item** on the stock hatch or buttoned hatch. Select **Slider**, **Follow**, or **Clip Box** in **Constraints** and use **Preview** to check the pose at a chosen open fraction. **Export Hatch Profile** writes a companion that uses the installed hatch models.

## Animate position, rotation and size on any item

1. Open the item in **Assets**. In **Properties** or **Animation**, expand **Item Motion** and choose **Placed / Loose**, **Held · First Person**, or **Held · Full Body**.
2. Enable **Use Custom Motion** and edit the item-local position in metres, rotation about the item’s X/Y/Z axes, and uniform size. **Object Preview** shows these edits on the selected visual without needing a character. Character preview also uses the chosen held placement.
3. To animate a placement, set its transform at two or more timeline frames and use **Key Position, Rotation and Size** at each frame. **Set Motion Preview Range** fits playback to that placement’s keys. Export samples Blender’s curves. Classic loops multi-key tracks and uses a single key as a static override. To make a smooth loop, match the first and last poses.
4. Use **Export → Export Item Motion**. A compatible Classic build can load that XML alongside an existing model, hatch profile, or item pose. Held motion starts when equipped and placed motion follows the unpaused scene clock. Authoring a view leaves the others at their Classic poses until you enable them.

The position, rotation and size are visual. They do not modify Barotrauma’s item bodies, mounting points or gameplay collision.

## Edit an item's XML

### Set up a vent motor in the sidebar

1. Open the vent and switch to **Constraints**. Select the blade mesh and click **Make Selected Move**. This creates a pivot at the centre of the blades, mounts it on the housing, and guesses the spin axis from the blades' flattest side. Use the trash button to remove a moving part. Its meshes keep their world transforms.
2. Place the pivot with **To 3D Cursor**, **To Part Centre** or **Match Part Axes**. None of these moves the blades. To drag the pivot by hand, turn on **Drag Pivot Without the Part** first. Pick **Spin** or **Slide** and the axis. The pivot's arrows show the axes.
3. Choose `Vent.SmoothedTotalOxygenFlow` under **Speed From**, or find it in **Properties** and click its link button. Set **RPM per Unit**. Every change is written to the Behavior XML immediately, and the status line shows **Saved to Behavior XML** or the problem. An older direct motor appears under **Old Motors**. **Convert** turns it into a moving part with the same speed and removes the old clip. Open **Advanced** only when the part rides on another moving part.
4. Click **Preview Behavior**, set the preview airflow and play the Blender timeline. Open **Export**, choose **Visible** (every mesh you haven't hidden) or **Selected**, and click **Export**. It writes the model plus the item's Behavior XML, item definition, motion and hold pose (whichever exist) to the mod. The page lists each file under the mod's full path, and the button's tooltip shows the full path of each file. **Materials** shows how the game will draw each prop material. Blender's exporter marks any material with image alpha as see-through glass, which the game draws without hiding what's behind it. So Export reads each texture's alpha where the mesh uses it and writes **Opaque** for solid textures and **Cut-out** for on/off alpha such as grates and fan blades. It keeps **Blend** only for real translucency. **Model Type** picks Prop Assembly automatically when the item has moving parts. **Also Replaces** lists items that could share the model. Items that draw the same stock model today, such as `loosevent` for the vent, are ticked. Plain `variantof` variants are offered unticked. A ticked item also gets the behavior when it has the components the behavior reads. Unticking an item and exporting again removes its lines. Wrecked versions such as `ventwrecked` use the clean item's model by themselves, without its behavior. **Texture Only** keeps the stock model and writes just the active material's texture. Use a Classic build that supports authored prop assemblies.

**Properties** lists the item's prefab attributes, component settings, runtime inputs, and events. **Animation** contains item motion and keyframing. **Constraints → Constraint Catalog** shows the design catalog and marks the options available for the current item. Attachment endpoints can refer to a mesh, Empty or armature bone. Spin and Slider currently drive rigid meshes and Empty hierarchies.

Open the item in **Assets**, choose **XML** in the workspace selector, and set **Output mod**. **Open in Text Editor** opens the document alongside the viewport. Drafts belong to the item project and are saved with its Blender file. **Export XML to Mod** validates the current document and writes it to the output package.

**Item Definition** edits the native prefab. Place the cursor inside a component's opening tag and choose **Insert Property / Signal**. For example, inside `<Vent>` the picker offers `ShouldOxygenFlowToHull`. Opening a vanilla or third-party definition creates an override in your package. Existing author-owned documents retain other item definitions and comments. Click a diagnostic to jump to the relevant line.

**Visual Behavior** connects an item component to a rendered target. Select the prop mesh in the viewport, choose a channel, and search **Insert Property / Signal** for `SmoothedTotalOxygenFlow`. This binding turns the stock vent mesh about its local Blender Z axis by 0.01 radians per unit of flow.

```xml
<ItemBehavior schemaVersion="1">
  <Bind source="Vent.SmoothedTotalOxygenFlow" target="part:Vent"
        channel="rotation.z" factor="0.01" />
</ItemBehavior>
```

**Preview Behavior** creates a simulated control for each input. Change its value to see the effect directly on the model. Position channels use metres and rotation channels use radians. Each mapping evaluates `input × factor + offset`. In Classic the reader uses the component on the rendered item instance. A numeric `Wiring.pinName` input reads the last signal on that pin, with empty or nonnumeric values interpreted as zero.

The `item` target moves the visual as a whole. A `part:` target addresses a named rigid prop mesh. An `attachment:` target moves an authored anchor. Its visible effect depends on what consumes it, for example a child prop mesh or a bound hand IK goal. `constraint:arm_l` and `constraint:arm_r` drive supported two-bone IK goals. **Find Target** lists the identifiers on the current item. Select **Insert Selected Target** inside a rule to replace its target.

To start a clip on successful use, choose the target and channel, enter a clip name, and click **Insert Clip**. Studio samples the active action's selected location or Euler rotation channel as an offset from the first key. With no matching curve it inserts editable starter keys. Choose the component's **Used** signal with the cursor on a blank line to insert the trigger.

```xml
<ItemBehavior schemaVersion="1">
  <On source="Holdable.Used" clip="use" />
  <Clip id="use" target="item" channel="position.z">
    <Key time="0" value="0" />
    <Key time="0.12" value="0.03" />
    <Key time="0.25" value="0" />
  </Clip>
</ItemBehavior>
```

Keys interpolate linearly in seconds. Triggered clips restart on the next successful use and release their channel at the end. A clip with no trigger loops. Bind a numeric input to `target="clip:use" channel="speed"` to vary its playback rate. In Blender, use **Fire** and play the timeline to exercise a trigger. The runtime observes successful component uses on the client where the event occurs.

### Custom components

The bundled catalog indexes shared-source item components in Barotrauma 1.15.34.1. Studio distinguishes prefab attributes from supported scalar runtime readers. To contribute a component, put a versioned schema at `Barotrauma3D/component-schema.json` in a content package and include it as an `Other` file.

```json
{
  "version": 1,
  "components": {
    "AirMeter": {
      "parent": "ItemComponent",
      "members": {
        "Threshold": { "type": "float", "xml": true },
        "Pressure": { "type": "float", "binding": "provider" },
        "Tripped": { "type": "signal", "binding": "provider" }
      }
    }
  }
}
```

The mod that implements `AirMeter` registers its live reader with `ExtensionApi.SetBehaviorReader("AirMeter.Pressure", component => ((AirMeter)component).Pressure)` and raises `ExtensionApi.FireBehaviorSignal(item, "AirMeter.Tripped")` when the event occurs. Pass a null reader on unload. A custom renderer can read a driven target with `ExtensionApi.TryGetBehaviorOffset`. Studio preserves unfamiliar native XML and labels unverified members. Classic reports missing providers and ambiguous component instances in `:3d extensions problems`.

Regenerate the bundled metadata after changing the supported game source version.

```powershell
dotnet run --project Tools/StudioCatalog -- resources/Barotrauma-Source-Code-1.15.34.1 1.15.34.1 Tools/BlenderAddon/barotrauma3d_tools/component_catalog.json
```

## Files

- `barotrauma3d_tools/__init__.py` — add-on registration, importers and exporters.
- `barotrauma3d_tools/studio_ui.py` and `studio_properties.py` — sidebar, properties and selection tools.
- `barotrauma3d_tools/studio_rig.py` — the Custom Rig tool: extra bones, drivers, named poses, state clips, checks and body export.
- `barotrauma3d_tools/gamedata.py` — reads the game's content packages, sprites and ragdolls; no bpy, testable on
  its own (`python -c "from barotrauma3d_tools import gamedata; gamedata.Catalog(r'<game folder>')"`).
- `barotrauma3d_tools/blender_manifest.toml` — extension manifest for Blender 4.2+.

`Extras/site/Publish-Site.ps1` zips the package as `files/barotrauma3d_tools.zip` on the modding site.

## Build from source

Run this from the repository root.

```powershell
dotnet publish Tools/StudioPreviewHost -c Release -o build/studio-release-preview
python Tools/BlenderAddon/Build-Addon.py build/barotrauma3d_tools.zip --preview-host build/studio-release-preview
```

The separate developer package contains the [internal fixture workflows](DEVELOPMENT.md).

## Conventions it follows

- Sprite size: pixels × the prefab's `scale` × 0.01 m (stock props: 0.005 m/px at scale 0.5).
- Model keys and material file names match the renderer's texture overrides (`ModelSources.ModelKey` and
  `MaterialFileName`): `Items/crowbar/crowbar.glb` is `Items/crowbar`; a material's `.png` suffix and Blender's
  `.001` duplicate suffix are dropped.
- Creature limb layout matches the site's Character Builder (`Tools/Build-ModelReferences.py`): joints from the
  default ragdoll, `texturescale / 100` metres per pixel.
