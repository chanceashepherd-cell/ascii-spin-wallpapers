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

# size = disc diameter as a fraction of screen height; tilt = viewer latitude; roll = axis tilt on screen;
# period = loop length in seconds; spins = rotations per loop
BODIES = {
    "sun":     dict(size=0.46, tilt=7,  roll=-7,  period=90, rim=False, seed=31),
    "mercury": dict(size=0.34, tilt=5,  roll=0,   period=60, seed=37, glare=True),
    "venus":   dict(size=0.40, tilt=6,  roll=-3,  period=80, retro=True, halo=True, seed=41),
    "earth":   dict(size=0.38, tilt=18, roll=-20, period=80, spins=2, halo=True, lon0=-20, seed=11),
    "moon":    dict(size=0.46, tilt=8,  roll=0,   period=60, seed=23, distant_earth=True),
    "mars":    dict(size=0.40, tilt=20, roll=-25, period=45, seed=43),
    "jupiter": dict(size=0.50, tilt=4,  roll=-3,  period=60, spins=2, seed=47),
    "saturn":  dict(size=0.32, tilt=22, roll=-12, period=70, spins=2, rings="saturn", seed=53),
    "uranus":  dict(size=0.28, tilt=45, roll=-80, period=60, rings="uranus", seed=59),
    "neptune": dict(size=0.40, tilt=10, roll=-28, period=40, halo=True, rings="neptune", seed=61),
    "pluto":   dict(size=0.30, tilt=15, roll=-55, period=60, retro=True, seed=67),
}
SIDE_LIGHT = (-0.62, 0.22, 0.75)  # sunlight from the front-left: a gibbous phase with a soft terminator

# Colors: every cell has a gray level (0-15) and one of up to 16 palette colors. "main" is the body's
# own color; the first three are shared by the star field.
COMMON_PAL = [("white", (236, 239, 246)), ("starblue", (165, 195, 255)), ("stargold", (255, 222, 165))]
BODY_PAL = {
    "sun":     [("main", (255, 200, 90)), ("core", (255, 247, 220)), ("mid", (255, 208, 100)), ("limb", (245, 135, 45)),
                ("spot", (140, 55, 25)), ("corona", (255, 222, 160)), ("prom", (255, 95, 70))],
    "mercury": [("main", (205, 195, 185)), ("dark", (158, 148, 140)), ("bright", (248, 244, 236)),
                ("glare", (255, 205, 125)), ("glarecore", (255, 246, 215))],
    "venus":   [("main", (245, 225, 175)), ("dark", (205, 168, 112)), ("bright", (255, 246, 220)), ("halo", (255, 228, 165))],
    "earth":   [("main", (110, 155, 230)), ("sea", (70, 125, 220)), ("green", (100, 180, 95)), ("forest", (60, 145, 75)),
                ("desert", (220, 185, 118)), ("tundra", (160, 172, 140)), ("ice", (228, 240, 255)), ("cloud", (242, 246, 252)),
                ("halo", (120, 178, 255)), ("moonbody", (205, 205, 210))],
    "moon":    [("main", (226, 223, 216)), ("mare", (158, 164, 182)), ("bright", (252, 252, 246)),
                ("sea", (70, 125, 220)), ("green", (100, 180, 95)), ("cloud", (242, 246, 252))],
    "mars":    [("main", (240, 135, 85)), ("dark", (165, 82, 52)), ("ice", (242, 244, 255)), ("bright", (250, 180, 125)),
                ("moonbody", (170, 150, 135))],
    "jupiter": [("main", (238, 222, 190)), ("belt", (196, 132, 82)), ("zone", (252, 243, 220)), ("red", (232, 102, 68)),
                ("pole", (172, 166, 172)), ("io", (242, 220, 105)), ("europa", (236, 226, 206)), ("ganymede", (176, 165, 150)),
                ("callisto", (130, 120, 110))],
    "saturn":  [("main", (240, 215, 160)), ("belt", (205, 168, 108)), ("ring", (228, 208, 168)), ("ringdark", (150, 140, 120)),
                ("titan", (238, 170, 82)), ("moonbody", (215, 210, 200))],
    "uranus":  [("main", (160, 235, 240)), ("bright", (218, 252, 252)), ("ring", (150, 172, 178)), ("moonbody", (186, 180, 175))],
    "neptune": [("main", (100, 140, 255)), ("dark", (38, 58, 172)), ("ring", (130, 140, 172)), ("triton", (232, 205, 200)),
                ("halo", (120, 160, 255))],
    "pluto":   [("main", (225, 200, 170)), ("heart", (252, 242, 228)), ("dark", (150, 78, 52)), ("charon", (186, 181, 176))],
}

