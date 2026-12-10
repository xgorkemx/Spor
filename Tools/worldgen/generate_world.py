#!/usr/bin/env python3
"""
Offline world generator for the city-builder base world (PART 1).

Produces a hand-designed (not random) geography with procedural detail:
  * 4096 m x 4096 m playable area (centred on origin) + 1024 m backdrop ring
    on every side => 6144 m x 6144 m heightmap at 2 m vertex spacing (3072^2).
  * Northern mountain range, eastern rolling hills, a flat city-centre plain,
    a flat industrial/port plain in the south-west, a southern coastline and
    south-east bay, a main river from the mountains to the sea, a hill lake in
    the north-east with an outflow creek.
  * Hydraulic (particle) + thermal erosion, river channels with monotonic
    water levels, lake basin with closed rim.
  * Terrain3D control map (base/overlay/blend bit-field), colour map (macro
    variation), vegetation instance lists, and a JSON world description used
    by the Godot builder (water bodies, zones, sea level).

Usage: python3 -I generate_world.py <project_root> [--seed N] [--preview-only] [--out DIR]
Unity: python3 -I Tools/worldgen/generate_world.py . --out WorldData/source
(then Tools/worldgen/export_unity.py converts the output for the Unity builder)
"""
import argparse
import json
import math
import os
import time

import numpy as np
from numba import njit
from PIL import Image
from scipy import ndimage
from scipy.spatial import cKDTree

# ----------------------------------------------------------------------------
# Grid definition
# ----------------------------------------------------------------------------
SPACING = 2.0          # metres per heightmap pixel (Terrain3D vertex_spacing)
N = 3072               # pixels per side
ORIGIN = -N * SPACING / 2.0   # world x/z of pixel (0,0) => -3072 m
PLAY_HALF = 2048.0     # playable area half extent (4096 m map)
SEA_LEVEL = 0.0

# Terrain texture slots (must match tools/fetch_ground_textures.py order)
T_GRASS, T_GRASS_SPARSE, T_FOREST, T_ROCK, T_SAND, T_MUD, T_ROCKY, T_SOIL = range(8)


def log(*a):
    print(f"[{time.strftime('%H:%M:%S')}]", *a, flush=True)


# ----------------------------------------------------------------------------
# Noise (vectorised gradient noise)
# ----------------------------------------------------------------------------
class Perlin:
    def __init__(self, seed):
        rng = np.random.default_rng(seed)
        p = rng.permutation(256)
        self.p = np.concatenate([p, p]).astype(np.int32)
        ang = rng.uniform(0, 2 * np.pi, 256)
        self.g = np.stack([np.cos(ang), np.sin(ang)], 1).astype(np.float32)

    def __call__(self, x, y):
        xi = np.floor(x).astype(np.int32)
        yi = np.floor(y).astype(np.int32)
        xf = (x - xi).astype(np.float32)
        yf = (y - yi).astype(np.float32)
        xi &= 255
        yi &= 255
        p, g = self.p, self.g

        def grad(h, dx, dy):
            gg = g[h & 255]
            return gg[..., 0] * dx + gg[..., 1] * dy

        aa = p[p[xi] + yi]
        ab = p[p[xi] + yi + 1]
        ba = p[p[xi + 1] + yi]
        bb = p[p[xi + 1] + yi + 1]
        u = xf * xf * xf * (xf * (xf * 6 - 15) + 10)
        v = yf * yf * yf * (yf * (yf * 6 - 15) + 10)
        x1 = grad(aa, xf, yf) + u * (grad(ba, xf - 1, yf) - grad(aa, xf, yf))
        x2 = grad(ab, xf, yf - 1) + u * (grad(bb, xf - 1, yf - 1) - grad(ab, xf, yf - 1))
        return (x1 + v * (x2 - x1)) * 1.41


def fbm(noise, x, y, octaves, lac=2.0, gain=0.5):
    amp, freq, total, norm = 1.0, 1.0, 0.0, 0.0
    for i in range(octaves):
        total = total + amp * noise(x * freq + i * 17.13, y * freq - i * 9.71)
        norm += amp
        amp *= gain
        freq *= lac
    return total / norm


def ridged(noise, x, y, octaves, lac=2.0, gain=0.5):
    amp, freq, total, norm, w = 1.0, 1.0, 0.0, 0.0, 1.0
    for i in range(octaves):
        n = 1.0 - np.abs(noise(x * freq + i * 31.7, y * freq + i * 11.3))
        n = n * n
        n = n * w
        w = np.clip(n * 1.6, 0, 1)
        total = total + amp * n
        norm += amp
        amp *= gain
        freq *= lac
    return total / norm


def smoothstep(e0, e1, x):
    t = np.clip((x - e0) / (e1 - e0), 0.0, 1.0)
    return t * t * (3 - 2 * t)


