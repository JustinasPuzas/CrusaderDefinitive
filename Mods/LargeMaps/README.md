# 1600 terrain editor for Crusader DE 2.8.2

The F8 toolbar lets you paint a continuous 1600-wide diamond with Crusader's grass and dirt brushes. The editor renders one 800-wide window at a time. Overlapping windows refer to the same tiles. Save a `.clterrain` project to keep the entire world, or export the current window to a standard 800-wide `.map`. A single playable 1600 battlefield still needs native simulation, rendering and save-format changes.

## Using the editor

On this PC, the existing BepInEx loader can load the plugin. To install or reinstall it from the project directory:

```powershell
py -3 -B Mods/LargeMaps/editor_plugin.py --install
```

1. Start the game after installation. Open Map Editor and create a blank map, or save your current map first. Press **F8**.
2. Choose **New terrain project** and confirm. Select the smallest grass or dirt brush in the ordinary editor. The initial window starts at world (400, 400), so the centre is already near the old coordinate limit. The toolbar reports the world coordinates of your last stroke.
3. Use **East**, **West**, **North** and **South** to shift the editor window by 200. Painted cells carry across the overlap. Use **Centre** to return to the original view.
4. Click **Save project**. To continue in another session, open F8, choose **Latest saved project** or enter its path, then **Reopen project**. The default directory is `Maps/LargeTerrain` under the game's user data directory.
5. **Export current 800 .map** writes the current view to the regular user Maps directory. That file opens in the normal editor. The full project stores grass and dirt on flat ground. Buildings, other terrain types, troops and cross-window gameplay are outside this version.

To remove the toolbar, run `py -3 -B Mods/LargeMaps/editor_plugin.py --remove` and restart the game. Saved projects remain on disk.

## Native checks

From the project directory on 64-bit Windows, run:

```powershell
py -3 Mods/LargeMaps/probe.py --geometry
py -3 Mods/LargeMaps/probe.py --terrain
```

The geometry check compares the stock 800 routines with the expanded 1600 routines. The terrain check uses three fresh processes. The first paints 153 world tiles with the native editor and saves the terrain project. The second reopens it, reads two views from the native terrain layer, and exports an 800-wide map. The third reopens that map through the native editor loader and checks the edited cells and an untouched neighbour. All outputs from this check are temporary.

Both checks require 64-bit Python and the supported game installation. Pass `--game "path to game"` if Steam library discovery misses it. The terrain and editor initialization probes and the plugin installer also use the Windows .NET Framework 4 compiler.

## What works

The geometry experiment copies three routines from the hash-checked installed DLL into its own process. It redirects their working memory, adjusts the dimension-dependent operands, and calls the routines with storage for the requested size. Nothing is installed in the game. The game uses a diamond inside the square coordinate space. Widening the diamond from 800 to 1600 increases its packed position count from 320,800 to 1,281,600.

The experiment checks every square coordinate against the expected diamond, checks the row and reverse lookup tables, and verifies that each of the four camera rotation tables visits every packed position exactly once. It checks that tiles near the far east and south edges are marked as interior. The editor initialization check separately shows that the unmodified editor returns the requested logical size for both 800 and 1600.

## Integration boundary

On this build the coordinate table builder starts at DLL RVA `0x4bc10`, the packed terrain border initializer at `0x59a90`, and the routine that populates the reverse row lookup at `0x50190`. The module still has ordinary simulation code that directly reads its original globals and assumes width 800. For example, lookup code at `0x10f0d` checks the first coordinate against 799 before the multiply at `0x10f2e`.

The toolbar uses native brush actions in local viewport coordinates. The terrain document stores one brush value per world tile in diamond row order. Reopening or moving the window rebuilds it from that document and replays up to 128 native brush commands per tick. Camera and simulation coordinates within each exported map are local to its 800-wide window.