# Moons, spacecraft and transits. orbit/size in planet radii; k = orbits per loop (negative = retrograde);
# phase = starting position (0-1); incl = orbit tilt (deg); craft = blinking spacecraft dot; alb 0 = silhouette.
MOONS = {
    "sun":     [dict(orbit=1.75, size=0.035, k=1, phase=0.02, incl=11, pal="spot", alb=0.0)],  # a planet in transit
    "mercury": [dict(orbit=1.35, size=0, k=2, phase=0.2, incl=60, pal="white", craft=True)],
    "venus":   [dict(orbit=1.45, size=0, k=2, phase=0.7, incl=10, pal="white", craft=True)],
    "earth":   [dict(orbit=3.0, size=0.15, k=1, phase=0.62, incl=6, pal="moonbody", alb=0.85),
                dict(orbit=1.10, size=0, k=6, phase=0.1, incl=51, pal="white", craft=True)],
    "moon":    [dict(orbit=1.12, size=0, k=3, phase=0.4, incl=85, pal="white", craft=True)],
    "mars":    [dict(orbit=1.6, size=0.03, k=6, phase=0.1, incl=1, pal="moonbody", alb=0.6),
                dict(orbit=2.5, size=0.02, k=2, phase=0.55, incl=2, pal="moonbody", alb=0.65)],
    "jupiter": [dict(orbit=1.6, size=0.05, k=4, phase=0.0, pal="io", alb=0.95),
                dict(orbit=2.05, size=0.045, k=2, phase=0.3, pal="europa", alb=0.95),
                dict(orbit=2.65, size=0.075, k=1, phase=0.62, pal="ganymede", alb=0.8),
                dict(orbit=3.3, size=0.07, k=1, phase=0.1, pal="callisto", alb=0.6)],
    "saturn":  [dict(orbit=4.0, size=0.075, k=1, phase=0.15, incl=0.3, pal="titan", alb=0.9),
                dict(orbit=3.1, size=0.04, k=2, phase=0.5, pal="moonbody", alb=0.9),
                dict(orbit=2.75, size=0.035, k=3, phase=0.8, pal="moonbody", alb=0.9),
                dict(orbit=2.5, size=0.032, k=4, phase=0.35, pal="moonbody", alb=0.9),
                dict(orbit=4.7, size=0.04, k=1, phase=0.65, incl=15, pal="moonbody", alb=0.6)],
    "uranus":  [dict(orbit=2.25, size=0.03, k=4, phase=0.1, pal="moonbody", alb=0.8),
                dict(orbit=2.5, size=0.04, k=3, phase=0.45, pal="moonbody", alb=0.85),
                dict(orbit=2.75, size=0.04, k=2, phase=0.75, pal="moonbody", alb=0.6),
                dict(orbit=3.05, size=0.05, k=1, phase=0.3, pal="moonbody", alb=0.8),
                dict(orbit=3.35, size=0.05, k=1, phase=0.85, pal="moonbody", alb=0.7)],
    "neptune": [dict(orbit=2.9, size=0.08, k=-1, phase=0.2, incl=23, pal="triton", alb=0.9)],
    "pluto":   [dict(orbit=2.7, size=0.5, k=1, phase=0.25, pal="charon", alb=0.7)],
}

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
    "neptune": [(1.69, 1.71, 0.3), (2.53, 2.56, 0.45)],  # faint Galle and Adams rings
}


def ring_density(rr, kind):
    d = np.zeros_like(rr)
    for lo, hi, v in RINGS[kind]:
        d = np.where((rr >= lo) & (rr < hi), v, d)
    if kind == "saturn":
        d *= 1 + 0.08 * np.sin(rr * 70)  # ringlets
    return d


# special colors for individual gas-giant spots (by index in GAS[...]["spots"])
SPOT_PAL = {"jupiter": {0: "red", 4: "belt"}, "neptune": {0: "dark", 1: "white", 2: "white", 3: "dark"}}
# palette by brightness for gas giants: (below, name) / (above, name)
GAS_PAL = {"jupiter": [("<", 0.6, "belt"), (">", 0.9, "zone")], "saturn": [("<", 0.75, "belt")],
           "uranus": [(">", 0.84, "bright")], "neptune": [("<", 0.42, "dark"), (">", 0.9, "white")],
           "venus": [("<", 0.74, "dark"), (">", 0.9, "bright")]}
# palette by albedo for rocky bodies
ROCK_PAL = {"moon": [("<", 0.5, "mare"), (">", 0.97, "bright")], "mercury": [("<", 0.62, "dark"), (">", 0.97, "bright")],
            "mars": [(">", 0.95, "ice"), ("<", 0.5, "dark"), (">", 0.8, "bright")],
            "pluto": [(">", 0.85, "heart"), ("<", 0.35, "dark")]}
