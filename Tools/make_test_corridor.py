"""Generates ModFiles/TestSubs/TestCorridor.sub: a long, straight test corridor for the 3D renderer.

Testing only. Five 12 m rooms in a row (60 m), joined by open doorways, with:
  - a ceiling lamp every 3 m (alternating warm/cool, unpowered: PowerConsumption 0),
  - a ladder up to a 2.6 m platform in every room, and stairs up to a 3.2 m landing in every other room,
  - cabinets, lockers and shelves against the back wall to cast shadows,
  - loose items on the floor (crates, toolboxes, tools),
  - one crew spawn per room, so the sandbox crew stand along the corridor.

Run from the workspace root:  python Tools/make_test_corridor.py
Structures need a name attribute (MapEntity.LoadAll reads it directly).
Units are Barotrauma display units (100 per metre). A rect is "left,top,width,height"; y grows upward.
"""
import gzip
import os
from xml.sax.saxutils import quoteattr

ROOMS = 5
ROOM_W = 1200          # 12 m per room
FLOOR = -200           # walking surface
CEIL = 400             # 6 m tall rooms: head room above the platforms and stair landings
WALL = 48              # deck and ceiling plate thickness
DOOR_H = 220           # doorway height
LEFT = -ROOMS * ROOM_W // 2
RIGHT = LEFT + ROOMS * ROOM_W
PLATFORM_Y = 60        # platform top, 2.6 m above the floor
STAIRS_W, STAIRS_H = 256, 320  # vanilla stairsright: 45 degrees, 3.2 m rise

next_id = 1
parts = []


def new_id():
    global next_id
    next_id += 1
    return next_id


def attrs(**kv):
    return " ".join(f"{k}={quoteattr(str(v))}" for k, v in kv.items())


def rect(x, y, w, h):
    return f"{int(x)},{int(y)},{int(w)},{int(h)}"


def structure(identifier, x, y, w, h, scale=0.5, depth=0.1, color="165,150,150,255", **extra):
    parts.append(f"  <Structure {attrs(name=identifier, identifier=identifier, ID=new_id(), rect=rect(x, y, w, h), Scale=scale, Rotation=0, SpriteColor=color, SpriteDepth=depth, **extra)} />")


def item(identifier, x, y, w, h, scale=0.5, children="", **extra):
    body = f"  <Item {attrs(name='', identifier=identifier, ID=new_id(), rect=rect(x, y, w, h), Scale=scale, **extra)}"
    parts.append(body + (f">\n{children}\n  </Item>" if children else " />"))


def hull(x, y, w, h, name):
    parts.append(f"  <Hull {attrs(ID=new_id(), rect=rect(x, y, w, h), water=0, RoomName=name, AmbientLight='40,60,90,25')} />")


def gap(x, y, w, h, horizontal):
    parts.append(f"  <Gap {attrs(ID=new_id(), horizontal=str(horizontal).lower(), rect=rect(x, y, w, h))} />")


def waypoint(x, y, **extra):
    wid = new_id()
    parts.append(f"  <WayPoint {attrs(ID=wid, x=int(x), y=int(y), **extra)} />")
    return wid


JOBS = [("captain", "id_captain"), ("engineer", "id_engineer"), ("mechanic", "id_mechanic"),
        ("securityofficer", "id_security"), ("medicaldoctor", "id_medic")]
LAMP_COLOURS = ["255,190,120,255", "170,210,255,255"]

