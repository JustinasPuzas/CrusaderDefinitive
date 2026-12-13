# Crusader Definitive

Open **Crusader Mod Loader.cmd** to manage mods and launch Stronghold Crusader Definitive Edition. Enable **Frontier Lords** once, then add your custom opponents in the normal game picker. The [Frontier project notes](Mods/CaptainDuel/README.md) cover the four lords, match modes, team leadership and castle planning. The [loader guide](ModLoader/README.md) covers installation, downloads and rejoining.

| Directory | Put your work here |
| --- | --- |
| [ModLoader](ModLoader) | Desktop launcher, package discovery, installation and Steam lobby sync |
| [CustomLords](CustomLords) | Editable lord definitions, castle layouts and portraits |
| [Mods](Mods) | One directory per mod or tool, including Captain Duel, Player Skirmish and Large Maps. Place importable DLL or ZIP packages directly in this folder. |
| [Shared game API](Shared/README.md) | Read maps, lord assets, terrain, troops and economies. Place buildings, move troops, step offline games and synchronize multiplayer orders. |

The current playable Frontier roster is the Salt Widow, Copper Rider, Bellfounder and Orchard Keeper. Each selected enemy seat runs a player controller throughout the match. The roster and specialties live in [FrontierLords.cs](Shared/Game/FrontierLords.cs). The [project notes](Mods/CaptainDuel/README.md#adding-a-future-frontier-lord) describe how to add another member. Ordinary imported custom lords and Firefly lords keep their existing behavior.

## Working in parallel

Open one of the sibling `agent-…` directories as your working folder. Each is a full Git worktree with its own files, index and `codex/agent-…` branch. Commit changes in that worktree. From `main`, review the branch, run the tests, and merge it when ready. A clean worktree can pick up merged changes with `git merge --ff-only main`.

```powershell
# From the main checkout
git worktree list
git diff main...codex/agent-loader
git merge codex/agent-loader

# Create another sibling checkout for a new task
git worktree add -b codex/map-tools ../agent-map-tools main
```

## Verify and package

### Concurrent Windows simulations

Use `python -B Tests/HeadlessSoak.py` for a **build-only** check of four simultaneous launchers.
It prints the diagnostics directory on D: and warms the compiler cache. Headless slots use
`D:\CrusaderHeadless` for private work, temporary files and cached builds. Each launch needs
at least 2.5 GiB of free physical RAM. Frontier sessions and local team plans are shared only
within a match. Automatic replays are disabled unless `Tests/FrontierMatchProbe.py --replays`
is requested, which keeps them inside the match folder.

Coordinate all native matches through the shared native trials queue. During an exclusive
reservation on `WinSta0\Default`, run `python -B Tests/HeadlessSoak.py --native` from the
checkout. It runs two Captain benchmarks, one Frontier match with four peers and a 1600-wide
write, march and resume sequence. It repeats Captain and Frontier across a wall-clock second.
Check `summary.json` and the individual `runner.log` files. A pass requires overlapping native
processes, matching repeat results, at least 15% average system idle during the mixed batch,
no top-level window shows and unchanged file names, sizes and write times in the game install,
LocalLow and CrusaderCaptain. Unrelated desktop activity can affect these measurements.

For individual runs, use `Mods/PlayerSkirmish/play.py --headless`, `Tests/FrontierMatchProbe.py`
or `Mods/LargeMaps/probe.py --match --size 1600`. Add `--lockstep --seed 1234` for synchronized
regression starts. Captain lockstep implies headless mode and excludes live advice, terminal
input and automatic browser opening. Use distinct D: output paths for simultaneous reports.

### Test suites and releases

```powershell
py -3 -B -m unittest discover -s ModLoader -v
py -3 -B -m unittest discover -s Tests -v
py -3 -B ModLoader/build_releases.py
```

The release builder writes the friend loader, standalone Captain installer, offline player tool, Frontier Lords pack and legacy Hard Lords archive to `dist/`. Warden Skirmish and Six Keeps read their original opponent assets from the checkout. The installed Steam game and Windows player profile are common to all worktrees. Use the test suite’s temporary installs for development.
