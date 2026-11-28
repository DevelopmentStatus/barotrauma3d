"""Build every vanilla body outfit and suit as per-limb low-poly shells.

Run inside Blender AFTER build_human_base.py (outfit pieces are parented to the
body limbs):
    exec(open(r"<this file>").read(), {"__name__": "outfits"})
Optional namespace keys: ONLY = {"orangejumpsuit1", ...} to build a subset.

Source data: every <Item> under Content/Items whose <Wearable> puts sprites on
body limbs (InnerClothes / OuterClothes / suits), excluding Bag-slot gear and
handcuffs. Head sprites (helmets, hoods) are left for the headgear pass.

Sprite placement follows the game (Wearable.cs, Limb.cs):
* inheritsourcerect / inheritorigin -> the body limb's SourceRect / Origin
  (all outfit sheets share the body sheet layout), otherwise the sprite's own;
* draw scale = scale x (texture x limb x ragdoll scale) when inherittexturescale,
  else just scale; in body-sheet units that is scale x limb scale, or
  scale / LimbScale (0.5) when not inherited.

Per limb piece:
* hidelimb=true  (bare limb hidden): traced from the clothing sprite exactly like
  the body limb (same width rules, scaled up for bulky suits), UVs inset like
  the body;
* hidelimb=false (body still visible, e.g. necklines): a shell around the body
  limb + OUTFIT_GAP, cut out by the clothing alpha so skin shows through.
UVs are the same mirrored side wrap as the body, onto the outfit's sheet.

Objects: <Sex>_<identifier>_<Limb>, parented to <Sex>_<Limb>, identity transform
(same origin as the body limb). Collection Outfits_<Sex>/Outfit_<identifier>_<Sex>,
hidden by default. Custom props: item, limb, hide_limb, hide_other_wearables,
hides_head (the item's Head sprite hides the head), slots, attach_limb.
"""
import glob
import math
import os
import xml.etree.ElementTree as ET

import bpy
import numpy as np

HERE = r"A:\gameassets\barotrauma3d\ModFiles\Models\Characters"
base = {"RUN_BUILD": False, "__name__": "human_base"}
exec(open(os.path.join(HERE, "build_human_base.py"), encoding="utf-8").read(), base)

GAME = os.path.dirname(os.path.dirname(base["CONTENT"].rstrip("\\/")))
GAME = os.path.dirname(GAME)                       # ...\build\test-game
ITEMS = os.path.join(GAME, "Content", "Items")
BODY_LIMBS = ("Torso", "Waist", "LeftArm", "RightArm", "LeftForearm", "RightForearm",
              "LeftHand", "RightHand", "LeftThigh", "RightThigh", "LeftLeg", "RightLeg",
              "LeftFoot", "RightFoot")
EXCLUDE = {"handcuffs"}
OUTFIT_GAP = 1.0           # display px (~5 mm) between body and a see-through shell
BULK_CAP = 1.6             # max widening of width-curve limbs for bulky suits
ALPHA_CUTOFF = 0.5
RAGDOLL_LIMB_SCALE = 0.5   # HumanDefaultRagdoll LimbScale
ONLY = globals().get("ONLY")


# ------------------------------------------------------------------ item data
def attr(el, name, default=None):
    """Case-insensitive XML attribute lookup."""
    low = name.lower()
    for k, v in el.attrib.items():
        if k.lower() == low:
            return v
    return default


def as_bool(v, default):
    return default if v is None else v.strip().lower() == "true"


def resolve_texture(xml_path, tex):
    if tex.replace("\\", "/").lower().startswith("content/"):
        return os.path.normpath(os.path.join(GAME, tex))
    return os.path.normpath(os.path.join(os.path.dirname(xml_path), tex))


def collect_outfits(limbs_by_type):
    outfits = []
    for xml_path in sorted(glob.glob(os.path.join(ITEMS, "**", "*.xml"), recursive=True)):
        try:
            root = ET.parse(xml_path).getroot()
        except ET.ParseError:
            continue
        for item in root.iter():
            if item.tag.lower() != "item":
                continue
            ident = attr(item, "identifier")
            for w in item:
                if w.tag.lower() != "wearable":
                    continue
                slots = attr(w, "slots", attr(item, "slots", "")) or ""
                sprites = [s for s in w if s.tag.lower() == "sprite" and attr(s, "limb") in BODY_LIMBS]
                if not sprites or "bag" in slots.lower() or ident in EXCLUDE:
                    continue
                if ONLY and ident not in ONLY:
                    continue
                pieces = []
                for s in sprites:
                    L = limbs_by_type[attr(s, "limb")]
                    inherit_rect = as_bool(attr(s, "inheritsourcerect"), False)
                    inherit_org = as_bool(attr(s, "inheritorigin"), False)
                    inherit_scale = as_bool(attr(s, "inheritscale", attr(s, "inherittexturescale")), False)
                    rect = L["rect"] if inherit_rect else [float(v) for v in attr(s, "sourcerect").split(",")]
                    org = L["origin"] if inherit_org else [float(v) for v in attr(s, "origin", "0.5,0.5").split(",")]
                    sc = float(attr(s, "scale", "1"))
                    scale = sc * L["scale"] if inherit_scale else sc / RAGDOLL_LIMB_SCALE
                    pieces.append(dict(limb=attr(s, "limb"), texture=resolve_texture(xml_path, attr(s, "texture")),
                                       rect=rect, origin=org, scale=scale,
                                       hide_limb=as_bool(attr(s, "hidelimb"), False),
                                       hide_other=as_bool(attr(s, "hideotherwearables"), False)))
                hides_head = any(attr(h, "limb") == "Head" and as_bool(attr(h, "hidelimb"), False)
                                 for h in w if h.tag.lower() == "sprite")
                outfits.append(dict(id=ident, slots=slots, xml=os.path.relpath(xml_path, ITEMS),
                                    pieces=pieces, hides_head=hides_head))
    return outfits


