# The orbit third-person camera, engine-agnostic

How a mouse-orbit third-person camera actually works, distilled from this
project's implementation (`scripts/player/FPSController.gd` +
`scripts/player/PlayerCamera.gd`, the `CameraPivot` / `OrbitBoom` /
`OrbitCamera` rig in `Player.tscn`) so the pattern can be dropped into a
different engine or game without dragging PZ-specific code along. Nothing
here is Godot- or PZ-specific; where this project's own numbers are useful as
a starting point they're called out as such.

## The rig: three nodes, not one

The whole trick is that "the camera" is actually three separate transforms,
each owning exactly one job. Collapsing them into one node is what makes an
orbit camera feel bad (facing and look direction fight each other) or look
bad (the camera clips through walls, the character, or its own shoulder).

```
Character (yaw only — rotation.y, "which way the body faces")
 └─ Pivot              (yaw + pitch — where the camera LOOKS, mouse-driven)
     └─ Boom            (a length, measured outward from Pivot; this is
     │                   "camera distance", not a free position)
     │                   -- collision-aware: see below
         └─ Camera      (sits at local zero at the far end of the boom;
                          never moves on its own)
```

- **Character** rotates only around the up axis, and only ever by *gameplay*
  logic (movement input, a turn animation, an aim-lock) — never directly by
  the raw mouse delta in third person. This is the single most important
  rule: in free-orbit third person, the camera orbiting the character must
  **not** spin the character. If it does, strafing while the camera is
  turned feels like the character has been glued to the camera, and there is
  no way to look at your own character from the side while walking in a
  straight line.
- **Pivot** holds the look direction as two independent Euler angles — yaw
  and pitch, each clamped separately. It is parented to the character (or to
  a point that moves with the character) so that moving the character
  carries the whole rig, but *rotating* the character does not have to
  rotate the pivot's accumulated look angles — they're stored on the pivot,
  not derived from the character's rotation.
- **Boom** is a length along the pivot's local -forward axis (or whatever
  axis your engine calls "back, out of the screen"), not a hand-placed
  offset vector. Treating it as a *distance to be solved for*, rather than a
  fixed position, is what lets step 4 below (collision) work: you shrink the
  one number, you don't have to re-derive a 3D offset every frame.
- **Camera** itself carries no logic. If a script is reading or writing the
  camera node's own transform for gameplay purposes (as opposed to debug
  tooling), that's usually a sign the boom/pivot split has been skipped.

Framing variants (over-the-shoulder vs. centered-behind, vs. a fixed
cinematic angle) are just different constant offsets applied to Pivot/Boom —
see "Shoulder offset" below — not different rigs.

## 1. Mouse input → two clamped angles, nothing else

```
yaw   = wrap(yaw   - mouse_dx * sensitivity, -PI, PI)
pitch = clamp(pitch - mouse_dy * sensitivity, -max_pitch, +max_pitch)
pivot.rotation = (pitch, yaw, 0)   # roll is always 0 — see below
```

Two things people get wrong here:

- **Yaw wraps, pitch clamps.** There's no reason to stop someone spinning
  the camera around in a full circle (yaw), but looking straight up and
  continuing "past vertical" flips the camera upside down and inverts
  left/right for one frame, which reads as a bug. `max_pitch` around 85-89°
  (never a full 90) avoids the gimbal case where yaw becomes meaningless.
