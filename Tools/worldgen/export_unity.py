#!/usr/bin/env python3
"""
Convert the generator output (generate_world.py) into the data the Unity world
builder (Assets/CityBuilder/Scripts/Editor/WorldBuilder*.cs) reads.

Coordinate systems
------------------
The generator uses a right-handed grid (Godot convention: -Z is north).
Unity is left-handed (+Z is north). Rows are flipped so that north stays north:

    unity_x = gen_x
    unity_z = -gen_z - SPACING        (row k of the flipped grid is at z = ORIGIN + k*SPACING)

so every Unity map below is row-major with row 0 at z = ORIGIN (south edge) and
column 0 at x = ORIGIN (west edge).

Outputs (<out>/):
    height.r32          float32 LE  [N][N]   terrain height in metres
    splat.u8            uint8       [8][N][N] terrain layer weights (sum 255)
    grass.u8            uint8       [2][N][N] grass density 0..255 (meadow, tall)
    vegetation.bin      instances   (see write_vegetation)
    world_unity.json    JsonUtility friendly description (rivers, lakes, zones, stats)

Usage: python3 -I Tools/worldgen/export_unity.py WorldData/source WorldData/unity
"""
import json
import os
import struct
import sys
import time

import numpy as np
from scipy import ndimage

T_GRASS, T_GRASS_SPARSE, T_FOREST, T_ROCK, T_SAND, T_MUD, T_ROCKY, T_SOIL = range(8)


def log(*a):
    print(f"[export {time.strftime('%H:%M:%S')}]", *a, flush=True)


