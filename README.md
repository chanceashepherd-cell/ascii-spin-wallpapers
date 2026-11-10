# ASCII Spin Wallpapers

Spinning ASCII-art planets as live wallpapers for Windows. You get the whole solar system: the Sun, Mercury through Neptune, the Moon and Pluto. Each monitor can show a different one, there's no Wallpaper Engine or Lively needed, and it uses close to zero CPU.

![All eleven bodies](docs/gallery.png)

| Earth | Moon |
|---|---|
| ![Earth](docs/earth.gif) | ![Moon](docs/moon.gif) |

*(The GIFs are cropped and slowed down. The real thing is full-screen at 15 fps.)*

## The bodies

| | Details |
|---|---|
| **Sun** | Limb-darkened disc with boiling granulation, sunspot groups, a streamer corona and flickering prominences |
| **Mercury** | Heavily cratered, with rayed craters, smooth northern plains and the Caloris basin |
| **Venus** | Swirling, Y-shaped cloud tops; spins backwards (retrograde) |
| **Earth** | Real continent outlines from a 1 km land mask, drifting cloud bands, arctic sea ice, an atmosphere halo |
| **Moon** | Maria roughly where the real ones are, about 270 shaded craters, rays from Tycho and Copernicus, a soft terminator |
| **Mars** | Dark albedo regions, polar ice caps, Olympus Mons and the Tharsis volcanoes, Valles Marineris, Hellas |
| **Jupiter** | Belts and zones with turbulent edges, the Great Red Spot with its bright collar, white ovals |
| **Saturn** | Shadowed rings with the Cassini division and Encke gap, plus the north-polar hexagon |
| **Uranus** | Tipped on its side with thin, narrow rings and a bright polar cap |
| **Neptune** | Great Dark Spot with bright companion clouds, and the "Scooter" |
| **Pluto** | Tombaugh Regio, the "heart", including the smooth crater-free Sputnik Planitia, plus the dark Cthulhu region; spins backwards |

**Everywhere:** twinkling stars, occasional shooting stars, and a seamless loop.

**Colors:** each body has an optional color tint (the Sun is orange, Mars rust, Neptune blue). Turn it off for classic white-on-black.

## Using it

1. Grab `AsciiWallpaper.zip` from **Releases**, unzip it anywhere and run `AsciiWallpaper.exe`. To build it yourself instead, run `player\build.bat`, which uses the C# compiler that ships with Windows, so nothing needs installing.
2. Right-click the **@** tray icon:
   - **Monitor 1 / Monitor 2 / …**: pick any body for each connected monitor, or *None* to show your normal wallpaper there
   - **Surprise me**: random bodies on every monitor
   - **Colors**: tinted or white-on-black
   - **Spin speed**: ½×, 1×, 2× or 4×
   - **Pause when**: another app is focused / a window is maximized or fullscreen / never
   - **Pause now**, **Start with Windows**, **Open folder**, **Reload**, **Exit** (Exit puts your normal wallpaper back)

Your choices are saved in `wallpaper.ini` next to the exe. If Wallpaper Engine is running, quit it first, or the two will fight over the desktop.

**Other screen sizes:** the release includes 1920×1080 and 2560×1600 renders, and the player picks whichever is closest to each monitor. For a perfect fit on another size, render your own (see below) and drop the files into the folder.

## Why it's so light

- **Everything is pre-rendered.** `ascii_spin.py` does all the 3D maths once (lighting, bump-mapped craters, rings and their shadows) and saves each loop as character grids. Frame 0 is stored in full, and every later frame stores only the cells that changed. A whole planet is 25–530 KB, and all eleven at two resolutions come to 4.5 MB.
- **The player only copies what changed.** Each frame it applies a few hundred changed cells by memory-copying glyph tiles from a small pre-drawn font atlas, then repaints just those strips. The planet and the sky are separate windows, so the twinkling sky only repaints twice a second (or at full speed while a shooting star is crossing).
- **Only what's on screen is loaded.** Having eleven bodies to choose from costs disk space, not memory.
- **Paused means fully idle.** The animation timer stops, there's no polling, and focus changes arrive as a Windows event. That's 0% CPU.

Measured on a 20-thread laptop: about 2–5% of one core while animating, which is roughly 0.1–0.25% of the whole CPU, about 50–60 MB of RAM, and 0% while paused.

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
