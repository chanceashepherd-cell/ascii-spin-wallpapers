```
                                      .
       .                                                                     %o.
                   .                  +         ___                                         '
                   .. :::,.:=======::.,:\\______---______//
 a          ..:-=++*===:++==*+*******\\\****=======,,-::...///
         ,:=+**=:-=+oa#############\\+*+*******+====---:::,.. //.
       ,-+**+,:+a########o*+=---,\\#ao***+++*******++==--::,,.  //+-::.
      .-++*-.+########*-,,,,,,..\#@%%@%aoo**+++++++++===--::,,.   /.,,,..
      .-*+*,,#######a:,,,,,.   (#%%@@@%%%#ao****++++===---::,,.    )...... ..
       ,=**=.o######a,,,,,    (@%%@@@@@@%###aao*+++===---::,,..     )......... ..
        ,-+*=,+######*:,,,.   (@@@@@@@@@%@%#aaooo**++===--::,,.     )   ........  ...
          ,=+*-:+#####a+:,,,. (%@@@@@@%@@@%%####aoo*++==--::,..     )      ........  ..,,
            .:++=-=*#####o=:,,(o#%@@@@@@@@%###aaoo**++==-::,,.      )        ....,:==,=*+-,
               .:=+=-=+a####a+(:,*a#%%@@%%%%%%#aao*++==--::,..      )     ....+*#####o.=**=,
                  .,:=+==++o####a*+-:,*ooa####aaooo**++==-:,.      )   .,,,,,:a#######,,*+*-.
                       .:-===++*oa####o*+--:,++*++++==--::,.      \..,,,,,,-*########+.-*++-.  .
                            .::-+/=++**o#####aoo+++=----,,,,,,,,\\,---=+*o########a+:,+**+-,
                                  ./:--+==+++*+*oo###########################ao+=-:=**+=:,
                                     ///---::,-=-+=-==+++=+**\*******+*==++:===*++=-:..
                                        //------.  ------\\:,.::=======:.,::: ..
                                                ---

```

# ascii planets

spinning ascii planets on your desktop. windows 10 / 11.

### [`[ download AsciiPlanets.exe ]`](https://www.chanceshepherd.com/downloads/AsciiPlanets.exe)

<table>
<tr>
<td><img src="https://www.chanceshepherd.com/photos/AsciiPlanets/earth.gif" alt="earth"><br><sub>earth, and the moon going around it</sub></td>
<td><img src="https://www.chanceshepherd.com/photos/AsciiPlanets/saturn.gif" alt="saturn"><br><sub>saturn, its rings, titan</sub></td>
</tr>
<tr>
<td><img src="https://www.chanceshepherd.com/photos/AsciiPlanets/jupiter.gif" alt="jupiter"><br><sub>jupiter's moons casting shadow dots</sub></td>
<td><img src="https://www.chanceshepherd.com/photos/AsciiPlanets/sun.gif" alt="sun"><br><sub>the sun, with a planet in transit</sub></td>
</tr>
</table>

## install

1. download `AsciiPlanets.exe` (one file, ~11 mb)
2. open it, hit `[ install ]`
3. click the `@` in your tray to pick a world

windows may say *"windows protected your pc"*. it's a small unsigned app, so click *more info*, then *run anyway*.
uninstall any time from settings > apps.

## worlds

```
sun       sunspots, a corona, a planet passing in front
mercury   craters and rays. the sun's glare in the corner
venus     swirling clouds. spins backwards
earth     real continents, clouds, sea ice. the moon goes around it
moon      maria, craters, tycho's rays. a tiny earth in the sky
mars      ice caps, olympus mons, valles marineris. phobos and deimos
jupiter   belts, the red spot. four moons casting shadow dots
saturn    rings with the cassini gap, the hexagon. titan and friends
uranus    tipped on its side, thin rings, five moons
neptune   the dark spot, faint rings. triton going backwards
pluto     the heart. charon
```

## the app

<img src="https://www.chanceshepherd.com/photos/AsciiPlanets/welcome.png" width="300" alt="welcome window"> <img src="https://www.chanceshepherd.com/photos/AsciiPlanets/picker.png" width="260" alt="picker window">

one world per screen, any screen size. `[x] colors` off for plain white-on-black.
it stops completely when your windows cover it.

## how it works

```
ascii_spin.py  -->  every frame as text  -->  AsciiPlanets.exe  -->  your desktop
(3d math, once)     (only what changes)       (tiny player)         (behind your icons)
```

all the heavy lifting happens once, ahead of time. the player just swaps the few
hundred characters that change each frame.

## build it yourself

```
pip install -r requirements.txt
python ascii_spin.py all --w 1920 --h 1080 --no-mp4 --out worlds
player\build.bat
```

made by [chance shepherd](https://chanceshepherd.com).