# ----------------------------------------------------------------------------
# Paths (rivers)
# ----------------------------------------------------------------------------
def catmull_rom(points, step):
    pts = np.asarray(points, np.float64)
    pts = np.vstack([2 * pts[0] - pts[1], pts, 2 * pts[-1] - pts[-2]])
    out = []
    for i in range(1, len(pts) - 2):
        p0, p1, p2, p3 = pts[i - 1], pts[i], pts[i + 1], pts[i + 2]
        seg = np.linalg.norm(p2 - p1)
        n = max(2, int(seg / step))
        for t in np.linspace(0, 1, n, endpoint=False):
            t2, t3 = t * t, t * t * t
            out.append(0.5 * ((2 * p1) + (-p0 + p2) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t2
                              + (-p0 + 3 * p1 - 3 * p2 + p3) * t3))
    out.append(pts[-2])
    return np.array(out)


def resample(path, step):
    d = np.r_[0, np.cumsum(np.linalg.norm(np.diff(path, axis=0), axis=1))]
    s = np.arange(0, d[-1], step)
    return np.stack([np.interp(s, d, path[:, 0]), np.interp(s, d, path[:, 1])], 1), s


def add_meander(path, s, amp_fn, wavelength, seed):
    rng = np.random.default_rng(seed)
    tang = np.gradient(path, axis=0)
    tang /= np.linalg.norm(tang, axis=1, keepdims=True)
    nrm = np.stack([-tang[:, 1], tang[:, 0]], 1)
    ph1, ph2 = rng.uniform(0, 6.28, 2)
    off = (np.sin(s / wavelength * 2 * np.pi + ph1) * 0.75
           + np.sin(s / (wavelength * 0.43) * 2 * np.pi + ph2) * 0.25)
    off *= amp_fn(path)
    # taper at ends so the path still hits its anchor points
    taper = np.clip(np.minimum(s, s[-1] - s) / 300.0, 0, 1)
    out = path + nrm * (off * taper)[:, None]
    out = ndimage.gaussian_filter1d(out, 3, axis=0, mode="nearest")
    return out


def world_to_px(xz):
    return (xz - ORIGIN) / SPACING


# ----------------------------------------------------------------------------
# Hydraulic erosion (particle based, numba)
# ----------------------------------------------------------------------------
@njit(cache=True)
def _height_grad(h, px, py):
    n = h.shape[0]
    x = int(px)
    y = int(py)
    u = px - x
    v = py - y
    hnw = h[y, x]
    hne = h[y, x + 1]
    hsw = h[y + 1, x]
    hse = h[y + 1, x + 1]
    gx = (hne - hnw) * (1 - v) + (hse - hsw) * v
    gy = (hsw - hnw) * (1 - u) + (hse - hne) * u
    hh = hnw * (1 - u) * (1 - v) + hne * u * (1 - v) + hsw * (1 - u) * v + hse * u * v
    return hh, gx, gy


@njit(cache=True)
def erode(h, mask, iterations, seed, inertia=0.05, capacity=4.0, min_cap=0.0004, deposit=0.3,
          erode_speed=0.3, evaporate=0.015, gravity=4.0, max_life=80, radius=3):
    np.random.seed(seed)
    n = h.shape[0]
    # precompute brush
    offs = []
    wts = []
    tot = 0.0
    for dy in range(-radius, radius + 1):
        for dx in range(-radius, radius + 1):
            d = math.sqrt(dx * dx + dy * dy)
            if d <= radius:
                w = 1.0 - d / radius
                offs.append((dy, dx))
                wts.append(w)
                tot += w
    for i in range(len(wts)):
        wts[i] /= tot
    for it in range(iterations):
        px = np.random.random() * (n - 2 * radius - 2) + radius + 1
        py = np.random.random() * (n - 2 * radius - 2) + radius + 1
        if mask[int(py), int(px)] < np.random.random():
            continue
        dx = 0.0
        dy = 0.0
        speed = 1.0
        water = 1.0
        sed = 0.0
        for life in range(max_life):
            nx = int(px)
            ny = int(py)
            ox = px - nx
            oy = py - ny
            hh, gx, gy = _height_grad(h, px, py)
            dx = dx * inertia - gx * (1 - inertia)
            dy = dy * inertia - gy * (1 - inertia)
            ln = math.sqrt(dx * dx + dy * dy)
            if ln > 1e-9:
                dx /= ln
                dy /= ln
            px += dx
            py += dy
            if (dx == 0 and dy == 0) or px < radius + 1 or py < radius + 1 or px >= n - radius - 2 or py >= n - radius - 2:
                break
            nh, _, _ = _height_grad(h, px, py)
            dh = nh - hh
            cap = max(-dh * speed * water * capacity, min_cap)
            if sed > cap or dh > 0:
                amt = min(dh, sed) if dh > 0 else (sed - cap) * deposit
                sed -= amt
                h[ny, nx] += amt * (1 - ox) * (1 - oy)
                h[ny, nx + 1] += amt * ox * (1 - oy)
                h[ny + 1, nx] += amt * (1 - ox) * oy
                h[ny + 1, nx + 1] += amt * ox * oy
            else:
                amt = min((cap - sed) * erode_speed, -dh)
                for k in range(len(wts)):
                    yy = ny + offs[k][0]
                    xx = nx + offs[k][1]
                    we = amt * wts[k]
                    d = h[yy, xx] if h[yy, xx] < we else we
                    h[yy, xx] -= d
                    sed += d
            speed = math.sqrt(max(0.0, speed * speed + dh * gravity))
            water *= (1 - evaporate)
    return h