DESERTS = [(15, 32, -17, 35), (15, 32, 35, 58), (24, 36, 58, 75), (36, 47, 75, 112), (-32, -19, 115, 145),
           (-28, -17, 12, 26), (-45, -18, -75, -66), (23, 38, -118, -103)]  # lat0, lat1, lon0, lon1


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

        # palette
        a.pal_names, a.pal_rgb = [], []
        for name, rgb in COMMON_PAL + BODY_PAL[kind]:
            if name not in a.pal_names:
                a.pal_names.append(name); a.pal_rgb.append(rgb)
        assert len(a.pal_names) <= 16
        a.PI = {n: i for i, n in enumerate(a.pal_names)}
        a.main = a.PI["main"]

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
        a.zplan = np.where(r < 1, np.sqrt(np.clip(1 - r ** 2, 0, 1)), -99.0)
        a.xs, a.ys = x[a.inn], y[a.inn]
        a.zs = np.sqrt(np.clip(1 - a.xs ** 2 - a.ys ** 2, 0, 1))

        a.view_lat, a.roll = np.radians(spec["tilt"]), np.radians(spec["roll"])
        a.lon0 = np.radians(spec.get("lon0", 0))
        a.dir = 1 if spec.get("retro") else -1  # prograde: surface moves left -> right
        a.spins = spec.get("spins", 1)
        L = np.array([-0.45, 0.35, 0.82]) if kind == "earth" else np.array(SIDE_LIGHT)
        a.L = L / np.linalg.norm(L)
        rng = np.random.default_rng(spec["seed"])
        seed = spec["seed"]

        if kind == "earth":
            a.land = earth_texture()
            a.clouds = Waves(5, octaves=4, base=3.0, per=7, loop=True)
            a.tex = Waves(9, octaves=3, base=8.0)
            a.dry = Waves(13, octaves=3, base=5.0)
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

        # body frame (without spin) <-> view: body = M @ view, view = M.T @ body
        a.M = np.stack([a.to_body(e, 0.0) for e in np.eye(3)], 1)
        a.pole = a.M[1, :]
        rx, ry = x[a.rim], y[a.rim]
        a.rim_nl = np.clip(np.stack([rx, ry, np.zeros_like(rx)], -1) / np.maximum(r[a.rim], 1e-6)[:, None] @ a.L, 0, 1)

        footprint = r <= 1.3
        # ---- rings: static in view space (axisymmetric texture, fixed sunlight), so precompute everything
        a.ring_back = a.ring_front = None
        a.ring_any = np.zeros(r.shape, bool)
        a.ring_z = np.full(r.shape, -99.0)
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
            a.ring_pal = np.where(cov > 0.3, a.PI.get("ring", a.main), a.PI.get("ringdark", a.PI.get("ring", a.main)))
            a.ring_any = a.ring_back | a.ring_front
            a.ring_z = np.where(a.ring_any, -(n[0] * x + n[1] * y) / n[2], -99.0)
            footprint |= cov > 0
            # ring shadow falling on the planet
            s = np.stack([a.xs, a.ys, a.zs], -1)
            tt = -(s @ n) / (n @ a.L)
            q = s + tt[:, None] * a.L
            a.ring_shadow = np.where(tt > 0, 1 - 0.7 * ring_density(np.linalg.norm(q, axis=-1), kindr), 1.0)

        # ---- glow outside the disc: an atmosphere halo, or the Sun's corona
        a.halo = None
        if spec.get("halo"):
            ring = (d >= half) & (d < half + 1.15 * np.hypot(np.cos(th) * a.cw, np.sin(th) * a.ch))
            ring &= rng.random(ring.shape) < 0.55
            if a.ring_back is not None:
                ring &= ~a.ring_back
            a.halo = ring
            nl = np.clip(np.cos(th) * a.L[0] + np.sin(th) * a.L[1], 0, 1)
            a.halo_g = 0.12 + 0.3 * nl[ring]
        a.corona = None
        if kind == "sun":
            out = (r >= 1) & (r < 1.95)
            a.corona = out
            thc, h = th[out], r[out] - 1
            c = 0.85 * np.exp(-h / 0.07) + 0.25 * np.exp(-h / 0.22)  # soft glow, brightest at the limb
            for _ in range(90):                                       # many fine, faint streamer rays
                t0, w = rng.uniform(-np.pi, np.pi), rng.uniform(0.015, 0.05)
                Ln, s0 = rng.uniform(0.08, 0.38), rng.uniform(0.06, 0.22)
                c += s0 * np.exp(-(angdiff(thc, t0) / w) ** 2) * np.exp(-h / Ln)
            a.cor_base = np.clip(c, 0, 1)
            a.cor_th = thc
            prom = np.zeros(h.shape)                           # prominences: arcs standing on the limb
            for tp, wp, hp in [(0.9, 0.07, 0.12), (2.6, 0.05, 0.08), (4.1, 0.09, 0.14), (5.3, 0.04, 0.07)]:
                u = angdiff(thc, tp) / wp
                arc = hp * np.sqrt(np.clip(1 - u ** 2, 0, 1))
                prom = np.maximum(prom, (np.abs(u) < 1) * np.exp(-((h - arc) / 0.018) ** 2))
            a.prom = prom
            footprint |= r < 1.95

        # ---- static scenery: the Sun's glare near Mercury, a distant Earth above the Moon
        a.deco = None
        deco_mask = np.zeros(r.shape, bool)
        if spec.get("glare"):
            px = (np.arange(a.cols) + 0.5)[None, :] * a.cw - a.cols * a.cw / 2 + W / 2
            py = (np.arange(a.rows) + 0.5)[:, None] * a.ch - a.rows * a.ch / 2 + H / 2
            dd = np.hypot(px - (-0.06 * W), py - (-0.16 * H)) - 0.3 * H   # distance outside the Sun's edge
            ang = np.arctan2(py + 0.16 * H, px + 0.06 * W)
            glow = 0.9 * np.exp(-np.maximum(dd, 0) / (0.07 * H)) * (0.8 + 0.2 * np.cos(ang * 23) ** 2)
            disk = dd < 0
            dm = (disk | (glow > 0.05)) & (r > 1.25)
            C = np.where(disk, SUN_IDX[np.clip((0.75 + 0.25 * np.clip(-dd / (0.05 * H), 0, 1)) * (len(SUN) - 0.01), 1, len(SUN) - 1).astype(int)],
                         CORONA_IDX[np.clip((glow * (len(CORONA) - 1.01)).astype(int), 0, len(CORONA) - 2)])
            Gv = np.where(disk, 0.95, 0.25 + 0.7 * glow)
            Pv = np.where(disk, a.PI["glarecore"], a.PI["glare"])
            a.deco = (dm, C[dm], Gv[dm], Pv[dm])
            deco_mask = dm
        if spec.get("distant_earth"):
            a.deco = a.distant_earth(W, H)
            deco_mask = a.deco[0]

        # ---- moons & spacecraft
        a.moons = MOONS.get(kind, [])
        for m in a.moons:  # make sure the whole orbit lands in the fast-updating box
            for t in np.linspace(0, 1, 97):
                c = a.moon_pos(m, t)
                rad = max(m.get("size", 0), 0.6 * a.ch / a.R) + 0.05
                footprint |= (np.abs(x - c[0]) < rad + a.cw / a.R) & (np.abs(y - c[1]) < rad + a.ch / a.R)
        a.moon_noise = Waves(seed + 9, octaves=3, base=4.0)

        # ---- star field: static positions, slow twinkle (whole number of cycles per loop)
        a.sky = (r > 1.18) & ~(r <= 1.3) & ~deco_mask & ~a.ring_any
        if a.corona is not None:
            a.sky &= ~a.corona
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
        a.star_pal = rng.choice([a.PI["white"]] * 15 + [a.PI["starblue"]] * 3 + [a.PI["stargold"]] * 2, ns)

        # ---- shooting stars: (start time in loop, duration, start cell, direction, length in cells)
        a.meteors = []
        n_met = max(1, round(spec["period"] / 35))
        for j in range(n_met):
            t0 = (j + rng.uniform(0.15, 0.85)) / n_met
            ang = rng.uniform(np.radians(200), np.radians(240)) if rng.random() < 0.5 else rng.uniform(np.radians(-60), np.radians(-20))
            start = (rng.uniform(0.06, 0.28) * a.rows, rng.uniform(0.1, 0.9) * a.cols)
            a.meteors.append((t0, 20 / n_frames, start, ang, rng.uniform(22, 34)))

    # ------------------------------------------------------------ geometry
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

    def moon_pos(a, m, t):
        """View-space position (planet radii) of a moon at loop time t, orbiting in the equatorial plane."""
        th = 2 * np.pi * (m.get("phase", 0) - a.dir * m["k"] * t)  # k > 0: same sense as the planet's spin
        p = np.array([np.sin(th), 0.0, np.cos(th)]) * m["orbit"]
        i = np.radians(m.get("incl", 0))
        p = np.array([p[0], p[1] * np.cos(i) - p[2] * np.sin(i), p[1] * np.sin(i) + p[2] * np.cos(i)])
        return a.M.T @ p

    def lit(a, p, Lb):
        """Lambert sunlight with a soft terminator."""
        return np.clip(p @ Lb, 0, 1) * np.clip(p @ Lb * 6 + 0.6, 0, 1)

    def palette_by(a, v, rules, default=None):
        out = np.full(v.shape, a.main if default is None else default)
        for op, thr, name in rules:
            out = np.where((v < thr) if op == "<" else (v > thr), a.PI[name], out)
        return out

    # ------------------------------------------------------------ surfaces per frame
    def sphere(a, t):
        """char index, gray and palette index for every cell inside the disc."""
        spin = a.lon0 + a.dir * 2 * np.pi * a.spins * t
        n_view = np.stack([a.xs, a.ys, a.zs], -1)
        lat, lon, p = a.latlon(a.xs, a.ys, spin)
        nl = np.clip(n_view @ a.L, 0, 1)
        k = a.kind
        if k == "earth":
            return a.earth(t, spin, lat, lon, p, nl)
        if k == "sun":
            mu = a.zs
            I = 0.62 + 0.38 * mu ** 0.5                           # limb darkening (edge stays crisp)
            I = I * (1 + 0.1 * a.gran(p, t))                      # boiling granulation
            spot = np.zeros(mu.shape, bool)
            for la, lo, ru, rp in SUNSPOTS:
                dd = np.degrees(np.arccos(np.clip(p @ unit(np.radians(la), np.radians(lo)), -1, 1)))
                I = np.where(dd < ru, I * 0.3, np.where(dd < rp, I * 0.62, I))
                spot |= dd < rp
            I = np.clip(I, 0, 1)
            pal = np.where(mu > 0.72, a.PI["core"], np.where(mu > 0.35, a.PI["mid"], a.PI["limb"]))
            pal = np.where(spot, a.PI["spot"], pal)
            ramp = np.clip((I - 0.3) / 0.75, 0, 1)                # spread the texture over the whole ramp
            return SUN_IDX[np.clip((ramp * (len(SUN) - 0.01)).astype(int), 1, len(SUN) - 1)], 0.5 + 0.5 * I, pal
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
            pal = a.palette_by(v, GAS_PAL.get(k, []))
            if k == "jupiter":
                pal = np.where(np.abs(np.degrees(lat)) > 45, a.PI["pole"], pal)
            for si, (la, lo_, hh, ww, val, collar) in enumerate(g["spots"]):
                dlat = (np.degrees(lat) - la) / hh
                dlon = np.degrees(angdiff(lon, np.radians(lo_))) / ww
                q = np.sqrt(dlat ** 2 + dlon ** 2)
                m = np.clip((1.15 - q) / 0.3, 0, 1)
                v = v * (1 - m) + val * m
                sp = SPOT_PAL.get(k, {}).get(si)
                if sp:
                    pal = np.where(m > 0.5, a.PI[sp], pal)
                if collar:  # bright ring around the Great Red Spot
                    ring = (q > 1.0) & (q < 1.35)
                    v = np.where(ring, np.maximum(v, collar), v)
                    pal = np.where(ring, a.PI.get("zone", a.main), pal)
            if g.get("hexagon"):  # Saturn's north-polar hexagon
                colat = 90 - np.degrees(lat)
                ang = (np.degrees(lon) % 60) - 30
                rh = 12 / np.cos(np.radians(ang))
                hexl = (np.abs(colat - rh) < 1.3) & (colat < 16)
                v = np.where(hexl, v * 0.55, v)
                pal = np.where(hexl, a.PI["belt"], pal)
            shade = a.lit(p, Lb) * a.ring_shadow
            b = np.clip(v * shade * 1.12 + 0.01 * v, 0, 1)
            return ROCK_IDX[(b * (len(ROCK) - 0.01)).astype(int)], 0.4 + 0.6 * b, pal
        # rocky bodies: albedo + bump-mapped craters
        alb = sample(a.albedo, lat, lon)
        ge, gn = sample(a.ge, lat, lon), sample(a.gn, lat, lon)
        east = np.stack([np.cos(lon), 0 * lon, -np.sin(lon)], -1)
        north = np.stack([-np.sin(lat) * np.sin(lon), np.cos(lat), -np.sin(lat) * np.cos(lon)], -1)
        nb = p - 0.6 * (ge[..., None] * east + gn[..., None] * north)
        nb /= np.linalg.norm(nb, axis=-1, keepdims=True)
        diff = np.clip(nb @ Lb, 0, 1) * np.clip(p @ Lb * 6 + 0.6, 0, 1)
        b = np.clip(alb * diff * 1.1 + 0.012 * alb, 0, 1)  # + faint earthshine
        pal = a.palette_by(alb, ROCK_PAL.get(k, []))
        return ROCK_IDX[(b * (len(ROCK) - 0.01)).astype(int)], 0.4 + 0.6 * b, pal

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
        # land colors: forest in the tropics, deserts, tundra, ice sheets
        latd, lond = np.degrees(lat), np.degrees(angdiff(lon, 0))
        jit = 2.5 * a.dry(p)
        desert = np.zeros(lat.shape, bool)
        for la0, la1, lo0, lo1 in DESERTS:
            desert |= (latd + jit > la0) & (latd + jit < la1) & (lond + jit > lo0) & (lond + jit < lo1)
        icesheet = (latd < -60) | ((latd > 59) & (lond > -74) & (lond < -11) & (latd + jit > 61))
        land_pal = np.where(np.abs(latd) < 13, a.PI["forest"], a.PI["green"])
        land_pal = np.where(np.abs(latd) + jit > 57, a.PI["tundra"], land_pal)
        land_pal = np.where(desert, a.PI["desert"], land_pal)
        land_pal = np.where(icesheet, a.PI["ice"], land_pal)
        limb = np.clip((0.55 - a.zs) / 0.55, 0, 1)
        sea_i = OCEAN_IDX[(limb ** 1.5 * (len(OCEAN) - 0.01)).astype(int)]
        sea_g = np.full(lat.shape, 0.55)
        sea_pal = np.full(lat.shape, a.PI["sea"])
        ice_edge = np.radians(73 + 4 * np.sin(3 * lon + 1) + 2 * np.sin(7 * lon))  # arctic sea ice
        ice = lat > ice_edge
        ice_i = ICE_IDX[np.clip(np.round((0.5 + 0.5 * shade) * (len(ICE) - 1) * np.clip((lat - ice_edge) / 0.06, 0.4, 1)), 1, len(ICE) - 1).astype(int)]
        sea_i = np.where(ice, ice_i, sea_i)
        sea_g = np.where(ice, 0.45 + 0.4 * shade, sea_g)
        sea_pal = np.where(ice, a.PI["ice"], sea_pal)
        belt = np.maximum.reduce([np.exp(-((latd - 6) / 9) ** 2), 0.9 * np.exp(-((latd - 50) / 12) ** 2),
                                  0.9 * np.exp(-((latd + 50) / 12) ** 2)]) + 0.12
        cl = np.clip((a.clouds(p, t) * belt - 0.3) / 0.8, 0, 1)
        cloudy = (cl > 0) & ~ice
        cloud_i = CLOUD_IDX[np.clip(np.ceil(cl * (len(CLOUD) - 1)), 1, len(CLOUD) - 1).astype(int)]
        sea_i = np.where(cloudy, cloud_i, sea_i)
        sea_g = np.where(cloudy, 0.35 + 0.4 * shade * (0.5 + 0.5 * cl), sea_g)
        sea_pal = np.where(cloudy, a.PI["cloud"], sea_pal)
        land = cov > 0.15
        return (np.where(land, land_i, sea_i), np.where(land, 0.55 + 0.45 * shade, sea_g),
                np.where(land, land_pal, sea_pal))

    def distant_earth(a, W, H):
        """A small, static Earth hanging in the Moon's sky (upper left), lit from the same side."""
        land = earth_texture()
        cx, cy, rad = 0.14 * W, 0.2 * H, 0.055 * H  # screen px
        px = (np.arange(a.cols) + 0.5)[None, :] * a.cw - a.cols * a.cw / 2 + W / 2
        py = (np.arange(a.rows) + 0.5)[:, None] * a.ch - a.rows * a.ch / 2 + H / 2
        u, v = (px - cx) / rad, -(py - cy) / rad
        u, v = np.broadcast_arrays(u, v)
        inside = u ** 2 + v ** 2 < 1
        w = np.sqrt(np.clip(1 - u ** 2 - v ** 2, 0, 1))
        nrm = np.stack([u, v, w], -1)
        lat = np.arcsin(np.clip(v * np.cos(0.35) + w * np.sin(0.35), -1, 1))
        lon = np.arctan2(u, w * np.cos(0.35) - v * np.sin(0.35)) + np.radians(15)
        isl = sample(land, lat, lon) > 0.5
        cloud = Waves(77, octaves=3, base=4.0)(unit(lat, lon)) > 0.55
        b = np.clip(nrm @ a.L, 0, 1) * np.clip(nrm @ a.L * 6 + 0.6, 0, 1)
        C = np.where(isl, LAND_IDX[np.clip((b * (len(LAND) - 0.01)).astype(int), 0, len(LAND) - 1)],
                     ROCK_IDX[np.clip((b * 0.7 * (len(ROCK) - 0.01)).astype(int), 0, len(ROCK) - 1)])
        C = np.where(cloud & (b > 0.1), CLOUD_IDX[-1], C)
        G = 0.35 + 0.65 * b
        P = np.where(cloud, a.PI["cloud"], np.where(isl, a.PI["green"], a.PI["sea"]))
        m = inside & (b > 0.03)
        return (m, C[m], G[m], P[m])

    # ------------------------------------------------------------ moons
    def draw_moons(a, C, G, P, t):
        cell_r = 0.5 * a.ch / a.R
        for mi, m in enumerate(a.moons):
            c = a.moon_pos(m, t)
            s, alb, pal = m.get("size", 0), m.get("alb", 0.8), a.PI[m["pal"]]
            if m.get("craft"):  # spacecraft: a blinking dot
                j = int(round(c[0] * a.R / a.cw + a.cols / 2 - 0.5)); i = int(round(-c[1] * a.R / a.ch + a.rows / 2 - 0.5))
                if 0 <= i < a.rows and 0 <= j < a.cols and a.zplan[i, j] < c[2]:
                    on = ((t * 40 + mi * 0.37) % 1) < 0.22
                    C[i, j] = CI["+"] if on else CI["."]
                    G[i, j] = 0.95 if on else 0.4
                    P[i, j] = pal
                continue
            if s > 0 and alb > 0:  # the moon's shadow on the planet: a black dot crossing the clouds
                bL = c @ a.L
                disc = bL ** 2 - (c @ c - 1)
                if bL > 0 and disc > 0:
                    tq = bL - np.sqrt(disc)
                    q = c - tq * a.L
                    if q[2] > 0:
                        rs = max(s, cell_r * 0.9)
                        sh = (a.inn | a.rim) & ((a.x - q[0]) ** 2 + (a.y - q[1]) ** 2 < rs ** 2)
                        C[sh] = 0; G[sh] = 0
            j0 = int(np.floor((c[0] - s) * a.R / a.cw + a.cols / 2 - 1)); j1 = int(np.ceil((c[0] + s) * a.R / a.cw + a.cols / 2 + 1))
            i0 = int(np.floor(-(c[1] + s) * a.R / a.ch + a.rows / 2 - 1)); i1 = int(np.ceil(-(c[1] - s) * a.R / a.ch + a.rows / 2 + 1))
            i0, j0 = max(i0, 0), max(j0, 0); i1, j1 = min(i1, a.rows), min(j1, a.cols)
            if i0 >= i1 or j0 >= j1:
                continue
            X, Y = a.x[i0:i1, j0:j1], a.y[i0:i1, j0:j1]
            if s * a.R < 0.75 * a.cw:  # smaller than a character: one dot, brightness by phase
                d2 = (X - c[0]) ** 2 + ((Y - c[1]) * a.cw / a.ch) ** 2
                ii, jj = np.unravel_index(np.argmin(d2), d2.shape)
                gi, gj = i0 + ii, j0 + jj
                hidden = a.zplan[gi, gj] > c[2] or (a.ring_any[gi, gj] and a.ring_z[gi, gj] > c[2] and a.ring_b[gi, gj] > 0.15 if a.ring_back is not None else False)
                if not hidden:
                    ph = 0.5 + 0.5 * (-c / np.linalg.norm(c)) @ a.L * -1 if alb > 0 else 0
                    b = alb * (0.35 + 0.65 * np.clip(ph, 0, 1)) if alb > 0 else 0
                    C[gi, gj] = ROCK_IDX[int(np.clip(b * (len(ROCK) - 0.01), 3 if alb > 0 else 0, len(ROCK) - 1))]
                    G[gi, gj] = 0.45 + 0.55 * b
                    P[gi, gj] = pal
                continue
            u, v = (X - c[0]) / s, (Y - c[1]) / s
            inside = u ** 2 + v ** 2 <= 1
            w = np.sqrt(np.clip(1 - u ** 2 - v ** 2, 0, 1))
            zsurf = c[2] + s * w
            vis = inside & (a.zplan[i0:i1, j0:j1] < zsurf)
            if a.ring_back is not None:
                vis &= ~(a.ring_any[i0:i1, j0:j1] & (a.ring_z[i0:i1, j0:j1] > zsurf) & (a.ring_b[i0:i1, j0:j1] > 0.15))
            nrm = np.stack([u, v, w], -1)
            tex = 1 + 0.12 * a.moon_noise(nrm @ np.array([[0.8, 0.1, 0.6], [0.2, 0.9, -0.1], [-0.5, 0.3, 0.8]]) + mi)
            b = np.clip(alb * tex * np.clip(nrm @ a.L, 0, 1) * np.clip(nrm @ a.L * 6 + 0.6, 0, 1) + 0.015 * alb, 0, 1)
            sub = (slice(i0, i1), slice(j0, j1))
            C[sub] = np.where(vis, ROCK_IDX[(b * (len(ROCK) - 0.01)).astype(int)], C[sub])
            G[sub] = np.where(vis, 0.4 + 0.6 * b, G[sub])
            P[sub] = np.where(vis, pal, P[sub])

    # ------------------------------------------------------------ frames
    def box(a):
        """Cell bounding box (c0, r0, c1, r1 exclusive) of everything that moves fast: body, rings, glow, moons."""
        rr, cc = np.nonzero(a.footprint)
        return int(cc.min()), int(rr.min()), int(cc.max()) + 1, int(rr.max()) + 1

    def meteor_active(a, k):
        t = (k % a.n) / a.n
        return any(0 <= (t - t0) / dur < 1 for t0, dur, *_ in a.meteors)

    def frame(a, k):
        """Returns (char index grid, color byte grid = palette << 4 | gray level) for frame k of n."""
        t = k / a.n
        C = np.zeros((a.rows, a.cols), np.uint8)
        G = np.zeros((a.rows, a.cols))
        P = np.full((a.rows, a.cols), a.main, np.int64)
        tw = a.star_base * (0.6 + 0.4 * np.sin(2 * np.pi * a.star_k * t + a.star_ph))
        C[a.star_pos] = a.star_ch
        G[a.star_pos] = tw
        P[a.star_pos] = a.star_pal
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
                        P[rr, cc] = a.PI["white"] if i < 3 else a.PI["stargold"]
        if a.deco is not None:
            m, dc, dg, dp = a.deco
            C[m] = dc; G[m] = dg; P[m] = dp
        if a.halo is not None:
            C[a.halo] = CI["."]
            G[a.halo] = a.halo_g
            P[a.halo] = a.PI.get("halo", a.main)
        if a.corona is not None:
            c = a.cor_base * (0.88 + 0.12 * a.flick(np.stack([np.cos(a.cor_th), np.sin(a.cor_th), 0 * a.cor_th], -1), t))
            pulse = a.prom * (0.75 + 0.25 * np.sin(2 * np.pi * t * 3 + a.cor_th * 5))
            is_prom = pulse > np.maximum(c * 0.8, 0.2)
            v = np.where(is_prom, pulse, c * 0.85)
            ci = CORONA_IDX[np.clip((v * (len(CORONA) - 1.01)).astype(int), 0, len(CORONA) - 2)]
            C[a.corona] = np.where(is_prom, CI["~"], ci)
            G[a.corona] = 0.3 + 0.7 * v
            P[a.corona] = np.where(is_prom, a.PI["prom"], a.PI["corona"])
        if a.ring_back is not None:
            b = a.ring_b[a.ring_back]
            C[a.ring_back] = ROCK_IDX[np.clip((b * (len(ROCK) - 0.01)).astype(int), 1, len(ROCK) - 1)]
            G[a.ring_back] = 0.35 + 0.65 * b
            P[a.ring_back] = a.ring_pal[a.ring_back]
        ci, g, pal = a.sphere(t)
        C[a.inn] = ci; G[a.inn] = g; P[a.inn] = pal
        C[a.rim] = a.rim_idx[a.rim]
        G[a.rim] = 0.35 + 0.65 * a.rim_nl
        P[a.rim] = a.main
        if a.ring_front is not None:
            b = a.ring_b[a.ring_front]
            C[a.ring_front] = ROCK_IDX[np.clip((b * (len(ROCK) - 0.01)).astype(int), 1, len(ROCK) - 1)]
            G[a.ring_front] = 0.35 + 0.65 * b
            P[a.ring_front] = a.ring_pal[a.ring_front]
        a.draw_moons(C, G, P, t)
        Gq = np.clip(np.round(G * (GRAY_LEVELS - 1)), 0, GRAY_LEVELS - 1).astype(np.uint8)
        Gq[C == 0] = 0
        C[Gq == 0] = 0
        Gc = np.where(Gq > 0, (P.astype(np.uint8) << 4) | Gq, 0).astype(np.uint8)
        return C, Gc

    def image(a, C, Gc):
        """RGB screenshot of a frame (for previews and MP4s)."""
        lvl = (Gc & 15).astype(np.float32) / (GRAY_LEVELS - 1)
        rgb = np.array(a.pal_rgb, np.float32)[Gc >> 4] / 255 * lvl[..., None]   # (rows, cols, 3)
        tiles = a.atlas[C][..., None] * rgb[:, :, None, None, :]                 # (rows, cols, ch, cw, 3)
        img = tiles.transpose(0, 2, 1, 3, 4).reshape(a.rows * a.ch, a.cols * a.cw, 3)
        out = np.zeros((a.H, a.W, 3), np.uint8)
        oy, ox = (a.H - img.shape[0]) // 2, (a.W - img.shape[1]) // 2
        out[oy:oy + img.shape[0], ox:ox + img.shape[1]] = np.clip(img * 255, 0, 255).astype(np.uint8)
        return out


