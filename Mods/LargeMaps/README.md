# Large Terrain Editor 0.2.0 for Crusader DE 2.8.2

Paint a 1600- or 3200-wide terrain project through a movable 800-wide native editor view. Each project uses one set of world coordinates. The visible window can be exported as a normal 800-wide map. The Steam skirmish generator exports 800-wide maps. Six Keeps Crossing has its own tactical window for full-width matches.

## Play Six Keeps Crossing

Choose **Twinwall March 1600** in a private Steam Co-op lobby for two human keeps against four custom lords. The Sapper and the March Marshal build one eastern curtain around two keeps, with a gate each. The Iron Warden and the Kestrel each build a private castle. The tactical view colors the walls by their current owner. To test construction, movement, saves and both seats locally, run `py -3 -B Mods/LargeMaps/twinwall_build.py --check-wide`. The separate 800-wide edition opens in the stock game. [Twinwall March 800](Twinwall%20March.md)

**Thornwatch Marches** (seed 91) gives the host marsh causeways and the allied keep a raised summit. Trees grow individually and in small stands among stone, scrub and shrubs. The four opponents occupy wooded approaches or rocky spurs. Choose it in **Landscape** or select **Thornwatch Marches 1600** in a Steam lobby.

**Reedwater Fords** has three shallow crossings and groves along the river bends. **Caravan Wells** follows a road between farmable oases with iron at the northern stop and quarry stone at the southern stop. The generator lays down the landscape, reserves routes, places frontier resources and then builds the starting economies. Each allied player in a 2v4 receives two home districts.

In the mod loader, choose a **Landscape** in the **Skirmish Map Generator** for a stock 800 map, or in **Six Keeps Crossing** to play one of the 1600 scenarios. To roll a new wide layout, run `py -3 -B Mods/LargeMaps/play_wide.py --landscape thornwatch --size 1600 --seed 91` and change the seed. The direct co-op invite carries the landscape and seed. Each published Steam scenario has its own saves.

Double-click **Play Six Keeps 1600.cmd** in the project root. Select your four blue archers with **Select army** or drag a rectangle around them. Right-click just beyond the dotted x=800 line to send them across. The starting archers are at x=775–778. **Home** returns to the garrison, **Whole map** shows the six keeps, the wheel zooms and middle-drag pans. **Save** writes the match. Relaunch the same size and seed and choose **Yes** to continue.

The launcher requires Windows, Python 3 and the installed DE 2.8.2 game. The Iron Warden, Kestrel, Sapper and March Marshal use the project's custom lord profiles and castle layouts. A fresh solo game gives you the Captain's profile as your ally. Keep positions and oasis shape vary with the seed. Each defender receives two home resource districts and each opposing seat gets one. The generator compares the teams' resources after reopening the native map.

### Play with a friend

For private Steam invites, share **Crusader Mod Loader - Steam.zip**. Choose **Host 1600 through Steam** in the Six Keeps guide. Your friend can install the scenario from the lobby after launching with the same loader. The same tactical battlefield also supports direct LAN play. [Steam lobby instructions](Steam%20Co-op.md)

To build the shareable Steam package from this checkout, run `py -3 -B Mods/LargeMaps/steam_build.py "dist/Six Keeps Steam 1600.zip"` with the supported game installed. Share one copy of that ZIP with both players so their assets and runtime hashes match.

Both players need the same release and game version. Open **Host Six Keeps Co-op.cmd** and send the printed invite to your friend on the same LAN. They open **Join Six Keeps Co-op.cmd** and paste it. The mod loader also has **Host LAN co-op** and **Join LAN co-op** in the Six Keeps details. The host sends the map, including edits, to the ally. Each player gets their own keep, four archers and their own construction and recruitment controls. Use **Home** to return to your keep. Use **Save** to checkpoint both seats. To resume, host the same size and seed, choose to continue and send the new invite to the same ally.

Hosting defaults to 1600. To host 3200, run `& ".\Host Six Keeps Co-op.cmd" --size 3200` in PowerShell. Add `--seed 17` to use a different layout. The invite contains a fresh secret as well as the size and seed. Share it privately. Direct TCP listens on all IPv4 interfaces on port 37842 by default. Use `--bind` with the host's LAN or private VPN address to choose one interface. Both players need the updated launcher and engine. The direct protocol authenticates both players and checks each frame for changes, but does not encrypt the map or orders. Steam matchmaking uses a separate game mode.