# ------------------------------------------------------------------ materials
def outfit_material(tex_path):
    name = "M_Outfit_" + os.path.splitext(os.path.basename(tex_path))[0]
    mat = bpy.data.materials.get(name)
    if mat is not None:
        return mat
    mat = bpy.data.materials.new(name)
    mat.use_nodes = True
    nt = mat.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
    tex = nt.nodes.new("ShaderNodeTexImage")
    tex.image = base["load_image"](tex_path)
    tex.interpolation = "Closest"
    tex.extension = "CLIP"
    lt = nt.nodes.new("ShaderNodeMath")                # glTF MASK: 1 - (alpha < cutoff)
    lt.operation = "LESS_THAN"
    lt.inputs[1].default_value = ALPHA_CUTOFF
    inv = nt.nodes.new("ShaderNodeMath")
    inv.operation = "SUBTRACT"
    inv.inputs[0].default_value = 1.0
    bsdf.inputs["Roughness"].default_value = 0.75
    nt.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
    nt.links.new(tex.outputs["Alpha"], lt.inputs[0])
    nt.links.new(lt.outputs["Value"], inv.inputs[1])
    nt.links.new(inv.outputs["Value"], bsdf.inputs["Alpha"])
    nt.links.new(bsdf.outputs["BSDF"], out.inputs["Surface"])
    tex.location, lt.location, inv.location, out.location = (-600, 100), (-300, -150), (-120, -150), (300, 0)
    return mat


# ------------------------------------------------------------------ shapes
class BodyRef:
    """Body limb silhouettes for one sex, for unions and bulk ratios."""

    def __init__(self, sex, limbs_by_type):
        tex = os.path.join(base["CONTENT"], f"Human_{sex.lower()}.png")
        self.mask, _, _ = base["alpha_of"](tex)
        self.limbs = limbs_by_type
        self.prof = {}
        torso = bpy.data.objects[f"{sex}_Torso"]
        larm = bpy.data.objects[f"{sex}_LeftArm"]
        self.shoulder_z = larm["pivot_px"][1] - torso["sprite_centre_px"][1]

    def profile(self, limb):
        if limb not in self.prof:
            L = self.limbs[limb]
            axis = base["LIMB_SHAPE"][base["limb_kind"](limb)].get("axis", "z")
            st, lo, hi, _, _ = base["trace_profile"](self.mask, L["rect"], L["origin"], L["scale"], 40, axis)
            order = np.argsort(st)
            self.prof[limb] = (np.array(st)[order], np.array(lo)[order], np.array(hi)[order])
        return self.prof[limb]

    def extent(self, limb, s):
        st, lo, hi = self.profile(limb)
        if s < st[0] or s > st[-1]:
            return None
        return float(np.interp(s, st, lo)), float(np.interp(s, st, hi))


