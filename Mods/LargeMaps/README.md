# Large Terrain Editor 0.2.0 for Crusader DE 2.8.2

Paint a 1600- or 3200-wide terrain project through a movable 800-wide native editor view. Each project uses one set of world coordinates. The visible window can be exported as a normal 800-wide map. **Full-width skirmish gameplay is still experimental and fails the native acceptance checks below.** The separate procedural skirmish generator currently targets 800.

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
This starts a disposable native editor process. It verifies distant grass clicks and
unchanged neighbors through the game's mapper and tick, places six owned keeps,
and checks that four archer stamps turn into live units. The in-game F8 plugin
uses its existing 800-wide viewport. The experiment has no installation entry point.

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

### Ground orders on the 1600 map

Run `py -3 -B Mods/LargeMaps/probe.py --ground-order --timeout 90` from the
repository root. It runs the stock 800 control and the experimental 1600 map.
Each starts with an editor-created map, launches a six-keep skirmish in a fresh
process, selects four archers and feeds a ground right-click through the native
selection and tick entry points. A third process reloads the resulting match.

On DE 2.8.2, clicking (826,794) gave the archers 81, 79, 80 and 77 planned
steps at tick 100. All four crossed x=800 and reached their individual formation
tiles by tick 1297. The match save restored the same soldiers on those tiles
and all six keeps. The Unity window and rendering remain outside this test.

### Native resource brushes on the 1600 map

Run `py -3 -B Mods/LargeMaps/probe.py --resources --timeout 90` to compare
stock 800 with the experimental 1600 world. The test plants an individual tree
(action 41) and uses size-five quarry (12) and iron (16) brushes near each of
six keeps. Two additional districts exercise high x and high y. At width 1600
their tree coordinates are (1508,808) and (784,1508).

Each mineral brush produces the stock 41-tile diamond and leaves its outer
ring untouched. All eight native trees, 328 quarry tiles and 328 iron tiles
survive separate editor load, skirmish start and match save/load processes.
The skirmish AI resource scan counts wood 24, stone 328 and iron 328 at their
expected world cells. These checks cover simulation data. The distant mineral
tiles still reported a zero ground graphic in the isolated wide editor.
