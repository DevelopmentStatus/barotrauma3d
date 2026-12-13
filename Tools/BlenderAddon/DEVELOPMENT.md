# Blender development fixtures

Build the separate developer package from the repository root. This ZIP exposes the hatch and crate fixture workflows. Use it in a separate Blender profile if you also use the release add-on. Both builds share the extension ID.

```powershell
python Tools/BlenderAddon/Build-Addon.py build/barotrauma3d_tools-development.zip --development
```

The hatch and item character previews need the Studio preview host. The crate workflow only needs the development build.

## Studio stock hatch

Choose **Constraints → Hatch Example** and open **Example & Targets**. Choose the hatch and click **Load Hatch Example**.
In **Slider**, choose a leaf and edit its travel. Open **Axis & Rest Position** to edit its starting pose.
Set **Open** or enable **Cycle** under **Preview**.
**Play** starts the shared preview host. Use **Pause**, **Step** and **Stop** to inspect ticks. The arrows and any
Clip Box wireframe are temporary preview objects. Invalid edits keep the accepted pose visible.

Choose **Follow → Add Button Target** to attach a visual button to the frame. **Clip Box → Clip moving leaves** adds a frame-local
box. Set its center and half-extents with the sidebar fields. **Export Hatch Profile** writes the XML definition,
manifest and file list for the selected prefab. Stock models resolve from the installed Barotrauma 3D assets.

Build an add-on ZIP with the preview host from the repository root:

```powershell
dotnet publish Tools/StudioPreviewHost -c Release -o build/studio-preview
python Tools/BlenderAddon/Build-Addon.py build/barotrauma3d_tools-development.zip --studio-host build/studio-preview
```

The bundled DLL uses a .NET 8 runtime. A development build can point **Preview host**
in the add-on preferences at the published DLL or a compatible standalone executable.

## Studio stock crate

Choose **Rigging → Two-Hand Grip**. Choose **Metal Crate** or **Secure Metal Crate**, then click
**Load Grip Example**. The two named Empties start at Classic’s handle positions on the installed mesh.
Move each Empty in the viewport or edit **Position** in the sidebar. Turn off either **Author Palm**
checkbox to use Classic’s grip for that hand. Move, rotate or scale the crate reference as a unit to inspect it.
The export reads each Empty relative to the crate.

Enable **Use Empty rotations** if you want to author the hand orientation. Point the Empty’s Blender local
**+X** along the fingers and **−Y** along the rig’s hand side. With the toggle off, Classic supplies the palm
orientation. The existing arm solver supplies elbow placement and clamps overreach in either mode.

Set the companion package and click **Export Crate Grips**. The add-on writes an XML profile with two
virtual attachments and stock arm bindings. Enable the companion with a runtime that supports
`VisualDefinition kind="itemPose"`. Compare the held crate in first and third person. The in-game
`:3d hold` diagnostic reports which grips were selected and the local player’s solved palm distances
from their requested targets.

## Item grips and character preview

The guitar has no separate example any more. Open it like any held item from the catalog. It starts from its
vanilla handles, and **Constraints → Apply Guitar Starter Pose** adds the fretboard grip, the strum grip and its
looping clip. Every other held item uses the same Hand Grips, Elbow Pole and Looping Clip controls.
**Preview Character** works for all held items. **Hands** chooses the game's hold, the right hand, the left hand or both.
The preview uses Classic's resting placement for the item's hold kind and the same arm solve as the game.
In Classic, the `:3d hold` diagnostic reports `item pose`, the grips in use, any clip state and elbow poles.
