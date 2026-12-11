# Frontier Lords

Enable **Frontier Lords** in the Crusader Mod Loader. Launch Stronghold Crusader Definitive Edition normally from Steam. Choose a fresh **Custom Skirmish**, **Multiplayer Skirmish**, **Extreme**, **Co-op** or **Co-op Extreme**. Add any of the four named custom lords to enemy CPU slots. You can play alone or invite a friend to a private lobby. Give each human and lord a start position and ready up. Every human PC needs the same Frontier release. Selecting the lords starts the controllers automatically. The match overlay shows the mode and how many Frontier controllers are active.

## The four custom opponents

| Lord | Specialty |
| --- | --- |
| The Salt Widow | Invests in armour production and recruits crossbows and pikemen when the right equipment is in stock. |
| The Copper Rider | Favors horse archers. A rider in contact with melee troops can lead its squad back to a reachable tile with more room. |
| The Bellfounder | Expands quarries and pairs crossbow defense with sappers for a breach. |
| The Orchard Keeper | Uses more late-game farm and bakery capacity and favors a ranged guard. He can send surplus food while retaining a reserve for his own population. |

Every Frontier opponent owns its settlement, pays for buildings and units, reads threats and can take part in relief and joint attacks. The engine's troop restrictions, peacetime, placement rules and available resources apply. During peace it builds, trades, stocks supplies and prepares defenses. After peace it recruits from its own population and treasury. A major siege can muster toward 300 field troops. There is no Frontier ceiling on army or wave size. A prosperous lord can keep recruiting after building space is exhausted. Home guards, ally relief and escort assignments are accounted for separately. Defensive crossbowmen have priority when the barracks, weapons and leather are available.

Prebuilt castles remains a game setting. The engine applies authored AI castle files to ordinary CPU seats. Each Frontier seat is registered as a player and develops its physical fortifications through construction orders. Its picker portrait and castle asset identify the lord. Its live layout adapts to the map.

## Teams, relief and long peace

Each distinct enemy team elects a leader. A lord explicitly linked to Luna or both models takes precedence. An explicit Terra link takes precedence over an unlinked seat. Within a tie, a configured eligible leader wins, then the lowest seat. A free-for-all lord leads its own party. The team leader publishes its strategic priority and enemy target. Each lord protects its own keep and decides how much it can afford to send.

Lords with surplus goods can supply food, building materials and equipment. A smith with iron can produce armour for an ally. A defender sizes relief against its field army, incoming pressure and home reserve. It can leave a guard and continue supplying an ally during repairs. Camps on opposing teams have independent plans and model sessions.

The planners survey a shared courtyard when every keep in the nearby group fits the configured distance. One member publishes a blueprint. Each builder receives the section nearest its own keep, including the access needed for its assigned tower. The survey tests gates and paths to the keeps, scores sites near ford approaches, and can reuse friendly walls, impassable banks and cliffs. A walkable ford stays an entrance to defend. Distant settlements plan their own perimeter. Lords reserve space before development crowds an approach. A healthy, growing economy can fund up to three outer stages, widening all sides or extending one district where geometry permits. Another ring requires a viable route and completion of the preceding enclosure.

## Frontier castle construction targets

These are the acceptance criteria for the layered castle planner. Check each stage against the structures and walkable routes present in the match.

1. **Keep enclosure.** Reserve room inside for the keep, granary, stockpile, armoury, barracks and marketplace, with routes between their entrances. Seal the perimeter with stone, functioning gates and verified impassable terrain. Establish a moat outside it and keep the gates usable. Start with a continuous wall and widen exposed sections toward five tiles as stone and space allow. Recheck the enclosure during play. A destroyed gatehouse or wall takes repair priority over further expansion and surplus towers.
2. **Tower positions.** Aim for four large, accessible towers on the keep perimeter with mounted ballistae. Place a lookout on both flanks of each main gate and another at the midpoint of each side without a gate. A four-sided castle with two gated sides has six lookout positions in addition to its four large towers.
3. **Manufacturing enclosure.** Build in affordable sections. The first continuous keep enclosure and usable gates have first claim on stone, followed by the manufacturing enclosure. Reserve space and walking access for missing essentials. Workshops can operate while wall construction is in progress. A secure first course allows manufacturing expansion while the keep still has optional towers, moat digging, garrison upgrades or thickening outstanding. Give workshops walkable aisles at least one tile wide. Two groups of two-by-three workshops separated by an aisle are one possible arrangement. Start with four large towers for mounted engines and crossbowmen. Use the same gate and lookout pattern, widen the wall toward five tiles, and dig the second moat after the first. On a long perimeter, detached towers must be reachable from the keep enclosure. Add workshop sections when this layer fills. Once the planned layers are funded and complete, spend surplus stone on reachable extra towers covering exposed approaches. Staff them with available archers early, then station crossbowmen as equipment, funds and recruits allow.
4. **Fields and mines.** Protect productive grassland and mines with separate enclosures when the economy can sustain them. A small number of towers with crossbowmen can protect workers and intercept fire raiders. Reserve legal quarry and iron-mine footprints plus worker and ox access before routing walls or moats. Record any site where terrain, resources or a gate crossing prevents part of the design.