Each co-op checkpoint contains the starting map and that player's command history alongside a native save. When you resume, both clients replay to the checkpoint and compare their restored soldiers and buildings before opening the tactical windows. Longer matches take longer to restore.

The mod loader's **Six Keeps Crossing → Play 1600 map** opens the same window. **Edit Six Keeps 1600.cmd** opens the full-width map for that seed. Choose Oasis, Tree, Quarry stone or Iron and drag on the ground. **Save map** reopens the edited map in a second process to check its six keeps before replacing it. The previous file is saved as `six-keeps.map.bak`. Start a new match to play your edited map. A saved match carries its own terrain.**Play Six Keeps 3200.cmd** launches the 3200 version. Add `--seed 17` on the command line to choose another layout. To edit 3200, run `py -3 -B Mods/LargeMaps/play_wide.py --size 3200 --edit`.The opening test places a hovel and granary, advances the native simulation for 10,000 ticks and requires positive population and food, all five AI settlements to have expanded, and all six keeps to survive. Full-match AI behavior and competitive balance remain unverified.
From the project root:

```powershell
py -3 -B Mods/LargeMaps/play_wide.py --size 1600 --seed 42
py -3 -B Mods/LargeMaps/play_wide.py --size 3200 --seed 42
```

Maps and saves are kept under `%LOCALAPPDATA%/Crusader Mod Loader/Six Keeps Crossing/<size>/<seed>/`. Co-op checkpoints are kept separately under `co-op-host` and `co-op-ally`. Use the matching launcher for these native files. To repeat the two-client test, run `py -3 -B Mods/LargeMaps/check_coop.py --size 1600` or use `--size 3200`.

## Update from 0.1.2

1. In your existing game, press F8 and choose **Save project**. Note the displayed project path and close Crusader normally when you are ready.
2. From the checkout containing this release, run `py -3 -B Mods/LargeMaps/editor_plugin.py --install`. This compiles and replaces only the terrain plugin DLL in the existing BepInEx folder. Restart the game and open the map editor.
3. Press F8, choose **Latest saved project** or enter the old path, then **Reopen project**. If the previous session closed with unsaved edits, look for `Recovery.clterrain` in the same folder. To keep a named copy, reopen the recovery file, change the filename in the panel and choose **Save project**. A 0.1.2 grass/dirt project opens directly. Its first save over the old path leaves a byte-for-byte copy beside it with a `.v1.bak` suffix. New files use the 0.2.0 format. To use the backup with 0.1.2, copy it to a fresh filename ending in `.clterrain`.
4. To remove only the toolbar after closing the game, use `py -3 -B Mods/LargeMaps/editor_plugin.py --remove`. The installer and remover do not touch terrain documents.

## Editing

Save any ordinary editor map before choosing **New terrain project**. Choose 1600 or 3200. To move the F8 panel, hold the left mouse button on its **Drag to move** title bar and release it at the new position. The panel remembers its position across launches. To move the terrain view, use the direction buttons to pan by 200 tiles. **Centre** returns to the middle. With the toolbar hidden, a compact status control shows tool restrictions and can reopen it.

Use the game's ordinary brush controls for grass/oasis, dirt, land, stones, quarry boulders, iron, river, ford, scrub grass, individual trees and supported shrubs. Brush sizes 1 through 9 use the native mapper. Trees place one engine object per click or drag sample even with a large brush selected. A brush must fit within the editable diamond and current window; shift the window for edits near its edge. Native tree and terrain sprite variants can vary after reconstruction; saved positions, action order and resource types are the project data. An object whose trunk is outside the loaded view is reconstructed when its trunk enters the view.

**Undo last stroke** removes the last click or drag and rebuilds the view. Undo history lasts for the open session. **Save project** writes the full terrain project. **Export current 800 .map** saves just the visible view to the game's Maps directory. **Save and return to ordinary editor** saves the project, exports that view and lets you continue working on the 800 map using the ordinary editor. Make buildings, scenario settings and gameplay changes in that ordinary map. Those edits belong to the export.

## Reproduce the checks

From the repository root on 64-bit Windows with a supported game installation:

~~~powershell
py -3 -B Mods/LargeMaps/probe.py --terrain --timeout 90
py -3 -B Mods/LargeMaps/probe.py --geometry --size 1600 --size 3200 --timeout 90
py -3 -B Mods/LargeMaps/probe.py --native-width --timeout 90
~~~

