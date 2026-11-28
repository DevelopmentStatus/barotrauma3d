# Structure / utility prop references

**`structure_spritesheet.png`** is the one image to give ChatGPT: 18 numbered cells, one
per part that needs a generated reference, each labelled with the file name it should
come back as. Upload it with the prompt below; put the zip ChatGPT returns at
`Refs/generated_refs.zip`.

`sprites/` (and `structure_sprites.zip`) hold the individual crops, including the
damage/overlay layers that are not on the sheet, cropped from the game's sprite sheets
(`A:\SteamLibrary\steamapps\common\Barotrauma\Content\Items`) and upscaled
nearest-neighbour on a grey background.

Sizes in metres = sprite px x item scale (0.5) x 0.01.

| File | Item (xml) | Sheet + sourcerect | In-game size | Notes |
|---|---|---|---|---|
| door_frame.png | door (Door/doors.xml) | door.png 0,0,49,416 | 0.245 x 2.08 m | frame, back layer |
| door_frame_front.png | door | door.png 49,0,49,416 | 0.245 x 2.08 m | frame, front layer |
| door_leaf.png | door | door.png 158,0,42,416 | 2.08 m tall | sliding panel (slides up) |
| door_leaf_windowed.png | windoweddoor | door.png 106,0,50,416 | 2.08 m tall | panel with window |
| door_welded.png | door | door.png 203,0,65,377 | | welded overlay |
| door_broken.png | door | door.png 271,0,121,416 | | broken state |
| door_button.png | doorwbuttons | Button/button.png 28,70,34,51 | | integrated buttons, both sides |
| hatch_frame.png | hatch | hatch.png 0,0,256,98 | 1.28 x 0.49 m | frame |
| hatch_frame_trim.png | hatch | hatch.png 0,180,256,50 | | trim layer |
| hatch_buttons_overlay.png | hatchwbuttons | hatch.png 0,234,256,193 | | buttons overlay |
| hatch_leaf.png | hatch | hatch.png 256,0,256,38 | 1.28 m | sliding lid (slides sideways) |
| hatch_broken.png | hatch | hatch.png 256,45,256,114 | | broken state |
| ladder_front.png | ladder (Ladder/ladder.xml) | ladder.png 34,8,22,240 | 0.11 m wide, any height | resizevertical |
| ladder_back.png | ladder | ladder.png 8,8,26,240 | | background layer |
| dockingport.png | dockingport | dockingport.png 0,0,226,418 | 1.13 x 2.09 m | |
| dockinghatch.png | dockinghatch | dockingport.png 252,4,256,224 | 1.28 x 1.12 m | |
| ductblock.png / ductblock_open.png | ductblock | door.png 37,430,64,64 / 313,430,64,64 | 0.32 m | vent cover |
| button.png | button (Button/button.xml) | button.png 28,70,34,51 | | |
| switch.png | switch | button.png 4,49,22,40 | | |
| lever.png | lever | button.png 64,1,63,62 | | |
| valve.png | valve | Pump/Pumps2.png 0,352,128,64 | | |
| lamp.png | lamp (Electricity/lights.xml) | signalcomp.png 304,528,64,96 | | |
| emergencylight.png | emergencylight | signalcomp.png 0,960,96,16 | | |
| alarmbuzzer.png | alarmbuzzer (Electricity/signalitems.xml) | signalcomp.png 221,138,42,57 | | |
| extinguisherbracket.png | extinguisherbracket (Containers/containers.xml) | containers.png 815,349,72,204 | | |

## Prompt for ChatGPT

Attach `structure_spritesheet.png`, then paste:

```
The attached image is a sprite sheet of 18 submarine interior parts from a 2D
side-view game. Each numbered cell is one part, labelled with a name and a
file name.

For EACH of the 18 cells, generate one separate reference image of that part as
a real 3D object, so a 3D artist can model it and project textures onto it.

Important about the sprites: the game is a side-on cross-section of the
submarine. Cells 01-03 (door), 05-06 (hatch), 07 (ladder), 08-09 (docking port
and hatch) are therefore seen EDGE-ON as thin strips; their front faces are
never drawn in the game. Use the strip's colors, materials, hazard stripes and
details to design a matching front face:
- 01 door frame: a rectangular steel doorway frame around a 0.9 m x 2.08 m
  opening, set in a 0.25 m thick wall.
- 02 / 03 door panel: the sliding watertight door panel that fills it (slides
  up into the frame); 03 has a window.
- 05 hatch frame: a frame around a 1.2 m opening in a 0.5 m thick floor.
- 06 hatch lid: the sliding lid that fills it (slides sideways).
- 07 ladder: a steel wall ladder with rungs (the sprite is one side rail).
- 08 / 09: docking port (in a wall) and docking hatch (in a floor/ceiling).
Cells 04 and 10-18 are wall-mounted items already seen from the front: keep
their design as drawn and just add depth.

For every image:
- Keep the game's look: same colors, materials, panel lines, hazard stripes,
  bolts, lights and wear. Do not restyle it.
- Two orthographic views side by side in one image, same scale and lighting:
  LEFT = straight-on front view, RIGHT = straight-on side view showing depth.
  For 05, 06 and 09 (floor parts) use top view + side view instead.
- No perspective, no cast shadows, flat even lighting, plain light-grey
  background. Glass and screens as opaque surfaces.
- No text, labels, logos or watermark in the images.
- Square, at least 1024 x 1024.

Name each image exactly as the file name in its cell (01_door_frame.png ...
18_extinguisherbracket.png). Keep the style identical across all 18; do them
in batches if needed. When all 18 are done, put them into ONE zip file named
generated_refs.zip and give me the download link.
```

If ChatGPT can't zip its generated images, download each one, name it as in its
cell, and zip them yourself.
