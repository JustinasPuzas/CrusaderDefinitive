# The Captain

The Captain plays a local human seat against the Iron Warden. Add the Kestrel and the Sapper as allies with `--opponents 2` or `--opponents 3`. The controller polls the player's HUD, spends the player's resources, places buildings, recruits mercenaries, selects groups and issues orders. The installed game engine handles placement restrictions, production, movement, damage and the opposing lord. The simulation runs in a separate Windows process without a Steam login or a lobby.

Double-click **Play Skirmish.cmd** in the project root to run a match and open its tactical replay. **Mods/PlayerSkirmish/Warden skirmish.html** is a recorded match you can watch immediately. The replay samples troop and building positions. Use the milestone menu to jump to the first attack or the result.

## Command line

To compare strategies over a bounded interval from one frozen native save, use the [snapshot CLI and device runbook](<../../Captain battles/Remote verification runners/Runbook.md>) in a repository checkout. The Player Skirmish release ZIP omits the runbook. These diagnostic runs cannot advance full-match progression.

From the project root, run the following in PowerShell.

~~~powershell
py -3 .\Mods\PlayerSkirmish\play.py --seed 1234 --ticks 150000 --report match.json --replay battle.html
~~~

The launcher checks the F: library and the local Steam library folders. Use `--game` to select a different installation. It requires 64-bit Windows, Python 3.8 or later, the Windows .NET Framework compiler, the supplied lord pack and the tested 2.8.2 game binaries. It compiles the controller into a temporary directory using the installed game assemblies. It checks the native DLL fingerprint because the read-only building and troop layouts are version-specific.

The [battle briefs and recorded matches](Battles/Battle%20briefs.md) cover the opening rush, the Warden siege and the 15- and 30-minute build-up trials.

## Peacetime and training matches

Use `--peace-minutes 15` or `--peace-minutes 30` to set the game's multiplayer peace timer. The Captain can build workshops and fortifications during peace. He waits for the native recruitment lock to expire before hiring or sending troops. For a match with multiple enemies, he gathers a home garrison before dispatching his first assault. Reports include an economic and military snapshot every 6,000 ticks and a separate snapshot when peace ends.

~~~powershell
py -3 .\Mods\PlayerSkirmish\play.py --opponents 3 --peace-minutes 30 --terra --ticks 240000 --report peace.json --replay peace.html
py -3 .\Mods\PlayerSkirmish\play.py --map "Crater Lake" --build-from-scratch --opponents 3 --replay open.html
~~~

Border Patrol, prebuilt enemy castles, 2,000 gold per seat and zero peacetime are the defaults. All opponents share a team. Use `--war-chest` for the equal 10,000-gold starting preset. `--terra` requires a configured adviser chat. The simulation waits for its reply at turn checkpoints and records each applied plan. Run one live-advised match at a time on a host. Unadvised matches can run independently.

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
