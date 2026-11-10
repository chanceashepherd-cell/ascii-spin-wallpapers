"""Render spinning ASCII-art planets (and the Sun, Moon and Pluto) as live wallpapers.

Outputs, for a given screen size:
  <body>_<W>x<H>.asciiloop   compact delta-encoded frames for the native player (AsciiWallpaper.exe)
  <body>_<W>x<H>.mp4         the same animation as a seamless looping video (optional)
Usage:
  python ascii_spin.py earth --w 1920 --h 1080
  python ascii_spin.py saturn --preview 0.3        # single PNG
  python ascii_spin.py all --w 2560 --h 1600 --no-mp4 --out player
Bodies: sun mercury venus earth moon mars jupiter saturn uranus neptune pluto
"""
import argparse, os, struct, subprocess, sys, zlib
import numpy as np
from PIL import Image, ImageDraw, ImageFont

LAND = " .:-+osyhdN@"      # coastline -> solid continent
ICE = " .:-=="             # polar sea ice
OCEAN = "  ..``"           # empty sea, a few specks toward the limb
CLOUD = " .-~~"            # drifting cloud bands over the sea
ROCK = " .,:-=+*oa#%@"     # general dark -> bright ramp (moons, rocky planets, gas giants, rings)
SUN = " .:-=+*o#%@"        # the photosphere
CORONA = " .'`:-~"         # glow and prominences around the Sun
STARS = ".'.+*.'"
RIM = "()/\\_-|"
CHARS = sorted(set(LAND + ICE + OCEAN + CLOUD + ROCK + SUN + CORONA + STARS + RIM))  # ' ' sorts first -> 0
CI = {c: i for i, c in enumerate(CHARS)}
ids = lambda s: np.array([CI[c] for c in s])
LAND_IDX, ICE_IDX, OCEAN_IDX, CLOUD_IDX, ROCK_IDX, SUN_IDX, CORONA_IDX = map(ids, (LAND, ICE, OCEAN, CLOUD, ROCK, SUN, CORONA))
GRAY_LEVELS = 16

# size = disc diameter as a fraction of screen height; tilt = viewer latitude; roll = axis tilt on screen
BODIES = {
    "sun":     dict(size=0.50, tilt=7,  roll=-7,  period=90, tint=(255, 196, 96),  rim=False, seed=31),
    "mercury": dict(size=0.34, tilt=5,  roll=0,   period=60, tint=(205, 195, 185), seed=37),
    "venus":   dict(size=0.40, tilt=6,  roll=-3,  period=80, tint=(245, 225, 175), retro=True, halo=True, seed=41),
    "earth":   dict(size=0.38, tilt=18, roll=-20, period=40, tint=(255, 255, 255), halo=True, lon0=-20, seed=11),
    "moon":    dict(size=0.46, tilt=8,  roll=0,   period=60, tint=(255, 255, 255), seed=23),
    "mars":    dict(size=0.40, tilt=20, roll=-25, period=45, tint=(255, 150, 100), seed=43),
    "jupiter": dict(size=0.52, tilt=4,  roll=-3,  period=30, tint=(240, 205, 165), seed=47),
    "saturn":  dict(size=0.34, tilt=22, roll=-12, period=35, tint=(240, 215, 160), rings="saturn", seed=53),
    "uranus":  dict(size=0.34, tilt=45, roll=-80, period=50, tint=(160, 235, 240), rings="uranus", seed=59),
    "neptune": dict(size=0.42, tilt=10, roll=-28, period=40, tint=(120, 160, 255), halo=True, seed=61),
    "pluto":   dict(size=0.34, tilt=15, roll=-55, period=60, tint=(235, 210, 185), retro=True, seed=67),
}
SIDE_LIGHT = (-0.62, 0.22, 0.75)  # sunlight from the front-left: a gibbous phase with a soft terminator


# ---------------------------------------------------------------- helpers
def unit(lat, lon):
    cl = np.cos(lat)
    return np.stack([cl * np.sin(lon), np.sin(lat), cl * np.cos(lon)], -1)


class Waves:
    """Seamless noise on the sphere (sum of random plane waves). With `loop`, every wave also
    drifts a whole number of wavelengths per animation loop, so the field morphs but repeats."""

    def __init__(self, seed, octaves=5, base=2.0, per=6, loop=False, stretch=(1, 1, 1)):
        rng = np.random.default_rng(seed)
        K, A, PH, M = [], [], [], []
        amp, f = 1.0, base
        for _ in range(octaves):
            for _ in range(per):
                k = rng.normal(size=3)
                K.append(k * f / np.linalg.norm(k) * np.array(stretch)); A.append(amp)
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


def smoothbox(x, lo, hi, soft):
    """~1 inside [lo, hi], ~0 outside, with soft edges."""
    return np.clip((x - lo) / soft + 0.5, 0, 1) * np.clip((hi - x) / soft + 0.5, 0, 1)


def angdiff(a, b):
    return np.angle(np.exp(1j * (a - b)))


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


