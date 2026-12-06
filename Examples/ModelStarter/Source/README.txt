Barotrauma 3D Model Starter
==========================

Install
1. Extract the ZIP and move "Barotrauma 3D Model Starter" into the game's
   LocalMods folder. LocalMods/Barotrauma 3D Model Starter/filelist.xml
   should exist after copying.
2. Enable Barotrauma 3D 0.1.3 or later and Barotrauma 3D Model Starter
   in the Mods menu.
3. Start a round and press F8 to switch to 3D with the default keybind.
   Open the F3 console and run "b3d extensions list" to list the package
   and its mappings in barotrauma3d-workshop.log.

What to look for
- Female hair in sprite-sheet slot (0,0) uses an alternate hairstyle.
  Check a character with that hairstyle in third person (F7 by default).
- The standard submarine oxygen generator uses a blue-tinted prop.
- The crowbar uses a 3D model. The welding tool is scaled to 115 percent.
  Use the F3 console commands "spawnitem crowbar cursor" and
  "spawnitem weldingtool cursor" to test them.

Make it your own
- Rename the package folder and change the name in filelist.xml.
- Replace any of the four GLBs with your own. Keep the paths, or update the
  filelist and model mappings to match. Export with embedded textures.
- For hair, use the character rig and keep the matching sheet_index
  property on the mesh node. For the oxygen generator, keep the node
  name StarterOxygenGenerator or update the Prop entry in Barotrauma3D.xml.
- Keep Barotrauma 3D as the required dependency. Use Mods > Publish in
  Barotrauma when your own model mod is ready.

The four sample models are adapted from Barotrauma 3D.
Guide: https://developmentstatus.github.io/barotrauma3d-docs/#workshop
