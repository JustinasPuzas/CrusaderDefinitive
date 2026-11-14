# The March Marshal

The Marshal builds a trading town behind a gatehouse, two flanking towers and a stone curtain. During peacetime he sells iron and surplus goods, sets taxes through the keep and stocks food. At the end of the game's countdown he hires a field army, retains a home guard and sends the rest toward the opposing keep. Each recruitment decision counts the troops still alive. A missile-heavy enemy draws assassins, swordsmen and mounted archers. Armour calls for crossbows and leather armour. Siege engines increase the share of mobile hunters.

## Pick him as an opponent

Choose **The March Marshal** for an AI seat in a fresh Custom Skirmish or regular private lobby. The loader entry installs his profile and adaptive controller together. At match start the host runs his strategy on the selected seat. You keep your settlement and can build and command troops normally. The Marshal uses the lobby map, teams, starting supplies and peacetime. Each friend in a private lobby needs the packages for the adaptive lords in that match.

## Play with a friend

1. Enable **The March Marshal** in the Crusader Mod Loader on both Windows PCs. The friend release includes it. Use Stronghold Crusader DE 2.8.2.
2. Launch the game on both PCs. On the main menu open **Private March Marshal 2v1** with **F5**. One player hosts and shares the invite code and their reachable LAN or VPN IPv4 address.
3. The second player enters the address and code and selects **Join as ally**. Each friend commands a settlement. The host runs the Marshal in a third native simulation. The match uses **Border Patrol**, normal starting supplies, ten minutes of game peacetime and TCP port **37283**. A fresh invite starts a new match.

[Private match menu](evidence/private-menu.jpg)

In a regular private Steam skirmish, **F6** hands the local human settlement to the adaptive controller. Press it again to take over. This mode uses the lobby's map, teams and peace setting and consumes one human seat. To play alongside or against the Captain, enable Captain Duel and put both lords in their own AI seats. Choose their teams in the lobby. The F5 match gives both friends their own settlements.

The standalone lord ZIP contains the native March Gate blueprint and army preferences for a game using only custom lord files. The adaptive player builds its own fortifications. In a regular match it can plan a shared enclosure around nearby allied CPU keeps.

## Picker verification

In a windowed Custom Skirmish on Border Patrol, a human on seat 1 selected The March Marshal for seat 2. The actual game picker started his helper. Changing taxes at the human keep left the Marshal in command of his own economy. By game clock 3,500 the Marshal had recruited 13 troops. With Captain Duel enabled, the human again changed taxes on seat 1, the Marshal recruited 16 troops on seat 2 by clock 3,500, and the Captain ran on seat 3. Both tests used an isolated profile with an offline Steam identity. [Three-seat picker](evidence/picker-roster.png)

The reproducible picker probe runs the shipped helper for 8,500 frames with the human building a granary. It repeats the test with the Captain on seat 3. In one run the human recruited zero, the Marshal recruited 19 and the Captain recruited 32. All three simulations agreed across 18 audits.

## Recorded matches

Two independent player-seat simulations played the local Captain controller on Border Patrol. Both used the ordinary starting goods setting, fairness 3, prebuild off, no external adviser and ten minutes on the native peace timer. Both replicas checked their battlefield clocks and hashes throughout play.

| Engine observation | Seed 1234 | Seed 2026 |
| --- | ---: | ---: |
| Engine clock at peace end | 24,001 | 24,001 |
| Residents / treasury at peace end | 81 / 3,297 | 80 / 3,304 |
| Food produced by peace end | 446 | 464 |
| Gatehouses / towers / wall tiles | 1 / 2 / 24 | 1 / 2 / 24 |
| Troops recruited before peace end | 0 | 0 |
| Troops recruited by the end | 194 | 299 |
| Gold acquired by the end | 14,766 | 21,325 |
| Highest sampled force within 40 tiles of the Captain's keep | 70 | 108 |
| Result | Captain defeated at clock 55,276 | Captain defeated at clock 79,439 |

