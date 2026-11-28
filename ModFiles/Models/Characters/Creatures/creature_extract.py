"""Phase 1 of the creature pipeline: read a species' ragdoll XML and sprite atlas.

    python creature_extract.py Crawler

Writes into Creatures/<Species>/:
    <species>_manifest.json   limbs, sprite rects, origins, joints (atlas pixels), rest pose
    references/segments/L<id>_<name>.png   each limb sprite, transparent, full resolution
    references/assembled_side.png          the rest pose assembled from the sprites (validation target)
    references/contact_sheet.png           annotated: limb ids, body centres, joint anchors
    textures/<species>_albedo.png           the atlas with colour bled into transparent pixels, alpha 1

Units. Everything is in atlas pixels with +Y up, relative to each limb's sprite origin (its body centre).
The game draws a sprite at Limb.Scale * TextureScale and places joints at anchor * Limb.Scale, so an XML
anchor is anchor / TextureScale atlas pixels from the origin (Limb.cs, Limb.Draw). Sprite orientation
only steers AI; it does not rotate the drawn sprite, so the rest pose is every body at angle 0.
"""
import json
import math
import os
import sys
import xml.etree.ElementTree as ET
from collections import deque

import numpy as np
from PIL import Image, ImageDraw
from scipy import ndimage

GAME = os.environ.get("BAROTRAUMA_DIR", r"A:\SteamLibrary\steamapps\common\Barotrauma")
HERE = os.path.dirname(os.path.abspath(__file__))


def floats(text, n=2):
    parts = [float(p) for p in text.replace(" ", "").split(",")]
    return parts[:n]


def game_path(rel):
    return os.path.join(GAME, rel.replace("/", os.sep))


def find_variant(species):
    """A <Charactervariant> (Content/Characters/Variants/<Species>/<Species>.xml) has no ragdoll of its own:
    it inherits the parent's ragdoll and may swap the texture. Returns (parent, texture or None), or None."""
    if os.path.isdir(game_path(f"Content/Characters/{species}")):
        return None
    for rel in (f"Content/Characters/Variants/{species}/{species}.xml", f"Content/Characters/Variants/{species}.xml"):
        path = game_path(rel)
        if os.path.isfile(path):
            root = ET.parse(path).getroot()
            va = {k.lower(): v for k, v in root.attrib.items()}
            rd = next(({k.lower(): v for k, v in el.attrib.items()} for el in root.iter() if el.tag.lower() == "ragdoll"), {})
            # sourcerectscale < 1: the variant's texture is a smaller copy of the parent's (Crawler_hatchling).
            return va["inherit"], va.get("texture") or None, float(rd.get("sourcerectscale", "1"))
    return None


def find_ragdoll(species):
    variant = find_variant(species)
    if variant:
        return find_ragdoll(variant[0])
    folder = game_path(f"Content/Characters/{species}/Ragdolls")
    if not os.path.isdir(folder):
        # Some species keep the ragdoll next to the character file (Spineling_morbusine_ragdoll.xml).
        folder = game_path(f"Content/Characters/{species}")
        files = [f for f in os.listdir(folder) if f.lower().endswith(".xml") and "ragdoll" in f.lower()]
        if not files:
            raise FileNotFoundError(f"no ragdoll XML for {species}")
        return os.path.join(folder, files[0])
    files = [f for f in os.listdir(folder) if f.lower().endswith(".xml")]
    default = [f for f in files if "default" in f.lower()]
    return os.path.join(folder, (default or files)[0])


def bleed(rgba, iterations=48):
    """Fill transparent pixels with the colour of the nearest opaque pixel, then make the atlas opaque.
    The mesh silhouette, not alpha, defines the outline, so rim UVs must never sample transparency."""
    alpha = rgba[..., 3] > 127
    if not alpha.any():
        return rgba
    _, (iy, ix) = ndimage.distance_transform_edt(~alpha, return_indices=True)
    out = rgba[iy, ix].copy()
    # Undo premultiplied-looking dark fringes: rim pixels with partial alpha take the inner colour.
    out[..., 3] = 255
    return out


def oriented(crop, limb):
    """MirrorHorizontally / MirrorVertically flip the image inside the same quad (SpriteEffects in PhysicsBody.Draw):
    the origin, and so the body centre, stays put. Segments are stored as drawn."""
    if limb["mirror_h"]:
        crop = crop.transpose(Image.FLIP_LEFT_RIGHT)
    if limb["mirror_v"]:
        crop = crop.transpose(Image.FLIP_TOP_BOTTOM)
    return crop


