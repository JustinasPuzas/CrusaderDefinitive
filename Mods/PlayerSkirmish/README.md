# The Captain

The Captain plays the local human seat against the Iron Warden on Border Patrol. The controller polls the player's HUD, spends the player's resources, places buildings, recruits mercenaries, selects groups and issues orders. The installed game engine handles placement restrictions, production, movement, damage and the opposing lord. The simulation runs in a separate Windows process without a Steam login or a lobby.

Double-click **Play Skirmish.cmd** in the project root to run a match and open its tactical replay. **Mods/PlayerSkirmish/Warden skirmish.html** is a recorded match you can watch immediately. The replay samples troop and building positions. Use the milestone menu to jump to the first attack or the result.

## Command line

From the project root, run the following in PowerShell.

~~~powershell
py -3 .\Mods\PlayerSkirmish\play.py --seed 1234 --ticks 150000 --report match.json --replay battle.html
~~~

The launcher checks the F: library and the local Steam library folders. Use `--game` to select a different installation. It requires 64-bit Windows, Python 3.8 or later, the Windows .NET Framework compiler, the supplied lord pack and the tested 2.8.2 game binaries. It compiles the controller into a temporary directory using the installed game assemblies. It checks the native DLL fingerprint because the read-only building and troop layouts are version-specific.

## Interactive play

To issue the orders yourself, or let a chat agent issue them through a terminal, start an interactive match.

~~~powershell
py -3 .\Mods\PlayerSkirmish\play.py --interactive
~~~

The simulation pauses between commands. `status` displays stocks, buildings, troop locations and nearby enemies. `step 900` advances time. In a tested opening, `build granary 256 396` and `build post 280 395` placed those buildings. After peasants arrived, `recruit slinger 5` hired five mercenaries. `move all 337 409` sent the currently available soldiers across the map. `engage all X Y` targets an enemy soldier near the specified tile. Type `help` for the full list, `auto` to hand over the rest of the match to the controller or `quit` to finish early.

## Opponent and objectives

- One local human seat against the Warden with his prebuilt fortress. The map and starting rules stay fixed when changing the seed. In-game timing can also introduce variation between matches.
- The Captain uses simulation coordinates and terrain to position his gate, towers and walls. He buys food when short, trades surplus materials and pays for his army. An optional visual adviser runs through **Start Terra Adviser.cmd** on the host. It sends a schematic tactical map and army counts to a signed-in Terra chat roughly once per minute. In accelerated offline simulations, the battle can advance too quickly for a reply to remain current.
- The Captain recognizes an assault when at least eight enemy soldiers including a siege engine, or ten including three pikemen or swordsmen, are within 75 tiles of its keep. It marks the attack cleared after 1,800 ticks with at most two troops in that area. These thresholds are the controller's observation rule.
- The Captain can raid before the first siege. Horse archers can break away from melee contact, and recruitment shifts toward counters to the rival’s units. Larger late attacks retain a home guard. The counterattack arrival event requires five soldiers from a confirmed counterattack order within 65 tiles of the enemy keep.
- Match outcomes and recruitment totals come from the engine. A time limit can end the run while both lords are alive. JSON reports include events, input settings, goods produced and buildings lost. Siege milestones describe the autonomous controller's observations while it has command. Passing `--replay` adds sampled battlefield frames.

The building and unit observations use field layouts cross-checked against this local build. [SHCDE Script Extender API](https://rawra-stronghold-crusader.gitlab.io/shcde-script-extender/api/SHCDESE.API.GameUnitManagerAPI.html)
