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

For Frontier Lords, the **Captain Trainer** Astra chat sets strategy, reviews replay evidence and decides which changes to integrate. Delegate implementation and deeper research to specialist chats. **Copper Rider siege match trials** owns native experiments and records the build, settings, native score and replay for each run. Other chats can analyze those recordings while the runner tests the next candidate.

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

```powershell
py -3 -B -m unittest discover -s ModLoader -v
py -3 -B -m unittest discover -s Tests -v
py -3 -B ModLoader/build_releases.py
```

The release builder writes the friend loader, standalone Captain installer, offline player tool, Frontier Lords pack and legacy Hard Lords archive to `dist/`. Warden Skirmish and Six Keeps read their original opponent assets from the checkout. The installed Steam game and Windows player profile are common to all worktrees. Use the test suite’s temporary installs for development.
