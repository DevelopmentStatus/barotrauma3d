# First-Person Camera: Rotation, Limits and Body Turn (porting guide)

How the PhysicalCombat first-person camera handles mouse look, pitch and yaw limits, and the point where the
body starts turning with the view. Sections 1–7 apply to any engine. Section 8 lists the KOTOR II (Steam 1.0.2)
values the code was built on.

Source: `src/camera/first_person.cpp`, mainly `hkOnAStickUpdate`, `bodyTurn` and `updateSoldier`.

---

## 1. Conventions

| Thing | Convention |
|---|---|
| Up axis | +Z |
| Forward at yaw 0 | +Y |
| Yaw | radians about +Z. Positive is counter-clockwise seen from above, so mouse right gives negative yaw |
| Forward vector from yaw | `fwd = (-sin(yaw), cos(yaw), 0)` |
| Pitch (`pitchDown`) | **degrees**, positive looks **down** |
| Quaternions | `w, x, y, z` |
| Camera model | looks down its own −Z. `Rx(90°)` is level. |
| Angle wrap | `wrapPi(a)` keeps a value in (−π, π] |

If your engine uses Y-up or −Z forward, convert once at the boundary. Keep the maths below in this frame.

---

## 2. Mouse input

```
each frame:
  centre = window client centre (screen coords)
  if captured_last_frame: dx, dy = cursor - centre
  else:                   dx = dy = 0            // skip the first delta after (re)capturing
  SetCursorPos(centre)
  captured_last_frame = capturing_this_frame
```

Do not capture when:
- first person is off
- the user pressed the "unlock mouse" key
- the game is paused or a menu is open
- another camera behaviour took over (dialogue, cutscene, death). KOTOR II detects this as "our camera update has
  not run for more than 250 ms"
- the game window is not in the foreground

Defaults: `mouseSensitivity = 0.15` degrees per pixel, `invertY = false`.

---

## 3. Yaw (horizontal), with no limit on the camera

Yaw is **not** stored by the mod. Each mouse delta is multiplied into the engine's own orbit-camera yaw **before**
the engine's camera update runs. Because of that, the engine's camera-relative movement still uses the view.

```
a   = -dx * sens * DEG * 0.5                 // half angle; right = clockwise from above
yaw = quat(cos a, 0, 0, sin a) * yaw         // pre-multiply, Z-axis rotation
```

Afterwards, read the yaw back and remove every part except the twist about Z:

```
n   = sqrt(yaw.w² + yaw.z²);  yaw = (yaw.w/n, 0, 0, yaw.z/n)
yawRadians = 2 * atan2(yaw.z, yaw.w)
```

The **camera** yaw has no limit. Only the body follows it inside limits (sections 5 and 6).

> Porting: if the other game has no orbit-yaw field you can drive, keep your own `viewYaw` float. Then also feed
> it to whatever that game uses for camera-relative movement. Otherwise W walks the old direction.

---

## 4. Pitch (vertical), clamped

The mod owns pitch. The engine never sees it.

```
pitchDown += (invertY ? -dy : dy) * sens
pitchDown  = clamp(pitchDown, -pitchLimit, +pitchLimit)     // pitchLimit = 75°
```

### Eye position (head bone plus offsets)

```
head    = world position of the head bone ("head_g")
fwdDist = eyeForward + lookDownForward * max(0, pitchDown) / 90
eye     = head + fwd(yaw) * fwdDist + (0, 0, eyeUp)
```

| Param | Default | Purpose |
|---|---|---|
| `eyeForward` | 0.10 | moves the camera ahead of the head bone, out of the skull |
| `eyeUp` | 0.06 | puts the camera at eye height above the bone |
| `lookDownForward` | 0.05 | extra forward offset at full look-down, so you see your body and not the inside of your chest |

Hide the head, hair and headgear by setting their scale to about 0.001. Restore the real scale for the moment you
read the head bone position, then hide them again.

### Orientation

```
h    = (90° - pitchDown) * DEG * 0.5
look = yaw * quat(cos h, sin h, 0, 0)        // yaw, then tilt about local X
```

If your camera looks down +Y and not −Z, drop the 90° offset and use `Rx(-pitchDown)`.

### Aim ray (for shots or hit tests)

```
dir = (fwd.x * cos(pitch), fwd.y * cos(pitch), -sin(pitch))      // pitch = pitchDown in radians
```

### Don't fight the engine's camera

At the end of the frame, save the engine's own camera pose and then write yours. Before the next engine camera
update, **put the engine's pose back**. Its smoothing and collision state then never start from your pose.

---

## 5. Standing still: the body-turn cone

This answers "how far can I look before the body turns".

- Inside **±`bodyTurnLimit`** (default **60°**) of the body's facing, only the view moves. The body stays put.
- Past that, the body turns so it stays exactly on the edge of the cone, `limit` degrees behind the view. The body
  is dragged along and never snaps to face forward.
- `bodyTurnLimit = 0` turns the feature off.

```
// only while standing (smoothed planar speed below 0.3 units/s) and not pressing move keys
speed += (|Δpos.xy| / dt - speed) * min(1, dt * 10)
if speed > 0.3: return

d = wrapPi(viewYaw - bodyYaw)
if |d| <= limit: return
target = viewYaw - sign(d) * limit
setFacing( (-sin target, cos target, 0) )
```

Notes:
- `setFacing` needs both the client facing and the authoritative (server) facing in an engine that has both. If you
  only set the visual model, the game resets it.
- One-time convention check: on first use, compare the facing vector the engine stores with the model's yaw
  forward. If `dot < 0.95`, turn the feature off. A wrong sign would spin the body the wrong way.