## Optional host settings

The defaults work without a keypress or a pre-created adviser chat. The host reads `%LOCALAPPDATA%/CrusaderCaptain/frontier-teams.ini` before the match and supplies those rules to all its Frontier helpers. An authenticated Codex CLI on the host provides model advice. Each leader continues using its local controller between replies and when the adviser is unavailable. Guests receive game orders.

```ini
default=both
shared_distance=64
outer_margin=30
# Example overrides. Remove the initial # for the settings you want.
# team.2=luna
# team.3=local
# seat.4=luna
# team.2.leader=4
```

Select `local`, `luna`, `terra` or `both`. In both mode, routine strategy goes to Luna and terrain, expansion and urgent transitions can go to Terra. The controller handles immediate input, placement and defense. You can set both enemy teams to Luna or choose a different mode per team. Seat numbers are the engine's one-based player slots. `shared_distance` accepts 20–96 tiles along either map axis. `outer_margin` accepts 18–48 tiles as the preferred starting distance for an outer wall. Terrain and existing settlements affect the final route.

## Keep defense and muster recording in 2.4.1

Frontier lords retain a local melee screen alongside crossbows, stagger close volleys and keep ground shooters firing when a push is already in range. Forward crews wait for the required number of engineers and choose a clear construction tile beside the crew. The replay lists the guards selected when the field army musters and follows their identities in later frames. See the Copper�Warden investigation in the battle briefs for recorded outcomes.

## Frontier field tactics and production in 2.4.0

The four Frontier lords use local tactical observations even when their team has no adviser. An exposed enemy industry can draw a raiding party. A gate detachment requires a sustained opening with at most three defenders near the keep. The lord also checks whether the opponent can replace the garrison. Working recruitment buildings keep the detachment home unless the enemy has lost at least half its observed industry and a friendly siege force is present. The detachment can recall if defenders return.

Horse archers react to closing melee and covered firing positions. They survey a corridor for retreat, retain assigned garrison and escort duties, and track actual movement. Engineer-built portable shields can advance in front of a siege force under ranged fire. Catapults need two engineers, trebuchets three and a portable shield one. The battery orders an escort ahead of the engineers, measures damage to the target and checks passage before committing breach infantry. Extra wall courses can protect an exposed tower face using surplus stone. Worker gates, stairs, mineral deposits and fertile land constrain their placement.

Quarries request three ox tethers when the settlement can support them. A long haul with a sustained stone shortage can request a fourth. Iron miners carry their own ore. The lord protects deposits, checks mine footprints and preserves its forging reserve before selling surplus iron. A settlement with suitable fertile land can add dairy farms and a tannery to supply leather for its crossbowmen. During a long truce it can expand workplaces and plan outer fortifications once food and investment funds exceed its reserve. If a mill and several bakeries are running low on both wheat and flour, a limited wheat purchase can restart production. The in-game market determines actual costs.

The market keeps 200 planks before selling a full batch of excess wood. Building and repairs can draw from that reserve. The lord keeps stone for active construction, repairs and ammunition, and reserves iron for working smiths, armourers and allied demand. Surplus batches can pay for scarce supplies and recruits. The lord sells the most abundant available food above a population-sized reserve, increasing that reserve under attack and keeping some of each available type. The Orchard Keeper keeps a larger minimum reserve.