@njit(cache=True)
def thermal(h, iters, talus, rate):
    n = h.shape[0]
    for _ in range(iters):
        for y in range(1, n - 1):
            for x in range(1, n - 1):
                c = h[y, x]
                for dy, dx in ((0, 1), (1, 0), (1, 1), (1, -1)):
                    o = h[y + dy, x + dx]
                    diff = c - o
                    lim = talus * (1.4142 if dx != 0 and dy != 0 else 1.0)
                    if diff > lim:
                        m = (diff - lim) * rate
                        h[y, x] -= m
                        h[y + dy, x + dx] += m
                        c -= m
                    elif -diff > lim:
                        m = (-diff - lim) * rate
                        h[y, x] += m
                        h[y + dy, x + dx] -= m
                        c += m
    return h


# ----------------------------------------------------------------------------
# Main generation
# ----------------------------------------------------------------------------
def generate(root, seed, preview_only=False, out=None):
    out = out or os.path.join(root, "assets", "terrain", "source")
    os.makedirs(out, exist_ok=True)
    rng = np.random.default_rng(seed)
    P = [Perlin(seed + i) for i in range(8)]

    log("grid")
    coords = ORIGIN + (np.arange(N, dtype=np.float32) + 0.0) * SPACING
    X, Z = np.meshgrid(coords, coords)  # X[row, col] = world x, Z[row, col] = world z
    U, V = X / 1000.0, Z / 1000.0       # kilometres; -V is north

    # ---- macro zones -------------------------------------------------------
    log("macro zones")
    warp_u = U + 0.18 * fbm(P[0], U * 0.6, V * 0.6, 3)
    warp_v = V + 0.18 * fbm(P[1], U * 0.6 + 5, V * 0.6 - 3, 3)

    # Coast line (sea is south / south-east)
    coast_v = (1.62 + 0.10 * np.sin(warp_u * 1.9 + 0.4)
               - 0.38 * smoothstep(0.25, 1.6, warp_u)
               + 0.10 * smoothstep(-0.8, -2.2, warp_u))
    coast_d = (V - coast_v) + 0.05 * fbm(P[2], U * 3, V * 3, 4)  # >0 => seaward (km)

    mountain = smoothstep(-0.55, -1.45, warp_v + 0.15 * fbm(P[3], U * 1.2, V * 1.2, 3))
    hills_e = np.exp(-(((warp_u - 1.45) / 0.75) ** 2 + ((warp_v + 0.15) / 0.85) ** 2))
    hills_w = 0.7 * np.exp(-(((warp_u + 1.75) / 0.55) ** 2 + ((warp_v + 0.45) / 0.55) ** 2))
    hills = np.clip(hills_e + hills_w, 0, 1) * (1 - mountain)

    # ---- base heights -------------------------------------------------------
    log("base heights")
    plain = 26.0 - 16.0 * smoothstep(-0.3, 1.5, V) + 2.5 * fbm(P[4], U * 1.5, V * 1.5, 5)
    plain += 1.2 * fbm(P[5], U * 6, V * 6, 3)

    mnt = 110.0 + 360.0 * ridged(P[6], warp_u * 0.9 + 3.3, warp_v * 0.9 - 1.7, 7, gain=0.52)
    mnt += 40.0 * fbm(P[7], U * 4, V * 4, 4)
    # mountains get higher further north (into the backdrop)
    mnt *= 0.75 + 0.45 * smoothstep(-1.2, -2.9, V)

    hil = 38.0 + 75.0 * (0.5 + 0.5 * fbm(P[3], warp_u * 1.6 + 7, warp_v * 1.6, 6, gain=0.5))
    hil += 18.0 * ridged(P[2], U * 2.5, V * 2.5, 4) - 9

    H = plain
    H = H + (np.maximum(hil, H) - H) * hills
    H = H + (np.maximum(mnt, H) - H) * mountain

    # ---- sea / coast --------------------------------------------------------
    land_t = smoothstep(0.0, -0.16, coast_d)              # 1 inland, 0 at coast
    beach_h = 0.35 + 2.6 * smoothstep(0.0, -0.14, coast_d)
    H = np.where(coast_d < 0, beach_h + (H - beach_h) * land_t, H)
    sea_depth = 0.35 - 2.5 * smoothstep(0.0, 0.04, coast_d) - 30.0 * smoothstep(0.0, 0.55, coast_d) - 3.0 * fbm(P[1], U * 4, V * 4, 3)
    H = np.where(coast_d >= 0, np.minimum(sea_depth, H), H)
    # rocky headlands where hills meet the sea (east)
    cliff_coast = smoothstep(0.9, 1.7, U) * smoothstep(-0.12, 0.0, coast_d) * smoothstep(0.08, 0.0, coast_d)
    H += cliff_coast * 14.0 * (0.5 + 0.5 * fbm(P[6], U * 8, V * 8, 3))

    # ---- rivers: design paths ----------------------------------------------
    log("river paths")
    main_ctrl = np.array([(-0.20, -3.05), (-0.25, -2.40), (-0.38, -1.75), (-0.62, -1.30), (-0.50, -0.85),
                          (-0.78, -0.40), (-0.66, 0.05), (-0.90, 0.48), (-0.80, 0.90), (-1.02, 1.30),
                          (-1.08, 1.80), (-1.12, 2.40)]) * 1000.0
    main = catmull_rom(main_ctrl, 10.0)
    main, s_main = resample(main, 4.0)
    main = add_meander(main, s_main,
                       lambda p: 18.0 + 45.0 * smoothstep(-900.0, -300.0, p[:, 1]),
                       420.0, seed + 11)
    main, s_main = resample(main, 4.0)

    # lake (NE hills)
    lake_c = np.array([1050.0, -1020.0])
    lake_R = 330.0

    creek_ctrl = np.array([(1.18, -0.74), (1.32, -0.35), (1.22, 0.05), (1.40, 0.45),
                           (1.46, 0.85), (1.56, 1.30), (1.62, 1.80)]) * 1000.0
    creek = catmull_rom(creek_ctrl, 10.0)
    creek, s_creek = resample(creek, 3.0)
    creek = add_meander(creek, s_creek, lambda p: np.full(len(p), 16.0), 210.0, seed + 12)
    creek, s_creek = resample(creek, 3.0)

    # ---- valley pre-carve (before erosion so erosion shapes it) -------------
    log("valley pre-carve")

    def path_query(path, maxd):
        tree = cKDTree(path)
        pts = np.stack([X.ravel(), Z.ravel()], 1)
        d, idx = tree.query(pts, distance_upper_bound=maxd, workers=-1)
        d = d.reshape(N, N)
        idx = idx.reshape(N, N)
        return d, np.minimum(idx, len(path) - 1)

    d_main, i_main = path_query(main, 900.0)
    vfloor = np.interp(s_main, [0, 1300, 2400, 3200, s_main[-1]], [190.0, 95.0, 30.0, 18.0, -2.0])
    # follow the plain where it is lower than the designed profile
    vf = vfloor[i_main]
    valley_w = np.where(main[i_main][..., 1] < -700, 330.0, 520.0)
    sv = smoothstep(0.12, 1.0, d_main / valley_w)
    carve = vf + (H - vf) * sv
    H = np.where(np.isfinite(d_main) & (H > carve), carve, H)

    d_creek, i_creek = path_query(creek, 400.0)
    cfloor = np.interp(s_creek, [0, s_creek[-1] * 0.25, s_creek[-1]], [70.0, 34.0, -1.0])
    cf = cfloor[i_creek]
    sv = smoothstep(0.1, 1.0, d_creek / 260.0)
    carve = cf + (H - cf) * sv
    H = np.where(np.isfinite(d_creek) & (H > carve), carve, H)

    # Lake: raise a plateau around the lake area so the basin is enclosed
    dl = np.hypot(X - lake_c[0], Z - lake_c[1])
    plateau = smoothstep(lake_R * 2.4, lake_R * 1.2, dl)
    H = np.maximum(H, H * (1 - plateau) + (84.0 + 6 * fbm(P[0], U * 5, V * 5, 3)) * plateau)

    # ---- erosion -------------------------------------------------------------
    log("hydraulic erosion")
    H_pre = H.copy()
    slope0 = np.hypot(*np.gradient(H, SPACING))
    er_mask = np.clip(slope0 * 2.2 - 0.08, 0, 1).astype(np.float64)
    er_mask *= smoothstep(5.0, 12.0, H).astype(np.float64)
    hs = (H / 60.0).astype(np.float64)
    hs = erode(hs, er_mask, 1_400_000, seed)
    H_er = (hs * 60.0).astype(np.float32)
    log("thermal erosion")
    hs = thermal(H_er.astype(np.float64), 12, 1.1 / 60.0 * 60.0 * 0.95, 0.25)
    H = ndimage.gaussian_filter(hs.astype(np.float32), 0.6)
    # keep the designed beach / sea-floor profile (erosion should not comb the shoreline)
    H = np.where(H_pre < 9.0, H_pre + (H - H_pre) * smoothstep(4.0, 9.0, H_pre), H)

    # ---- flatten build zones -------------------------------------------------
    log("build zones")
    zones = {
        "city_center": {"center": [150.0, 250.0], "radius": 720.0, "height": None},
        "industrial": {"center": [-1580.0, 760.0], "radius": 380.0, "height": None},
        "suburb_east": {"center": [980.0, 250.0], "radius": 420.0, "height": None},
        "suburb_north": {"center": [250.0, -780.0], "radius": 360.0, "height": None},
    }
    for name, zd in zones.items():
        cx, cz = zd["center"]
        r = zd["radius"]
        d = np.hypot(X - cx, Z - cz) / r
        d = d * (1 + 0.18 * fbm(P[4], U * 3 + len(name), V * 3, 3))
        m = smoothstep(1.0, 0.55, d)
        sel = d < 0.6
        target = float(np.median(H[sel]))
        zd["height"] = round(target, 2)
        gentle = target + 0.9 * fbm(P[5], U * 3, V * 3, 3) + 0.3 * fbm(P[6], U * 12, V * 12, 2)
        if name.startswith("suburb"):
            # suburbs keep a gentle relief
            gentle = target + (H - target) * 0.25
        H = H + (gentle - H) * m

    # ---- river channels ------------------------------------------------------
    log("river channels")
    Hs = ndimage.minimum_filter(H, size=9)
    Hs = ndimage.gaussian_filter(Hs, 4)

    def channel(H, path, s, width_fn, depth, bank_h, bank_w, wl_start=None, edge_extra=8.0):
        # stop the river where it reaches open sea
        pp0 = world_to_px(path)
        h_along = ndimage.map_coordinates(H, [pp0[:, 1], pp0[:, 0]], order=1, mode="nearest")
        wet = np.nonzero(h_along < SEA_LEVEL - 1.5)[0]
        if len(wet):
            cut = min(len(path), wet[0] + 12)
            path, s = path[:cut], s[:cut]
        pp = world_to_px(path)
        samp = ndimage.map_coordinates(Hs, [pp[:, 1], pp[:, 0]], order=1, mode="nearest")
        wl = samp - 1.4
        if wl_start is not None:
            wl[0] = min(wl[0], wl_start)
        wl = np.minimum.accumulate(wl)
        wl = ndimage.uniform_filter1d(wl, 25, mode="nearest")
        wl = np.minimum.accumulate(wl)
        wl = np.maximum(wl, SEA_LEVEL + 0.15)
        width = width_fn(s)
        d, idx = path_query(path, float(width.max()) / 2 + bank_w + 40.0)
        ok = np.isfinite(d)
        w = width[idx] / 2.0
        L = wl[idx]
        dd = np.where(ok, d, 1e9)
        bed = L - depth * np.clip(1 - (dd / w) ** 2, 0, 1) - 0.3
        bank = L - 0.3 + (bank_h + 0.3) * smoothstep(0.0, bank_w, dd - w)
        target = np.where(dd < w, bed, bank)
        blend = smoothstep(w + bank_w * 0.6, w + bank_w + 35.0, dd)
        newH = target + (H - target) * blend
        # inside the channel never raise terrain above the bed
        newH = np.where(dd < w, np.minimum(newH, H), newH)
        # never build banks/levees out into the sea
        newH = np.where(H < SEA_LEVEL + 1.0, np.minimum(newH, H), newH)
        H = np.where(ok, newH, H)
        water = {"points": [[float(a), float(b)] for a, b in path],
                 "levels": [float(x) for x in wl],
                 "widths": [float(x) + 2 * edge_extra for x in width]}
        return H, water, dd, w, path, s

    H, river_main, dmain, wmain, main, s_main = channel(
        H, main, s_main,
        lambda s: np.interp(s, [0, 1500, 3500, s[-1]], [18.0, 26.0, 44.0, 70.0]),
        depth=4.5, bank_h=2.2, bank_w=28.0)

    # lake level from its rim
    ang = np.arctan2(Z - lake_c[1], X - lake_c[0])
    rr = lake_R * (1 + 0.22 * P[2](np.cos(ang) * 1.3 + 3, np.sin(ang) * 1.3 - 2) + 0.08 * P[3](np.cos(ang) * 4, np.sin(ang) * 4))
    dn = dl / rr
    ring = (dn > 1.15) & (dn < 1.45)
    lake_level = float(np.percentile(H[ring], 3)) - 1.5
    log(f"lake level {lake_level:.2f}")

    H, river_creek, dcreek, wcreek, creek, s_creek = channel(
        H, creek, s_creek,
        lambda s: np.interp(s, [0, s[-1]], [10.0, 20.0]),
        depth=2.0, bank_h=1.6, bank_w=16.0, wl_start=lake_level - 0.25, edge_extra=6.0)

    # lake basin + guaranteed rim
    basin = lake_level - 0.35 - 11.0 * np.clip(1 - dn ** 2, 0, 1) ** 0.8
    shore = lake_level - 0.35 + 3.2 * smoothstep(1.0, 1.28, dn)
    tgt = np.where(dn < 1.0, basin, shore)
    bl = smoothstep(1.15, 1.6, dn)
    newH = tgt + (np.maximum(H, lake_level + 0.4) - tgt) * bl
    in_creek = dcreek < (wcreek + 4)
    H = np.where((dn < 1.6) & ~in_creek, newH, H)
    lake_disc_r = 1.32

    # Final light smoothing for clean normals
    H = ndimage.gaussian_filter(H, 0.5).astype(np.float32)

    # ---- analysis maps -------------------------------------------------------
    log("analysis")
    gz, gx = np.gradient(H, SPACING)
    slope_deg = np.degrees(np.arctan(np.hypot(gx, gz)))
    sea = (H < SEA_LEVEL)
    # sea-connected low land
    lab, _ = ndimage.label(H < SEA_LEVEL + 0.0)
    sea_lab = np.unique(lab[-1, :][lab[-1, :] > 0])
    ocean = np.isin(lab, sea_lab)
    dist_sea = ndimage.distance_transform_edt(~ocean) * SPACING
    water_main = dmain < wmain
    water_creek = dcreek < wcreek
    lake_water = (dn < 1.0)
    in_water = water_main | water_creek | lake_water | ocean
    dist_fresh = ndimage.distance_transform_edt(~(water_main | water_creek | lake_water)) * SPACING

    # ---- control map --------------------------------------------------------
    log("control map")
    n1 = fbm(P[0], U * 7, V * 7, 4)
    n2 = fbm(P[1], U * 2.5, V * 2.5, 4)
    n3 = fbm(P[5], U * 18, V * 18, 3)
    forest_noise = fbm(P[7], U * 3.2 + 2, V * 3.2, 5) + 0.25 * n3

    zone_dist = np.full_like(H, 9e9)
    for zd in zones.values():
        zone_dist = np.minimum(zone_dist, np.hypot(X - zd["center"][0], Z - zd["center"][1]) / zd["radius"])

    W = np.zeros((8,) + H.shape, np.float32)
    rock = smoothstep(31 + 4 * n1, 40 + 4 * n1, slope_deg)
    rocky = smoothstep(20 + 5 * n1, 30, slope_deg) * (1 - rock) + smoothstep(330, 420, H + 40 * n2) * 0.8
    forest_mask = (smoothstep(-0.05, 0.25, forest_noise + 0.35 * hills + 0.3 * mountain - 0.15)
                   * smoothstep(380, 300, H + 30 * n1)
                   * smoothstep(0.55, 0.95, zone_dist)
                   * smoothstep(30.0, 60.0, dist_sea)
                   * smoothstep(8.0, 22.0, dist_fresh)
                   * (1 - rock))
    sand = smoothstep(4.0 + 1.5 * n1, 1.5, H) * smoothstep(260.0, 60.0, dist_sea)
    mud = smoothstep(10.0 + 4 * n1, 2.0, dist_fresh) + lake_water.astype(np.float32) + water_main + water_creek
    soil = smoothstep(0.15, 0.45, n2 * 0.6 + n3 * 0.4) * 0.6 * smoothstep(30, 10, slope_deg)
    soil += smoothstep(0.75, 0.3, np.hypot(X + 1580, Z - 760) / 380.0) * 0.8  # industrial yard
    sparse = smoothstep(-0.1, 0.35, n2 + 0.3 * n3) * 0.7 + smoothstep(180, 300, H) * 0.6

    W[T_ROCK] = rock * 1.3
    W[T_ROCKY] = rocky
    W[T_FOREST] = forest_mask * 1.1
    W[T_SAND] = sand * 1.6 + ocean * 2.0
    W[T_MUD] = np.clip(mud, 0, 1.3) * (1 - ocean)
    W[T_SOIL] = soil
    W[T_GRASS_SPARSE] = sparse * (1 - forest_mask * 0.7)
    W[T_GRASS] = 0.65 + 0.15 * n3
    W = np.maximum(W, 0)

    order = np.argsort(-W, axis=0)
    b_id = order[0].astype(np.uint32)
    o_id = order[1].astype(np.uint32)
    wb = np.take_along_axis(W, order[0][None], 0)[0]
    wo = np.take_along_axis(W, order[1][None], 0)[0]
    blend = np.clip(wo / np.maximum(wb + wo, 1e-5), 0, 1)
    blend = np.clip(blend * 2.0 - 0.15, 0, 1)          # sharpen a bit, still smooth
    blend = ndimage.gaussian_filter(blend, 0.7)
    blend_u8 = np.clip(blend * 255, 0, 255).astype(np.uint32)
    uv_angle = (np.clip((n3 * 0.5 + 0.5) * 16, 0, 15)).astype(np.uint32)
    # rock faces use a larger scale (uv_scale index 0..7 => Terrain3D: 0=100%,1..)
    uv_scale = np.zeros_like(b_id)
    ctrl = ((b_id & 0x1F) << 27) | ((o_id & 0x1F) << 22) | ((blend_u8 & 0xFF) << 14) \
        | ((uv_angle & 0xF) << 10) | ((uv_scale & 0x7) << 7)
    # navigation bit on walkable land
    nav = ((slope_deg < 30) & ~in_water).astype(np.uint32)
    ctrl |= (nav & 1) << 1
    ctrl = ctrl.astype(np.uint32)

    # ---- colour map (macro variation; A = roughness modifier, 0.5 neutral) --
    log("colour map")
    c1 = fbm(P[2], U * 1.3, V * 1.3, 5)
    c2 = fbm(P[3], U * 5.0, V * 5.0, 4)
    r = 1.0 + 0.06 * c1 + 0.05 * c2 + 0.04 * smoothstep(100, 350, H)
    g = 1.0 + 0.05 * c1 - 0.03 * c2
    b = 0.97 + 0.04 * c1 - 0.04 * c2
    lum = 1.0 - 0.07 * forest_mask - 0.05 * smoothstep(8, 1, dist_fresh)
    col = np.stack([r * lum, g * lum, b * lum], -1)
    col = np.clip(col * 0.94, 0, 1)
    rough = np.clip(0.5 - 0.08 * smoothstep(6, 0.5, dist_fresh) - 0.06 * smoothstep(2.5, 0.0, H) * smoothstep(60, 0, dist_sea), 0, 1)
    color_img = np.dstack([col, rough]).astype(np.float32)

    # ---- vegetation ----------------------------------------------------------
    log("vegetation")
    veg = {}
    play = (np.abs(X) < PLAY_HALF) & (np.abs(Z) < PLAY_HALF)

    def scatter(name, spacing, density_map, jitter=0.9, seed_off=0, backdrop_factor=0.5):
        step_px = spacing / SPACING
        ny = int(N / step_px)
        gy, gx_ = np.mgrid[0:ny, 0:ny].astype(np.float32)
        rr_ = np.random.default_rng(seed + seed_off)
        jx = (gx_ + 0.5 + (rr_.random(gx_.shape) - 0.5) * jitter) * step_px
        jy = (gy + 0.5 + (rr_.random(gy.shape) - 0.5) * jitter) * step_px
        dens = ndimage.map_coordinates(density_map, [jy.ravel(), jx.ravel()], order=1, mode="nearest")
        wx = ORIGIN + jx.ravel() * SPACING
        wz = ORIGIN + jy.ravel() * SPACING
        inside = (np.abs(wx) < PLAY_HALF) & (np.abs(wz) < PLAY_HALF)
        dens = np.where(inside, dens, dens * backdrop_factor)
        keep = rr_.random(dens.shape) < dens
        wx, wz = wx[keep], wz[keep]
        yaw = rr_.uniform(0, 2 * np.pi, wx.shape)
        sc = rr_.uniform(0.0, 1.0, wx.shape)  # 0..1, mapped to per-mesh range in Godot
        var = rr_.random(wx.shape)            # selects model variant
        arr = np.stack([wx, wz, yaw, sc, var], 1).astype(np.float32)
        veg[name] = arr
        log(f"  {name}: {len(arr)}")

    dry_land = (~in_water) & (H > 1.2)
    slope_ok = smoothstep(36, 26, slope_deg)
    conifer_share = np.clip(smoothstep(70, 220, H + 50 * n2) * 0.85 + 0.15 * (n1 > 0.2), 0, 1)
    tree_base = (forest_mask ** 0.8) * slope_ok * dry_land
    # solitary trees in open land (meadows, edges of build zones)
    lone = 0.025 * smoothstep(0.5, 1.2, zone_dist) * dry_land * slope_ok * smoothstep(20, 40, dist_sea)
    lone += 0.06 * smoothstep(25, 8, dist_fresh) * dry_land * (1 - (dist_fresh < 6))  # riparian
    scatter("conifer", 7.0, np.clip(tree_base * conifer_share * 0.95 + lone * 0.3, 0, 1), seed_off=1)
    scatter("broadleaf", 8.0, np.clip(tree_base * (1 - conifer_share) * 0.95 + lone * 0.9, 0, 1), seed_off=2)
    shrub_d = np.clip(0.25 * tree_base + 0.06 * smoothstep(0.6, 1.1, zone_dist) * dry_land * slope_ok
                      + 0.2 * smoothstep(18, 6, dist_fresh) * dry_land, 0, 1)
    scatter("shrub", 6.0, shrub_d, seed_off=3, backdrop_factor=0.0)
    rock_d = np.clip(0.35 * rocky + 0.25 * rock + 0.02 * tree_base, 0, 1) * dry_land
    scatter("rock", 12.0, rock_d, seed_off=4, backdrop_factor=0.3)
    boulder_d = np.clip(0.12 * rock + 0.04 * rocky, 0, 1) * dry_land * smoothstep(48, 35, slope_deg)
    scatter("boulder", 30.0, boulder_d, seed_off=5, backdrop_factor=0.3)

    # ---- write outputs -------------------------------------------------------
    log("write")
    if not preview_only:
        H.astype("<f4").tofile(os.path.join(out, "height.r32"))
        ctrl.astype("<u4").tofile(os.path.join(out, "control.r32"))
        Image.fromarray((np.clip(color_img, 0, 1) * 255 + 0.5).astype(np.uint8), "RGBA").save(
            os.path.join(out, "color.png"))
        for k, arr in veg.items():
            arr.astype("<f4").tofile(os.path.join(out, f"veg_{k}.f32"))
    # Masks the game can use later for zoning / pathing (8-bit PNG previews too)
    build = ((slope_deg < 8) & ~in_water & (H > 1.0) & (dist_fresh > 12)).astype(np.uint8) * 255
    Image.fromarray(build).save(os.path.join(out, "buildable_mask.png"))

    meta = {
        "generator": "tools/worldgen/generate_world.py",
        "seed": seed,
        "heightmap": {"file": "height.r32", "format": "float32_le", "size": N, "vertex_spacing": SPACING,
                      "origin": [ORIGIN, ORIGIN], "min": float(H.min()), "max": float(H.max())},
        "control": {"file": "control.r32", "format": "uint32_le (Terrain3D control bit-field)"},
        "color": {"file": "color.png"},
        "playable_half_extent": PLAY_HALF,
        "world_size_m": N * SPACING,
        "sea_level": SEA_LEVEL,
        "texture_slots": ["grass_meadow", "grass_sparse", "forest_floor", "rock_cliff", "beach_sand",
                          "river_mud", "rocky_ground", "soil_dirt"],
        "rivers": {"main": river_main, "creek": river_creek},
        "lakes": [{"name": "north_east_lake", "center": lake_c.tolist(), "radius": lake_R,
                   "disc_radius": lake_R * lake_disc_r * 1.3, "level": lake_level}],
        "zones": zones,
        "vegetation": {k: {"file": f"veg_{k}.f32", "count": int(len(v)), "stride": 5,
                           "fields": ["x", "z", "yaw", "scale01", "variant01"]} for k, v in veg.items()},
        "stats": {
            "buildable_km2_playable": float((build[play] > 0).sum() * SPACING * SPACING / 1e6),
            "forest_km2_playable": float((forest_mask[play] > 0.5).sum() * SPACING * SPACING / 1e6),
            "water_km2_playable": float(in_water[play].sum() * SPACING * SPACING / 1e6),
        },
    }
    json.dump(meta, open(os.path.join(out, "world.json"), "w"), indent=1)

    # ---- previews -----------------------------------------------------------
    log("previews")
    prev_dir = os.path.join(out, "preview")
    os.makedirs(prev_dir, exist_ok=True)
    ls = np.array([-1, -1, 1.2]) / np.linalg.norm([-1, -1, 1.2])
    nrm = np.dstack([-gx, -gz, np.ones_like(H)])
    nrm /= np.linalg.norm(nrm, axis=2, keepdims=True)
    shade = np.clip(nrm @ ls, 0, 1)
    pal = np.array([[96, 140, 60], [150, 160, 90], [50, 85, 40], [120, 115, 110], [220, 205, 160],
                    [110, 90, 70], [150, 140, 125], [130, 100, 70]], np.float32) / 255
    tex = pal[b_id] * (1 - blend[..., None] * 0.5) + pal[o_id] * (blend[..., None] * 0.5)
    tex = np.where(in_water[..., None], np.array([0.15, 0.3, 0.45]), tex)
    img = tex * (0.35 + 0.75 * shade[..., None])
    Image.fromarray((np.clip(img, 0, 1) * 255).astype(np.uint8)).resize((1536, 1536), Image.LANCZOS).save(
        os.path.join(prev_dir, "map_preview.png"))
    hn = (H - H.min()) / (H.max() - H.min())
    Image.fromarray((hn * 255).astype(np.uint8)).resize((1024, 1024)).save(os.path.join(prev_dir, "height_preview.png"))
    log("done", json.dumps(meta["stats"]), f"H range {H.min():.1f}..{H.max():.1f}")


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("root")
    ap.add_argument("--seed", type=int, default=1923)
    ap.add_argument("--preview-only", action="store_true")
    ap.add_argument("--out", default=None, help="output directory (default <root>/assets/terrain/source)")
    a = ap.parse_args()
    generate(a.root, a.seed, a.preview_only, a.out)