def main(species):
    xml_path = find_ragdoll(species)
    root = ET.parse(xml_path).getroot()
    a = {k.lower(): v for k, v in root.attrib.items()}
    texture_scale = float(a.get("texturescale", "1"))
    limb_scale = float(a.get("limbscale", "1"))
    joint_scale = float(a.get("jointscale", "1"))
    texture_rel = a.get("texture", "")
    variant = find_variant(species)
    parent_texture = texture_rel
    if variant and variant[1]:
        texture_rel = variant[1]
    atlas = Image.open(game_path(texture_rel)).convert("RGBA")
    if variant and variant[1] and variant[2] != 1.0:
        # Scale the variant's texture back up to the parent's layout, so the parent's source rects fit it.
        size = Image.open(game_path(parent_texture)).size
        atlas = atlas.resize(size, Image.LANCZOS)
    atlas_np = np.array(atlas)
    out_dir = os.path.join(HERE, species)
    seg_dir = os.path.join(out_dir, "references", "segments")
    os.makedirs(seg_dir, exist_ok=True)
    os.makedirs(os.path.join(out_dir, "textures"), exist_ok=True)

    limbs = {}
    for el in root.iter("limb"):
        la = {k.lower(): v for k, v in el.attrib.items()}
        sprite = None
        for child in el:
            if child.tag.lower() in ("sprite", "deformablesprite"):
                sprite = child
                break
        if sprite is None:
            continue
        sa = {k.lower(): v for k, v in sprite.attrib.items()}
        x, y, w, h = [int(round(float(v))) for v in sa["sourcerect"].split(",")]
        ox, oy = floats(sa.get("origin", "0.5,0.5"))
        lid = int(la["id"])
        name = la.get("name", f"Limb {lid}")
        tex = sa.get("texture") or texture_rel
        if tex == parent_texture:
            tex = texture_rel
        limbs[lid] = {
            "id": lid,
            "name": name,
            "bone": f"L{lid}_" + "".join(w[:1].upper() + w[1:] for w in name.split() if w).replace("-", ""),
            "type": la.get("type", "None"),
            "hidden": la.get("hide", "false").lower() == "true",
            "flip": la.get("flip", "false").lower() == "true",
            "mirror_h": la.get("mirrorhorizontally", "false").lower() == "true",
            "mirror_v": la.get("mirrorvertically", "false").lower() == "true",
            "scale": float(la.get("scale", "1")),
            "radius": float(la.get("radius", "0")),
            "width": float(la.get("width", "0")),
            "height": float(la.get("height", "0")),
            "sprite_orientation": la.get("spriteorientation", "NaN"),
            "sprite_depth": float(sa.get("depth", "0")),
            "deformable": sprite.tag.lower() == "deformablesprite",
            # Sprites with Color alpha 0 are invisible while alive (eye scars that show on death, status lights).
            "color_alpha": int(float((sa.get("color") or "255,255,255,255").split(",")[3])) if len((sa.get("color") or "").split(",")) == 4 else 255,
            "texture": tex,
            "rect": [x, y, w, h],
            # Origin in pixels from the rect's top-left corner, +Y down (the game's convention).
            "origin_px": [ox * w, oy * h],
            "children_tags": sorted({c.tag for c in el if c is not sprite}),
        }

    # Sprites that use another texture (Crawlerhusk's ovipositors use the broken diving suit) are packed to the right
    # of the main atlas in one combined atlas, and their rects shifted, so the rest of the pipeline sees one texture.
    extra = sorted({l["texture"] for l in limbs.values() if l["texture"] and l["texture"] != texture_rel})
    if extra:
        # Only the region each extra texture's sprites use is packed (the Cyborgworm borrows small pieces of large
        # ruin textures), padded so bleeding and filtering stay inside the piece.
        pad = 8
        images, regions = [], []
        for t in extra:
            im = Image.open(game_path(t)).convert("RGBA")
            used = [l["rect"] for l in limbs.values() if l["texture"] == t]
            x0 = max(0, min(r[0] for r in used) - pad)
            y0 = max(0, min(r[1] for r in used) - pad)
            x1 = min(im.width, max(r[0] + r[2] for r in used) + pad)
            y1 = min(im.height, max(r[1] + r[3] for r in used) + pad)
            images.append(im.crop((x0, y0, x1, y1)))
            regions.append((x0, y0))
        combined = Image.new("RGBA", (atlas.width + sum(im.width for im in images),
                                      max([atlas.height] + [im.height for im in images])), (0, 0, 0, 0))
        combined.paste(atlas, (0, 0))
        offsets, x = {}, atlas.width
        for t, im, (x0, y0) in zip(extra, images, regions):
            combined.paste(im, (x, 0))
            offsets[t] = (x - x0, -y0)
            x += im.width
        for l in limbs.values():
            if l["texture"] in offsets:
                l["source_rect"] = list(l["rect"])
                l["rect"][0] += offsets[l["texture"]][0]
                l["rect"][1] += offsets[l["texture"]][1]
        atlas = combined
        atlas_np = np.array(atlas)
        texture_packing = [{"texture": texture_rel, "dx": 0, "dy": 0}] + [
            {"texture": t, "dx": offsets[t][0], "dy": offsets[t][1]} for t in extra]
    else:
        texture_packing = [{"texture": texture_rel, "dx": 0, "dy": 0}]

    joints = []
    for el in root.iter("joint"):
        ja = {k.lower(): v for k, v in el.attrib.items()}
        l1, l2 = int(ja["limb1"]), int(ja["limb2"])
        a1, a2 = floats(ja["limb1anchor"]), floats(ja["limb2anchor"])
        joints.append({
            "name": ja.get("name", f"Joint {l1} - {l2}"),
            "limb1": l1, "limb2": l2,
            # Atlas pixels from each limb's origin, +Y up.
            "limb1_anchor_px": [a1[0] / texture_scale, a1[1] / texture_scale],
            "limb2_anchor_px": [a2[0] / texture_scale, a2[1] / texture_scale],
            "lower_limit_deg": float(ja.get("lowerlimit", "0")),
            "upper_limit_deg": float(ja.get("upperlimit", "0")),
            "limit_enabled": ja.get("limitenabled", "true").lower() == "true",
            "can_be_severed": ja.get("canbesevered", "true").lower() == "true",
            "weld": ja.get("weldjoint", "false").lower() == "true",
        })

    # Hierarchy: from the main limb outwards over the joints (either direction), skipping hidden limbs.
    main_limb = next((l["id"] for l in limbs.values() if l["type"].lower() == a.get("mainlimb", "torso").lower()), None)
    if main_limb is None:
        main_limb = min(limbs)
    # Limbs the profile marks "sprite_only" (glow overlays, effects) are left out of the model and keep their
    # 2D sprite in game, like hidden limbs.
    sprite_only = set()
    profile_path = os.path.join(out_dir, "anatomy_profile.json")
    if os.path.exists(profile_path):
        with open(profile_path) as f:
            sprite_only = {int(k) for k, v in json.load(f).get("limbs", {}).items() if v.get("sprite_only")}
    rest = {main_limb: [0.0, 0.0]}
    parent = {main_limb: None}
    parent_joint = {main_limb: None}
    queue = deque([main_limb])
    while queue:
        cur = queue.popleft()
        for j in joints:
            for here, there, ah, at in ((j["limb1"], j["limb2"], j["limb1_anchor_px"], j["limb2_anchor_px"]),
                                        (j["limb2"], j["limb1"], j["limb2_anchor_px"], j["limb1_anchor_px"])):
                if here != cur or there in rest or there not in limbs or limbs[there]["hidden"] or there in sprite_only:
                    continue
                rest[there] = [rest[cur][0] + ah[0] - at[0], rest[cur][1] + ah[1] - at[1]]
                parent[there] = cur
                parent_joint[there] = j["name"]
                queue.append(there)

    for lid, limb in limbs.items():
        limb["in_rig"] = lid in rest
        limb["parent"] = parent.get(lid)
        limb["parent_joint"] = parent_joint.get(lid)
        limb["rest_centre_px"] = rest.get(lid)
        if lid in rest and parent.get(lid) is not None:
            j = next(j for j in joints if j["name"] == parent_joint[lid])
            mine = j["limb2_anchor_px"] if j["limb2"] == lid else j["limb1_anchor_px"]
            limb["pivot_px"] = [rest[lid][0] + mine[0], rest[lid][1] + mine[1]]
        elif lid in rest:
            limb["pivot_px"] = list(rest[lid])

        x, y, w, h = limb["rect"]
        crop = oriented(atlas.crop((x, y, x + w, y + h)), limb)
        limb["segment_png"] = f"references/segments/{limb['bone']}.png"
        crop.save(os.path.join(out_dir, limb["segment_png"]))
        alpha = np.array(crop)[..., 3]
        limb["opaque_px"] = int((alpha > 127).sum())

    manifest = {
        "species": species,
        "ragdoll_xml": os.path.relpath(xml_path, GAME).replace(os.sep, "/"),
        "texture": texture_rel,
        "texture_size": list(atlas.size),
        # How each source texture's rects map into the combined atlas: combined = source + (dx, dy).
        "texture_packing": texture_packing,
        "texture_scale": texture_scale,
        "limb_scale": limb_scale,
        "joint_scale": joint_scale,
        # Game metres per atlas pixel at Params.Scale 1: Limb.Scale (Params.Scale * JointScale) * TextureScale / 100.
        "game_m_per_px": joint_scale * texture_scale / 100.0,
        "main_limb": main_limb,
        "limbs": [limbs[k] for k in sorted(limbs)],
        "joints": joints,
        "notes": "Pixels are atlas pixels, +Y up, relative to the limb's sprite origin unless stated. "
                 "rest_centre_px is the body centre in the assembled rest pose (all bodies at angle 0), main limb at 0,0.",
    }
    with open(os.path.join(out_dir, f"{species.lower()}_manifest.json"), "w") as f:
        json.dump(manifest, f, indent=1)

    # Opaque bled atlas for the meshes.
    Image.fromarray(bleed(atlas_np)).save(os.path.join(out_dir, "textures", f"{species.lower()}_albedo.png"))

    # Assembled rest pose, drawn back (high depth) to front, at 1 atlas pixel per pixel.
    rig = [limbs[k] for k in rest]
    pad = 40
    boxes = []
    for l in rig:
        cx, cy = l["rest_centre_px"]
        ox, oy = l["origin_px"]
        w, h = l["rect"][2:]
        left, top = cx - ox, cy + oy        # top in +Y-up space
        boxes.append((left, top - h, left + w, top))
    minx = min(b[0] for b in boxes) - pad
    miny = min(b[1] for b in boxes) - pad
    maxx = max(b[2] for b in boxes) + pad
    maxy = max(b[3] for b in boxes) + pad
    W, H = int(math.ceil(maxx - minx)), int(math.ceil(maxy - miny))

    def to_img(px, py):
        return px - minx, maxy - py

    canvas = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    for l in sorted(rig, key=lambda l: -l["sprite_depth"]):
        x, y, w, h = l["rect"]
        crop = oriented(atlas.crop((x, y, x + w, y + h)), l)
        cx, cy = l["rest_centre_px"]
        ix, iy = to_img(cx - l["origin_px"][0], cy + l["origin_px"][1])
        canvas.alpha_composite(crop, (int(round(ix)), int(round(iy))))
    canvas.save(os.path.join(out_dir, "references", "assembled_side.png"))
    frame = {"min_x_px": minx, "max_y_px": maxy, "width": W, "height": H}
    manifest["assembled_frame"] = frame
    with open(os.path.join(out_dir, f"{species.lower()}_manifest.json"), "w") as f:
        json.dump(manifest, f, indent=1)

    sheet = Image.new("RGBA", (W * 2, H * 2), (40, 46, 54, 255))
    big = canvas.resize((W * 2, H * 2), Image.LANCZOS)
    sheet.alpha_composite(big)
    d = ImageDraw.Draw(sheet)
    for l in rig:
        cx, cy = to_img(*l["rest_centre_px"])
        d.ellipse([cx * 2 - 5, cy * 2 - 5, cx * 2 + 5, cy * 2 + 5], outline=(80, 255, 120), width=2)
        d.text((cx * 2 + 7, cy * 2 - 6), f"{l['id']} {l['name']}", fill=(255, 255, 120))
        if l.get("parent") is not None:
            px, py = to_img(*l["pivot_px"])
            d.ellipse([px * 2 - 4, py * 2 - 4, px * 2 + 4, py * 2 + 4], fill=(255, 70, 70))
            pcx, pcy = to_img(*limbs[l["parent"]]["rest_centre_px"])
            d.line([pcx * 2, pcy * 2, px * 2, py * 2, cx * 2, cy * 2], fill=(255, 120, 120), width=1)
    sheet.save(os.path.join(out_dir, "references", "contact_sheet.png"))
    print(json.dumps({"limbs": len(limbs), "rigged": len(rest), "joints": len(joints), "frame": frame}))


if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else "Crawler")
