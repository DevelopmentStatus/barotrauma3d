"""Draft an anatomy_profile.json for a species from its manifest (run creature_extract.py first).

    python creature_profile_draft.py Mudraptor [--force] [--flat 0.55]

The draft is a starting point, not a finished profile: it guesses roles, widths, mirror pairs and joint
blending from limb names, types, source rects and sprite depths. Edit the result by hand afterwards.
An existing anatomy_profile.json is kept unless --force is given.

Rules:
  - Role and width from the limb name and type (head, jaw, armour, fin, claw/foot/toe, leg/arm, tail, body).
  - Mirror pairs: limbs that share a source rect with a different sprite depth, or Left/Right name pairs.
    The one drawn in front (lower depth) is the near side (+z), the other the far side (-z).
    Chains splay outwards: each paired limb sits a little further out than its paired parent.
  - Tails taper along the chain.
  - Head, jaw, armour, claws, feet and toes are rigid; joints touching a rigid limb do not blend.
  - Blend radius is a third of the smaller of the two sprites' short sides.
"""
import json
import math
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))

BODY_WORDS = ("torso", "spine", "chest", "pelvis", "neck", "body", "abdomen", "thorax")


def words(limb):
    return f"{limb['name']} {limb['type']}".lower()


def kind_of(w):
    if "armor" in w or "armour" in w or "shell" in w or "plate" in w:
        return "armour"
    if "jaw" in w or "mandible" in w or "chin" in w:
        return "jaw"
    if "head" in w or "skull" in w:
        return "head"
    if "fin" in w:
        return "fin"
    if any(k in w for k in ("claw", "foot", "toe", "pincer", "hand")):
        return "claw"
    if "tail" in w:
        return "tail"
    if any(k in w for k in ("leg", "arm", "thigh", "shoulder", "appendage", "tentacle")):
        return "leg"
    if any(k in w for k in BODY_WORDS):
        return "body"
    return None


def classify(limb):
    # The name wins over the XML type: the Latcher's legs are typed Tail, Jove's chin has no type at all.
    return kind_of(limb["name"].lower()) or kind_of(limb["type"].lower()) or "part"


_ROUND = {"open_px": 4}
HUMANOID = {
    "torso": {"width_ratio": [[0.0, 1.35], [0.5, 1.3], [1.0, 1.1]], "axis_deg": 90, "open_px": 6, "thin_k": 0.6},
    "waist": {"width_ratio": 1.45, "axis_deg": 90, "open_px": 6, "thin_k": 0.6},
    "head": {"width_ratio": 0.7, "axis_deg": 90, "open_px": 6},
    "leftarm": {"width_ratio": 0.9, **_ROUND}, "rightarm": {"width_ratio": 0.9, **_ROUND},
    "leftforearm": {"width_ratio": 0.85, **_ROUND}, "rightforearm": {"width_ratio": 0.85, **_ROUND},
    "lefthand": {"width_ratio": 0.6, "open_px": 3, "thin_k": 0.6}, "righthand": {"width_ratio": 0.6, "open_px": 3, "thin_k": 0.6},
    "leftthigh": {"width_ratio": 1.0, **_ROUND}, "rightthigh": {"width_ratio": 1.0, **_ROUND},
    "leftleg": {"width_ratio": 1.0, **_ROUND}, "rightleg": {"width_ratio": 1.0, **_ROUND},
    "leftfoot": {"width_ratio": 0.75, **_ROUND}, "rightfoot": {"width_ratio": 0.75, **_ROUND},
}


def side_key(name):
    n = name.lower()
    # "RightArm (2)" and "LeftArm (4)": the limb ID in brackets differs between the halves of a pair.
    return re.sub(r"\(\d+\)|left|right|\s", "", n)


