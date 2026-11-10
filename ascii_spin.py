"""Render spinning ASCII-art Earth / Moon wallpapers.

Outputs, for a given screen size:
  <kind>_<W>x<H>.asciiloop   compact delta-encoded frames for the native player (AsciiWallpaper.exe)
  <kind>_<W>x<H>.mp4         the same animation as a seamless looping video
Usage:
  python ascii_spin.py earth --w 1920 --h 1080
  python ascii_spin.py moon  --w 2560 --h 1600
  python ascii_spin.py moon --preview            # single PNG
"""
import argparse, os, struct, subprocess, zlib
import numpy as np
from PIL import Image, ImageDraw, ImageFont

LAND = " .:-+osyhdN@"      # coastline -> solid continent
ICE = " .:-=="             # polar sea ice
OCEAN = "  ..``"           # empty sea, a few specks toward the limb
CLOUD = " .-~~"            # drifting cloud bands over the sea
MOON = " .,:-=+*oa#%@"     # dark -> bright
STARS = ".'.+*.'"
RIM = "()/\\_-|"
CHARS = sorted(set(LAND + ICE + OCEAN + CLOUD + MOON + STARS + RIM))  # ' ' sorts first -> index 0
CI = {c: i for i, c in enumerate(CHARS)}
ids = lambda s: np.array([CI[c] for c in s])
LAND_IDX, ICE_IDX, OCEAN_IDX, CLOUD_IDX, MOON_IDX = map(ids, (LAND, ICE, OCEAN, CLOUD, MOON))
GRAY_LEVELS = 16


# ---------------------------------------------------------------- helpers
def unit(lat, lon):
    cl = np.cos(lat)
    return np.stack([cl * np.sin(lon), np.sin(lat), cl * np.cos(lon)], -1)


class Waves:
    """Seamless noise on the sphere (sum of random plane waves). With `loop`, every wave also
    drifts a whole number of wavelengths per animation loop, so the field morphs but repeats."""

    def __init__(self, seed, octaves=5, base=2.0, per=6, loop=False):
        rng = np.random.default_rng(seed)
        K, A, PH, M = [], [], [], []
        amp, f = 1.0, base
        for _ in range(octaves):
            for _ in range(per):
                k = rng.normal(size=3)
                K.append(k * f / np.linalg.norm(k)); A.append(amp)
                PH.append(rng.uniform(0, 2 * np.pi))
                M.append(rng.choice([-2, -1, 1, 2]) if loop else 0)
            amp *= 0.55; f *= 2.0
        self.K, self.A, self.PH, self.M = map(np.array, (K, A, PH, M))
        self.norm = np.sqrt(np.sum(self.A ** 2) / 2)

    def __call__(self, p, t=0.0):
        return np.sin(p @ self.K.T + self.PH + 2 * np.pi * t * self.M) @ self.A / self.norm


def sample(tex, lat, lon):
    """Bilinear sample of an equirectangular texture (rows = lat 90..-90, col 0 = lon 0)."""
    h, w = tex.shape
    u = (lon / (2 * np.pi) % 1.0) * w - 0.5
    v = np.clip((0.5 - lat / np.pi) * h - 0.5, 0, h - 1.001)
    x0 = np.floor(u).astype(int); y0 = np.floor(v).astype(int)
    fx = u - x0; fy = v - y0
    x0 %= w; x1 = (x0 + 1) % w; y1 = np.minimum(y0 + 1, h - 1)
    a = tex[y0, x0] * (1 - fx) + tex[y0, x1] * fx
    b = tex[y1, x0] * (1 - fx) + tex[y1, x1] * fx
    return a * (1 - fy) + b * fy


