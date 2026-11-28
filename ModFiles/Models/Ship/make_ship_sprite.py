r"""Composite a submarine's exterior sprite from its .sub file, for a ChatGPT reference.

    python make_ship_sprite.py [Humpback]

Draws every exterior structure (shell walls, nose and tail caps, fins, shuttle plates)
the way Structure.Draw does: the prefab sprite tiled over the structure rect at
TextureScale x Scale, tinted by SpriteColor, flipped, rotated about the rect centre,
back to front by SpriteDepth. Items (turrets, docking ports) and interior structures
are left out. 1 px = 1 game unit = 1 cm.

Writes to Refs/<Sub>/:
  exterior_sprite.png   full-resolution composite, transparent background
  exterior_sheet.png    1536 x 1024 sheet for ChatGPT: composite on flat grey
  silhouette_sheet.png  same framing: outer outline (white) and hull cells (dark)
  layout.json           sub-local framing (metres), cells, sheet mapping
Sub-local coordinates match ShipLayout: file coords minus the hull bounding-box
centre snapped to the 16-unit grid (Submarine.Load), / 100 for metres, Y up.
"""
import gzip
import json
import math
import os
import sys
import xml.etree.ElementTree as ET

import numpy as np
from PIL import Image, ImageDraw
from scipy import ndimage

HERE = os.path.dirname(os.path.abspath(__file__))
GAME = os.path.normpath(os.path.join(HERE, "..", "..", "..", "build", "test-game"))
PREFABS = ["Content/Map/StructurePrefabs.xml", "Content/Items/Shipwrecks/StructurePrefabsWrecked.xml"]
EXTERIOR = {"exteriorshell", "exteriorshuttleshell", "decorativeshuttlepiece", "frontwithcollision",
            "tailwithcollision", "tailnocollision"}
EXTERIOR_TEXTURES = {"ExteriorWallsA.png", "FinsA.png", "ShuttleWalls.png", "SubRearBow3.png"}
SKIP_SUBS = {"PowerTestSub"}
SHEET = (1536, 1024)
SHEET_MARGIN = 48
BACKDROP = (128, 128, 128)


def vec(text, n=2):
    return [float(v) for v in text.split(",")][:n]


def load_prefabs():
    out = {}
    for rel in PREFABS:
        root = ET.fromstring(open(os.path.join(GAME, rel), encoding="utf-8-sig").read())
        for el in root.iter():
            ident = el.get("identifier")
            if ident and el.find("sprite") is not None:
                out.setdefault(ident.lower(), el)
    return out


def is_exterior(ident, prefab):
    tex = prefab.find("sprite").get("texture").split("/")[-1]
    if tex in EXTERIOR_TEXTURES:
        return True
    return prefab.get("descriptionidentifier") in EXTERIOR and "Wrecked" not in tex


def effective_rect(struct, prefab):
    """The rect as loaded: a non-resizable axis is saved at the prefab's default size and
    rescaled by Scale / prefab scale on load (Structure.Scale), anchored at the top-left."""
    x, y, w, h = [int(v) for v in struct.get("rect").split(",")]
    rel = float(struct.get("Scale", prefab.get("scale", "1"))) / float(prefab.get("scale", "1"))
    if prefab.get("resizehorizontal", "false").lower() != "true":
        w = max(1, int(w * rel))
    if prefab.get("resizevertical", "false").lower() != "true":
        h = max(1, int(h * rel))
    return x, y, w, h


_textures = {}


def texture(path):
    if path not in _textures:
        _textures[path] = Image.open(os.path.join(GAME, path)).convert("RGBA")
    return _textures[path]


