# Crusader game interaction API

Use the shared C# sources when writing a BepInEx mod or a controller that runs its own copy of the Windows x64 Crusader DE 2.8.2 simulation. Mods can read the battlefield, issue normal player inputs, and interpret orders without carrying their own table offsets or packet parser. Declarative custom lords use the game's `.lordjson` and `.aivjson` formats. A lord with custom decision code needs a controller running its registered seat.

| Area | Entry points | Where to call them |
| --- | --- | --- |
| Game data | `Battlefield.Buildings()`, `Army(includeLords)`, `GameWorld.TryReadTile`, `PlayerEconomy`, `GameWorld.ReadScore()` | On the simulation thread after a tick. Building and army lists are managed copies in native slot order. |
| Player actions | `BuildOption.Catalog`, `PlayerOrders.Build`, `Recruit`, `Buy`, `Sell`, `SetTax`, `TroopOrder` | On the replica that controls the acting seat. The seat argument identifies the player registered as local. |
| Offline play | `OfflineSimulation.BeginSetup`, `LoadMap`, `Start`, `Step` | In a helper process that owns the native simulation and a separate working directory. |
| Online play | `SteamLobby.Current()`, `OrderBatch.Pack`, `Validate`, `Dispatch`, `Apply` | Read the Steam lobby on the UI thread before start. Exchange and apply simulation orders at the frame boundary. Private TCP play also uses `OrderBatch`. |

## Look up maps and lords from Python

Run from the repository root. Each map keeps its source (stock, user or workshop) and full path. Files with the same name in different folders remain distinguishable. The lord catalog reads editable project folders by default. Pass the installed profile's CustomLords directory to inspect installed lords instead.

```python
from Shared.catalog import custom_lords, map_files
from Shared.game import default_profile

maps = map_files()
border_patrol = next(m.path for m in maps if m.source == "stock" and m.path.stem == "Border Patrol")
installed = custom_lords(default_profile() / "CustomLords")
for lord in installed:
    print(lord.profile.stem, list(lord.read_profile()), [c.name for c in lord.castles])
```

Map enumeration reads filenames. In a simulation, `GameWorld.LoadSkirmishMap` returns the engine's decoded map size and seat assignments.

## Include the API

From the repository root, `Shared.game.api_sources()` returns the paths to compile with your C# sources. Set `offline=True` for the offline harness, `online=True` for native order batches, and `steam=True` for the Steam lobby reader. Use the x64 .NET Framework compiler with `/unsafe` and the installed game's managed assemblies. Offline custom-lord JSON loading also references the framework's `System.Web.Extensions.dll`. `Shared.game.MANAGED` lists the baseline references. The Steam reader also needs `com.rlabrecque.steamworks.net.dll`. See the [offline compiler invocation](../Mods/PlayerSkirmish/play.py) and the [plugin and peer builds](../Mods/CaptainDuel/setup.py). These are source-level interfaces compiled into each consumer.

The game and order methods verify the native build on first use. To check it explicitly, call `GameBuild.RequireSupportedModule()` after the simulation loads. The check hashes the loaded DLL before the battlefield reader follows build-specific tables. When adding support for a new game build, verify table layouts, structure sizes, and order behavior against that binary before changing the supported hash.

## Read a settlement and place a building

This example runs in a tick callback. The controller gets `localSeat` from match setup. Create the reader and orders once per match. Pass the proposed tile in native map coordinates.

```csharp
using Crusader.Game;

var board = new Battlefield();
var orders = new PlayerOrders(localSeat);
var woodcutter = BuildOption.Find("woodcutter");

// Inside the tick callback with the current PlayStateReturnData* hud
var economy = new PlayerEconomy(hud);
EngineInterface.LogicDebugInfo tile;
if (economy.Stock(Enums.Goods.STORED_WOOD_PLANKS) >= 5 &&
    GameWorld.TryReadTile(x, y, out tile) && tile.structure_layer == 0)
    orders.Build(woodcutter, x, y);

// On a later tick, confirm the result from the game.
bool placed = board.Buildings().Exists(b => b.Owner == localSeat &&
    b.Type == (int)woodcutter.Structure && b.X == x && b.Y == y);
```

Submit a placement once, then check subsequent observations before retrying. Terrain suitability, ownership, occupancy and cost can affect the result. A placement tool ID differs from a completed structure type. For example, the woodcutter uses mapper 51 and appears as structure 3. The catalog pairs the two for every building in the manual skirmish menu. Building observations include slot ID, owner, type, position and health. Army observations cover the controller's military type filters. Pass `true` to include lords. Soldiers expose current and maximum health and elevation. Track a soldier by serial across ticks because the engine can reuse a slot.

`PlayerEconomy` copies all 25 HUD goods slots plus gold, population, housing, popularity, free peasants, food, tax rate and game clock. The HUD belongs to the local seat. To change taxes in a headless controller, call `OpenKeep`, issue `SetTax` on the following tick, then `CloseKeep` a few ticks later and check `PlayerEconomy.TaxRate`. For other players, query observable buildings, troops and the seat-indexed match score. Coordinates use the native 800-wide array. `TryReadTile` returns false outside that array. Within it, inspect the tile's terrain and path fields for the active map. The [1600 terrain editor](../Mods/LargeMaps/README.md) translates between a project coordinate and an 800-wide editing window.

## Share a defensive perimeter

