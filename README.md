# ASCII Spin Wallpapers

Spinning ASCII-art planets as live wallpapers for Windows. You get the whole solar system: the Sun, Mercury through Neptune, the Moon and Pluto. Each monitor can show a different one, there's no Wallpaper Engine or Lively needed, and it uses close to zero CPU.

![All eleven bodies](docs/gallery.png)

| Earth and its Moon | Jupiter and the Galilean moons |
|---|---|
| ![Earth](docs/earth.gif) | ![Jupiter](docs/jupiter.gif) |
| **Saturn, Titan and friends** | **The Sun** |
| ![Saturn](docs/saturn.gif) | ![Sun](docs/sun.gif) |

*(The GIFs are cropped and shown at half frame rate. The real thing is full-screen at 15 fps.)*

## The bodies

| | Details |
|---|---|
| | Details | Company |
|---|---|---|
| **Sun** | White-hot core fading to an orange limb, boiling granulation, sunspot groups, a fine-rayed corona, red prominences | A planet crossing its face in transit |
| **Mercury** | Heavily cratered, with rayed craters, smooth northern plains and the Caloris basin | The Sun's glare in the corner; an orbiting spacecraft |
| **Venus** | Swirling, Y-shaped cloud tops; spins backwards (retrograde) | An orbiting spacecraft |
| **Earth** | Real continents from a 1 km land mask, colored forest, desert, tundra and ice; drifting clouds, arctic sea ice, a blue halo | The Moon orbiting; a blinking space station |
| **Moon** | Maria roughly where the real ones are, about 270 shaded craters, rays from Tycho and Copernicus, a soft terminator | A tiny Earth in its sky; a polar orbiter |
| **Mars** | Dark albedo regions, white polar caps, Olympus Mons and the Tharsis volcanoes, Valles Marineris, Hellas | Phobos and Deimos |
| **Jupiter** | Belts and zones with turbulent edges, a red Great Red Spot with its bright collar, white ovals | Io, Europa, Ganymede and Callisto in a 4:2:1 resonance, casting black shadow dots as they cross |
| **Saturn** | Shadowed rings with the Cassini division and Encke gap, plus the north-polar hexagon | Orange Titan and four more moons, slipping behind the rings |
| **Uranus** | Tipped on its side with thin, narrow rings and a bright polar cap | Its five major moons |
| **Neptune** | Great Dark Spot with bright companion clouds, the "Scooter", and faint rings | Triton, orbiting backwards on a tilted orbit |
| **Pluto** | Tombaugh Regio, the "heart", including the smooth crater-free Sputnik Planitia, plus the dark red Cthulhu region; spins backwards | Charon, half its size |

**Everywhere:** twinkling stars in faint blue and gold, occasional shooting stars, and a seamless loop.

**Colors:** every character has its own color (up to 16 per world), so Earth gets blue seas, green and desert land, white clouds and ice. Turn Colors off for classic white-on-black.

## Using it

1. Grab `AsciiWallpaper.zip` from **Releases**, unzip it anywhere and run `AsciiWallpaper.exe`. To build it yourself instead, run `player\build.bat`, which uses the C# compiler that ships with Windows, so nothing needs installing.
2. Right-click the **@** tray icon:
   - **Monitor 1 / Monitor 2 / …**: pick any body for each connected monitor, or *None* to show your normal wallpaper there
   - **Surprise me**: random bodies on every monitor
   - **Colors**: full color or white-on-black
   - **Spin speed**: ½×, 1×, 2× or 4×
   - **Pause when**:
     - *windows completely cover it* (the default): keeps spinning whenever any of the planet peeks out from behind your windows
     - *a window is maximized or fullscreen*
     - *another app is focused*
     - *never*
   - **Pause now**, **Start with Windows**, **Open folder**, **Reload**, **Exit** (Exit puts your normal wallpaper back)

Your choices are saved in `wallpaper.ini` next to the exe. If Wallpaper Engine is running, quit it first, or the two will fight over the desktop.

**Other screen sizes:** the release includes 1920×1080 and 2560×1600 renders, and the player picks whichever is closest to each monitor. For a perfect fit on another size, render your own (see below) and drop the files into the folder.

## Why it's so light

- **Everything is pre-rendered.** `ascii_spin.py` does all the 3D maths once (lighting, bump-mapped craters, rings and their shadows) and saves each loop as character grids. Frame 0 is stored in full, and every later frame stores only the cells that changed. A whole world, moons included, is 70–790 KB, and all eleven at two resolutions come to about 7 MB.
- **The player only copies what changed.** Each frame it applies a few hundred changed cells by memory-copying glyph tiles from a small pre-drawn font atlas (one row per color and brightness), then repaints only the small tiles around those cells. The planet and the sky are separate windows, so the twinkling sky only repaints twice a second (or at full speed while a shooting star is crossing).
- **Only what's on screen is loaded.** Having eleven bodies to choose from costs disk space, not memory.
- **Paused means idle.** The animation timer stops. Focus changes, moves and minimizes arrive as Windows events. In the default "covered" mode, a quick region check (well under a millisecond) runs a couple of times a second to notice when the planet peeks out again.

Measured on a 20-thread laptop: about 3–6% of one core while a world is animating (busier ones with several moons are at the top of that range), which is roughly 0.15–0.3% of the whole CPU. It uses about 55–60 MB of RAM, and about 0.2% of one core while covered.

The player is a single small C# file (Win32 + GDI, .NET Framework 4, no dependencies). It parents its windows into the desktop's wallpaper layer behind the icons (the `WorkerW` window), using layered child windows so it also works on Windows 11 24H2+. If Explorer restarts, a monitor is plugged in or unplugged, or the display layout changes, it reattaches itself.

## Making your own

```bash
pip install -r requirements.txt
python ascii_spin.py saturn --w 3840 --h 2160 --no-mp4 --out player   # one body at 4K
python ascii_spin.py all --w 1920 --h 1200 --no-mp4 --out player      # every body, in parallel
python ascii_spin.py jupiter --period 20 --scale 1.3                  # faster spin, bigger characters
python ascii_spin.py mars --preview 0.3                               # one PNG, 30% of the way through the loop
```

- `--period` is seconds per rotation.
- `--scale` is character size.
- `--fps` is the frame rate.
- Leaving out `--no-mp4` also writes a looping MP4 of the animation.

Each body is a row in the `BODIES` table in `ascii_spin.py` (size, tilt, spin, tint), with its surface defined just below it, so adding a new world is mostly data.
