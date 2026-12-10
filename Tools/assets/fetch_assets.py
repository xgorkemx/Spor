#!/usr/bin/env python3
"""
Download the CC0 assets the Unity world needs and convert them into a layout
Unity imports without any third-party importer.

  Ground PBR materials (Poly Haven + ambientCG, 2K):
      Assets/CityBuilder/Generated/Textures/Ground/<slot>_albedo.png   RGB albedo
      Assets/CityBuilder/Generated/Textures/Ground/<slot>_normal.png   OpenGL normal (Unity convention)
      Assets/CityBuilder/Generated/Textures/Ground/<slot>_mask.png     URP mask: R metal, G AO, B height, A smoothness

  Bark (Poly Haven bark_brown_02, 1K) for the procedural trees:
      Assets/CityBuilder/Generated/Textures/Bark/bark_{albedo,normal,mask}.png

  Scanned models (Poly Haven glTF, 1K) for shrubs / rocks / boulders:
      WorldData/models/<name>.cbmesh   simple binary mesh (Unity space, see write_cbmesh)
      WorldData/models/<name>.json     material description for the editor builder
      Assets/CityBuilder/Generated/Textures/Models/<asset>/<material>_{albedo,normal,mask}.png

  WorldData/asset_sources.json         provenance of every download (credits / licenses)

Everything here is CC0 1.0. Nothing is executed from the downloads; images are
decoded with Pillow and glTF buffers are read as plain binary.

Usage:  python3 -I Tools/assets/fetch_assets.py <project_root>
"""
import io
import json
import os
import struct
import sys
import time
import urllib.error
import urllib.request
import zipfile

import numpy as np
from PIL import Image

UA = {"User-Agent": "citybuilder-asset-fetcher/1.0"}

GROUND = [  # slot name, source, remote id   (order == terrain layer index, see generate_world.py)
    ("grass_meadow", "ambientcg", "Grass004"),
    ("grass_sparse", "polyhaven", "sparse_grass"),
    ("forest_floor", "polyhaven", "forrest_ground_01"),
    ("rock_cliff", "polyhaven", "aerial_rocks_02"),
    ("beach_sand", "polyhaven", "coast_sand_01"),
    ("river_mud", "polyhaven", "brown_mud_02"),
    ("rocky_ground", "polyhaven", "aerial_ground_rock"),
    ("soil_dirt", "ambientcg", "Ground037"),
]
GROUND_RES = "2k"

BARK = "bark_brown_02"

# output name, Poly Haven asset, glTF node, category
MODELS = [
    ("shrub_tall", "shrub_02", "shrub_02_a", "shrub"),
    ("shrub_round", "shrub_02", "shrub_02_d", "shrub"),
    ("bush_low", "wild_rooibos_bush", "wild_rooibos_bush_a", "shrub"),
    ("fern", "fern_02", "fern_02_b", "shrub"),
    ("rock_moss_a", "rock_moss_set_01", "rock_moss_set_01_rock01", "rock"),
    ("rock_moss_b", "rock_moss_set_01", "rock_moss_set_01_rock04", "rock"),
    ("rock_moss_c", "rock_moss_set_02", "rock_moss_set_02_rock10", "rock"),
    ("rock_moss_d", "rock_moss_set_02", "rock_moss_set_02_rock11", "rock"),
    ("boulder_face_a", "rock_face_01", "rock_face_01", "boulder"),
    ("boulder_face_b", "rock_face_02", "rock_face_02", "boulder"),
]


def log(*a):
    print(f"[assets {time.strftime('%H:%M:%S')}]", *a, flush=True)


def get(url, tries=4):
    for i in range(tries):
        try:
            req = urllib.request.Request(url, headers=UA)
            with urllib.request.urlopen(req, timeout=300) as r:
                return r.read()
        except urllib.error.HTTPError as e:
            if e.code == 404:
                raise
            if i == tries - 1:
                raise
        except Exception:
            if i == tries - 1:
                raise
        time.sleep(2 + 3 * i)


def get_cached(url, path):
    if os.path.exists(path) and os.path.getsize(path) > 0:
        with open(path, "rb") as f:
            return f.read()
    data = get(url)
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "wb") as f:
        f.write(data)
    return data