Call `TeamEnclosure.Plan(home, alliedKeeps, enemy, buildings, readTile)` with a current building snapshot and the eligible same-team CPU keeps. A null result selects the lord's individual layout. Reserve the tiles reported by `Reserved(x,y)` during economic construction. In an enclosure, permanent terrain fills part of the boundary, and a friendly gate, tower or standing wall can satisfy existing wall work.

Future player controllers sharing a team should use one coordinator's plan and the same list of participating builder seats. Each consumes only `WorkFor(ownSeat, activeBuilders)`. This assigns each site to the nearest participating keep and breaks ties by seat number. Native CPU lords contribute their existing defenses and continue following their AIV. A lord supplies and pays for its own player orders. Recheck construction in the simulation and call `TryBypass` if a later obstruction blocks the contour.

## Recruit, move and engage

Call `orders.Recruit(Enums.eChimps.CHIMP_TYPE_ARAB_SLINGER, 1)` when the match rules permit hiring. Use the current match's peacetime, recruitment building, gold and peasant availability. Low-level game actions can accept requests that a locked UI panel would suppress. Costs, selection and command effects can be checked on subsequent ticks.

To move a group, create `new TroopOrder(localSeat, soldiers, x, y)` from a fresh army observation. To engage a specific unit, pass its current slot ID as the last argument. Advance the order once after each tick and supply its `MouseX` and `MouseY` to the next tick until `Complete` becomes true. One gesture uses the local player's selection and cursor. Serialize gestures with building or wall-drag input. The [Captain's order handler](../Mods/PlayerSkirmish/Orders.cs) reads confirmed selections before the right click and tracks arrivals by serial.

## Offline match lifecycle

1. In a dedicated helper, resolve the game's managed assemblies and set the native DLL directory. Call `BeginSetup(streamingAssets, workDirectory)` to get the engine's match settings.
2. Set starting positions and rules, apply the setup, register seats, and call `CustomLord.Register(seat, lordType, team, profilePath, castlePath)` for each custom CPU opponent after `EngineInterface.InitAIVLoading()`. The [working skirmish runner](../Mods/PlayerSkirmish/Match.cs) shows the registration order.
3. Call `LoadMap(mapPath, seed)`, check the returned map size and seat assignments, then call `Start(seed)`. Each helper process owns one match.
4. Call `simulation.Step(mouseX, mouseY, afterTick)` for each update. Use `-1, -1` for an idle cursor. The HUD and selection pointers are valid inside the callback. Copy values you want to retain. When the setup has peacetime, use `simulation.TryReadPeaceTimer(out remainingClockTicks)` after stepping to observe the countdown and add it to the current HUD clock. A false result means this frame supplied no timer. Read the score to detect a lord's death.

From the checkout or the extracted player ZIP, this starts a reproducible offline game and saves its events and final score.

```powershell
py -3 -B Mods/PlayerSkirmish/play.py --seed 1234 --ticks 3600 --report match.json
```

## Steam and private play

`SteamLobby.Current()` returns a managed snapshot of the active lobby, or null when unavailable. Read its map, local seat, host seat, member names, teams, ready flags and selected custom lords before launch. Seats are 1–8. An unassigned Steam ID can resolve to -1 during setup. The [Steam match coordinator](../Mods/CaptainDuel/SteamCaptain.cs) validates the final assignments and runs the Captain peer on the host.

For a synchronized controller, run decisions once on the owning replica. Capture its outgoing native chores after each tick using `OrderBatch.Pack`. The native buffer ends with a negative length. A packed batch contains a sequence of little-endian payload lengths, a destination byte (0 for broadcast or 1–8), and payload bytes. An empty batch is valid. Bind the sender seat to the peer established during the handshake. `OrderBatch.Apply(batch, sender, localSeat)` validates the complete batch, filters by destination and feeds the engine. `Dispatch` takes a callback to inspect the delivered payloads independently of the engine. Deliver remote seats in the agreed order before the next tick. The sender already ran its own input.

| Path | Implementation and boundary |
| --- | --- |
| Captain Duel | Shipped matches use Steam lobbies through [SteamCaptain](../Mods/CaptainDuel/SteamCaptain.cs), [lobby frames](../Mods/CaptainDuel/LobbyFrames.cs) and [Steam orders](../Mods/CaptainDuel/SteamOrders.cs). [PrivateLobby](../Mods/CaptainDuel/PrivateLobby.cs) is a hardened legacy TCP adapter retained for tests. |
| Six Keeps LAN or VPN | [WideCoop](../Mods/LargeMaps/WideCoop.cs) uses the [authenticated lobby](Online/AuthenticatedLobby.cs) and [framed stream](../Mods/CaptainDuel/DuelWire.cs) over direct TCP. The host can select an IPv4 interface with `--bind`. The invite authenticates both peers and each direction has its own sequenced HMAC frames. Map, checkpoint and order data are unencrypted. |
| Six Keeps Steam | [SteamWideLobby](../Mods/LargeMaps/SteamWideLobby.cs) and [SteamWideBridge](../Mods/LargeMaps/SteamWideBridge.cs) use Steam between machines. Each WideCoop child connects to its own loopback bridge. |
| Mod downloads | [Loader sync](../ModLoader/README.md) handles build and package matching, restart and rejoin before play. |

For adviser integration, the [War Room publisher](../Mods/PlayerSkirmish/WarRoom.cs) exports versioned per-match terrain, economy, units and buildings. The [adviser](../Mods/PlayerSkirmish/adviser.py) returns posture and recruitment focus. The controller owns tick-by-tick orders.