- The facing jumps to the cone edge, but the hips (section 6) ease toward it at `kHipsRate`. The turn looks smooth.

---

## 6. Moving: hips, waist and shoulders (SWBF2-style)

While a move key is held, the body is **not** turned by the cone from section 5. These limits apply:

| Constant | Value | Meaning |
|---|---|---|
| `kLegLimit` | **72°** | hips/legs may point at most this far from the view yaw |
| `kBackEnter` | **108°** | move direction more than this far from the view: backpedal mode |
| `kBackLeave` | **72°** | leave backpedal below this (hysteresis) |
| `kTwistLimit` | **80°** | waist (`torso_g`) twist toward the view, clamped |
| `kHipsRate` | 9 /s | hips yaw easing rate |
| `kTwistRate` | 14 /s | waist twist, bend and shoulder easing rate |
| `kAlertBlend` | 4 /s | blends aim pitch in and out (about 0.25 s) |

```
f = W - S;  s = D - A;  if both non-zero: scale by 0.7071
off     = atan2(-s, f)              // move dir relative to the view, 0 = forward, + = left
backward: on when |off| > 108°, off when |off| < 72°
moveYaw = viewYaw + off
setFacing(moveYaw)                  // the engine steps along the facing, so the body goes straight there
legs       = wrapPi((backward ? moveYaw + π : moveYaw) - viewYaw)
hipsTarget = viewYaw + clamp(legs, -72°, +72°)
if backward: play the walk/run clip at negative speed
```

Standing, `hipsTarget` is the engine's own body facing, which the cone from section 5 limits.

**Stopping:** while the engine plays its stop frames after the keys are released, hold `hipsYaw` where it is.
Once those frames end, write `hipsYaw` back as the facing. Without that, the body swings to the old move direction
(behind you after walking backwards).

**Every frame:**

```
hipsYaw  = wrapPi(hipsYaw + wrapPi(hipsTarget - hipsYaw) * min(1, dt * 9))
twistTgt = clamp(wrapPi(viewYaw - hipsYaw), -80°, +80°)
twist   += (twistTgt - twist) * min(1, dt * 14)
```

Apply the hips yaw by replacing the yaw the engine writes to the model (hook its set-orientation call). Apply the
waist as `torso_local = Rz(twist) * Rx(bend) * animated_local`.

**Order of operations:** before the engine's animation update, put the animated local rotation back, then apply
the twist again after the update. If your twist is still on the bone when the animation blend runs, it is counted
twice. That showed up as a −152° waist during the walk-to-run change.

### Pitch shared across the body while aiming

```
aim = -pitchDown * DEG * alertWeight              // negative = weapon down
blaster:   shoulder = clamp(aim * 0.8, ±55°)      // aimShoulderShare, aimShoulderLimit
           bend     = clamp(aim - shoulder, ±45°) // kWaistLimit
other:     bend     = aim * aimBendShare (default 0)
```

Both upper arms rotate about the **same** world axis, the view's right vector `(cos yaw, sin yaw, 0)`. A two-handed
weapon then moves as one rigid piece: `local' = P⁻¹ · R · P · local`, where P is the parent's world rotation.

---

## 7. Summary of limits

| What | Limit | Default |
|---|---|---|
| Camera yaw | none | – |
| Camera pitch | ±`pitchLimit` | 75° |
| View-to-body angle, standing | ±`bodyTurnLimit`, body dragged at the edge | 60° (0 = off) |
| Standing threshold | smoothed planar speed | < 0.3 units/s |
| Hips from the view, moving | ±`kLegLimit` | 72° |
| Backpedal hysteresis | enter / leave | 108° / 72° |
| Waist twist | ±`kTwistLimit` | 80° |
| Shoulder pitch (blasters) | ±`aimShoulderLimit` | 55° |
| Waist bend | ±`kWaistLimit` | 45° |

The waist twist limit (80°) is larger than the standing cone (60°). The torso therefore always reaches the view
before the body has to turn, and the upper body never lags behind the camera.

INI keys (`[Camera]` in `PhysicalCombat.ini`): `MouseSensitivity`, `PitchLimit`, `LookDownForward`,
`BodyTurnLimit`, `StartInFirstPerson`. `eyeForward`, `eyeUp` and `invertY` have header defaults in
`include/camera/first_person.h`.

---

## 8. KOTOR II reference (Steam 1.0.2, base 0x400000)

Use these only for KOTOR II. Find the equivalents in the other game; don't copy the addresses.

- Hooked: `CSWBehaviorCameraOnAStick::Update(float dt)`, the follow camera. Mouse yaw goes into the behaviour's yaw
  quaternion (`cam::BehYawQuat`) before the original runs. The pose is written after it, with the camera vtable's
  `SetPosition` / `SetOrientation`.
- The vanilla mouse turn (`BehMouseTurn`) and keyboard turn (`BehKeyTurn`) are set to 0 while the mouse is
  captured, so A/D strafe and right-drag does nothing.
- Facing: client `SetFacing` vtable slot plus server `CSWSObject::SetFacing`. The player-turn path the game itself
  uses is 0x7F3EA0.
- Head bone: `head_g`, through `Gob::FindNode`. Player-created characters keep it on a separate head model, reached
  with `CSWCAnimBase::GetPartModel(0xFE)`.
- Pause detection: the sum of the player's animation channel times stops changing for 3 frames.
- All offsets are in `include/engine/profile_steam_102.h`. The evidence is in `docs/ENGINE_FINDINGS.md`
  F-040…F-053.
