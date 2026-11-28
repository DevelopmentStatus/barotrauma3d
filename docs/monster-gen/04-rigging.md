# Rigging

## Spaces

| Space | Axes | Notes |
|---|---|---|
| Atlas pixels (game) | +X right, +Y down | Source rects and origins in the XML |
| Rest pixels (pipeline) | +X forward, +Y up | Relative to the main limb's body centre; every body at angle 0 |
| Model (glTF) | +X forward, +Y up, +Z creature right | Rest pixels × `px_to_m`; z from `z_px` ± depth |
| Blender | Z up | Built at Blender (x, −z, y); the exporter's +Y-up conversion maps Blender (x, y, z) to glTF (x, z, −y) |
| Game (runtime) | 2D X/Y, +Z towards the 2D viewer | Submarine-local metres |

## Bones

- **One bone per rigged ragdoll limb**, named `L<id>_<Name>` (`L0_Head`, `L1_Torso`, `L9_Limb9`, `L15_RightClaw`). The runtime reads the id from the name, so keep the `L<id>_` prefix.
- **Parent** = the limb's parent in the joint BFS from `mainlimb`.
- **Head** on the joint pivot to the parent (`pivot_px × px_to_m`, at the limb's `z_px`). The root's head is its body centre.
- **Tail** at the only child's pivot; otherwise along the centre direction, or +X. The minimum length is 2 cm. Tails and rolls don't matter at runtime.
- Hidden limbs (`hide="True"`) get no bone.
- The armature is exported in rest position. glTF inverse bind matrices give the runtime the bone heads, which `creature_metrics.py` uses to check the anchors.

## Mesh extras (node custom properties)

| Key | Meaning | Used by |
|---|---|---|
| `rig_limb` | Bone name the mesh belongs to | Runtime (`Mesh.Limb`) |
| `limb_id` | Ragdoll XML limb id | Runtime, metrics |
| `centre_m` | Limb body centre in model space `[x, y, 0]` | Runtime pose formula |
| `px_to_m` | Model metres per atlas pixel | Runtime `k` |
| `sprite_centre_px`, `pivot_px` | Rest-pixel body centre and joint pivot | Consistency with the human schema, debugging |
| `limb_name`, `limb_type`, `species`, `role` | Descriptive | Debugging |
| `inferred_depth` | Always true: depth is inferred anatomy | Documentation |

## Weights

Every vertex has weight 1 on its own bone, minus blending:

```
for each joint J next to this limb (parent joint and child joints)
    if J's profile radius_px > 0 and its sides include this limb ("both", "child" or "parent"):
        r = 2D distance from the vertex to J's pivot (rest pixels)
        w_other = 0.5 * max(0, 1 - r / radius_px)
keep at most 3 partners; if their total > 0.8, scale them down to 0.8
own = 1 - total
```

- **Rigid limbs** (`"rigid": true` in the profile) never blend their own vertices, whatever the joint says. On the Crawler: head, jaw, both claws.
- **sides**: `child` blends only the child's vertices towards the parent. Use it where the parent is big and stiff, like the torso under a neck or shoulder. `both` blends both sides, for tail segments and knees. `none` is a hard hinge.
- 50/50 at the pivot means both bones carry the joint vertex equally, which closes the crease when the joint bends. Overlapping volumes in the sprites also hide gaps.
- Result on the Crawler: at most 2 influences per vertex, all normalised (`report.json`).

### Crawler joint table

| Joint | Limbs | Radius px | Sides | Why |
|---|---|---|---|---|
| Joint 0 - 1 | head ↔ torso | 36 | child | Head is rigid; the torso side of the neck bends |
| Joint 1 - 2 | torso ↔ tail 1 | 44 | both | Continuous body |
| Joint 2 - 3 … 6 - 7 | tail chain | 34 → 16 | both | Radius shrinks with the segment |
| Joint 1 - 9, 1 - 13 | torso ↔ shoulders | 30 | child | Shoulder bulge follows the torso near the socket |
| Joint 9 - 10, 13 - 12 | shoulder ↔ upper leg | 22 | both | Knee |
| Joint 0 - 8 | head ↔ jaw | 0 | none | Hard hinge |
| Joint 10 - 15, 12 - 11 | leg ↔ claw | 0 | none | Hard claw |

## Severing

Blending must not glue a cut limb back on. At runtime, a vertex's partner bone is replaced by its own bone when:
- the partner limb is missing or not posed this frame, or
- the partner's `IsSevered` differs from the own limb's.

Two severed limbs still attached to each other keep blending.

## Joint limits

The physics joints enforce the XML limits, so the renderer applies none. `creature_render.py` still poses every joint at its lower and upper limit through the armature (rotating about model +Z at each pivot), to check that the weights and overlaps hold. See [Validation](06-validation.md).

## Pose formula (runtime)

The same as the humans. For each limb body (position P, rotation θ, facing Dir):

```
bone = T(-centre_m.xy) · S(k) · (Dir < 0 ? Ry(180°) : I) · Rz(θ) · T(P.x, P.y, depth) · Turn
k    = MetresPerPixel / px_to_m
MetresPerPixel = Limb.Scale · TextureScale / Params.Scale / 100   (from the first posed limb)
```

The vertex is the weighted sum over its bones of `vertex · bone`. Positions are in model space, with no inverse bind matrix needed, because every bone maps from the same rest pose.