def piece_shape(sex, piece, mask, body):
    limb = piece["limb"]
    kind = base["limb_kind"](limb)
    spec = base["LIMB_SHAPE"][kind]
    axis = spec.get("axis", "z")
    union = not piece["hide_limb"]
    extra, zs = (), 0.0
    if "width_curve" in spec:
        zs = body.shoulder_z if spec["curve_ref"] == "shoulder" else 0.0
        extra = [k + zs for k, _ in spec["width_curve"][sex]]
    rect = [int(round(v)) for v in piece["rect"]]
    sub = mask[rect[1]:rect[1] + rect[3], rect[0]:rect[0] + rect[2]]
    if not sub.any():
        return None
    rings = spec["rings"] + 2
    st, lo, hi, ta, tb = base["trace_profile"](mask, rect, piece["origin"], piece["scale"], rings, axis, extra)
    lo, hi = list(lo), list(hi)
    bulk = []
    for i, s in enumerate(st):
        b = body.extent(limb, s)
        if b is None:
            bulk.append(1.0)
            continue
        if union:
            lo[i] = min(lo[i], b[0] - OUTFIT_GAP)
            hi[i] = max(hi[i], b[1] + OUTFIT_GAP)
        bulk.append(min(max((hi[i] - lo[i]) / max(b[1] - b[0], 1e-3), 1.0), BULK_CAP))
    if "width_curve" in spec:
        xs, ys = zip(*spec["width_curve"][sex])
        lateral = [float(np.interp(s - zs, xs, ys)) * k + (OUTFIT_GAP if union else 0.0)
                   for s, k in zip(st, bulk)]
    elif "plan" in spec:
        fx, fy = zip(*spec["plan"])
        lateral = [spec["width"][sex] * 1.1 * float(np.interp((s - ta) / (tb - ta), fx, fy)) for s in st]
    else:
        lateral = []
        for s, a, b_ in zip(st, lo, hi):
            lat = (b_ - a) * 0.5 * spec["ratio"][sex]
            if union:
                be = body.extent(limb, s)
                if be is not None:
                    lat = max(lat, (be[1] - be[0]) * 0.5 * spec["ratio"][sex] + OUTFIT_GAP)
            lateral.append(lat)
    geo = None
    if "min_height" in spec:
        mh = spec["min_height"]
        geo = (list(lo), [max(b_, a + mh) for a, b_ in zip(lo, hi)])
    prof = (st, lo, hi, ta, tb)
    return dict(prof=prof, lateral=lateral, axis=axis, geo=geo, uv_inset=1.0 if union else None,
                offset=spec.get("offset", 0.0), expo=spec.get("expo", 2.0))


# ------------------------------------------------------------------ build
def build_outfit(sex, outfit, body):
    col_parent = base["get_collection"](f"Outfits_{sex}")
    cname = f"Outfit_{outfit['id']}_{sex}"
    col = bpy.data.collections.get(cname)
    if col is None:
        col = bpy.data.collections.new(cname)
        col_parent.children.link(col)
    for ob in list(col.objects):
        bpy.data.objects.remove(ob, do_unlink=True)
    made, skipped = [], []
    for piece in outfit["pieces"]:
        mask, iw, ih = base["alpha_of"](piece["texture"])
        shape = piece_shape(sex, piece, mask, body)
        if shape is None:
            skipped.append(piece["limb"])
            continue
        verts_px, faces, uv_px = base["build_limb_geometry"](
            shape["prof"], shape["axis"], shape["lateral"], piece["scale"],
            shape["offset"], shape["expo"], shape["geo"], uv_inset=shape["uv_inset"])
        limb_ob = bpy.data.objects[f"{sex}_{piece['limb']}"]
        s = limb_ob["px_to_m"]
        cx, cz = limb_ob["sprite_centre_px"]
        px, pz = limb_ob["pivot_px"]
        name = f"{sex}_{outfit['id']}_{piece['limb']}"
        old = bpy.data.meshes.get(name)
        if old is not None:
            bpy.data.meshes.remove(old)
        me = bpy.data.meshes.new(name)
        me.from_pydata([((cx + x - px) * s, y * s, (cz + z - pz) * s) for x, y, z in verts_px], [], faces)
        uv = me.uv_layers.new(name="UVMap")
        rx, ry, rw, rh = piece["rect"]
        ox, oy = rx + piece["origin"][0] * rw, ry + piece["origin"][1] * rh
        sc = piece["scale"]
        for loop in me.loops:
            x, _, z = uv_px[loop.vertex_index]
            uv.data[loop.index].uv = ((ox + x / sc) / iw, 1.0 - (oy - z / sc) / ih)
        me.materials.append(outfit_material(piece["texture"]))
        for p in me.polygons:
            p.use_smooth = True
        me.validate()
        me.update()
        ob = bpy.data.objects.new(name, me)
        col.objects.link(ob)
        ob.parent = limb_ob
        ob.matrix_parent_inverse.identity()
        ob.location = (0.0, 0.0, 0.0)
        ob["item"] = outfit["id"]
        ob["limb"] = piece["limb"]
        ob["attach_limb"] = piece["limb"]
        ob["hide_limb"] = piece["hide_limb"]
        ob["hide_other_wearables"] = piece["hide_other"]
        ob["hides_head"] = outfit["hides_head"]          # e.g. exosuit: helmet is in the torso sprite
        ob["slots"] = outfit["slots"]
        ob["sprite_rect"] = [float(v) for v in piece["rect"]]
        ob["build_style"] = "outfit_shell" if not piece["hide_limb"] else "outfit_limb"
        ob.hide_set(True)
        ob.hide_render = True
        made.append(len(me.polygons))
    return dict(pieces=len(made), faces=sum(made), skipped=skipped)


def build_all_outfits():
    limbs, _ = base["parse_ragdoll"]()
    by_type = {L["type"]: L for L in limbs.values()}
    outfits = collect_outfits(by_type)
    result = {"count": len(outfits), "items": {}}
    for sex in ("Male", "Female"):
        body = BodyRef(sex, by_type)
        for o in outfits:
            r = build_outfit(sex, o, body)
            result["items"].setdefault(o["id"], {})[sex] = r
    return result


if globals().get("RUN_BUILD", True):
    OUTFIT_RESULT = build_all_outfits()