def render(struct, prefab):
    """The structure's pixels (RGBA, rect size before rotation) and its rotation in degrees."""
    sprite = prefab.find("sprite")
    sx, sy, sw, sh = [int(v) for v in sprite.get("sourcerect").split(",")]
    src = texture(sprite.get("texture")).crop((sx, sy, sx + sw, sy + sh))
    _, _, w, h = effective_rect(struct, prefab)
    scale = float(struct.get("Scale", prefab.get("scale", "1")))
    tsx, tsy = vec(struct.get("TextureScale", "1,1"))
    tw, th = max(1, round(sw * tsx * scale)), max(1, round(sh * tsy * scale))
    tile = src.resize((tw, th), Image.LANCZOS)
    ox, oy = vec(struct.get("TextureOffset", "0,0"))
    ox, oy = int(-ox) % tw, int(-oy) % th
    canvas = Image.new("RGBA", (w, h))
    for y in range(-oy, h, th):
        for x in range(-ox, w, tw):
            canvas.alpha_composite(tile, (max(0, x), max(0, y)), (max(0, -x), max(0, -y)))
    r, g, b, a = [int(v) / 255 for v in struct.get("SpriteColor", "255,255,255,255").split(",")]
    px = np.asarray(canvas).astype(np.float32)
    px *= np.array([r, g, b, a], np.float32)
    canvas = Image.fromarray(px.clip(0, 255).astype(np.uint8))
    if struct.get("flippedx") == "true":
        canvas = canvas.transpose(Image.FLIP_LEFT_RIGHT)
    if struct.get("flippedy") == "true":
        canvas = canvas.transpose(Image.FLIP_TOP_BOTTOM)
    return canvas, float(struct.get("Rotation", "0"))


def main(name):
    raw = gzip.open(os.path.join(GAME, "Content", "Submarines", f"{name}.sub")).read().decode("utf-8")
    sub = ET.fromstring(raw)
    prefabs = load_prefabs()

    hulls = [[int(v) for v in h.get("rect").split(",")] for h in sub.findall("Hull")]
    left, top = min(r[0] for r in hulls), max(r[1] for r in hulls)
    right, bottom = max(r[0] + r[2] for r in hulls), min(r[1] - r[3] for r in hulls)
    cx, cy = (left + right) / 2, (top + bottom) / 2
    cx -= math.fmod(cx, 16)   # C# % truncates toward zero, like math.fmod
    cy -= math.fmod(cy, 16)

    pieces = []
    for s in sub.findall("Structure"):
        prefab = prefabs.get(s.get("identifier").lower())
        if prefab is None or not is_exterior(s.get("identifier"), prefab):
            continue
        img, rot = render(s, prefab)
        x, y, w, h = effective_rect(s, prefab)
        depth = float(s.get("SpriteDepth", prefab.find("sprite").get("depth", "0.5")))
        if rot:
            img = img.rotate(-rot, resample=Image.BICUBIC, expand=True)  # game rotation is clockwise
        centre = (x + w / 2, y - h / 2)
        pieces.append((depth, centre, img, s.get("identifier")))

    # Canvas in game units, Y flipped (image row 0 = top).
    pad = 16
    xs0 = min(c[0] - i.width / 2 for _, c, i, _ in pieces) - pad
    xs1 = max(c[0] + i.width / 2 for _, c, i, _ in pieces) + pad
    ys0 = min(c[1] - i.height / 2 for _, c, i, _ in pieces) - pad
    ys1 = max(c[1] + i.height / 2 for _, c, i, _ in pieces) + pad
    W, H = math.ceil(xs1 - xs0), math.ceil(ys1 - ys0)
    comp = Image.new("RGBA", (W, H))
    for depth, (px, py), img, _ in sorted(pieces, key=lambda p: -p[0]):
        comp.alpha_composite(img, (round(px - img.width / 2 - xs0), round(ys1 - py - img.height / 2)))

    out_dir = os.path.join(HERE, "Refs", name)
    os.makedirs(out_dir, exist_ok=True)
    comp.save(os.path.join(out_dir, "exterior_sprite.png"))

    # Outer silhouette: shell + cells, holes filled.
    alpha = np.asarray(comp)[:, :, 3] > 40
    cells = np.zeros_like(alpha)
    for x, y, w, h in hulls:
        cells[round(ys1 - y):round(ys1 - y + h), round(x - xs0):round(x - xs0 + w)] = True
    body = ndimage.binary_fill_holes(ndimage.binary_closing(alpha | cells, iterations=6))

    # Sheet: fit width inside the margin, centred.
    k = min((SHEET[0] - 2 * SHEET_MARGIN) / W, (SHEET[1] - 2 * SHEET_MARGIN) / H)
    sw, sh = round(W * k), round(H * k)
    ox, oy = (SHEET[0] - sw) // 2, (SHEET[1] - sh) // 2
    sheet = Image.new("RGBA", SHEET, BACKDROP + (255,))
    sheet.alpha_composite(comp.resize((sw, sh), Image.LANCZOS), (ox, oy))
    sheet.convert("RGB").save(os.path.join(out_dir, "exterior_sheet.png"))

    sil = Image.new("RGB", SHEET, BACKDROP)
    mask = Image.fromarray((body * 255).astype(np.uint8)).resize((sw, sh), Image.LANCZOS)
    sil.paste((235, 235, 235), (ox, oy), mask)
    draw = ImageDraw.Draw(sil)
    for x, y, w, h in hulls:
        x0, y0 = ox + (x - xs0) * k, oy + (ys1 - y) * k
        draw.rectangle([x0, y0, x0 + w * k, y0 + h * k], fill=(70, 70, 70), outline=(30, 30, 30))
    sil.save(os.path.join(out_dir, "silhouette_sheet.png"))

    m = lambda v: round(v / 100, 3)
    layout = {
        "sub": name,
        "units_per_metre": 100,
        "sprite_px": [W, H],
        "sprite_bounds_m": {"left": m(xs0 - cx), "right": m(xs1 - cx), "bottom": m(ys0 - cy), "top": m(ys1 - cy)},
        "sheet_px": list(SHEET),
        "sheet_ship_box_px": [ox, oy, sw, sh],
        "sheet_px_per_metre": round(k * 100, 4),
        "cells_m": [{"left": m(x - cx), "top": m(y - cy), "width": m(w), "height": m(h)} for x, y, w, h in hulls],
        "pieces": sorted({p[3] for p in pieces}),
    }
    json.dump(layout, open(os.path.join(out_dir, "layout.json"), "w"), indent=1)
    print(json.dumps({k2: layout[k2] for k2 in ("sprite_px", "sprite_bounds_m", "sheet_ship_box_px", "sheet_px_per_metre")}))
    print(len(pieces), "pieces")