def img(data, mode):
    im = Image.open(io.BytesIO(data))
    if mode == "L" and im.mode in ("I;16", "I;16B", "I", "F"):
        a = np.asarray(im).astype(np.float32)
        return (a - a.min()) / max(1e-6, a.max() - a.min())
    return np.asarray(im.convert(mode)).astype(np.float32) / 255.0


def resize_to(a, w, h):
    if a.shape[0] == h and a.shape[1] == w:
        return a
    mode = "L" if a.ndim == 2 else "RGB"
    im = Image.fromarray((np.clip(a, 0, 1) * 255 + 0.5).astype(np.uint8), mode)
    return np.asarray(im.resize((w, h), Image.LANCZOS)).astype(np.float32) / 255.0


def save(a, path, mode):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    Image.fromarray((np.clip(a, 0, 1) * 255 + 0.5).astype(np.uint8), mode).save(path)


# ----------------------------------------------------------------------------
# Ground materials
# ----------------------------------------------------------------------------
def polyhaven_tex(pid, res, cache):
    files = json.loads(get(f"https://api.polyhaven.com/files/{pid}"))
    info = json.loads(get(f"https://api.polyhaven.com/info/{pid}"))

    def pick(keys):
        for k in keys:
            if k in files and res in files[k]:
                for fmt in ("png", "jpg"):
                    if fmt in files[k][res]:
                        return files[k][res][fmt]["url"]
        return None

    urls = {"albedo": pick(["Diffuse", "diff"]), "normal": pick(["nor_gl"]), "rough": pick(["Rough", "rough"]),
            "ao": pick(["AO", "ao"]), "height": pick(["Displacement", "disp"])}
    maps = {k: (get_cached(u, os.path.join(cache, os.path.basename(u))) if u else None) for k, u in urls.items()}
    meta = {"source": "Poly Haven", "page": f"https://polyhaven.com/a/{pid}", "license": "CC0 1.0",
            "authors": list(info.get("authors", {}).keys()), "files": {k: v for k, v in urls.items() if v}}
    return maps, meta


def ambientcg_tex(aid, res, cache):
    js = json.loads(get(f"https://ambientcg.com/api/v2/full_json?id={aid}&include=downloadData"))
    asset = js["foundAssets"][0]
    dl = asset["downloadFolders"]["default"]["downloadFiletypeCategories"]["zip"]["downloads"]
    url = None
    for want in (f"{res.upper()}-PNG", f"{res.upper()}-JPG"):
        for d in dl:
            if d["attribute"] == want and url is None:
                url = d["fullDownloadPath"]
    z = zipfile.ZipFile(io.BytesIO(get_cached(url, os.path.join(cache, f"{aid}_{res}.zip"))))
    maps = dict.fromkeys(["albedo", "normal", "rough", "ao", "height"])
    for n in z.namelist():
        low = n.lower()
        if not low.endswith((".png", ".jpg")):
            continue
        for key, tag in (("albedo", "_color."), ("normal", "_normalgl."), ("rough", "_roughness."),
                         ("ao", "_ambientocclusion."), ("height", "_displacement.")):
            if tag in low:
                maps[key] = z.read(n)
    meta = {"source": "ambientCG", "page": f"https://ambientcg.com/view?id={aid}", "license": "CC0 1.0",
            "authors": ["ambientCG (Lennart Demes)"], "files": {"zip": url}}
    return maps, meta