def main(src, out):
    os.makedirs(out, exist_ok=True)
    meta = json.load(open(os.path.join(src, "world.json")))
    hm = meta["heightmap"]
    N = int(hm["size"])
    SP = float(hm["vertex_spacing"])
    ORIGIN = float(hm["origin"][0])
    assert float(hm["origin"][1]) == ORIGIN

    def uz(z):
        return -float(z) - SP

    # ---- height ---------------------------------------------------------------
    log("height")
    H = np.fromfile(os.path.join(src, "height.r32"), "<f4").reshape(N, N)
    Hu = np.ascontiguousarray(H[::-1])
    Hu.astype("<f4").tofile(os.path.join(out, "height.r32"))

    # ---- splat weights from the control bit-field ----------------------------
    log("splat")
    C = np.fromfile(os.path.join(src, "control.r32"), "<u4").reshape(N, N)
    base = ((C >> 27) & 0x1F).astype(np.int32)
    over = ((C >> 22) & 0x1F).astype(np.int32)
    blend = ((C >> 14) & 0xFF).astype(np.float32) / 255.0
    del C
    W = np.zeros((8, N, N), np.float32)
    for k in range(8):
        W[k] = np.where(base == k, 1.0 - blend, 0.0) + np.where(over == k, blend, 0.0)
        # soften pixel stair-steps a little (Terrain3D blends per-pixel with height,
        # Unity's terrain blends the alpha maps linearly)
        W[k] = ndimage.gaussian_filter(W[k], 0.75)
    W /= np.maximum(W.sum(0, keepdims=True), 1e-5)
    W = W[:, ::-1]
    Wq = np.floor(W * 255.0 + 0.5).astype(np.int32)
    # make every texel sum exactly 255 (put the rounding error on the strongest layer)
    err = 255 - Wq.sum(0)
    top = W.argmax(0)
    np.put_along_axis(Wq, top[None], np.take_along_axis(Wq, top[None], 0) + err[None], 0)
    Wq = np.clip(Wq, 0, 255).astype(np.uint8)
    Wq.tofile(os.path.join(out, "splat.u8"))

    # ---- grass density --------------------------------------------------------
    log("grass")
    slope = np.hypot(*np.gradient(Hu, SP))
    slope_deg = np.degrees(np.arctan(slope))

    def sstep(e0, e1, x):
        t = np.clip((x - e0) / (e1 - e0), 0.0, 1.0)
        return t * t * (3 - 2 * t)

    land = sstep(1.0, 2.5, Hu) * sstep(34.0, 22.0, slope_deg)
    meadow = (W[T_GRASS] * 1.0 + W[T_GRASS_SPARSE] * 0.45 + W[T_FOREST] * 0.12 + W[T_SOIL] * 0.15) * land
    tall = (W[T_GRASS_SPARSE] * 0.9 + W[T_GRASS] * 0.15 + W[T_MUD] * 0.35 + W[T_FOREST] * 0.1) * land
    tall *= sstep(1.5, 3.5, Hu)
    G = np.stack([meadow, tall])
    G = np.clip(G * 255.0 + 0.5, 0, 255).astype(np.uint8)
    G.tofile(os.path.join(out, "grass.u8"))
    del W, G

    # ---- vegetation -----------------------------------------------------------
    log("vegetation")
    gy, gx = np.gradient(H, SP)  # generator grid: rows = z, cols = x

    def sample(arr, x, z):
        px = (x - ORIGIN) / SP
        pz = (z - ORIGIN) / SP
        return ndimage.map_coordinates(arr, [pz, px], order=1, mode="nearest")

    cats = []
    for name in ["conifer", "broadleaf", "shrub", "rock", "boulder"]:
        info = meta["vegetation"].get(name)
        if not info:
            continue
        raw = np.fromfile(os.path.join(src, info["file"]), "<f4").reshape(-1, int(info["stride"]))
        x, z, yaw, s01, v01 = (raw[:, i].astype(np.float64) for i in range(5))
        y = sample(H, x, z)
        dhx = sample(gx, x, z)
        dhz = sample(gy, x, z)
        keep = y > 0.8  # no vegetation on beaches / in the sea
        n = np.stack([-dhx, np.ones_like(dhx), -dhz], 1)
        n /= np.linalg.norm(n, axis=1, keepdims=True)
        # mirror z: positions, yaw and normal z
        rec = np.stack([x, y, -z - SP, -yaw, s01, v01, n[:, 0], -n[:, 2]], 1)[keep].astype("<f4")
        cats.append((name, rec))
        log(f"  {name}: {len(rec)} (dropped {int((~keep).sum())} below 0.8 m)")

    with open(os.path.join(out, "vegetation.bin"), "wb") as f:
        # magic, version, category count; then per category: name, count, stride, float32 data
        f.write(b"CBVG")
        f.write(struct.pack("<ii", 1, len(cats)))
        for name, rec in cats:
            nb = name.encode("ascii")
            f.write(struct.pack("<i", len(nb)))
            f.write(nb)
            f.write(struct.pack("<ii", rec.shape[0], rec.shape[1]))
            f.write(rec.tobytes())

    # ---- JSON description -----------------------------------------------------
    log("json")
    rivers = []
    for rname, r in meta["rivers"].items():
        pts = np.asarray(r["points"], np.float64)
        rivers.append({
            "name": rname,
            "x": [round(float(v), 3) for v in pts[:, 0]],
            "z": [round(uz(v), 3) for v in pts[:, 1]],
            "level": [round(float(v), 3) for v in r["levels"]],
            "width": [round(float(v), 3) for v in r["widths"]],
        })
    lakes = [{"name": l["name"], "centerX": float(l["center"][0]), "centerZ": uz(l["center"][1]),
              "radius": float(l["radius"]), "discRadius": float(l["disc_radius"]), "level": float(l["level"])}
             for l in meta["lakes"]]
    zones = [{"name": k, "centerX": float(v["center"][0]), "centerZ": uz(v["center"][1]),
              "radius": float(v["radius"]), "height": float(v["height"])} for k, v in meta["zones"].items()]
    st = meta["stats"]
    doc = {
        "seed": int(meta["seed"]),
        "gridSize": N,
        "spacing": SP,
        "origin": ORIGIN,
        "heightMin": float(Hu.min()),
        "heightMax": float(Hu.max()),
        "playableHalfExtent": float(meta["playable_half_extent"]),
        "worldSize": float(meta["world_size_m"]),
        "seaLevel": float(meta["sea_level"]),
        "textureSlots": list(meta["texture_slots"]),
        "rivers": rivers,
        "lakes": lakes,
        "zones": zones,
        "stats": {
            "buildableKm2Playable": float(st["buildable_km2_playable"]),
            "forestKm2Playable": float(st["forest_km2_playable"]),
            "waterKm2Playable": float(st["water_km2_playable"]),
        },
        "vegetation": [{"name": n, "count": int(r.shape[0])} for n, r in cats],
    }
    json.dump(doc, open(os.path.join(out, "world_unity.json"), "w"))
    log("done", out)


if __name__ == "__main__":
    if len(sys.argv) != 3:
        print(__doc__)
        sys.exit(2)
    main(sys.argv[1], sys.argv[2])