The Frontier tax controller reads the same monthly forecast as the keep. It aims for at least +1 below 100 popularity and accepts a neutral forecast at 100. A rise takes one tax bracket at a time. The gaps between brackets can leave a larger surplus. In two native trials, the idle campfire filled to 24 while the town had spare housing. Hiring a peasant opened a place for a new arrival. With space available, arrivals at 100 popularity were faster than at 90. Building workplaces, feeding the new residents and maintaining housing let the town increase the tax base. [Population trials and tax examples](../PlayerSkirmish/Battles/Battle%20briefs.md#population-and-tax)

Open the newest HTML file in `%LOCALAPPDATA%\CrusaderCaptain\Replays\Whole matches` to review the recorded lords together. Each game checkpoint updates that offline file. Individual seat recordings remain in the parent folder. To compare older recordings, open a new viewer and use **Open seat recordings** to select the files from the same match. Each seat shows where its own observations end.

Drag to pan and use the wheel to zoom over a tile. At tile scale the grid lets you inspect wall segments, gates, stairs, towers, troops and their owners. The survey distinguishes a recorded opening from unobserved ground. Click a decision on the economy graph or timeline to follow its formation on the map. The selected tick applies to the map, the orders and the accounts together.

The economy panel shows stock balances, popularity and its monthly forecast, production counters and market orders. An observed trade has matching changes in goods and treasury. A dispatched gift has a matching deduction at the donor. The ledger leaves other changes unclassified. The game exposes cumulative food production but no direct gross food-consumption counter.

The replay includes locally installed Firefly reference pictures for the five tower types, stone walls, crenellations, stairs and moat. Physical wall observations record tile type, height above ground and stair direction when the adjacent steps establish it. The recorder surveys terrain in strips from the start of the match and revisits known masonry every 100 controller steps. Click a tile to see its history. Legacy recordings show the detail available at the time.

For workplaces, scrub the same building to compare health, assigned staff, required staff and the native sleeping switch. Sleeping an industry releases its workers to the campfire. The recorder matches workers by live identity and reports observed motion and carried goods. The woodcutter’s work cycle can distinguish walking to a tree, chopping, processing and delivering timber. For other activities, the viewer shows the supported observation. A stationary worker may still be producing.

Defensive digging now starts along an actual wall frontage with room for a connected trench. The planner tests access to gates, workplaces and the dry bank with the proposed water treated as impassable. The earlier tower-offset planner could leave isolated rectangles near a future castle.

## Online peace time in 2.3.2

In Steam Multiplayer Skirmish, Extreme, Co-op and Co-op Extreme, the Frontier lords treat their starting armies as unavailable until the game's peace timer ends. During peace they can build the economy, buy supplies, construct walls, gates, towers and stairs, and survey dry ground for a future moat. Towers can stand empty at the end of peace. Once the countdown expires each lord reads the troops present, starts hiring as its economy permits and assigns available shooters, ballista crews and moat diggers. Even a small first group of shooters can man a reachable tower while leaving a guard at the keep. This applies automatically when the host selects a Frontier lord.

## Worker gates in 2.3.1

The four Frontier lords can give a castle or shared enclosure up to one gate on each wall side. They check routes to their farms, mines and other workplaces, and check the wall outline again before building a solo castle. A second gate on a quieter side can also serve a settlement whose workplaces are still inside the wall. Cliffs, water or narrow approaches can leave just one usable entrance. A separate farm or mining enclosure must have a route from each planned gate to the workplaces and back home.

When enemy troops or a siege engine approach one gate, the lord checks for a built, open entrance on a quieter side of the same enclosure. It waits for the threatened doorway to clear before closing it. Workers then use the game's own pathfinding. After the approach has been clear for 600 game updates, the lord reopens the gate it closed. The game can also close gates automatically as enemies approach.

In a native test, the same orchard farmer delivered through the east gate, switched to the north gate after the east was closed, and resumed using the east after it reopened. The controller kept the east gate open when the second gate was locked, both sides were threatened or the farmer was standing in the doorway. The test supplied troop sightings and used real workers, fortifications and gate orders.

## Peacetime defenses in 2.3.0

In a long truce the four Frontier lords survey a wall outline early and begin construction when food, stone and gold can sustain it. Outer lookouts cover approaches and a separate square tower can carry a ballista. In offline Custom Skirmish, during the final five game minutes, available starting shooters move onto outer lookouts while a reserve stays at the keep. If they fail to reach a lookout, the lord checks for another tower with stairs. With spare stone, the builder thickens standing exposed wall runs to two or three tiles, checking that adjacent ground stays connected and leaving gates and stairs open.

In offline matches with starting troops, existing spearmen and spare engineers can dig during peace. On suitable low ground they start small moat sections near the towers. Once the lord can spare the workers, they extend along standing walls, preferring sites that join existing sections. The gate approach, worker routes, planned masonry and productive ground stay dry. After the truce the lord can pay for additional diggers if its food, peasants, home guard and treasury permit it. The lord reserves two engineers per mounted ballista. Firefly documents both the player marking tool and engineer digging. [DE manual, section 8.6](https://store.steampowered.com/manual/3024040) · [Firefly's October patch notes](https://steamcommunity.com/app/3024040/discussions/0/599666256597257027/)

A lord with stable home defenses and a working economy can surround an exposed cluster of farms, mines or quarries with a separate gated wall. A lord that depends on market stone prices the whole enclosure and keeps gold for recruitment. It checks the routes to the workplaces and back to the settlement, places the gate first and checks the terrain after construction for gaps. Players reported using a similar combination of a tower over stone and a protected food oasis in the sixth co-op mission. [Co-op players' field reports](https://steamcommunity.com/app/3024040/discussions/0/596281849306813493/)

## Frontier barracks in 2.2.2

The controller checks the 15 stone that a barracks costs in Crusader DE. During a long truce the lord widens the site search when its first attempts near the keep fail. A lord with a timber shortage can still use a barracks to unlock crossbow recruitment when weapons, leather, gold and recruits are available. [Firefly's DE manual, Castle Buildings](https://store.steampowered.com/manual/3024040)

## Frontier field defenses in 2.2.1

Across the four custom lords, the first usable firing post can precede completion of the perimeter. The controller checks for a standing tower, a connecting wall and stair access, and keeps shooters assigned to the roof. The lookout is a preferred missile post. The square or round tower can mount one ballista. The controller assigns engineers to that engine, explicitly selects enemy catapults, and revisits a shot when repeated orders produce no observed damage. The game resolves each shot. Nearby defenders hold an inner reserve and may flank a siege train after contact if the route and force balance permit it.

Quarry expansion uses the outstanding stone work, workforce, local deposits and ox service. The market can finance stone with exports while protecting food and recruitment cash. During a food emergency the lord can sell spare stone and reduce rations. Battle reviews now include stone stocks and targets, quarries and ox tethers. Roster, team leadership and adviser selection follow the existing match defaults.

## Adding a future Frontier lord

1. Add the lord definition, castle asset, portrait and illustrated description under `CustomLords/<lord name>/`.
2. Register the same name and a specialty in `Shared/Game/FrontierLords.cs` and add the player-facing description in `ModLoader/packages.py`.
3. Give the lord personality-specific priorities as needed. Selecting a registered lord already supplies its seat controller, team election, adviser, peacetime economy, reinforcement and shared wall planning.
4. Run both test suites and add the new opponent to a native multiplayer fixture. Verify its own building and troop counters and its behavior in a team before release.

The standard release covers fresh skirmishes. Resuming saved Steam matches and campaign trails use separate game paths. The optional Six Keeps 1600 scenario has its own simulation and supported four-lord rosters. It uses a separate castle survey. The standard Frontier player-controller tests below cover ordinary game maps. The installer backs up retired project profiles when enabling Frontier. Firefly's stock roster is independent.

## Match briefs from this release

- **Normal game launcher.** With one human, all five routes reached a playable map. The Salt Widow started in Custom Skirmish, the Copper Rider in Steam Skirmish, the Orchard Keeper in Steam Extreme, and the Bellfounder in Co-op and Co-op Extreme.
- **Close Encounters, private Co-op Extreme.** One human started with Saladin and the Bellfounder. The Bellfounder connected on seat 3 and applied a live Luna decision. The game and the player controller agreed on the battlefield through frame 1,200.
- **Two model decisions on Border Patrol.** In separate native runs the Salt Widow had 52 residents, 52 gold, eight wood and zero stone. Luna and Terra both chose an economy milestone. Each decision reached the controller and the town added two woodcutters during the next 1,000 ticks. Terra’s explanation overstated the proximity of the enemy. The tactical controller still uses measured game distances.
- **Four allies, 10 minutes of peace.** The Bellfounder surveyed a shared enclosure with the Orchard Keeper at update 100. The Orchard Keeper adopted the plan at 120. At 13,500 the Bellfounder’s assigned section included 113 of his wall tiles and two from his ally. He sent his neighbor five blocks of stone at 15,700. All four waited to recruit until the truce expired. At update 40,000 their settlements had 129, 128, 90 and 103 buildings in roster order.
- **Four allies, short peace.** The original Salt Widow exhausted her timber and filled her housing. After the housing fix she hired 27 troops with the prebuilt option off and 23 with it on by update 16,000. Across four team/starting-castle combinations the human observer and four controller replicas passed 1,104 battlefield comparisons.
- **Long-peace development on Border Patrol.** Each lord reserved an outer route before its workshops filled the keep approaches. All four completed a first perimeter. By update 85,000 there were 157–170 buildings and 46–49 physical wall tiles at least 25 tiles from the keep in the four development runs.

### Strength benchmark

The initial 2.0 build of the Copper Rider played Crater Lake with 2,000 starting gold per seat, prebuilt enemy castles, seed 1234 and 30 minutes of peace. Local strategy was active. The engine recorded a defeat against the Iron Warden at update 139,750, against the Warden and Kestrel at 103,140, and against those two plus the Sapper at 101,910. The Rider recruited 25, 36 and 18 troops respectively. He repelled the first siege in the duel. His treasury and food reserve at the end of peace were both zero in that match.

In 2.0.2 Frontier lords use the neutral tax setting when food or popularity drops. During long truces they reserve gold before buying extra food varieties. Under the same conditions the Rider had 170, 711 and 582 gold when peace ended. He survived the Warden duel to the 160,000-update limit. Against two opponents he hired 64 troops and lost at update 100,650. Against three he hired 54 troops and lost at update 101,830. Those two defenses fell slightly sooner than in the first test. A victory against any of these configurations still needs to be demonstrated.

## Field armies and allied siege cover in 2.1.1

All four Frontier lords can lead or screen a siege. The Salt Widow protects her armour supply, the Copper Rider favors mounted support, the Bellfounder invests in quarry capacity, and the Orchard Keeper maintains a deeper food reserve. In a truce of at least ten minutes they survey nearby iron, stone and fertile terrain before choosing production. A lord with an armoury, functioning barracks and affordable supplies gives defensive crossbowmen priority. Population, gold, food and the game's recruitment rules determine how many soldiers it can maintain.

A major siege aims for about 300 troops against a defended castle. The lord can attack a weak target earlier, wait to accumulate a larger force, or send reinforcements to a siege in progress. The controller has no 500-troop selection or recruitment ceiling for Frontier lords. The nearest defensive shooters remain at home and reserves grow with the army. A fire raid uses a smaller detachment, looks for an exposed economic building and withdraws when it stalls or loses too many troops. The report distinguishes issued orders, units selected by the game, observed movement and target health.

When a team's siege train advances, an available Frontier ally can send ranged cover and a melee screen. Each helper orders its own soldiers. The election considers the size and distance of the supporting army and enemies near its own keep. A lone lord can allocate its own escort. Long-range engines require engineers, suitable ground and a target in reach. Builders use the game's ordinary selection, equipment and map controls. These decisions run automatically in the existing Custom Skirmish and multiplayer controllers.

## Reproducing match checks

```powershell
py -3 -B -m unittest discover -s Tests -v
py -3 -B -m unittest discover -s ModLoader -v
py -3 -B Tests/FrontierMatchProbe.py --ticks 16000
py -3 -B Tests/FrontierMatchProbe.py --online --teams split --prebuilt on --peace-minutes 30 --ticks 78000
py -3 -B Mods/PlayerSkirmish/play.py --frontier "The Copper Rider" --map "Crater Lake" --peace-minutes 30 --opponents 1 --report rider.json
```

The native probe starts a human observer and four real Frontier helper processes on a six-start map. It checks shared state, separate settlements, recruitment before and after peace, and the prebuilt setting on an ordinary CPU. A second physical Steam client is a separate end-to-end check.

In Frontier benchmark matches, `--terra` requests a decision from the elected leader’s Terra session at each checkpoint. The replay records who supplied each plan. For a test of the deterministic local controller, omit `--terra`. In live games, replies arrive asynchronously. A mobile, ranged or heavy focus influences uncommitted recruitment after paying for the keep guard, siege crew and allied escorts.


## Local controller synchronization in 2.4.2

The local four-lord controller follows the host's native game clock, including frames where the engine holds time without setting its pause or skip flags. Held frames drain pending native commands without issuing another AI decision. The host checks clock agreement on every local controller report and keeps the exact battlefield checks before applying audited orders. The DLL and helper install together as version 2.4.2.

The Reedwater Fords 1600 regression match used the 40,000-player / 3,000-bot Deathmatch preset with all four Frontier lords and native Baldwin. All four reached victory at native tick 26,171, with 264 matching replica comparisons and continued commands beyond 23,998. The test included 16 unflagged held host frames.


## Coordinated local autosaves in 2.4.3

Local multi-lord matches keep the autosave interval selected in the lobby: off, 5, 10 or 20 minutes. The host writes the normal Saves/autosave.msv snapshot after all controllers agree on the native clock and battlefield. Independent native autosave timers are disabled only in the copied local-controller settings; the lobby preference stays unchanged.

Snapshots are written to a sibling native .msv file and replace the normal autosave atomically after successful writing and unchanged clock/state checks. A failed or partial write keeps the previous valid autosave and retries later. The next controller audit is also forced. The existing 2.4.2 clock protection remains active.
