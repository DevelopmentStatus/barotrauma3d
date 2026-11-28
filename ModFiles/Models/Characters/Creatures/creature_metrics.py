"""Phase 6b of the creature pipeline: numbers for the renders from creature_render.py.

    python creature_metrics.py Crawler

Writes <Species>/validation/report.json, silhouette_overlay.png (red = sprite only, green = model only,
yellow = both) and texture_diff.png. Checks:
  - neutral side-view silhouette IoU against references/assembled_side.png, and bounding-box differences;
  - joint anchors read back from the exported GLB (inverse bind matrices) against the XML pivots;
  - GLB node extras the runtime needs;
  - texture alignment: mean colour error where both images are opaque.
"""
import json
import os
import struct
import sys

import numpy as np
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))


def read_glb(path):
    with open(path, "rb") as f:
        data = f.read()
    _, _, _ = struct.unpack_from("<III", data, 0)
    n, _ = struct.unpack_from("<II", data, 12)
    js = json.loads(data[20:20 + n])
    off = 20 + n
    bn, _ = struct.unpack_from("<II", data, off)
    return js, data[off + 8:off + 8 + bn]


def accessor(js, binary, index):
    acc = js["accessors"][index]
    view = js["bufferViews"][acc["bufferView"]]
    comps = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4, "MAT4": 16}[acc["type"]]
    dtype = {5126: np.float32, 5123: np.uint16, 5125: np.uint32, 5121: np.uint8}[acc["componentType"]]
    start = view.get("byteOffset", 0) + acc.get("byteOffset", 0)
    arr = np.frombuffer(binary, dtype, acc["count"] * comps, start)
    return arr.reshape(acc["count"], comps)


def bbox(mask):
    ys, xs = np.nonzero(mask)
    return [int(xs.min()), int(ys.min()), int(xs.max()), int(ys.max())]


def main(species):
    folder = os.path.join(HERE, species)
    val = os.path.join(folder, "validation")
    with open(os.path.join(folder, f"{species.lower()}_manifest.json")) as f:
        manifest = json.load(f)
    with open(os.path.join(folder, "anatomy_profile.json")) as f:
        profile = json.load(f)
    px = profile["px_to_m"]
    report = {"species": species}

    ref = np.array(Image.open(os.path.join(folder, "references", "assembled_side.png")).convert("RGBA"))
    sil = np.array(Image.open(os.path.join(val, "side_silhouette.png")).convert("RGBA"))
    flat = np.array(Image.open(os.path.join(val, "side_flat.png")).convert("RGBA"))
    a = ref[..., 3] >= profile["defaults"]["alpha_threshold"]
    b = sil[..., 3] > 127
    inter, union = (a & b).sum(), (a | b).sum()
    report["side_iou"] = round(float(inter / union), 4)
    report["side_sprite_px"] = int(a.sum())
    report["side_model_px"] = int(b.sum())
    report["sprite_only_px"] = int((a & ~b).sum())
    report["model_only_px"] = int((b & ~a).sum())
    ba, bb = bbox(a), bbox(b)
    report["bbox_sprite_px"] = ba
    report["bbox_model_px"] = bb
    report["bbox_diff_px"] = [bb[i] - ba[i] for i in range(4)]
    overlay = np.zeros(a.shape + (3,), np.uint8) + 30
    overlay[a & ~b] = (230, 50, 50)
    overlay[b & ~a] = (60, 220, 80)
    overlay[a & b] = (220, 200, 60)
    Image.fromarray(overlay).save(os.path.join(val, "silhouette_overlay.png"))

    both = a & (flat[..., 3] > 200)
    diff = np.abs(ref[..., :3].astype(int) - flat[..., :3].astype(int)).mean(axis=2)
    report["texture_mean_abs_error"] = round(float(diff[both].mean()), 2)
    report["texture_px_within_24"] = round(float((diff[both] <= 24).mean()), 4)
    vis = np.zeros(a.shape, np.uint8)
    vis[both] = np.clip(diff[both] * 3, 0, 255).astype(np.uint8)
    Image.fromarray(vis).save(os.path.join(val, "texture_diff.png"))

    js, binary = read_glb(os.path.join(folder, f"{species}.glb"))
    skin = js["skins"][0]
    names = [js["nodes"][j]["name"] for j in skin["joints"]]
    inv = accessor(js, binary, skin["inverseBindMatrices"])
    limbs = {l["bone"]: l for l in manifest["limbs"]}
    errors = {}
    for name, m in zip(names, inv):
        mat = m.reshape(4, 4).T          # column-major
        head = np.linalg.inv(mat)[:3, 3]
        limb = limbs[name]
        want = np.array([limb["pivot_px"][0] * px, limb["pivot_px"][1] * px,
                         profile["limbs"].get(str(limb["id"]), {}).get("z_px", 0) * px])
        errors[name] = round(float(np.linalg.norm(head - want) / px), 4)
    report["joints"] = len(names)
    report["anchor_error_px_max"] = max(errors.values())
    report["anchor_error_px"] = errors
    needed = ("rig_limb", "limb_id", "centre_m", "px_to_m", "sprite_centre_px", "pivot_px")
    meshes = [n for n in js["nodes"] if "mesh" in n]
    report["mesh_nodes"] = len(meshes)
    report["mesh_nodes_missing_extras"] = [n["name"] for n in meshes if not all(k in n.get("extras", {}) for k in needed)]
    tris = 0
    max_influences = 0
    unnormalised = 0
    for mesh in js["meshes"]:
        for p in mesh["primitives"]:
            tris += js["accessors"][p["indices"]]["count"] // 3
            w = accessor(js, binary, p["attributes"]["WEIGHTS_0"]).astype(np.float64)
            if w.dtype != np.float64 or w.max() > 1.5:
                w = w / 255.0
            max_influences = max(max_influences, int((w > 1e-4).sum(axis=1).max()))
            unnormalised += int((np.abs(w.sum(axis=1) - 1) > 0.01).sum())
    report["triangles"] = tris
    report["max_influences"] = max_influences
    report["unnormalised_vertices"] = unnormalised
    build = os.path.join(folder, "work", "build_report.json")
    if os.path.exists(build):
        with open(build) as f:
            b = json.load(f)
        report["non_manifold_edges"] = {k: v["non_manifold_edges"] for k, v in b["limbs"].items() if v["non_manifold_edges"]}
    report["target_iou"] = 0.95
    report["iou_pass"] = report["side_iou"] >= 0.95
    with open(os.path.join(val, "report.json"), "w") as f:
        json.dump(report, f, indent=1)
    print(json.dumps({k: v for k, v in report.items() if k != "anchor_error_px"}, indent=1))


if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else "Crawler")
