# ascii planets

spinning ascii planets on your desktop. windows 10 / 11.

| | |
|---|---|
| ![earth](docs/earth.gif) | ![jupiter](docs/jupiter.gif) |
| ![saturn](docs/saturn.gif) | ![sun](docs/sun.gif) |

## install

1. grab `AsciiPlanets.exe` from [releases](../../releases/latest)
2. open it, hit `[ install ]`
3. click the `@` in your tray to pick a world

windows may say *"windows protected your pc"*. it's a small unsigned app, so click *more info*, then *run anyway*.

## what's in it

```
sun  mercury  venus  earth  moon  mars
jupiter  saturn  uranus  neptune  pluto
```

each with its moons and bits: the moon going around earth, jupiter's moons
casting shadows, saturn's rings, pluto and charon, and so on.

- one world per screen, any screen size
- pauses itself when windows cover it, so it's light on your pc
- `[x] colors` off for plain white-on-black
- uninstall from settings > apps

## build it yourself

```
pip install -r requirements.txt
python ascii_spin.py all --w 1920 --h 1080 --no-mp4 --out worlds
player\build.bat
```

`ascii_spin.py` draws every frame ahead of time as text. the player just plays it
back, swapping only the characters that change.