These run separate processes with temporary save paths. The terrain check uses the managed mapper click/drag calls used by the editor and checks native readback. It paints at both sides of world x=799/800 or 1599/1600, and at x=1500 or 3100, undoes a drag, reopens in overlapping views, rotates four ways and reopens a native 800 export. Readback covers wood, quarry stone, iron, farm ground, river and ford. The checks do not automate a physical mouse or verify the appearance of the GUI.

The geometry check runs copies of three audited engine routines with their own expanded storage. It verifies every coordinate in the diamond and all four rotation permutations. Width 1600 has 1,281,600 packed positions and uses 41,018,800 bytes for the experiment. Width 3200 has 5,123,200 positions and uses 163,953,200 bytes. This excludes the simulation's terrain, pathfinding and rendering buffers.

### Single-map simulation and serialization limits

The native-width check uses the **unmodified** engine. It requests the given width, places six keeps, paints a tile, writes a normal multiplayer map, reloads it, starts a skirmish, reads back keep positions and issues a movement order when a human unit exists.

| Requested width | Click and packing result | Keeps at requested positions | Movement result |
| --- | --- | --- | --- |
| 800 | Farm flag present at (500,399) | 6/6 | Selected unit reached (325,381) |
| 1600 | (900,399) and (100,400) share native offset 160500; no farm flag from distant click | 2/6 | Selected unit failed to reach (900,399) after 3200 ticks |
| 3200 | (1700,399) and (101,401) share native offset 161300; no farm flag from distant click | 0/6 | No human unit available for a movement order |

The native editor and skirmish loader returned the requested width at all three sizes. The saved oversized files still use a simulation with aliased tile coordinates. Without a relocation of the backing layers, a large size field and a radar header cannot provide world-addressable playable terrain or a seeded six-player battlefield at those widths.

For this DLL build the packed coordinate builder starts at RVA 0x4bc10, the terrain border initializer at 0x59a90 and the reverse lookup builder at 0x50190. A normal simulation path checks x and y against 799 at 0x10f0d and 0x10f21 and indexes a fixed grid with stride 800 at 0x10f2e. Native editor initialization at 0x5bccc iterates 320,800 packed positions. The managed renderer also declares RAW_MAP_SIZE=800, an 800Ã—800 height map and a 640,000-byte debug layer. These subsystems still need full-width integration before enabling skirmish export at 1600 or 3200.


### 1600 native relocation experiment

Run `py -3 -B Mods/LargeMaps/probe.py --relocated` on the supported Windows build.
The probe requires a writable `D:` drive for temporary files and cached builds.
This starts a disposable native editor process. It verifies distant grass clicks and
unchanged neighbors through the game's mapper and tick, places six owned keeps,
and checks that four archer stamps turn into live units. The in-game F8 plugin
uses its existing 800-wide viewport. The tactical launcher installs these changes in its own process.

The native inspector reads expanded layers by original layer RVA.
`WideRuntime.Open(plan)` builds the coordinate tables once after editor initialization.
`Layer(stockRva, requiredBytes)` returns the same buffer to a native save-section
binder in that process. The stock geometry builders are restored immediately after
constructing the private grid so stock reload paths can rebuild their own storage.
The native AI resource scan uses 320×320 coarse cells and enlarged queues.
A grass click at (1520,800) saved in the map and produced two resource counts
of 1 on skirmish load. The adjacent unpainted coarse cell at (1515,800) read 0.
The game computes navigation links from each interior tile of the initial flat
world. A distant open cell has eight links and component 1. Full AI economy
behavior and component updates after changing the terrain still need validation.

### Reproduce the crossings

`probe.py --match --size 1600 --timeout 120` writes the map, starts the 2v4 skirmish, sends the ordinary ground right-click through native selection, and follows all four soldier IDs. A third process opens the resulting match save and checks all six keeps and the soldiers on the far side. Use `--size 3200` for the x=1600 crossing. `--ground-order` runs a separate test for exact final formation positions at 800 and 1600. `--wide-save --size 3200` exercises the native serializer and loader with markers in all 25 expanded tile sections.

`play_wide.py --check --size 1600 --output <new-folder>` also exercises the tactical window's projection, box selection and right-click on the seeded map. The same check runs at 3200. Both sizes use private, enlarged native file buffers. Seed 42 passed on both widths, including saved soldier identities, positions and six occupied keeps. The width check on the stock engine above is a baseline.