- **Build the rotation as one assignment, not three chained increments.**
  If pitch and yaw are applied as `pivot.rotate_x(...)` then
  `pivot.rotate_y(...)` on separate lines across separate frames, those are
  *incremental* rotations composed through whatever basis the node already
  has, and floating-point error slowly bleeds into roll even when you never
  touch it. Store yaw/pitch as two plain floats and rebuild
  `pivot.rotation = Vector3(pitch, yaw, 0)` (or the equivalent quaternion
  built fresh from the two angles) every frame instead. This project hit
  exactly this bug (`FPSController._apply_look()`'s "rebuilt as one Vector3
  assignment" comment) after mixing `rotate_x()`/`rotate_y()` calls with a
  property-based Euler set.

## 2. Camera orbit vs. character facing — pick a policy, don't blend one in by accident

This is the actual design decision an "orbit camera" forces, and different
games answer it differently on purpose:

| Policy | What happens to yaw | Feel |
|---|---|---|
| **Locked** | Mouse yaw *is* character yaw; pivot yaw is just a readout of it | Classic FPS-in-third-person. Character always faces where the camera looks. Simple, but you can never look at your own character from an angle. |
| **Free orbit** | Mouse yaw only ever moves Pivot. Character yaw is driven separately (movement direction, an explicit aim key, a turn animation) and never written by the look handler | Cinematic / RPG-style. You can orbit all the way around a stationary character. Requires a second system to decide which way the body actually faces. |
| **Leashed** (hybrid) | Pivot yaw tracks the mouse 1:1 up to some max offset from the body's current yaw; past that offset the *body* starts turning to catch up, animated, not snapped | Over-the-shoulder aim cameras (PZ's own, this project's third-person mode). Lets you glance side to side without spinning the body, but a full flick-around still turns the character, at a turn rate instead of instantly. |

The leashed policy is worth detailing because it's the one that looks
simplest and is actually the easiest to get subtly wrong:

```
target_pivot_yaw = pivot.yaw - mouse_dx * sensitivity   # uncapped
pivot.yaw = clamp(target_pivot_yaw, -MAX_HEAD_YAW, +MAX_HEAD_YAW)  # relative to body yaw = 0
# body yaw is NOT touched here at all
```

Then, every frame, a *separate* step eases the body toward the pivot's
current offset at a fixed turn rate (not instantly, not via the raw mouse
delta):

```
# only once the offset exceeds some trigger angle, e.g. 45-70°
body.yaw = move_toward(body.yaw, body.yaw + pivot_offset, turn_rate_deg_per_sec * dt)
pivot.yaw -= (the amount body.yaw just moved)   # keep world-space look direction fixed while the body catches up
```

The bug this avoids: if you instead clamp the *mouse's raw target* into the
body's rotation directly (`body.rotate_y(target_yaw - clamped_yaw)`), every
degree past the clamp gets dumped into the body in the same frame, 1:1 with
the mouse. The body is then *always* already facing where the camera looks,
so any "turn in place" animation never has anything to animate — the facing
error that should trigger it is zero by construction. Keep the whole offset
on the pivot, consumed by a rate-limited catch-up, and the turn animation
gets real, non-instant work to do.

A **fixed/cinematic** fourth mode is the free-orbit policy with the body's
own yaw write disabled entirely at the input layer (movement still works,
steered in world space or camera-relative space, but nothing ever calls
`body.rotate_y()`). It's the same pivot/boom math as free orbit — the only
difference is which systems are allowed to touch `character.yaw`.

## 3. The boom is a scalar distance, and that's what makes zoom and shoulder-swap free

Because distance is one number, not a vector:

- **Scroll-wheel zoom** is `boom_length = clamp(boom_length + wheel * step, min, max)`.
  Nothing else needs to change.
- **Shoulder swap** (flip the camera from over the right shoulder to over the
  left) is a *lateral offset applied to the pivot's local position*, not the
  boom — the boom still points straight back from wherever the pivot sits.
  `pivot.position.x = shoulder_offset * (side == RIGHT ? 1 : -1)`. This is
  why an over-the-shoulder rig and a dead-centered "fixed" rig can share one
  boom: the only difference is whether that lateral offset is nonzero.
- **Vertical framing** (look slightly down at the character instead of dead
  level with its chest) is a constant vertical lift on the pivot's anchor
  point, applied once, not per frame — e.g. anchor the pivot a bit *below*
  the head/eye point that the first-person camera would use, then lift the
  boom a bit above that. Two small constants, not a special case.

## 4. Collision: shrink the boom, don't move the camera sideways

The camera should never end up inside a wall, and it should never clip
*through* the character either. The robust way to do this with a scalar
boom length:

1. Cast a ray (or thin shape) from the pivot outward along the boom's
   direction, for the boom's *configured* length.
2. If it hits something before reaching full length, use the hit distance
   (minus a small skin margin) as *this frame's* actual boom length instead.
3. Recover smoothly back toward the configured length once the obstruction
   clears — either instantly (pop) or eased over a few frames (smoother, but
   can lag behind a camera moving fast through tight geometry).

Godot's `SpringArm3D` is exactly this pattern built in (this project just
sets `spring_length` and lets it cast); other engines call it a "camera
collision probe" or implement it by hand as a raycast each frame. The
**shape** of the probe matters: a bare ray can poke through a thin diagonal
wall at a grazing angle that a small sphere/capsule probe would catch —
prefer a thin capsule/sphere sweep over a single ray if your engine makes
that easy.

Do **not** try to solve camera collision by sliding the camera sideways or
by raising/lowering it — either breaks the orbit (the camera is no longer
on the sphere the player expects it to be on) and reintroduces exactly the
clipping problem in some other direction. Shrinking the one scalar is the
only move that keeps the geometry of "camera orbits at radius R around the
pivot" intact under all orientations.

## 5. Where the pivot actually sits

Anchoring the pivot to the literal character origin (feet, usually) means a
third-person camera is pointed at the ground and the character fills the
bottom third of the frame. Anchor it to a point on the upper body instead —
this project uses the head/eye bone's world position minus a fixed drop
(roughly chest height), falling back to a fixed height above the character's
origin if no skeleton/bone is available yet. If the character has a skeleton
and plays animations, prefer deriving the anchor from a bone each frame
rather than a constant local offset: a constant drifts away from the actual
model the moment a crouch, a lean, or any other animation moves the rig, and
the camera then floats relative to what's on screen.

## 6. Practical checklist when porting this to a new engine/game

- [ ] Pivot's rotation is two independent floats (yaw wraps, pitch clamps),
      rebuilt from scratch each frame — never chained incremental rotations.
- [ ] Decide locked / free-orbit / leashed / fixed *per camera mode*, and
      make sure the mouse-look function is the only place that writes the
      pivot's yaw/pitch, and — for free-orbit/fixed — that it is explicitly
      forbidden from writing the character's own yaw.
- [ ] Boom distance is a single clamped scalar; zoom and shoulder-swap are
      both expressed purely in terms of it plus one lateral offset.
- [ ] A collision probe shrinks that scalar before the camera is placed;
      nothing else moves the camera to avoid geometry.
- [ ] Pivot anchor tracks a bone/attach point on the upper body, not the
      character's feet-level origin, and re-reads that point every frame if
      the rig animates.
- [ ] If there's also a first-person mode sharing the character, make sure
      its camera sync and this orbit sync are two separate functions picked
      by mode — trying to parametrize one function to cover both is usually
      where head-bob, look-down offsets, or other first-person-only effects
      leak into third person.

None of the above is tied to Godot's node names — `SpringArm3D` is just this
project's collision probe, `CameraPivot`/`OrbitBoom`/`OrbitCamera` are just
this project's names for Pivot/Boom/Camera. Any engine with a scene graph,
a raycast, and per-frame script access to a couple of floats can reproduce
the whole thing.