# ---------------------------------------------------------------- surfaces
def earth_texture():
    from global_land_mask import globe
    h, w = 720, 1440  # 0.25 deg
    lat = np.linspace(90, -90, h * 2 + 1)[1::2]
    lon = np.linspace(-180, 180, w * 2 + 1)[1::2]
    LON, LAT = np.meshgrid(lon, lat)
    land = globe.is_land(LAT, LON).astype(np.float32)
    land[LAT < -62] = 1.0  # Antarctic ice shelves read as land
    return np.roll(land, -w // 2, axis=1)


def moon_textures(seed=7):
    h, w = 360, 720  # 0.5 deg
    lat = np.radians(np.linspace(90, -90, h * 2 + 1)[1::2])
    lon = np.radians(np.linspace(0, 360, w * 2 + 1)[1::2])
    LON, LAT = np.meshgrid(lon, lat)
    P = unit(LAT, LON)

    def gdist(lat0, lon0):
        c = unit(np.radians(lat0), np.radians(lon0))
        return np.degrees(np.arccos(np.clip(P @ c, -1, 1)))

    maria = [  # approximate real maria: lat, lon, radius (deg); near side faces lon 0
        (20, -55, 17), (5, -50, 14), (32, -45, 11), (-2, -40, 10), (40, -58, 9),
        (33, -16, 14), (28, 17, 9), (8, 31, 10), (17, 59, 7), (-6, 52, 8),
        (-15, 35, 5), (-21, -17, 10), (-24, -39, 5), (-10, -23, 6), (7, -30, 7),
        (13, 4, 4), (56, -35, 5), (57, -12, 6), (56, 10, 6), (55, 32, 5),
        (27, 147, 4), (-20, 128, 4), (-35, -95, 6),
    ]
    warp = Waves(seed, octaves=4, base=4.0)(P) * 3.0
    mare = np.zeros(LAT.shape)
    for la, lo, r in maria:
        mare = np.maximum(mare, np.clip((r + warp - gdist(la, lo)) / 2.5, 0, 1))
    albedo = 0.84 + 0.07 * Waves(seed + 1, octaves=6, base=3.0)(P)
    albedo = albedo * (1 - mare) + (0.33 + 0.05 * Waves(seed + 2, base=6.0)(P)) * mare
    albedo -= 0.06 * np.clip((40 - gdist(-53, 169)) / 40, 0, 1)  # South Pole-Aitken basin

    rng = np.random.default_rng(seed)
    height = np.zeros(LAT.shape)
    # named craters first: Tycho, Copernicus, Kepler, Aristarchus (bright, rayed) + a few big ones
    craters = [(-43, -11, 3.0, 1), (10, -20, 3.0, 1), (8, -38, 1.2, 1), (24, -47, 1.3, 1),
               (-9, -1, 4, 0), (-58, -14, 5, 0), (-13, -3, 3, 0)]
    n = 260
    zs = rng.uniform(-1, 1, n); ph = rng.uniform(0, 2 * np.pi, n)
    rs = 0.8 * (1 - rng.uniform(0, 0.985, n)) ** -0.55  # power-law sizes
    for z, p, r in zip(zs, ph, rs):
        craters.append((np.degrees(np.arcsin(z)), np.degrees(p), min(r, 9.0), 0))
    for la, lo, r, bright in craters:
        d = gdist(la, lo)
        s = d / r
        bowl = np.where(s < 1, s * s - 1, 0)
        rim = np.where((s >= 0.8) & (s < 1.6), 0.35 * np.cos((s - 0.8) / 0.8 * np.pi / 2) ** 2, 0)
        height += r * (0.9 * bowl + rim)
        if bright:
            albedo = np.maximum(albedo, np.where(s < 1.3, 1.0, 0))
            c0 = unit(np.radians(la), np.radians(lo))
            north = np.array([0, 1, 0]) - c0[1] * c0; north /= np.linalg.norm(north)
            east = np.cross(north, c0)
            tang = P - (P @ c0)[..., None] * c0
            bear = np.arctan2(tang @ east, tang @ north)
            ray = np.zeros(LAT.shape)
            for b in rng.uniform(-np.pi, np.pi, 18):
                db = np.angle(np.exp(1j * (bear - b)))
                ray = np.maximum(ray, np.exp(-(db * np.radians(d) / np.radians(0.9)) ** 2))
            albedo += 0.22 * ray * np.clip(1 - d / rng.uniform(25, 45), 0, 1) * (d > r)
    albedo = np.clip(albedo, 0, 1)

    hr = np.radians(height) * 0.9
    g_n = -np.gradient(hr, axis=0) / (np.pi / h)
    g_e = (np.roll(hr, -1, 1) - np.roll(hr, 1, 1)) / (4 * np.pi / w) / np.maximum(np.cos(LAT), 0.15)
    return albedo, g_e, g_n


# ---------------------------------------------------------------- renderer
class Renderer:
    def __init__(a, kind, W, H, scale, n_frames):
        a.kind, a.W, a.H, a.n = kind, W, H, n_frames
        a.font_px = max(8, round(12 * H / 1080 * scale))
        font = ImageFont.truetype("C:/Windows/Fonts/consola.ttf", a.font_px)
        asc, desc = font.getmetrics()
        a.cw, a.ch, a.asc = round(font.getlength("M")), asc + desc, asc
        a.atlas = np.zeros((len(CHARS), a.ch, a.cw), np.float32)
        for i, c in enumerate(CHARS):
            im = Image.new("L", (a.cw, a.ch), 0)
            ImageDraw.Draw(im).text((0, 0), c, fill=255, font=font)
            a.atlas[i] = np.asarray(im, np.float32) / 255

        # full-screen character grid, sphere in the middle
        a.cols, a.rows = W // a.cw, H // a.ch
        a.R = {"earth": 0.38, "moon": 0.46}[kind] * H / 2
        jc = np.arange(a.cols) + 0.5 - a.cols / 2
        ic = np.arange(a.rows) + 0.5 - a.rows / 2
        x = np.broadcast_to(jc[None, :] * a.cw / a.R, (a.rows, a.cols))
        y = np.broadcast_to(-ic[:, None] * a.ch / a.R, (a.rows, a.cols))
        r = np.hypot(x, y)
        th = np.arctan2(y, x)
        d = (r - 1) * a.R  # px from the circle
        half = 0.5 * np.hypot(np.cos(th) * a.cw, np.sin(th) * a.ch)
        a.rim = np.abs(d) < half
        a.inn = (r < 1) & ~a.rim
        sector = ((np.degrees(th) % 360 + 22.5) // 45).astype(int) % 8
        a.rim_idx = ids(")/_\\(/-\\")[sector]  # right, top-right, top, top-left, left, ...
        a.rim_nl = None
        a.x, a.y, a.r, a.d, a.half = x, y, r, d, half
        # sphere cells as flat arrays
        a.xs, a.ys = x[a.inn], y[a.inn]
        a.zs = np.sqrt(np.clip(1 - a.xs ** 2 - a.ys ** 2, 0, 1))

        rng = np.random.default_rng({"earth": 11, "moon": 23}[kind])
        if kind == "earth":
            a.land = earth_texture()
            a.view_lat, a.roll, a.lon0 = np.radians(18), np.radians(-20), np.radians(-20)
            a.L = np.array([-0.45, 0.35, 0.82])
            a.clouds = Waves(5, octaves=4, base=3.0, per=7, loop=True)
            a.tex = Waves(9, octaves=3, base=8.0)
        else:
            a.albedo, a.ge, a.gn = moon_textures()
            a.view_lat, a.roll, a.lon0 = np.radians(8), 0.0, 0.0
            a.L = np.array([-0.62, 0.22, 0.75])
        a.L = a.L / np.linalg.norm(a.L)
        rx, ry = x[a.rim], y[a.rim]
        a.rim_nl = np.clip(np.stack([rx, ry, np.zeros_like(rx)], -1) / np.maximum(r[a.rim], 1e-6)[:, None] @ a.L, 0, 1)

        # atmosphere halo (earth only): a sparse ring of dim dots just outside the rim
        a.halo = None
        if kind == "earth":
            ring = (d >= half) & (d < half + 1.15 * np.hypot(np.cos(th) * a.cw, np.sin(th) * a.ch))
            ring &= rng.random(ring.shape) < 0.55
            a.halo = ring
            nl = np.clip(np.cos(th) * a.L[0] + np.sin(th) * a.L[1], 0, 1)
            a.halo_g = 0.10 + 0.22 * nl[ring]

        # star field: static positions, slow twinkle (whole number of cycles per loop)
        sky = r > 1.18
        if a.halo is not None:
            sky &= ~a.halo
        stars = sky & (rng.random(sky.shape) < 0.0065)
        a.star_pos = np.nonzero(stars)
        ns = len(a.star_pos[0])
        a.star_ch = rng.choice(ids(STARS), ns)
        bright = np.isin(a.star_ch, ids("+*"))
        a.star_base = np.where(bright, rng.uniform(0.45, 0.85, ns), rng.uniform(0.18, 0.6, ns))
        a.star_k = np.where(rng.random(ns) < 0.12, rng.integers(8, 20, ns), rng.integers(1, 5, ns))
        a.star_ph = rng.uniform(0, 2 * np.pi, ns)

        # shooting stars: (start time in loop, duration, start cell, direction, length in cells)
        a.meteors = []
        for t0 in ({"earth": [0.62], "moon": [0.27, 0.81]}[kind]):
            ang = rng.uniform(np.radians(200), np.radians(240)) if rng.random() < 0.5 else rng.uniform(np.radians(-60), np.radians(-20))
            start = (rng.uniform(0.08, 0.3) * a.rows, rng.uniform(0.1, 0.9) * a.cols)
            a.meteors.append((t0, 20 / n_frames, start, ang, rng.uniform(22, 34)))  # ~20 frames long

    def to_body(a, v, spin):
        x, y, z = v[..., 0], v[..., 1], v[..., 2]
        cr, sr = np.cos(a.roll), np.sin(a.roll)          # undo axial roll
        x, y = cr * x + sr * y, -sr * x + cr * y
        ct, st = np.cos(a.view_lat), np.sin(a.view_lat)  # undo viewer tilt
        y, z = y * ct + z * st, -y * st + z * ct
        cs, ss = np.cos(spin), np.sin(spin)              # spin about the pole
        x, z = cs * x + ss * z, -ss * x + cs * z
        return np.stack([x, y, z], -1)

    def latlon(a, x, y, spin):
        z = np.sqrt(np.clip(1 - x * x - y * y, 0, 1))
        p = a.to_body(np.stack([x, y, z], -1), spin)
        return np.arcsin(np.clip(p[..., 1], -1, 1)), np.arctan2(p[..., 0], p[..., 2]), p

    def sphere(a, t):
        """char index + gray for every cell inside the disc."""
        spin = a.lon0 - 2 * np.pi * t
        n_view = np.stack([a.xs, a.ys, a.zs], -1)
        lat, lon, p = a.latlon(a.xs, a.ys, spin)
        nl = np.clip(n_view @ a.L, 0, 1)
        if a.kind == "earth":
            cov = 0
            for dx in (-1 / 3, 0, 1 / 3):
                for dy in (-1 / 3, 0, 1 / 3):
                    la, lo, _ = a.latlon(a.xs + dx * a.cw / a.R, a.ys + dy * a.ch / a.R, spin)
                    cov = cov + (sample(a.land, la, lo) > 0.5)
            cov = cov / 9
            shade = 0.45 + 0.55 * nl
            grain = 0.92 + 0.08 * a.tex(p)  # a little surface texture inside continents
            v = np.clip(cov * 1.25, 0, 1) * shade * grain
            n = len(LAND) - 1
            land_i = LAND_IDX[np.clip(np.round(v * n), 1, n).astype(int)]
            limb = np.clip((0.55 - a.zs) / 0.55, 0, 1)
            sea_i = OCEAN_IDX[(limb ** 1.5 * (len(OCEAN) - 0.01)).astype(int)]
            sea_g = np.full(lat.shape, 0.5)
            # sea ice around the north pole, edge wobbles with longitude
            ice_edge = np.radians(73 + 4 * np.sin(3 * lon + 1) + 2 * np.sin(7 * lon))
            ice = lat > ice_edge
            ice_i = ICE_IDX[np.clip(np.round((0.5 + 0.5 * shade) * (len(ICE) - 1) * np.clip((lat - ice_edge) / 0.06, 0.4, 1)), 1, len(ICE) - 1).astype(int)]
            sea_i = np.where(ice, ice_i, sea_i)
            sea_g = np.where(ice, 0.45 + 0.4 * shade, sea_g)
            # cloud bands: tropics + mid-latitude storm tracks, drifting and morphing (loops seamlessly)
            latd = np.degrees(lat)
            belt = np.maximum.reduce([np.exp(-((latd - 6) / 9) ** 2), 0.9 * np.exp(-((latd - 50) / 12) ** 2),
                                      0.9 * np.exp(-((latd + 50) / 12) ** 2)]) + 0.12
            c = a.clouds(p, t) * belt
            cl = np.clip((c - 0.3) / 0.8, 0, 1)
            cloudy = (cl > 0) & ~ice
            cloud_i = CLOUD_IDX[np.clip(np.ceil(cl * (len(CLOUD) - 1)), 1, len(CLOUD) - 1).astype(int)]
            sea_i = np.where(cloudy, cloud_i, sea_i)
            sea_g = np.where(cloudy, 0.3 + 0.35 * shade * (0.5 + 0.5 * cl), sea_g)
            land = cov > 0.15
            return np.where(land, land_i, sea_i), np.where(land, 0.55 + 0.45 * shade, sea_g)
        alb = sample(a.albedo, lat, lon)
        ge, gn = sample(a.ge, lat, lon), sample(a.gn, lat, lon)
        Lb = a.to_body(a.L, spin)
        east = np.stack([np.cos(lon), 0 * lon, -np.sin(lon)], -1)
        north = np.stack([-np.sin(lat) * np.sin(lon), np.cos(lat), -np.sin(lat) * np.cos(lon)], -1)
        nb = p - 0.6 * (ge[..., None] * east + gn[..., None] * north)
        nb /= np.linalg.norm(nb, axis=-1, keepdims=True)
        diff = np.clip(nb @ Lb, 0, 1) * np.clip(p @ Lb * 6 + 0.6, 0, 1)  # bumps + soft terminator
        b = np.clip(alb * diff * 1.1 + 0.012 * alb, 0, 1)                 # + faint earthshine
        return MOON_IDX[(b * (len(MOON) - 0.01)).astype(int)], 0.4 + 0.6 * b

    def box(a):
        """Cell bounding box (c0, r0, c1, r1 exclusive) of the sphere + rim + halo: the fast-updating area."""
        rr, cc = np.nonzero(a.r <= 1.3)
        return int(cc.min()), int(rr.min()), int(cc.max()) + 1, int(rr.max()) + 1

    def meteor_active(a, k):
        t = (k % a.n) / a.n
        return any(0 <= (t - t0) / dur < 1 for t0, dur, *_ in a.meteors)

    def frame(a, k):
        """Returns (char index grid, gray-level grid 0..15) for frame k of n."""
        t = k / a.n
        C = np.zeros((a.rows, a.cols), np.uint8)
        G = np.zeros((a.rows, a.cols))
        # stars
        tw = a.star_base * (0.6 + 0.4 * np.sin(2 * np.pi * a.star_k * t + a.star_ph))
        C[a.star_pos] = a.star_ch
        G[a.star_pos] = tw
        # shooting stars
        for t0, dur, (r0, c0), ang, length in a.meteors:
            s = (t - t0) / dur
            if 0 <= s < 1:
                env = np.sin(np.pi * s) ** 0.6
                dxp, dyp = np.cos(ang), -np.sin(ang)  # pixel direction, screen y points down
                step = 0.8 * a.cw                      # px per trail step
                head = s * length * 1.5
                chr_ = "\\" if dxp * dyp > 0.25 else "/" if dxp * dyp < -0.25 else "-"
                for i in range(12, -1, -1):  # tail first so the head wins shared cells
                    rr = int(round(r0 + dyp * (head - i) * step / a.ch))
                    cc = int(round(c0 + dxp * (head - i) * step / a.cw))
                    if 0 <= rr < a.rows and 0 <= cc < a.cols and a.r[rr, cc] > 1.15 and head - i >= 0:
                        C[rr, cc] = CI["*" if i == 0 else chr_ if i < 6 else "."]
                        G[rr, cc] = env * (1 - i / 13)
        if a.halo is not None:
            C[a.halo] = CI["."]
            G[a.halo] = a.halo_g
        ci, g = a.sphere(t)
        C[a.inn] = ci; G[a.inn] = g
        C[a.rim] = a.rim_idx[a.rim]
        G[a.rim] = 0.35 + 0.65 * a.rim_nl
        Gq = np.clip(np.round(G * (GRAY_LEVELS - 1)), 0, GRAY_LEVELS - 1).astype(np.uint8)
        Gq[C == 0] = 0
        C[Gq == 0] = 0
        return C, Gq

    def image(a, C, G):
        tiles = a.atlas[C] * (G.astype(np.float32) / (GRAY_LEVELS - 1))[..., None, None]
        img = tiles.transpose(0, 2, 1, 3).reshape(a.rows * a.ch, a.cols * a.cw)
        out = np.zeros((a.H, a.W), np.uint8)
        oy, ox = (a.H - img.shape[0]) // 2, (a.W - img.shape[1]) // 2
        out[oy:oy + img.shape[0], ox:ox + img.shape[1]] = np.clip(img * 255, 0, 255).astype(np.uint8)
        return out


def write_asciiloop(path, r, fps, frames):
    """Header + raw-deflate body: frame 0 (chars, grays), then n deltas (frame k -> k+1, wrapping).
    Each delta: u16 count (bit 15 set = a shooting star is moving, so redraw the sky at full rate),
    then count x (u16 cell index, u8 char, u8 gray)."""
    n = len(frames)
    cells = r.rows * r.cols
    assert cells < 65536
    body = bytearray()
    body += frames[0][0].tobytes() + frames[0][1].tobytes()
    for k in range(n):
        (c0, g0), (c1, g1) = frames[k], frames[(k + 1) % n]
        ch = np.nonzero((c0 != c1).ravel() | (g0 != g1).ravel())[0]
        assert len(ch) < 0x8000
        urgent = r.meteor_active(k) or r.meteor_active(k + 1)
        body += struct.pack("<H", len(ch) | (0x8000 if urgent else 0))
        rec = np.zeros(len(ch), dtype=[("i", "<u2"), ("c", "u1"), ("g", "u1")])
        rec["i"], rec["c"], rec["g"] = ch, c1.ravel()[ch], g1.ravel()[ch]
        body += rec.tobytes()
    comp = zlib.compressobj(9, zlib.DEFLATED, -15)
    data = comp.compress(bytes(body)) + comp.flush()
    chars = "".join(CHARS)
    # u16 x15: version, cols, rows, cell w, cell h, font px, fps, design W, design H, #chars, baseline px,
    #          sphere box c0, r0, c1, r1 (cells)
    hdr = b"ASCL" + struct.pack("<15H", 3, r.cols, r.rows, r.cw, r.ch, r.font_px, fps, r.W, r.H, len(chars), r.asc,
                                *r.box())
    hdr += struct.pack("<I", n) + chars.encode("utf-16-le")
    with open(path, "wb") as f:
        f.write(hdr + data)
    return os.path.getsize(path)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("kind", choices=["earth", "moon"])
    ap.add_argument("--w", type=int, default=1920)
    ap.add_argument("--h", type=int, default=1080)
    ap.add_argument("--fps", type=int, default=15)
    ap.add_argument("--period", type=float, default=None, help="seconds per rotation")
    ap.add_argument("--scale", type=float, default=1.0, help="character size multiplier")
    ap.add_argument("--preview", type=float, nargs="?", const=0.0, default=None,
                    help="write one PNG at this point in the loop (0..1) instead")
    ap.add_argument("--no-mp4", action="store_true")
    o = ap.parse_args()
    period = o.period or {"earth": 40, "moon": 60}[o.kind]
    n = int(round(period * o.fps))
    r = Renderer(o.kind, o.w, o.h, o.scale, n)
    base = f"{o.kind}_{o.w}x{o.h}"
    if o.preview is not None:
        Image.fromarray(r.image(*r.frame(int(o.preview * n)))).save(f"{o.kind}_preview.png")
        print("wrote", f"{o.kind}_preview.png")
        return
    frames = []
    for k in range(n):
        frames.append(r.frame(k))
        if k % 150 == 0:
            print(f"{o.kind}: frame {k}/{n}", flush=True)
    size = write_asciiloop(base + ".asciiloop", r, o.fps, frames)
    print("wrote", base + ".asciiloop", size // 1024, "KB")
    if o.no_mp4:
        return
    import imageio_ffmpeg
    cmd = [imageio_ffmpeg.get_ffmpeg_exe(), "-y", "-loglevel", "error",
           "-f", "rawvideo", "-pix_fmt", "gray", "-s", f"{o.w}x{o.h}", "-r", str(o.fps), "-i", "-",
           "-c:v", "libx264", "-preset", "slow", "-crf", "18", "-tune", "animation",
           "-pix_fmt", "yuv420p", "-movflags", "+faststart", base + ".mp4"]
    ff = subprocess.Popen(cmd, stdin=subprocess.PIPE)
    for C, G in frames:
        ff.stdin.write(r.image(C, G).tobytes())
    ff.stdin.close(); ff.wait()
    print("wrote", base + ".mp4", os.path.getsize(base + ".mp4") // 1024, "KB")


if __name__ == "__main__":
    main()