def pack_all():
    """Every player sub and drone in Content/Submarines, plus Refs/ship_sprites.zip for ChatGPT."""
    import zipfile
    folder = os.path.join(GAME, "Content", "Submarines")
    names = sorted(f[:-4] for f in os.listdir(folder) if f.endswith(".sub") and f[:-4] not in SKIP_SUBS)
    lines = ["Ship sprites: one side-view sprite and one silhouette per ship, 1536 x 1024.",
             "Bow points RIGHT. Light area in the silhouette = full outline; dark boxes = rooms inside.",
             "", "ship | length x height (m) | px per metre on its sheets | ship box on sheet (x, y, w, h)"]
    zpath = os.path.join(HERE, "Refs", "ship_sprites.zip")
    with zipfile.ZipFile(zpath, "w", zipfile.ZIP_DEFLATED) as z:
        for name in names:
            try:
                main(name)
            except Exception as error:  # a sub with no exterior pieces
                print("skip", name, error)
                continue
            d = os.path.join(HERE, "Refs", name)
            lay = json.load(open(os.path.join(d, "layout.json")))
            b = lay["sprite_bounds_m"]
            lines.append(f"{name} | {b['right'] - b['left']:.1f} x {b['top'] - b['bottom']:.1f} | "
                         f"{lay['sheet_px_per_metre']:.1f} | {tuple(lay['sheet_ship_box_px'])}")
            z.write(os.path.join(d, "exterior_sheet.png"), f"{name}_sprite.png")
            z.write(os.path.join(d, "silhouette_sheet.png"), f"{name}_silhouette.png")
        z.writestr("ships.txt", "\n".join(lines) + "\n")
        prompt = os.path.join(HERE, "Refs", "chatgpt_prompts_all_ships.txt")
        if os.path.exists(prompt):
            z.write(prompt, "PROMPT.txt")
    print(zpath)


if __name__ == "__main__":
    arg = sys.argv[1] if len(sys.argv) > 1 else "all"
    pack_all() if arg == "all" else main(arg)
