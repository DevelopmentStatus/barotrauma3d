# Underwater hazards

The exterior renderer builds these models at the spawned level objects’ positions and uses their stock rotation, scale, and sprite pivot. The meshes sit on the gameplay plane and receive the same diver lights and water fog as the cave walls.

| Level object | Prefab IDs | 3D model and behavior |
| --- | --- | --- |
| Ice and crystal cutting hazards | `icecaveshards`, `crystalcaveshards1`, `crystalcaveshards2` | Faceted blades in tall and wide clusters. Ice has blue faces and the tallest crystal blade has a rust-red tip. The cluster disappears when the stock trigger hides it or damage breaks it. |
| Stalactites and sharp formations | `icecavehazards1`, `rockcavehazards1`, `crystalcavelevelobjects`, `devilspikes` | Hanging ice and rock, mineral outcrops, and jagged basalt. These prefabs serve as scenery. |
| Explosive mushrooms | `mushroomcavebulb1` through `mushroomcavebulb4` | Luminous, raised bulbs with a collapsed husk when spent. Breaking the object hides it. |
| Cave vents | `forestcavevents`, `rockcavevents` | Clustered, hollow stone outlets at the source of the tank-draining effect. |
| Lava vents and black smokers | `lavavent`, `lavavent2`, `blacksmoker1` through `blacksmoker3` | Hollow chimneys with mineral rims. The stock particle renderer draws their plumes and eruptions. |
| Entangling roots and webs | `forestcaveroots`, `web1` through `web7` | Tapered roots and connecting web strands around the drag trigger. |
| Sonar flora | `sonarflora2` through `sonarflora6` | Luminous bulbs at the source of the sonar interference. |

Water currents (`watercurrent1`, `watercurrentvertical`, `watercurrentcave`) are force zones. Acid spores, ballast flora spores, and the hallucination emitter are environmental effects. The game defines those hazards without a solid object and supplies any associated particle emitters. Large destructible ice spires and cave plugs already use the separate terrain mesh path.

Run `:3d exterior hazards` in the 3D view to list each modeled prefab in the current level, its instance count, the nearest instance’s world coordinates and distance in metres, and its current state. The exterior startup log also records the instance counts.
