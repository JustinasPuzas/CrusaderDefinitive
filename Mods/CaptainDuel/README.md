# Frontier Lords

Enable **Frontier Lords** in the Crusader Mod Loader. Launch Stronghold Crusader Definitive Edition normally from Steam. Choose a fresh **Custom Skirmish**, **Multiplayer Skirmish**, **Extreme**, **Co-op** or **Co-op Extreme**. Add any of the four named custom lords to enemy CPU slots. You can play alone or invite a friend to a private lobby. Give each human and lord a start position and ready up. Every human PC needs the same Frontier release. Selecting the lords starts the controllers automatically. The match overlay shows the mode and how many Frontier controllers are active.

## The four custom opponents

| Lord | Specialty |
| --- | --- |
| The Salt Widow | Invests in armour production and recruits crossbows and pikemen when the right equipment is in stock. |
| The Copper Rider | Favors horse archers. A rider in contact with melee troops can lead its squad back to a reachable tile with more room. |
| The Bellfounder | Expands quarries and pairs crossbow defense with sappers for a breach. |
| The Orchard Keeper | Uses more late-game farm and bakery capacity and favors a ranged guard. He can send surplus food while retaining a reserve for his own population. |

Every Frontier opponent owns its settlement, pays for buildings and units, reads threats and can take part in relief and joint attacks. The engine's troop restrictions, peacetime, placement rules and available resources apply. During peace it builds, trades, stocks supplies and prepares defenses. After peace it starts recruiting and can assemble siege groups of up to 500 troops per lord. The cap is a maximum per wave. Actual dispatch size depends on available units, reserves and the target.

Prebuilt castles remains a game setting. The engine applies authored AI castle files to ordinary CPU seats. Each Frontier seat is registered as a player and develops its physical fortifications through construction orders. Its picker portrait and castle asset identify the lord. Its live layout adapts to the map.

## Teams, relief and long peace

Each distinct enemy team elects a leader. A lord explicitly linked to Luna or both models takes precedence. An explicit Terra link takes precedence over an unlinked seat. Within a tie, a configured eligible leader wins, then the lowest seat. A free-for-all lord leads its own party. The team leader publishes its strategic priority and enemy target. Each lord protects its own keep and decides how much it can afford to send.

Lords with surplus goods can supply food, building materials and equipment. A smith with iron can produce armour for an ally. A defender sizes relief against its field army, incoming pressure and home reserve. It can leave a guard and continue supplying an ally during repairs. Camps on opposing teams have independent plans and model sessions.

The planners survey a shared courtyard when every keep in the nearby group fits the configured distance. One member publishes a blueprint. Each builder receives the section nearest its own keep, including the access needed for its assigned tower. The survey tests gates and paths to the keeps, scores sites near ford approaches, and can reuse friendly walls, impassable banks and cliffs. A walkable ford stays an entrance to defend. Distant settlements plan their own perimeter. Lords reserve space before development crowds an approach. A healthy, growing economy can fund up to three outer stages, widening all sides or extending one district where geometry permits. Another ring requires a viable route and completion of the preceding enclosure.

## Optional host settings

Shipped matches default to `local` so they run completely offline without a keypress, pre-created adviser chat, or Codex CLI sign-in. Before a match starts, the host checks `FRONTIER_TEAM_RULES` (if set) or reads `%LOCALAPPDATA%/CrusaderCaptain/frontier-teams.ini` and supplies those rules to all its Frontier helpers. Copying the example below with `default=both` explicitly opts into Codex CLI model advice on the host. Each leader continues using its local controller between replies and when the adviser is unavailable. Guests receive game orders.

```ini
# Shipped default is local (offline). Setting default=both opts into Codex CLI inference.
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

## Reproducing match checks

```powershell
py -3 -B -m unittest discover -s Tests -v
py -3 -B -m unittest discover -s ModLoader -v
py -3 -B Tests/FrontierMatchProbe.py --ticks 16000
```

The native probe starts a human observer and four real Frontier helper processes on a six-start map. It checks shared state, separate settlements, recruitment before and after peace, and the prebuilt setting on an ordinary CPU. A second physical Steam client is a separate end-to-end check.