def pack_ground(maps, out_dir, name):
    alb = img(maps["albedo"], "RGB")
    h, w = alb.shape[:2]
    nrm = resize_to(img(maps["normal"], "RGB"), w, h) if maps["normal"] else None
    rough = resize_to(img(maps["rough"], "L"), w, h) if maps["rough"] else np.full((h, w), 0.85, np.float32)
    ao = resize_to(img(maps["ao"], "L"), w, h) if maps["ao"] else np.ones((h, w), np.float32)
    height = resize_to(img(maps["height"], "L"), w, h) if maps["height"] else np.full((h, w), 0.5, np.float32)
    lo, hi = np.percentile(height, 0.5), np.percentile(height, 99.5)
    height = np.clip((height - lo) / max(1e-4, hi - lo), 0, 1)
    save(alb, os.path.join(out_dir, f"{name}_albedo.png"), "RGB")
    if nrm is None:
        nrm = np.dstack([np.full((h, w), 0.5), np.full((h, w), 0.5), np.ones((h, w))]).astype(np.float32)
    save(nrm, os.path.join(out_dir, f"{name}_normal.png"), "RGB")
    mask = np.dstack([np.zeros((h, w), np.float32), ao, height, 1.0 - rough])
    save(mask, os.path.join(out_dir, f"{name}_mask.png"), "RGBA")
    missing = [k for k, v in maps.items() if v is None]
    return f"{w}x{h}", missing


# ----------------------------------------------------------------------------
# glTF -> cbmesh
# ----------------------------------------------------------------------------
COMP = {5120: ("b", 1), 5121: ("B", 1), 5122: ("h", 2), 5123: ("H", 2), 5125: ("I", 4), 5126: ("f", 4)}
NCOMP = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4, "MAT4": 16}


def read_accessor(gltf, buf, idx):
    acc = gltf["accessors"][idx]
    bv = gltf["bufferViews"][acc["bufferView"]]
    fmt, size = COMP[acc["componentType"]]
    nc = NCOMP[acc["type"]]
    count = acc["count"]
    start = bv.get("byteOffset", 0) + acc.get("byteOffset", 0)
    stride = bv.get("byteStride", size * nc)
    dt = np.dtype("<" + fmt)
    if stride == size * nc:
        a = np.frombuffer(buf, dt, count * nc, start).reshape(count, nc)
    else:
        a = np.stack([np.frombuffer(buf, dt, nc, start + i * stride) for i in range(count)])
    a = a.astype(np.float64)
    if acc.get("normalized"):
        a /= float(np.iinfo(dt).max)
    return a