def rocky_textures(seed, maria=(), named=(), n_craters=260, base=0.84, mare_alb=0.33, crater_max=9.0,
                   crater_depth=0.9, extra=None):
    """Albedo + height-gradient maps for a cratered body.
    maria: (lat, lon, radius) dark plains; named: (lat, lon, radius, rayed) craters placed first."""
    h, w = 360, 720  # 0.5 deg
    lat = np.radians(np.linspace(90, -90, h * 2 + 1)[1::2])
    lon = np.radians(np.linspace(0, 360, w * 2 + 1)[1::2])
    LON, LAT = np.meshgrid(lon, lat)
    P = unit(LAT, LON)

    def gdist(lat0, lon0):
        c = unit(np.radians(lat0), np.radians(lon0))
        return np.degrees(np.arccos(np.clip(P @ c, -1, 1)))

    warp = Waves(seed, octaves=4, base=4.0)(P) * 3.0
    mare = np.zeros(LAT.shape)
    for la, lo, r in maria:
        mare = np.maximum(mare, np.clip((r + warp - gdist(la, lo)) / 2.5, 0, 1))
    albedo = base + 0.07 * Waves(seed + 1, octaves=6, base=3.0)(P)
    albedo = albedo * (1 - mare) + (mare_alb + 0.05 * Waves(seed + 2, base=6.0)(P)) * mare

    rng = np.random.default_rng(seed)
    height = np.zeros(LAT.shape)
    craters = [(la, lo, r, b) for la, lo, r, b in named]
    zs = rng.uniform(-1, 1, n_craters); ph = rng.uniform(0, 2 * np.pi, n_craters)
    rs = 0.8 * (1 - rng.uniform(0, 0.985, n_craters)) ** -0.55  # power-law sizes
    for z, p, r in zip(zs, ph, rs):
        craters.append((np.degrees(np.arcsin(z)), np.degrees(p), min(r, crater_max), 0))
    for la, lo, r, bright in craters:
        d = gdist(la, lo)
        s = d / r
        bowl = np.where(s < 1, s * s - 1, 0)
        rim = np.where((s >= 0.8) & (s < 1.6), 0.35 * np.cos((s - 0.8) / 0.8 * np.pi / 2) ** 2, 0)
        height += r * crater_depth * (bowl + rim / 0.9)
        if bright:  # fresh crater: bright floor + rays along random bearings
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
    if extra is not None:
        albedo, height = extra(gdist, LAT, LON, P, albedo, height)
    albedo = np.clip(albedo, 0, 1)

    hr = np.radians(height) * 0.9
    g_n = -np.gradient(hr, axis=0) / (np.pi / h)
    g_e = (np.roll(hr, -1, 1) - np.roll(hr, 1, 1)) / (4 * np.pi / w) / np.maximum(np.cos(LAT), 0.15)
    return albedo, g_e, g_n


def moon_surface():
    maria = [(20, -55, 17), (5, -50, 14), (32, -45, 11), (-2, -40, 10), (40, -58, 9),
             (33, -16, 14), (28, 17, 9), (8, 31, 10), (17, 59, 7), (-6, 52, 8),
             (-15, 35, 5), (-21, -17, 10), (-24, -39, 5), (-10, -23, 6), (7, -30, 7),
             (13, 4, 4), (56, -35, 5), (57, -12, 6), (56, 10, 6), (55, 32, 5),
             (27, 147, 4), (-20, 128, 4), (-35, -95, 6)]
    named = [(-43, -11, 3.0, 1), (10, -20, 3.0, 1), (8, -38, 1.2, 1), (24, -47, 1.3, 1),  # Tycho, Copernicus, Kepler, Aristarchus
             (-9, -1, 4, 0), (-58, -14, 5, 0), (-13, -3, 3, 0)]

    def spa(gdist, LAT, LON, P, alb, hgt):  # South Pole-Aitken basin, slightly darker
        return alb - 0.06 * np.clip((40 - gdist(-53, 169)) / 40, 0, 1), hgt
    return rocky_textures(7, maria, named, extra=spa)


def mercury_surface():
    plains = [(65, -30, 20), (70, 60, 14), (30, 170, 13)]  # northern smooth plains, Caloris interior
    named = [(58, 17, 1.6, 1), (-34, 12, 2.0, 1), (-11, -31, 1.2, 1), (-60, -150, 1.4, 1),  # Hokusai, Debussy, Kuiper...
             (30, 170, 14, 0), (-36, -60, 7, 0)]  # Caloris basin rim, Rembrandt
    return rocky_textures(37, plains, named, n_craters=420, base=0.72, mare_alb=0.58, crater_max=8.0)


