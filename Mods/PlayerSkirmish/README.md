# The Captain

The Captain plays a local human seat against the Iron Warden. Add the Kestrel and the Sapper as allies with `--opponents 2` or `--opponents 3`. The controller polls the player's HUD, spends the player's resources, places buildings, recruits mercenaries, selects groups and issues orders. The installed game engine handles placement restrictions, production, movement, damage and the opposing lord. The simulation runs in a separate Windows process without a Steam login or a lobby.

Use `--frontier "The Copper Rider"` to run the selectable Frontier player controller in the same match harness. The playable names also include The Salt Widow, The Bellfounder and The Orchard Keeper.

Double-click **Play Skirmish.cmd** in the project root to run a match and open its tactical replay. **Mods/PlayerSkirmish/Warden skirmish.html** is a recorded match you can watch immediately. The replay samples troop and building positions. Use the milestone menu to jump to the first attack or the result.

The four Frontier controllers share the mineral, tower, siege and cavalry routines. The Copper Rider benchmark records the population, idle peasants, wheat and flour, gold, monthly tax, garrison and force composition at each review. The installed multiplayer controller uses the same player code. Online peace postpones troop orders until the engine releases the army.

Open the replay’s fortification key for tower and masonry pictures. The inspector shows the selected tile’s observed height and stairs, or the selected building’s health, staff and workers at that point in the match. New reports store these values. Older reports can still show recorded structures and troops. The locally installed game supplies the optional picture references.

## Command line

From the project root, run the following in PowerShell.

~~~powershell
py -3 .\Mods\PlayerSkirmish\play.py --seed 1234 --ticks 150000 --report match.json --replay battle.html
~~~

The launcher checks the F: library and the local Steam library folders. Use `--game` to select a different installation. It requires 64-bit Windows, Python 3.8 or later, the Windows .NET Framework compiler, the supplied lord pack and the tested 2.8.2 game binaries. It compiles the controller into a temporary directory using the installed game assemblies. It checks the native DLL fingerprint because the read-only building and troop layouts are version-specific.

The [battle briefs and recorded matches](Battles/Battle%20briefs.md) cover the opening rush, the Warden siege and the 15- and 30-minute build-up trials.

## Frontier towers and supplies