def write_asciiloop(path, r, fps, frames):
    """Header + raw-deflate body: frame 0 (chars, colors), then n deltas (frame k -> k+1, wrapping).
    Each delta: u16 count (bit 15 set = a shooting star is moving, so redraw the sky at full rate),
    then count x (u16 cell index, u8 char, u8 color = palette << 4 | gray level)."""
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
    # u16 x16: version, cols, rows, cell w, cell h, font px, fps, design W, design H, #chars, baseline px,
    #          fast box c0, r0, c1, r1 (cells), #palette colors; then u32 frames, chars (UTF-16), palette (RGB bytes)
    hdr = b"ASCL" + struct.pack("<16H", 5, r.cols, r.rows, r.cw, r.ch, r.font_px, fps, r.W, r.H, len(chars), r.asc,
                                *r.box(), len(r.pal_rgb))
    hdr += struct.pack("<I", n) + chars.encode("utf-16-le") + bytes(np.array(r.pal_rgb, np.uint8).ravel())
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
               "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", f"{w}x{h}", "-r", str(fps), "-i", "-",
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
    ap.add_argument("--period", type=float, default=None, help="seconds per loop")
    ap.add_argument("--scale", type=float, default=1.0, help="character size multiplier")
    ap.add_argument("--preview", type=float, nargs="?", const=0.0, default=None,
                    help="write one PNG at this point in the loop (0..1) instead")
    ap.add_argument("--no-mp4", action="store_true")
    ap.add_argument("--out", default=".", help="output folder")
    ap.add_argument("--jobs", type=int, default=6, help="parallel renders for several bodies")
    o = ap.parse_args()
    kinds = list(BODIES) if o.kind == "all" else o.kind.split(",")
    for k in kinds:
        if k not in BODIES:
            ap.error(f"unknown body {k!r}; choose from {', '.join(BODIES)} or all")
    if o.preview is not None:
        for kind in kinds:
            n = int(round((o.period or BODIES[kind]["period"]) * o.fps))
            r = Renderer(kind, o.w, o.h, o.scale, n)
            Image.fromarray(r.image(*r.frame(int(o.preview * n)))).save(os.path.join(o.out, f"{kind}_preview.png"))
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