def mars_surface():
    dark = [(10, 70, 10), (18, 66, 7), (-3, 0, 8), (-8, 25, 10), (-25, -40, 14), (45, -30, 11),
            (-22, 145, 12), (-15, 110, 10), (-30, -150, 12), (45, 110, 10), (-12, -50, 6), (-40, 20, 9)]

    def features(gdist, LAT, LON, P, alb, hgt):
        latd = np.degrees(LAT)
        edge = 3 * Waves(5, octaves=3, base=6.0)(P)
        caps = np.clip((latd - (79 + edge)) / 2, 0, 1) + np.clip((-(latd) - (83 + edge)) / 2, 0, 1)
        for la, lo, r, a in [(-42, 70, 12, 0.86), (-50, -42, 8, 0.8)]:  # Hellas, Argyre: bright basins
            m = np.clip((r - gdist(la, lo)) / 3, 0, 1)
            alb = alb * (1 - m) + a * m
            hgt -= 2.0 * m * r / 10
        for lo in np.linspace(-95, -42, 12):  # Valles Marineris: a dark canyon
            m = np.clip((2.2 - gdist(-9 + 3 * np.sin(np.radians(lo * 4)), lo)) / 1.0, 0, 1)
            alb = alb * (1 - 0.6 * m); hgt -= 3.0 * m
        for la, lo, r, hh in [(18, -134, 8, 6), (12, -104, 3.5, 3), (1, -113, 3.5, 3), (-9, -121, 4, 3)]:
            s = gdist(la, lo) / r  # Olympus Mons + the Tharsis volcanoes
            hgt += hh * np.clip(1 - s, 0, 1) ** 1.5 - hh * 0.5 * np.exp(-(s / 0.12) ** 2)
        alb = alb * (1 - caps) + caps
        return alb, hgt
    return rocky_textures(43, dark, n_craters=160, base=0.66, mare_alb=0.36, crater_max=7.0,
                          crater_depth=0.6, extra=features)


def pluto_surface():
    dark = [(-5, 95, 14), (-12, 120, 16), (-15, 145, 13), (-8, 70, 10), (-10, 40, 8)]  # Cthulhu Macula

    def heart(gdist, LAT, LON, P, alb, hgt):
        for la, lo, r, a, flat in [(25, 175, 14, 0.98, 1), (8, 200, 15, 0.88, 0)]:  # Tombaugh Regio lobes
            m = np.clip((r - gdist(la, lo)) / 2.5, 0, 1)
            alb = alb * (1 - m) + a * m
            if flat:
                hgt = hgt * (1 - m)  # Sputnik Planitia: a smooth nitrogen-ice plain, no craters
        polar = np.clip((np.degrees(LAT) - 55) / 15, 0, 1) * 0.15
        return alb + polar, hgt
    return rocky_textures(67, dark, n_craters=70, base=0.62, mare_alb=0.22, crater_max=6.0,
                          crater_depth=0.7, extra=heart)


# gas giants: latitude bands (lat_lo, lat_hi, brightness) + spots (lat, lon, half-height, half-width deg, brightness)
GAS = {
    "jupiter": dict(base=0.74, turb=2.2, streak=0.07, bands=[
        (-7, 7, 0.95), (7, 18, 0.42), (18, 24, 0.88), (24, 31, 0.55), (31, 36, 0.82), (36, 42, 0.6),
        (42, 90, 0.58), (-20, -7, 0.4), (-28, -20, 0.88), (-34, -28, 0.55), (-40, -34, 0.8), (-90, -42, 0.56)],
        spots=[(-22.5, 60, 6.0, 11, 0.6, 0.95), (-33, 140, 2.2, 3.5, 0.97, 0), (-33, 175, 2.0, 3.0, 0.97, 0),
               (-39, 230, 1.8, 3.0, 0.95, 0), (16, 250, 1.6, 4.0, 0.3, 0)]),
    "saturn": dict(base=0.78, turb=1.8, streak=0.09, hexagon=True, bands=[
        (-10, 10, 0.9), (10, 22, 0.68), (22, 35, 0.84), (35, 48, 0.7), (60, 90, 0.6),
        (-22, -10, 0.7), (-35, -22, 0.84), (-48, -35, 0.72), (-90, -60, 0.62)],
        spots=[(42, 120, 2.2, 6, 0.97, 0), (-30, 220, 1.6, 3.5, 0.95, 0), (50, 300, 1.4, 3.5, 0.95, 0),
               (28, 30, 1.2, 8, 0.45, 0), (-40, 330, 1.3, 3, 0.5, 0)]),
    "uranus": dict(base=0.74, turb=1.4, streak=0.07, bands=[
        (-90, -40, 0.86), (-25, -15, 0.78), (15, 25, 0.77), (55, 65, 0.82)],
        spots=[(30, 40, 2.2, 5, 0.95, 0), (-20, 200, 1.8, 4, 0.94, 0), (40, 250, 1.6, 4, 0.92, 0),
               (5, 120, 1.5, 6, 0.55, 0)]),
    "neptune": dict(base=0.62, turb=1.2, streak=0.05, bands=[
        (-10, 10, 0.58), (-30, -20, 0.72), (20, 30, 0.7), (55, 70, 0.52), (-72, -58, 0.78)],
        spots=[(-20, 30, 5, 10, 0.22, 0), (-25.5, 30, 1.4, 7, 0.97, 0), (-42, 150, 1.6, 4, 0.95, 0),
               (-55, 260, 2.5, 3, 0.3, 0.9)]),
    "venus": dict(base=0.84, turb=5.0, streak=0.1, bands=[(60, 90, 0.92), (-90, -60, 0.92)],
                  spots=[(-5, 200, 4, 14, 0.62, 0), (12, 300, 3, 10, 0.66, 0)]),
}