Frontier lords can build gates on different sides for workers. Under siege, the lord can close a threatened gate if its doorway is empty and another exit on the same ring is open and clear. [Worker gate behavior and test](../CaptainDuel/README.md#worker-gates-in-231)

In offline matches that supply starting troops, each Frontier lord can post shooters on outer lookouts before peace expires, widen exposed wall runs with surplus stone, dig low-ground moat patches with eligible troops and build a separate gated district around an exposed resource cluster. Replay reviews report the observed water, wall reinforcements, lookouts and artillery towers. [Frontier field defenses](../CaptainDuel/README.md#peacetime-defenses-in-230)

The Frontier barracks uses its native price of 15 stone, and a crowded settlement searches farther from the keep for a first site during long-peace matches. The four Frontier controllers build a large firing tower with an adjoining wall and stair before completing a long perimeter when the terrain and treasury permit it. Lookouts give missile troops the greatest height advantage but have little room. Archers and crossbowmen can take these posts. The larger square and round towers can mount a ballista. The controller assigns engineers, picks an enemy catapult by unit ID ahead of a trebuchet or infantry, and records changes in the target's health. The native engine resolves range, movement, line of fire and damage. In a stationary single-shooter test, both the archer and crossbowman hit at 47 tiles. Neither fired at the tested 51–56 tile distances. The observation did not establish the lookout bonus. [Crusader Definitive Edition manual, sections 8.3–8.7](https://store.steampowered.com/manual/3024040) · [Player discussion of tower range](https://steamcommunity.com/app/3024040/discussions/0/529855118245535832/) · [Player reports of shots falling short](https://steamcommunity.com/app/3024040/discussions/0/571542703540718995/)

Each lord budgets stone for unfinished works, responds to a sustained shortage with quarry and ox capacity, and trades surplus goods through its market. A food emergency releases spare stone for bread and reduces rations. Home defense compares the strength and health of nearby units, holds a reserve and can send a small flanking party against exposed siege engines after contact. The local engagement and reserve logic draws on the approach used in other RTS bots. [0 A.D. Petra defense manager](https://github.com/0ad/0ad/blob/master/binaries/data/mods/public/simulation/ai/petra/defenseManager.js) · [OpenRA squad manager](https://github.com/OpenRA/OpenRA/blob/bleed/OpenRA.Mods.Common/Traits/BotModules/SquadManagerBotModule.cs)

## Peacetime and training matches

In Steam lobbies, starting troops become available after peace. During the countdown a Frontier lord prepares the castle, supplies and moat sites. Tower garrisons, ballista crews and digging parties require troops present after the countdown. [Online peace time](../CaptainDuel/README.md#online-peace-time-in-232)

Use `--peace-minutes 15` or `--peace-minutes 30` to set the game's multiplayer peace timer. The Captain can build workshops and fortifications during peace. He waits for the native recruitment lock to expire before hiring or sending troops. For a match with multiple enemies, he gathers a home garrison before dispatching his first assault. Reports include an economic and military snapshot every 6,000 ticks and a separate snapshot when peace ends.

~~~powershell
py -3 .\Mods\PlayerSkirmish\play.py --opponents 3 --peace-minutes 30 --terra --ticks 240000 --report peace.json --replay peace.html
py -3 .\Mods\PlayerSkirmish\play.py --map "Crater Lake" --build-from-scratch --opponents 3 --replay open.html
~~~

Border Patrol, prebuilt enemy castles, 2,000 gold per seat and zero peacetime are the defaults. All opponents share a team. Use `--war-chest` for the equal 10,000-gold starting preset. The legacy Captain’s `--terra` option requires a configured adviser chat. For a Frontier benchmark, add both `--frontier "The Copper Rider"` and `--terra` to request a dedicated Terra session. A Frontier benchmark without `--terra` uses the local controller. The simulation waits at each strategic checkpoint and records the applied plan in the replay. Run one live-advised match at a time on a host. Unadvised matches can run independently.

## Interactive play

To issue the orders yourself, or let a chat agent issue them through a terminal, start an interactive match.

~~~powershell
py -3 .\Mods\PlayerSkirmish\play.py --interactive
~~~

The simulation pauses between commands. `status` displays stocks, buildings, troop locations and nearby enemies. `step 900` advances time. In a tested opening, `build granary 256 396` and `build post 280 395` placed those buildings. After peasants arrived, `recruit slinger 5` hired five mercenaries. `move all 337 409` sent the currently available soldiers across the map. `engage all X Y` targets an enemy soldier near the specified tile. Type `help` for the full list, `auto` to hand over the rest of the match to the controller or `quit` to finish early.

## How the Captain plays

When enemies have to build their castles, he recruits a group of assassins once the lobby permits it and sends reinforcements toward the next surviving enemy lord. Against a prebuilt fortress he looks for walls and moats near a gate, assigns troops to open a crossing and sends assassins through it. For a prebuilt duel with peace he stocks crossbows and leather armour, then pays to turn available peasants into crossbowmen once recruitment opens. Against several prebuilt fortresses he first assembles ranged defenders at home. Horse archers can break contact with nearby melee troops.

He places iron mines on deposits and farms on oasis tiles. He plans a gate and two flanking towers against the nearby terrain. He trades surplus supplies and adjusts taxes to attract peasants before recruitment opens. The offline ladder records how many troops and how much food, gold and population survive each siege.

Terra receives a schematic battlefield map and the current economy and army counts. In a live game the optional adviser runs asynchronously. Offline, `--terra` pauses at decision checkpoints and records the orders to fortify or attack and the preferred troop mix. The controller handles recruitment, building placement and individual troop orders. On an open start the scripted assassin rush takes precedence. A match that reaches its tick limit with opposing lords alive is reported as unresolved.

The building and unit observations use field layouts cross-checked against this local build. [SHCDE Script Extender API](https://rawra-stronghold-crusader.gitlab.io/shcde-script-extender/api/SHCDESE.API.GameUnitManagerAPI.html)