def main(species, force=False, flat=1.0):
    folder = os.path.join(HERE, species)
    out_path = os.path.join(folder, "anatomy_profile.json")
    if os.path.exists(out_path) and not force:
        print(f"keep {out_path} (use --force to redraft)")
        return
    with open(os.path.join(folder, f"{species.lower()}_manifest.json")) as f:
        m = json.load(f)
    limbs = {l["id"]: l for l in m["limbs"] if l.get("in_rig")}
    main_limb = limbs[m["main_limb"]]

    # Mirror pairs.
    side = {}
    ids = sorted(limbs)
    for i in ids:
        for j in ids:
            if j <= i or i in side or j in side:
                continue
            a, b = limbs[i], limbs[j]
            # A mirror pair shares a sprite AND sits in the same place in the rest pose. Limbs that only reuse a
            # sprite along the body (tail segments, a row of spikes) are not pairs.
            gap = math.dist(a["rest_centre_px"], b["rest_centre_px"])
            same_rect = (all(abs(p - q) <= 3 for p, q in zip(a["rect"], b["rect"]))
                         and gap < 0.25 * max(a["rect"][2], a["rect"][3]))
            same_name = side_key(a["name"]) == side_key(b["name"]) and a["name"].lower() != b["name"].lower()
            # Left/Right halves already apart in the sprite at the same depth (top or front views: the Endworm's
            # armour plates, Jove's mirrored torso) stay in the sprite plane.
            equal_depth = abs(a["sprite_depth"] - b["sprite_depth"]) <= 1e-4
            if same_name and equal_depth and gap >= 0.25 * max(a["rect"][2], a["rect"][3]):
                same_name = False
            if classify(a) in ("tail", "body", "head", "jaw") and not same_name:
                same_rect = False
            if not (same_rect or same_name):
                continue
            if abs(a["sprite_depth"] - b["sprite_depth"]) > 1e-4:
                near, far = (i, j) if a["sprite_depth"] < b["sprite_depth"] else (j, i)
            else:
                near, far = (i, j) if "right" in a["name"].lower() else (j, i)
            side[near], side[far] = 1, -1
    # A part attached to a paired limb inherits its side (toes, claws drawn with their own rect).
    changed = True
    while changed:
        changed = False
        for lid, l in limbs.items():
            if lid not in side and l["parent"] in side and classify(l) in ("claw", "leg", "fin", "part", "armour"):
                side[lid] = side[l["parent"]]
                changed = True

    # Body orientation: from the main limb to the farthest tail limb (or the farthest limb). Worms and front-view
    # creatures (Endworm, Jove, Ancient) run vertically in the sprite, so their cross-sections are horizontal runs.
    tails = [l for l in limbs.values() if classify(l) == "tail"] or list(limbs.values())
    far = max(tails, key=lambda l: math.dist(l["rest_centre_px"], main_limb["rest_centre_px"]))
    dx = far["rest_centre_px"][0] - main_limb["rest_centre_px"][0]
    dy = far["rest_centre_px"][1] - main_limb["rest_centre_px"][1]
    vertical = abs(dy) > abs(dx)
    body_axis = 90 if vertical else 0
    body_half_h = main_limb["rect"][2 if vertical else 3] / 2.0
    base_z = 0.45 * 0.72 * body_half_h * flat

    def pair_depth(lid):
        n, cur = 0, limbs[lid]["parent"]
        while cur is not None and cur in side:
            n += 1
            cur = limbs[cur]["parent"]
        return n

    def tail_index(lid):
        n, cur = 0, lid
        while cur is not None and classify(limbs[cur]) == "tail":
            n += 1
            cur = limbs[cur]["parent"]
        return n

    tail_len = max([tail_index(l) for l in limbs] + [1])
    types = {l["type"].lower() for l in limbs.values()}
    humanoid = {"torso", "leftarm", "rightarm", "leftthigh", "rightthigh"} <= types and vertical
    profile_limbs = {}
    rigid = set()
    for lid, l in sorted(limbs.items()):
        kind = classify(l)
        s = {"role": f"{kind} ({l['name']})"}
        if kind == "head":
            s.update(width_ratio=[[0.0, 0.6], [0.4, 0.85], [1.0, 0.6]], open_px=6, rigid=True, axis_deg=body_axis)
        elif kind == "jaw":
            s.update(width_ratio=[[0.0, 0.7], [1.0, 0.45]], open_px=6, thin_k=0.6, rigid=True, axis_deg=body_axis)
        elif kind == "armour":
            s.update(width_ratio=0.85, open_px=5, thin_k=0.6, rigid=True)
        elif kind == "fin":
            s.update(width_ratio=0.28, open_px=3, thin_k=0.4)
        elif kind == "claw":
            s.update(width_ratio=0.35, open_px=3, thin_k=0.45, rigid=True)
        elif kind == "tail":
            t = (tail_index(lid) - 1) / max(tail_len - 1, 1)
            s.update(width_ratio=round(0.68 - 0.3 * t, 2), open_px=6, thin_k=0.55, axis_deg=body_axis)
        elif kind == "leg":
            s.update(width_ratio=0.65, open_px=4)
        elif kind == "body":
            s.update(width_ratio=[[0.0, 0.66], [0.5, 0.76], [1.0, 0.7]], open_px=7, thin_k=0.55, axis_deg=body_axis)
        else:
            s.update(width_ratio=0.7, open_px=5)
        human = HUMANOID.get(l["type"].lower()) if humanoid else None
        if human:
            # Human-shaped limbs (husks): the side sprite shows front-to-back depth; the body is wider than deep.
            s = {"role": f"{l['type'].lower()} ({l['name']})", **human, "rigid": l["type"].lower() in ("head", "lefthand", "righthand")}
            if not s["rigid"]:
                del s["rigid"]
        if flat != 1.0 and isinstance(s["width_ratio"], (int, float)) and kind not in ("fin", "claw"):
            s["width_ratio"] = round(s["width_ratio"] * flat, 2)
        elif flat != 1.0 and isinstance(s["width_ratio"], list):
            s["width_ratio"] = [[p, round(r * flat, 2)] for p, r in s["width_ratio"]]
        if lid in side and human:
            # Arms hang at the shoulders, legs at the hips, measured from the torso's front-to-back depth. Ratios taken from Human_Male.glb in the broken diving suit (arm centres 0.16 m, leg centres 0.078 m out, torso 0.40 m deep), with the arms 3 cm further out so they clip less into the torso, matching ArmSpread in CharacterModels.cs.
            lateral = 0.68 if l["type"].lower().endswith(("arm", "forearm", "hand")) else 0.28
            s["z_px"] = round(side[lid] * lateral * body_half_h)
        elif lid in side:
            s["z_px"] = round(side[lid] * base_z * (1 + 0.25 * pair_depth(lid)))
        if l.get("color_alpha", 255) == 0:
            # Invisible while alive (Color alpha 0): keep it a 2D sprite so it never shows as a solid.
            s = {"role": f"invisible while alive ({l['name']})", "sprite_only": True}
        if s.get("rigid"):
            rigid.add(lid)
        profile_limbs[str(lid)] = s

    joints = {"_doc": "blend: vertices within radius_px of the pivot take up to 50% of the other limb's bone "
                      "(50/50 at the pivot). sides: both | child | parent | none.",
              "default": {"radius_px": 0, "sides": "none"}}
    for lid, l in sorted(limbs.items()):
        if l["parent"] is None:
            continue
        p = limbs[l["parent"]]
        r = round(min(min(l["rect"][2:]), min(p["rect"][2:])) / 3.0)
        if lid in rigid or p["id"] in rigid:
            joints[l["parent_joint"]] = {"radius_px": 0, "sides": "none"}
        elif lid in side and p["id"] not in side:
            joints[l["parent_joint"]] = {"radius_px": r, "sides": "child"}
        else:
            joints[l["parent_joint"]] = {"radius_px": r, "sides": "both"}

    profile = {
        "species": species,
        "_measured": f"Length, height, side silhouette, joint pivots and limits come from the sprites and {os.path.basename(m['ragdoll_xml'])}.",
        "_inferred": "Drafted by creature_profile_draft.py, then tuned by hand: widths, lateral offsets of mirror pairs, "
                     "thin-feature rounding and joint blending. A side sprite cannot establish these.",
        "px_to_m": round(m["game_m_per_px"], 6),
        "defaults": {"width_ratio": 0.7, "z_px": 0, "open_px": 5, "thin_k": 0.85, "grid_px": 6,
                     "alpha_threshold": 110, "min_island_px": 60, "rigid": False},
        "limbs": profile_limbs,
        "joints": joints,
    }
    with open(out_path, "w") as f:
        json.dump(profile, f, indent=1)
    print(json.dumps({"species": species, "limbs": len(profile_limbs), "pairs": len(side), "rigid": len(rigid), "vertical": vertical}))


if __name__ == "__main__":
    args = sys.argv[1:]
    flat = 1.0
    if "--flat" in args:
        k = args.index("--flat")
        flat = float(args[k + 1])
        del args[k:k + 2]
    force = "--force" in args
    args = [a for a in args if a != "--force"]
    main(args[0], force=force, flat=flat)