SUNSPOTS = [(15, 40, 1.6, 3.6), (18, 48, 1.0, 2.4), (-12, 160, 2.2, 4.6), (-14, 170, 1.2, 2.6),
            (22, 250, 1.7, 3.4), (-20, 300, 1.0, 2.2), (9, 320, 1.3, 2.8)]  # lat, lon, umbra r, penumbra r (deg)

RINGS = {  # (inner, outer, density) in planet radii
    "saturn": [(1.24, 1.53, 0.22), (1.53, 1.95, 0.92), (1.95, 2.03, 0.06), (2.03, 2.21, 0.62),
               (2.21, 2.225, 0.05), (2.225, 2.27, 0.55)],
    "uranus": [(1.64, 1.655, 0.6), (1.70, 1.712, 0.6), (1.75, 1.762, 0.6), (1.84, 1.855, 0.7),
               (1.96, 2.0, 0.95)],
}


def ring_density(rr, kind):
    d = np.zeros_like(rr)
    for lo, hi, v in RINGS[kind]:
        d = np.where((rr >= lo) & (rr < hi), v, d)
    if kind == "saturn":
        d *= 1 + 0.08 * np.sin(rr * 70)  # ringlets
    return d


# ---------------------------------------------------------------- renderer
class Renderer:
    def __init__(a, kind, W, H, scale, n_frames):
        spec = BODIES[kind]
        a.kind, a.spec, a.W, a.H, a.n = kind, spec, W, H, n_frames
        a.font_px = max(8, round(12 * H / 1080 * scale))
        font = ImageFont.truetype("C:/Windows/Fonts/consola.ttf", a.font_px)
        asc, desc = font.getmetrics()
        a.cw, a.ch, a.asc = round(font.getlength("M")), asc + desc, asc
        a.atlas = np.zeros((len(CHARS), a.ch, a.cw), np.float32)
        for i, c in enumerate(CHARS):
            im = Image.new("L", (a.cw, a.ch), 0)
            ImageDraw.Draw(im).text((0, 0), c, fill=255, font=font)
            a.atlas[i] = np.asarray(im, np.float32) / 255

        # full-screen character grid, body in the middle
        a.cols, a.rows = W // a.cw, H // a.ch
        a.R = spec["size"] * H / 2
        jc = np.arange(a.cols) + 0.5 - a.cols / 2
        ic = np.arange(a.rows) + 0.5 - a.rows / 2
        x = np.broadcast_to(jc[None, :] * a.cw / a.R, (a.rows, a.cols))
        y = np.broadcast_to(-ic[:, None] * a.ch / a.R, (a.rows, a.cols))
        r = np.hypot(x, y)
        th = np.arctan2(y, x)
        d = (r - 1) * a.R  # px from the circle
        half = 0.5 * np.hypot(np.cos(th) * a.cw, np.sin(th) * a.ch)
        a.rim = np.abs(d) < half
        if not spec.get("rim", True):
            a.rim[:] = False
        a.inn = (r < 1) & ~a.rim
        sector = ((np.degrees(th) % 360 + 22.5) // 45).astype(int) % 8
        a.rim_idx = ids(")/_\\(/-\\")[sector]  # right, top-right, top, top-left, left, ...
        a.x, a.y, a.r, a.th = x, y, r, th
        a.xs, a.ys = x[a.inn], y[a.inn]
        a.zs = np.sqrt(np.clip(1 - a.xs ** 2 - a.ys ** 2, 0, 1))

        a.view_lat, a.roll = np.radians(spec["tilt"]), np.radians(spec["roll"])
        a.lon0 = np.radians(spec.get("lon0", 0))
        a.dir = 1 if spec.get("retro") else -1  # prograde: surface moves left -> right
        L = np.array([-0.45, 0.35, 0.82]) if kind == "earth" else np.array(SIDE_LIGHT)
        a.L = L / np.linalg.norm(L)
        rng = np.random.default_rng(spec["seed"])
        seed = spec["seed"]

        if kind == "earth":
            a.land = earth_texture()
            a.clouds = Waves(5, octaves=4, base=3.0, per=7, loop=True)
            a.tex = Waves(9, octaves=3, base=8.0)
        elif kind in ("moon", "mercury", "mars", "pluto"):
            a.albedo, a.ge, a.gn = {"moon": moon_surface, "mercury": mercury_surface,
                                    "mars": mars_surface, "pluto": pluto_surface}[kind]()
        elif kind in GAS:
            g = GAS[kind]
            a.gas = g
            a.turb = Waves(seed, octaves=4, base=3.0, per=6, loop=True)
            a.streaks = Waves(seed + 1, octaves=3, base=5.0, per=6, loop=True, stretch=(0.35, 3.0, 0.35))
            if kind == "venus":
                a.swirl = Waves(seed + 2, octaves=3, base=2.5, per=6, loop=True)
        elif kind == "sun":
            a.gran = Waves(seed, octaves=2, base=28.0, per=8, loop=True)
            a.flick = Waves(seed + 1, octaves=2, base=3.0, per=5, loop=True)

        # body axis in view space (for rings): body = M @ view, so view-space pole = M[1, :]
        M = np.stack([a.to_body(e, 0.0) for e in np.eye(3)], 1)
        a.pole = M[1, :]
        rx, ry = x[a.rim], y[a.rim]
        a.rim_nl = np.clip(np.stack([rx, ry, np.zeros_like(rx)], -1) / np.maximum(r[a.rim], 1e-6)[:, None] @ a.L, 0, 1)

        footprint = r <= 1.3
        # ---- rings: static in view space (axisymmetric texture, fixed sunlight), so precompute everything
        a.ring_back = a.ring_front = None
        a.ring_shadow = np.ones(a.xs.shape)
        if spec.get("rings"):
            kindr = spec["rings"]
            n = a.pole
            cov = np.zeros(r.shape); lit = np.zeros(r.shape); front_w = np.zeros(r.shape)
            S = 4
            for sx in (np.arange(S) + 0.5) / S - 0.5:
                for sy in (np.arange(S) + 0.5) / S - 0.5:
                    px = x + sx * a.cw / a.R; py = y + sy * a.ch / a.R
                    zr = -(n[0] * px + n[1] * py) / n[2]
                    rr = np.sqrt(px ** 2 + py ** 2 + zr ** 2)
                    dens = ring_density(rr, kindr)
                    on_disk = px ** 2 + py ** 2 < 1
                    zs = np.sqrt(np.clip(1 - px ** 2 - py ** 2, 0, 1))
                    visible = ~on_disk | (zr > zs)
                    P = np.stack([px, py, zr], -1)
                    pl = P @ a.L
                    shadowed = (pl < 0) & (np.linalg.norm(P - pl[..., None] * a.L, axis=-1) < 1)
                    cov += dens * visible
                    lit += dens * visible * np.where(shadowed, 0.12, 1.0)
                    front_w += dens * visible * on_disk
            cov /= S * S; lit /= S * S; front_w /= S * S
            b = np.clip(lit * (0.75 + 0.25 * abs(n @ a.L)) * 1.05, 0, 1)
            disk = a.inn | a.rim
            a.ring_back = (~disk) & (b > 0.05)
            a.ring_front = disk & (front_w > 0.2)
            a.ring_b = b
            footprint |= cov > 0
            # ring shadow falling on the planet
            s = np.stack([a.xs, a.ys, a.zs], -1)
            tt = -(s @ n) / (n @ a.L)
            q = s + tt[:, None] * a.L
            a.ring_shadow = np.where(tt > 0, 1 - 0.7 * ring_density(np.linalg.norm(q, axis=-1), kindr), 1.0)

        # ---- glow outside the disc: earth-like atmosphere halo, or the Sun's corona
        a.halo = None
        if spec.get("halo"):
            ring = (d >= half) & (d < half + 1.15 * np.hypot(np.cos(th) * a.cw, np.sin(th) * a.ch))
            ring &= rng.random(ring.shape) < 0.55
            if a.ring_back is not None:
                ring &= ~a.ring_back
            a.halo = ring
            nl = np.clip(np.cos(th) * a.L[0] + np.sin(th) * a.L[1], 0, 1)
            a.halo_g = 0.10 + 0.22 * nl[ring]
        a.corona = None
        if kind == "sun":
            out = (r >= 1) & (r < 1.75)
            a.corona = out
            thc, h = th[out], r[out] - 1
            streamer = sum(np.exp(-(angdiff(thc, t0) / w) ** 2) * k for t0, w, k in
                           [(0.3, 0.22, 1.0), (1.9, 0.3, 0.8), (3.4, 0.25, 0.9), (4.6, 0.35, 0.7), (5.6, 0.18, 0.6)])
            a.cor_base = np.exp(-h / (0.09 + 0.22 * streamer)) * (0.6 + 0.4 * streamer)
            a.cor_th = thc
            # prominences: little arcs standing on the limb
            prom = np.zeros(h.shape)
            for tp, wp, hp in [(0.9, 0.07, 0.12), (2.6, 0.05, 0.08), (4.1, 0.09, 0.14), (5.3, 0.04, 0.07)]:
                u = angdiff(thc, tp) / wp
                arc = hp * np.sqrt(np.clip(1 - u ** 2, 0, 1))
                prom = np.maximum(prom, (np.abs(u) < 1) * np.exp(-((h - arc) / 0.018) ** 2))
            a.prom = prom
            footprint |= r < 1.75

        # ---- star field: static positions, slow twinkle (whole number of cycles per loop)
        a.sky = (r > 1.18) & ~footprint
        if a.halo is not None:
            a.sky &= ~a.halo
        a.footprint = footprint
        stars = a.sky & (rng.random(r.shape) < 0.0065)
        a.star_pos = np.nonzero(stars)
        ns = len(a.star_pos[0])
        a.star_ch = rng.choice(ids(STARS), ns)
        bright = np.isin(a.star_ch, ids("+*"))
        a.star_base = np.where(bright, rng.uniform(0.45, 0.85, ns), rng.uniform(0.18, 0.6, ns))
        a.star_k = np.where(rng.random(ns) < 0.12, rng.integers(8, 20, ns), rng.integers(1, 5, ns))
        a.star_ph = rng.uniform(0, 2 * np.pi, ns)

        # ---- shooting stars: (start time in loop, duration, start cell, direction, length in cells)
        a.meteors = []
        n_met = max(1, round(spec["period"] / 35))
        for j in range(n_met):
            t0 = (j + rng.uniform(0.15, 0.85)) / n_met
            ang = rng.uniform(np.radians(200), np.radians(240)) if rng.random() < 0.5 else rng.uniform(np.radians(-60), np.radians(-20))
            start = (rng.uniform(0.06, 0.28) * a.rows, rng.uniform(0.1, 0.9) * a.cols)
            a.meteors.append((t0, 20 / n_frames, start, ang, rng.uniform(22, 34)))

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

    def lit(a, p, Lb):
        """Lambert sunlight with a soft terminator."""
        return np.clip(p @ Lb, 0, 1) * np.clip(p @ Lb * 6 + 0.6, 0, 1)

    def sphere(a, t):
        """char index + gray for every cell inside the disc."""
        spin = a.lon0 + a.dir * 2 * np.pi * t
        n_view = np.stack([a.xs, a.ys, a.zs], -1)
        lat, lon, p = a.latlon(a.xs, a.ys, spin)
        nl = np.clip(n_view @ a.L, 0, 1)
        k = a.kind
        if k == "earth":
            return a.earth(t, spin, lat, lon, p, nl)
        if k == "sun":
            mu = a.zs
            I = 0.58 + 0.42 * mu ** 0.5                           # limb darkening (edge stays crisp)
            I = I * (1 + 0.07 * a.gran(p, t))                     # boiling granulation
            for la, lo, ru, rp in SUNSPOTS:
                dd = np.degrees(np.arccos(np.clip(p @ unit(np.radians(la), np.radians(lo)), -1, 1)))
                I = np.where(dd < ru, I * 0.22, np.where(dd < rp, I * 0.6, I))
            I = np.clip(I, 0, 1)
            return SUN_IDX[np.clip((I * (len(SUN) - 0.01)).astype(int), 1, len(SUN) - 1)], 0.45 + 0.55 * I
        Lb = a.to_body(a.L, spin)
        if k in GAS:
            g = a.gas
            latd = np.degrees(lat) + g["turb"] * a.turb(p, t)
            v = np.full(lat.shape, g["base"])
            for lo_, hi_, val in g["bands"]:
                m = smoothbox(latd, lo_, hi_, 2.5)
                v = v * (1 - m) + val * m
            v += g["streak"] * a.streaks(p, t)
            if k == "venus":  # dark, swirling Y-shaped cloud features
                yband = np.exp(-((np.degrees(lat) - 22 * np.cos(lon)) / 10) ** 2) + np.exp(-((np.degrees(lat) + 22 * np.cos(lon)) / 10) ** 2)
                v -= 0.16 * yband * (0.6 + 0.4 * np.cos(lon)) + 0.05 * a.swirl(p, t)
            for la, lo_, hh, ww, val, collar in g["spots"]:
                dlat = (np.degrees(lat) - la) / hh
                dlon = np.degrees(angdiff(lon, np.radians(lo_))) / ww
                q = np.sqrt(dlat ** 2 + dlon ** 2)
                m = np.clip((1.15 - q) / 0.3, 0, 1)
                v = v * (1 - m) + val * m
                if collar:  # bright ring around the Great Red Spot
                    v = np.where((q > 1.0) & (q < 1.35), np.maximum(v, collar), v)
            if g.get("hexagon"):  # Saturn's north-polar hexagon
                colat = 90 - np.degrees(lat)
                ang = (np.degrees(lon) % 60) - 30
                rh = 12 / np.cos(np.radians(ang))
                v = np.where((np.abs(colat - rh) < 1.3) & (colat < 16), v * 0.55, v)
            shade = a.lit(p, Lb) * a.ring_shadow
            b = np.clip(v * shade * 1.12 + 0.01 * v, 0, 1)
            return ROCK_IDX[(b * (len(ROCK) - 0.01)).astype(int)], 0.4 + 0.6 * b
        # rocky bodies: albedo + bump-mapped craters
        alb = sample(a.albedo, lat, lon)
        ge, gn = sample(a.ge, lat, lon), sample(a.gn, lat, lon)
        east = np.stack([np.cos(lon), 0 * lon, -np.sin(lon)], -1)
        north = np.stack([-np.sin(lat) * np.sin(lon), np.cos(lat), -np.sin(lat) * np.cos(lon)], -1)
        nb = p - 0.6 * (ge[..., None] * east + gn[..., None] * north)
        nb /= np.linalg.norm(nb, axis=-1, keepdims=True)
        diff = np.clip(nb @ Lb, 0, 1) * np.clip(p @ Lb * 6 + 0.6, 0, 1)
        b = np.clip(alb * diff * 1.1 + 0.012 * alb, 0, 1)  # + faint earthshine
        return ROCK_IDX[(b * (len(ROCK) - 0.01)).astype(int)], 0.4 + 0.6 * b

    def earth(a, t, spin, lat, lon, p, nl):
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
        ice_edge = np.radians(73 + 4 * np.sin(3 * lon + 1) + 2 * np.sin(7 * lon))  # arctic sea ice
        ice = lat > ice_edge
        ice_i = ICE_IDX[np.clip(np.round((0.5 + 0.5 * shade) * (len(ICE) - 1) * np.clip((lat - ice_edge) / 0.06, 0.4, 1)), 1, len(ICE) - 1).astype(int)]
        sea_i = np.where(ice, ice_i, sea_i)
        sea_g = np.where(ice, 0.45 + 0.4 * shade, sea_g)
        latd = np.degrees(lat)  # cloud bands: tropics + storm tracks, drifting and morphing
        belt = np.maximum.reduce([np.exp(-((latd - 6) / 9) ** 2), 0.9 * np.exp(-((latd - 50) / 12) ** 2),
                                  0.9 * np.exp(-((latd + 50) / 12) ** 2)]) + 0.12
        cl = np.clip((a.clouds(p, t) * belt - 0.3) / 0.8, 0, 1)
        cloudy = (cl > 0) & ~ice
        cloud_i = CLOUD_IDX[np.clip(np.ceil(cl * (len(CLOUD) - 1)), 1, len(CLOUD) - 1).astype(int)]
        sea_i = np.where(cloudy, cloud_i, sea_i)
        sea_g = np.where(cloudy, 0.3 + 0.35 * shade * (0.5 + 0.5 * cl), sea_g)
        land = cov > 0.15
        return np.where(land, land_i, sea_i), np.where(land, 0.55 + 0.45 * shade, sea_g)

    def box(a):
        """Cell bounding box (c0, r0, c1, r1 exclusive) of everything that moves fast: body, rings, glow."""
        rr, cc = np.nonzero(a.footprint)
        return int(cc.min()), int(rr.min()), int(cc.max()) + 1, int(rr.max()) + 1

    def meteor_active(a, k):
        t = (k % a.n) / a.n
        return any(0 <= (t - t0) / dur < 1 for t0, dur, *_ in a.meteors)

    def frame(a, k):
        """Returns (char index grid, gray-level grid 0..15) for frame k of n."""
        t = k / a.n
        C = np.zeros((a.rows, a.cols), np.uint8)
        G = np.zeros((a.rows, a.cols))
        tw = a.star_base * (0.6 + 0.4 * np.sin(2 * np.pi * a.star_k * t + a.star_ph))
        C[a.star_pos] = a.star_ch
        G[a.star_pos] = tw
        for t0, dur, (r0, c0), ang, length in a.meteors:
            s = (t - t0) / dur
            if 0 <= s < 1:
                env = np.sin(np.pi * s) ** 0.6
                dxp, dyp = np.cos(ang), -np.sin(ang)  # pixel direction, screen y points down
                step = 0.8 * a.cw
                head = s * length * 1.5
                chr_ = "\\" if dxp * dyp > 0.25 else "/" if dxp * dyp < -0.25 else "-"
                for i in range(12, -1, -1):  # tail first so the head wins shared cells
                    rr = int(round(r0 + dyp * (head - i) * step / a.ch))
                    cc = int(round(c0 + dxp * (head - i) * step / a.cw))
                    if 0 <= rr < a.rows and 0 <= cc < a.cols and a.sky[rr, cc] and head - i >= 0:
                        C[rr, cc] = CI["*" if i == 0 else chr_ if i < 6 else "."]
                        G[rr, cc] = env * (1 - i / 13)
        if a.halo is not None:
            C[a.halo] = CI["."]
            G[a.halo] = a.halo_g
        if a.corona is not None:
            c = a.cor_base * (0.85 + 0.15 * a.flick(np.stack([np.cos(a.cor_th), np.sin(a.cor_th), 0 * a.cor_th], -1), t))
            pulse = a.prom * (0.75 + 0.25 * np.sin(2 * np.pi * t * 3 + a.cor_th * 5))
            v = np.maximum(c * 0.8, pulse)
            ci = CORONA_IDX[np.clip((v * (len(CORONA) - 0.01)).astype(int), 0, len(CORONA) - 1)]
            ci = np.where(pulse > c * 0.8, CI["~"] * (pulse > 0.25) + ci * (pulse <= 0.25), ci)
            C[a.corona] = ci
            G[a.corona] = 0.3 + 0.7 * v
        if a.ring_back is not None:
            b = a.ring_b[a.ring_back]
            C[a.ring_back] = ROCK_IDX[np.clip((b * (len(ROCK) - 0.01)).astype(int), 1, len(ROCK) - 1)]
            G[a.ring_back] = 0.35 + 0.65 * b
        ci, g = a.sphere(t)
        C[a.inn] = ci; G[a.inn] = g
        C[a.rim] = a.rim_idx[a.rim]
        G[a.rim] = 0.35 + 0.65 * a.rim_nl
        if a.ring_front is not None:
            b = a.ring_b[a.ring_front]
            C[a.ring_front] = ROCK_IDX[np.clip((b * (len(ROCK) - 0.01)).astype(int), 1, len(ROCK) - 1)]
            G[a.ring_front] = 0.35 + 0.65 * b
        Gq = np.clip(np.round(G * (GRAY_LEVELS - 1)), 0, GRAY_LEVELS - 1).astype(np.uint8)
        Gq[C == 0] = 0
        C[Gq == 0] = 0
        return C, Gq

    def image(a, C, G, tint=False):
        tiles = a.atlas[C] * (G.astype(np.float32) / (GRAY_LEVELS - 1))[..., None, None]
        img = tiles.transpose(0, 2, 1, 3).reshape(a.rows * a.ch, a.cols * a.cw)
        out = np.zeros((a.H, a.W), np.uint8)
        oy, ox = (a.H - img.shape[0]) // 2, (a.W - img.shape[1]) // 2
        out[oy:oy + img.shape[0], ox:ox + img.shape[1]] = np.clip(img * 255, 0, 255).astype(np.uint8)
        if tint:
            return (out[..., None] * (np.array(a.spec["tint"]) / 255)).astype(np.uint8)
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
    # u16 x18: version, cols, rows, cell w, cell h, font px, fps, design W, design H, #chars, baseline px,
    #          fast box c0, r0, c1, r1 (cells), tint r, g, b
    hdr = b"ASCL" + struct.pack("<18H", 4, r.cols, r.rows, r.cw, r.ch, r.font_px, fps, r.W, r.H, len(chars), r.asc,
                                *r.box(), *r.spec["tint"])
    hdr += struct.pack("<I", n) + chars.encode("utf-16-le")
    with open(path, "wb") as f:
        f.write(hdr + data)
    return os.path.getsize(path)


def render(kind, w, h, fps=15, period=None, scale=1.0, mp4=True, out="."):
    period = period or BODIES[kind]["period"]
    n = int(round(period * fps))
    r = Renderer(kind, w, h, scale, n)
    base = os.path.join(out, f"{kind}_{w}x{h}")
    frames = [r.frame(k) for k in range(n)]
    size = write_asciiloop(base + ".asciiloop", r, fps, frames)
    msg = f"wrote {base}.asciiloop {size // 1024} KB ({n} frames)"
    if mp4:
        import imageio_ffmpeg
        cmd = [imageio_ffmpeg.get_ffmpeg_exe(), "-y", "-loglevel", "error",
               "-f", "rawvideo", "-pix_fmt", "gray", "-s", f"{w}x{h}", "-r", str(fps), "-i", "-",
               "-c:v", "libx264", "-preset", "slow", "-crf", "18", "-tune", "animation",
               "-pix_fmt", "yuv420p", "-movflags", "+faststart", base + ".mp4"]
        ff = subprocess.Popen(cmd, stdin=subprocess.PIPE)
        for C, G in frames:
            ff.stdin.write(r.image(C, G).tobytes())
        ff.stdin.close(); ff.wait()
        msg += f", {base}.mp4 {os.path.getsize(base + '.mp4') // 1024} KB"
    return msg


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("kind", help="a body name, a comma list of them, or 'all'")
    ap.add_argument("--w", type=int, default=1920)
    ap.add_argument("--h", type=int, default=1080)
    ap.add_argument("--fps", type=int, default=15)
    ap.add_argument("--period", type=float, default=None, help="seconds per rotation")
    ap.add_argument("--scale", type=float, default=1.0, help="character size multiplier")
    ap.add_argument("--preview", type=float, nargs="?", const=0.0, default=None,
                    help="write one PNG at this point in the loop (0..1) instead")
    ap.add_argument("--no-mp4", action="store_true")
    ap.add_argument("--out", default=".", help="output folder")
    ap.add_argument("--jobs", type=int, default=6, help="parallel renders for 'all'")
    o = ap.parse_args()
    kinds = list(BODIES) if o.kind == "all" else o.kind.split(",")
    for k in kinds:
        if k not in BODIES:
            ap.error(f"unknown body {k!r}; choose from {', '.join(BODIES)} or all")
    if o.preview is not None:
        for kind in kinds:
            n = int(round((o.period or BODIES[kind]["period"]) * o.fps))
            r = Renderer(kind, o.w, o.h, o.scale, n)
            Image.fromarray(r.image(*r.frame(int(o.preview * n)), tint=True)).save(os.path.join(o.out, f"{kind}_preview.png"))
            print("wrote", f"{kind}_preview.png", flush=True)
        return
    if len(kinds) > 1:
        from concurrent.futures import ProcessPoolExecutor
        with ProcessPoolExecutor(o.jobs) as ex:
            futs = [ex.submit(render, k, o.w, o.h, o.fps, o.period, o.scale, not o.no_mp4, o.out) for k in kinds]
            for f in futs:
                print(f.result(), flush=True)
        return
    print(render(kinds[0], o.w, o.h, o.fps, o.period, o.scale, not o.no_mp4, o.out))


if __name__ == "__main__":
    main()