height = CEIL - FLOOR
for room in range(ROOMS):
    x0 = LEFT + room * ROOM_W
    hull(x0, CEIL, ROOM_W, height, f"Test corridor {room + 1}")
    # Back wall, deck and ceiling plates.
    structure("FF_Wall_D2", x0, CEIL, ROOM_W, height, scale=1, depth=0.9, color="205,205,190,255",
              TextureScale="0.5,0.5")
    structure("ff_x_wall", x0, FLOOR, ROOM_W, WALL)
    structure("ff_x_wall", x0, CEIL + WALL, ROOM_W, WALL)

    # Ceiling lamps every 3 m.
    for i, lx in enumerate(range(150, ROOM_W, 300)):
        colour = LAMP_COLOURS[(room * 4 + i) % 2]
        light_attrs = attrs(Range=900, CastShadows="True", IsOn="True", Flicker=0, PulseFrequency=0,
                            BlinkFrequency=0, LightColor=colour, MinVoltage=0, PowerConsumption=0, Voltage=1)
        light = f"    <LightComponent {light_attrs} />"
        item("lighthalogenmm02", x0 + lx - 32, CEIL, 64, 40, scale=0.4, children=light)

    # A ladder up to a platform; the platform and ladder throw shadows across the floor and back wall.
    px = x0 + 150
    structure("platform", px, PLATFORM_Y, 360, 27, scale=1, depth=0.8, color="255,255,255,255")
    item("ladder", px - 14, PLATFORM_Y + 40, 11, PLATFORM_Y + 40 - FLOOR, Tags="ladder")

    # Shadow casters against the back wall.
    item("mediumsteelcabinet", x0 + 20, FLOOR + 187, 87, 187)

    # Every other room: stairs up to a landing (the stairs' own steps and the landing cast shadows too).
    if room % 2 == 1:
        sx = x0 + 620
        structure("stairsright", sx, FLOOR + STAIRS_H, STAIRS_W, STAIRS_H, scale=1, depth=0.1, color="200,200,200,255",
                  Layer="Ladders")
        structure("platform", sx + STAIRS_W, FLOOR + STAIRS_H, ROOM_W - 620 - STAIRS_W - 40, 27, scale=1, depth=0.8,
                  color="255,255,255,255")
    item("divingsuitlocker", x0 + 880, FLOOR + 127, 49, 127)
    item("suppliescabinet", x0 + 980, FLOOR + 140, 60, 66)
    item("mediumsteelcabinet", px + 120, PLATFORM_Y + 187, 87, 187)

    # Loose items on the floor (they settle when the round starts).
    for dx, identifier in [(300, "metalcrate"), (650, "toolbox"), (760, "wrench"), (820, "crowbar"),
                           (1060, "flashlight"), (1120, "weldingtool")]:
        item(identifier, x0 + dx, FLOOR + 60, 40, 40)

    # One crew spawn per room, and a walking path along the floor.
    job, card = JOBS[room % len(JOBS)]
    waypoint(x0 + 600, FLOOR + 60, spawn="Human", job=job, idcardtags=card)

    # Divider to the next room: a wall above an open doorway.
    if room < ROOMS - 1:
        bx = x0 + ROOM_W
        structure("y_wallwpipes", bx - 16, CEIL, 32, height - DOOR_H)
        gap(bx - 16, FLOOR + DOOR_H, 32, DOOR_H, horizontal=True)

# End walls.
structure("y_wallwpipes", LEFT - 32, CEIL + WALL, 32, height + 2 * WALL)
structure("y_wallwpipes", RIGHT, CEIL + WALL, 32, height + 2 * WALL)

# Path waypoints along the floor, linked in a chain so the crew can walk the corridor.
path = []
for x in range(LEFT + 100, RIGHT, 200):
    path.append((new_id(), x))
for i, (wid, x) in enumerate(path):
    links = {}
    n = 0
    for j in (i - 1, i + 1):
        if 0 <= j < len(path):
            links[f"linkedto{n}"] = path[j][0]
            n += 1
    parts.append(f"  <WayPoint {attrs(ID=wid, x=x, y=FLOOR + 60, spawn='Path', **links)} />")

width = RIGHT - LEFT + 64
header = attrs(name="TestCorridor", description="Barotrauma 3D test corridor (testing only).", type="Player",
               tier=1, price=1000, gameversion="1.15.24.0", dimensions=f"{width},{height + 2 * WALL}",
               cargocapacity=0, recommendedcrewsizemin=1, recommendedcrewsizemax=5,
               recommendedcrewexperience="CrewExperienceLow", requiredcontentpackages="", initialsuppliesspawned="true",
               noitems="false", lowfuel="false", ismanuallyoutfitted="true", tags="0", outposttags="")
xml = f"<Submarine {header}>\n" + "\n".join(parts) + "\n</Submarine>\n"

root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
out = os.path.join(root, "ModFiles", "TestSubs", "TestCorridor.sub")
os.makedirs(os.path.dirname(out), exist_ok=True)
with gzip.open(out, "wb") as f:
    f.write(xml.encode("utf-8"))
print(f"Wrote {out}: {ROOMS} rooms, {ROOMS * ROOM_W / 100:.0f} m long, {len(parts)} entities.")