def quat_to_mat(q):
    x, y, z, w = q
    return np.array([[1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
                     [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
                     [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])


def write_cbmesh(path, pos, nrm, uv, tan, submeshes):
    """Little-endian: 'CBMS', int version(1), int vertexCount, int hasTangents,
    float3 pos[], float3 normal[], float2 uv[], (float4 tangent[]), int submeshCount,
    per submesh: int indexCount, uint32 indices[]."""
    with open(path, "wb") as f:
        f.write(b"CBMS")
        f.write(struct.pack("<iii", 1, len(pos), 1 if tan is not None else 0))
        f.write(pos.astype("<f4").tobytes())
        f.write(nrm.astype("<f4").tobytes())
        f.write(uv.astype("<f4").tobytes())
        if tan is not None:
            f.write(tan.astype("<f4").tobytes())
        f.write(struct.pack("<i", len(submeshes)))
        for ind in submeshes:
            f.write(struct.pack("<i", len(ind)))
            f.write(ind.astype("<u4").tobytes())


def convert_model(root, cache, out_name, pid, node_name, category, sources, tex_done):
    files = json.loads(get(f"https://api.polyhaven.com/files/{pid}"))
    info = json.loads(get(f"https://api.polyhaven.com/info/{pid}"))
    g = files["gltf"]["1k"]["gltf"]
    mdir = os.path.join(cache, pid)
    gltf = json.loads(get_cached(g["url"], os.path.join(mdir, os.path.basename(g["url"]))))
    inc = {k: v["url"] for k, v in g.get("include", {}).items()}
    for rel, url in inc.items():
        get_cached(url, os.path.join(mdir, rel))
    buf = open(os.path.join(mdir, gltf["buffers"][0]["uri"]), "rb").read()

    node = next((n for n in gltf["nodes"] if n.get("name") == node_name), None)
    if node is None:
        raise RuntimeError(f"{pid}: node {node_name} not found")
    M = np.eye(3)
    if "rotation" in node:
        M = quat_to_mat(node["rotation"])
    if "scale" in node:
        M = M @ np.diag(node["scale"])
    mesh = gltf["meshes"][node["mesh"]]

    P, Nn, UV, T, subs, mats = [], [], [], [], [], []
    base = 0
    has_tan = all("TANGENT" in p["attributes"] for p in mesh["primitives"])
    for prim in mesh["primitives"]:
        a = prim["attributes"]
        p = read_accessor(gltf, buf, a["POSITION"]) @ M.T
        n = read_accessor(gltf, buf, a["NORMAL"]) @ M.T
        n /= np.maximum(np.linalg.norm(n, axis=1, keepdims=True), 1e-9)
        uv = read_accessor(gltf, buf, a["TEXCOORD_0"]) if "TEXCOORD_0" in a else np.zeros((len(p), 2))
        t = read_accessor(gltf, buf, a["TANGENT"]) if has_tan else None
        ind = read_accessor(gltf, buf, prim["indices"]).astype(np.int64).ravel() if "indices" in prim \
            else np.arange(len(p))
        P.append(p); Nn.append(n); UV.append(uv)
        if t is not None:
            T.append(t)
        subs.append(ind + base)
        mats.append(prim.get("material", 0))
        base += len(p)
    P = np.concatenate(P); Nn = np.concatenate(Nn); UV = np.concatenate(UV)
    T = np.concatenate(T) if has_tan else None

    # glTF (right-handed) -> Unity (left-handed): mirror X, flip V, reverse winding
    P[:, 0] *= -1
    Nn[:, 0] *= -1
    if T is not None:
        T[:, 0] *= -1
        T[:, 3] *= -1
    UV[:, 1] = 1.0 - UV[:, 1]
    subs = [s.reshape(-1, 3)[:, ::-1].ravel() for s in subs]
    # pivot at the bottom centre
    lo, hi = P.min(0), P.max(0)
    P -= np.array([(lo[0] + hi[0]) * 0.5, lo[1], (lo[2] + hi[2]) * 0.5])
    size = hi - lo

    # merge primitives that share a material into one submesh
    by_mat = {}
    for s, m in zip(subs, mats):
        by_mat.setdefault(m, []).append(s)
    mat_ids = sorted(by_mat)
    merged = [np.concatenate(by_mat[m]) for m in mat_ids]

    out_models = os.path.join(root, "WorldData", "models")
    os.makedirs(out_models, exist_ok=True)
    write_cbmesh(os.path.join(out_models, f"{out_name}.cbmesh"), P, Nn, UV, T, merged)

    # materials -> textures
    tex_dir_rel = f"Assets/CityBuilder/Generated/Textures/Models/{pid}"
    tex_dir = os.path.join(root, tex_dir_rel)
    sub_desc = []
    for m in mat_ids:
        mat = gltf["materials"][m]
        mname = mat.get("name", f"{pid}_{m}")
        pbr = mat.get("pbrMetallicRoughness", {})

        def tex_path(ref):
            if ref is None:
                return None
            src = gltf["textures"][ref["index"]]["source"]
            return os.path.join(mdir, gltf["images"][src]["uri"])

        alb_p = tex_path(pbr.get("baseColorTexture"))
        nrm_p = tex_path(mat.get("normalTexture"))
        mr_p = tex_path(pbr.get("metallicRoughnessTexture"))
        alpha_mode = mat.get("alphaMode", "OPAQUE")
        key = (pid, mname)
        if key not in tex_done:
            alb = img(open(alb_p, "rb").read(), "RGB")
            h, w = alb.shape[:2]
            alpha = None
            if alpha_mode != "OPAQUE":
                # Poly Haven ships the cut-out mask as a separate *_alpha map
                diff_url = inc.get(os.path.relpath(alb_p, mdir).replace(os.sep, "/"), "")
                cand = diff_url.replace("/Models/jpg/", "/Models/png/").replace("_diff_", "_alpha_").replace(".jpg", ".png")
                try:
                    alpha = resize_to(img(get_cached(cand, os.path.join(mdir, "textures", os.path.basename(cand))), "L"), w, h)
                except Exception as e:  # noqa: BLE001 - fall back to opaque
                    log(f"  no alpha map for {mname}: {e}")
            if alpha is not None:
                save(np.dstack([alb, alpha]), os.path.join(tex_dir, f"{mname}_albedo.png"), "RGBA")
            else:
                save(alb, os.path.join(tex_dir, f"{mname}_albedo.png"), "RGB")
            if nrm_p:
                save(resize_to(img(open(nrm_p, "rb").read(), "RGB"), w, h), os.path.join(tex_dir, f"{mname}_normal.png"), "RGB")
            if mr_p:
                arm = resize_to(img(open(mr_p, "rb").read(), "RGB"), w, h)
                if "_rough_" in os.path.basename(mr_p):
                    ao, rough, metal = np.ones((h, w)), arm[..., 1], np.zeros((h, w))
                else:  # Poly Haven ARM: R=AO, G=roughness, B=metallic
                    ao, rough, metal = arm[..., 0], arm[..., 1], arm[..., 2]
            else:
                ao, rough, metal = np.ones((h, w)), np.full((h, w), 0.8), np.zeros((h, w))
            save(np.dstack([metal, ao, np.full((h, w), 0.5), 1.0 - rough]), os.path.join(tex_dir, f"{mname}_mask.png"), "RGBA")
            tex_done[key] = alpha is not None
        has_alpha = tex_done[key]
        sub_desc.append({
            "material": mname,
            "albedo": f"{tex_dir_rel}/{mname}_albedo.png",
            "normal": f"{tex_dir_rel}/{mname}_normal.png" if nrm_p else "",
            "mask": f"{tex_dir_rel}/{mname}_mask.png",
            "alphaClip": bool(has_alpha),
            "cutoff": float(mat.get("alphaCutoff", 0.5)),
            "doubleSided": bool(mat.get("doubleSided", False)),
        })
    tris = int(sum(len(s) for s in merged) // 3)
    desc = {"name": out_name, "asset": pid, "node": node_name, "category": category,
            "height": float(size[1]), "width": float(max(size[0], size[2])), "triangles": tris,
            "submeshes": sub_desc}
    json.dump(desc, open(os.path.join(out_models, f"{out_name}.json"), "w"), indent=1)
    sources[f"model:{out_name}"] = {"source": "Poly Haven", "page": f"https://polyhaven.com/a/{pid}",
                                    "license": "CC0 1.0", "authors": list(info.get("authors", {}).keys()),
                                    "files": {"gltf": g["url"]}, "node": node_name, "triangles": tris}
    log(f"  model {out_name} <- {pid}:{node_name}: {tris} tris, {len(merged)} submesh(es), "
        f"h={size[1]:.2f} m, alpha={[s['alphaClip'] for s in sub_desc]}")


# ----------------------------------------------------------------------------
def main(root):
    cache = os.path.join(root, "WorldData", "download")
    os.makedirs(cache, exist_ok=True)
    sources = {}

    gdir = os.path.join(root, "Assets", "CityBuilder", "Generated", "Textures", "Ground")
    for slot, (name, src, rid) in enumerate(GROUND):
        log(f"ground {name} <- {src}:{rid}")
        sub = os.path.join(cache, "ground", rid)
        os.makedirs(sub, exist_ok=True)
        maps, meta = polyhaven_tex(rid, GROUND_RES, sub) if src == "polyhaven" else ambientcg_tex(rid, GROUND_RES, sub)
        res, missing = pack_ground(maps, gdir, name)
        meta.update({"slot": slot, "remote_id": rid, "resolution": res, "missing_maps": missing})
        sources[f"ground:{name}"] = meta
        log(f"   {res} missing={missing}")

    log(f"bark {BARK}")
    bmaps, bmeta = polyhaven_tex(BARK, "1k", os.path.join(cache, BARK))
    bdir = os.path.join(root, "Assets", "CityBuilder", "Generated", "Textures", "Bark")
    pack_ground(bmaps, bdir, "bark")
    sources[f"bark:{BARK}"] = bmeta

    tex_done = {}
    for out_name, pid, node, cat in MODELS:
        convert_model(root, cache, out_name, pid, node, cat, sources, tex_done)

    json.dump(sources, open(os.path.join(root, "WorldData", "asset_sources.json"), "w"), indent=2)
    log("done")


if __name__ == "__main__":
    if len(sys.argv) != 2:
        print(__doc__)
        sys.exit(2)
    main(os.path.abspath(sys.argv[1]))
