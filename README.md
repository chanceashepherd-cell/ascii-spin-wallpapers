# ASCII Spin Wallpapers

Spinning ASCII-art Earth and Moon live wallpapers for Windows: one per monitor, no Wallpaper Engine or Lively needed, and close to zero CPU.

| Earth | Moon |
|---|---|
| ![Earth](docs/earth.gif) | ![Moon](docs/moon.gif) |

*(The GIFs are cropped and slowed down. The real thing is full-screen at 15 fps.)*

## What's in it

**Earth**
- Real continent outlines, sampled from a 1 km land/sea mask, with a tilted axis and gentle side lighting
- Cloud bands that drift and change shape (tropics plus the mid-latitude storm tracks), with arctic sea ice and a faint atmosphere halo

**Moon**
- Dark maria roughly where the real ones are
- About 270 craters with bump-mapped shading, plus Tycho and Copernicus with bright ray systems
- Fixed sunlight, so a soft terminator sweeps across features as it turns

**Both**
- A twinkling star field, a shooting star now and then, and a seamless loop (40 s Earth, 60 s Moon)

## Using it

1. Download or clone the repo, or grab the ready-to-run zip from **Releases**.
2. Build the player by double-clicking `player\build.bat`. It uses the C# compiler that ships with Windows, so nothing needs installing.
3. Run `player\AsciiWallpaper.exe`. The `player` folder already holds `wallpaper.ini` and both `.asciiloop` files, and the release zip is laid out the same way. You can move the folder anywhere, as long as it stays together.
4. To stop it or change it, right-click the **@** tray icon:
   - **Pause**
   - **Start with Windows**
   - **Edit settings**
   - **Reload**
   - **Exit** (puts your normal wallpaper back)

If Wallpaper Engine is running, quit it first, or the two will fight over the desktop.

### Settings (`wallpaper.ini`)

```ini
DISPLAY1 = earth_1920x1080.asciiloop   # which animation goes on which monitor ("primary" also works)
DISPLAY2 = moon_2560x1600.asciiloop
pause = focus                          # focus | maximized | never
```

| `pause =` | Behaviour |
|---|---|
| `focus` (default) | Animates only while the desktop itself is focused. Click any app and it freezes, which is how Wallpaper Engine's "pause when another app is focused" works. |
| `maximized` | Keeps animating, but pauses a monitor while a maximized or fullscreen window covers it. |
| `never` | Always animates. |

## Why it's so light

- **Everything is pre-rendered.** `ascii_spin.py` does all the 3D maths once and saves each loop as character grids. Frame 0 is stored in full, and every later frame stores only the cells that changed. The whole Earth loop is 229 KB.
- **The player only copies what changed.** Each frame it applies about 150–250 changed cells by memory-copying glyph tiles from a small pre-drawn font atlas, then repaints just those strips. The globe and the sky are separate windows, so the twinkling sky only repaints twice a second (or at full speed while a shooting star is crossing).
- **Paused means fully idle.** The animation timer stops, there's no polling, and focus changes arrive as a Windows event. That's 0% CPU.

Measured on a 20-thread laptop with both monitors running (1920×1080 plus 2560×1600): about 2–5% of one core while animating, which is roughly 0.1–0.25% of the whole CPU, about 60 MB of RAM, and 0% while paused.

The player is a single small C# file (Win32 + GDI, .NET Framework 4, no dependencies). It parents its windows into the desktop's wallpaper layer behind the icons (the `WorkerW` window), using layered child windows so it also works on Windows 11 24H2+. If Explorer restarts or the display layout changes, it reattaches itself.

## Making your own

```bash
pip install -r requirements.txt
python ascii_spin.py earth --w 1920 --h 1080         # writes earth_1920x1080.asciiloop + .mp4
python ascii_spin.py moon  --w 2560 --h 1600 --period 90 --scale 1.2
python ascii_spin.py moon  --preview 0.3              # one PNG, 30% of the way through the loop
```

- `--period` is seconds per rotation.
- `--scale` is character size.
- `--fps` is the frame rate.
- `--no-mp4` skips the video.

The MP4 is the same animation as a seamless looping video, which is handy for previews or other wallpaper apps.