In the first duel, 19 of 38 observed enemy fighters were missile troops at clock 33,019. The Marshal shifted his recruitment mix. At the final sample he had 37 assassins, 24 Arabian swordsmen and 17 mounted archers. An earlier exchange left him with 54 field troops and 22 observed losses at clock 29,501. Two thousand ticks later he had 69 field troops, with the engine recruit counter up from 64 to 79.

In a separate drill, the opposing settlement bought Arabian swordsmen after one minute of peace. The Marshal saw six armoured fighters at clock 2,530 and switched to crossbow recruitment. By clock 3,501 his field army included five crossbowmen. [Armour drill report](evidence/armour-drill.json)

The siege drill pitted the Marshal against the native Iron Warden with prebuilt castles enabled and ten minutes of peace. The Marshal had recruited zero when peace ended at clock 24,001. He switched to siege hunters when he saw two ballistas at clock 24,365. At clock 42,001 the Warden had four ballistas and five fire ballistas, and the Marshal fielded 53 assassins and 27 horse archers. [Siege drill report](evidence/siege-drill.json)

The [first report](evidence/captain-1234.json) and [second report](evidence/captain-2026.json) contain the native score, timer transitions, doctrine changes and battlefield samples. Production and recruitment are cumulative engine counters. Treasury and population are current HUD values. Field counts exclude the lord, engineers, miners and portable shields. Losses count previously sampled fighter serials missing from a later census; a fighter recruited and killed between samples can be missed. The game can create fighters outside the recruit counter, so living field strength and recruitment have separate columns.

In the three-seat private test, the packaged Marshal helper played seat 2 and the two allies each built a granary through ordinary input. All three simulations passed the clock and battlefield audits through 30,000 frames, including a 20-frame pause. Peace ended at clock 24,001. At clock 29,981 the Marshal had earned 8,109 gold, produced 634 food and recruited 68 troops. [Three-seat test log](evidence/private-2v1.txt)

The packaged controller also ran in two windowed game clients on one PC, using separate profiles and a loopback connection. F5 opened the private menu. A test harness bypassed Steam initialization, entered the invitation details and sampled the host's engine counters. At clock 24,000 the Marshal had one gate, two towers, 5,585 gold acquired, 457 food produced and zero recruits. By clock 30,000 he had recruited 67 troops and had 78 living field units. Both windows recorded the same battlefield hash at frame 30,000. Closing the guest window returned the host to the menu, stopped the helper and freed TCP port 37283. The on-screen host and join buttons, a second invitation, and play across separate PCs or Steam accounts remain unverified. [Two-client game log](evidence/private-gui.txt)

In the native custom lord picker test, the Marshal built four towers and three gates by the end of peace. He had recruited no troops at that point. Against an idle settlement, he had recruited 89 troops and built six towers by clock 90,001. [Native custom lord report](evidence/picker.json)

## Build and reproduce

Run these commands from this checkout's root with Python 3 and the Windows x64 .NET Framework compiler installed.

~~~powershell
py -3 -B Mods/MarchMarshal/marshal.py package
py -3 -B Mods/MarchMarshal/marshal.py picker-probe
py -3 -B Mods/MarchMarshal/marshal.py private-probe
py -3 -B Mods/MarchMarshal/marshal.py lord-probe --report marshal-picker.json
py -3 -B Mods/MarchMarshal/marshal.py siege-drill --report marshal-siege.json
py -3 -B Mods/MarchMarshal/marshal.py duel --opponent armour --peace 1 --ticks 24000 --report marshal-armour.json
py -3 -B Mods/MarchMarshal/marshal.py duel --seed 1234 --peace 10 --ticks 130000 --report marshal-match.json
~~~

The package command writes both ZIPs under `dist/MarchMarshal`. The private probe uses the executable from the built ZIP. Each process uses its own temporary save directory. The duel uses the Captain in this checkout. Use `--captain-root` to compare a different checkout. The report records the Captain source checksum. Game time and match outcomes may vary between runs. The shared game API supplies the battlefield reader, player orders, tile queries, score and multiplayer order parser.
