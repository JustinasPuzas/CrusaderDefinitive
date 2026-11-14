# Play against the Captain

## Regular Steam multiplayer lobby

Enable **Captain Duel** in the Crusader Mod Loader on the host and every guest PC, then launch Crusader normally. In a fresh multiplayer skirmish, invite your friend through Steam. Add **The Captain - Local Duel** from the custom lord picker, set the teams and start the match. The Captain can occupy an AI slot alongside other lords. Choose one Captain and give him at least one opponent. The **Steam match · The Captain** indicator confirms that the controller is active.

The host runs the player controller and starts the configured Terra adviser automatically. Guests receive the Captain’s orders over Steam. Only the host needs a signed-in Codex installation for Terra. The Captain plays locally if the host has no adviser configured. The Steam route uses the selected skirmish map and ordinary lobby settings. Start a fresh match after leaving or losing a connection. This release supports fresh skirmishes. Saved-game resume and co-op campaign trails use separate game paths.

When the Captain has CPU teammates, he checks their farms, mines, workshops and barracks to choose supply partners. He keeps food for his own peasants, can forge metal armour when he has a mine and an allied barracks lacks an armourer, and uses the in-game ally commands to offer supplies or request goods. After peace ends he can dispatch a relief force, call for help at his own keep and invite surviving allies to attack the same target. Native lords choose how to answer. This works with any same-team CPU lord alongside the Captain. Put any two or more custom CPU lords on the same team and start the match. The custom lord in the lowest numbered slot leads automatically, using the Captain’s strategy and castle building. The other lords keep their castles and armies. Existing and future custom lord profiles qualify. One team can use the controller per match. If several teams qualify, the team with the most custom lords leads, with the lowest eligible seat breaking ties. An explicitly added Captain takes precedence. F7 still cycles through manual choices, off and automatic. In private Steam skirmishes the host publishes the choice to all players.

## Co-op and Co-op Extreme

Launch the normal game and create a private **Multiplayer → Co-op** or **Co-op Extreme** skirmish. Choose a map with at least four starts for two humans and two enemy lords. Invite your friend, add **The Captain - Local Duel** and **The March Marshal** or another lord to the enemy side, then ready up and click the pointing hand at the bottom right. The in-game indicator shows **Co-op · The Captain** or **Co-op Extreme · The Captain**. You can also start with just the host and the Captain.

The Captain tries to enclose nearby allied CPU keeps together. On **Close-Knit Lords 2v2**, put the Captain and March Marshal at the two close starts on the same bank. Set peacetime if you want to watch construction before the first attack.

The survey includes allies within 64 tiles on each map axis and keeps a courtyard around each keep. It checks the route from the proposed entrance to each settlement, reuses standing allied walls and counts impassable river, sea and cliff tiles as part of the boundary. Fords need a defended approach. The Captain buys or produces stone for the missing sections, adds lookout towers where there is room, and tries to reconnect the wall around later obstructions. He keeps a home guard and can reinforce a threatened tower. With distant starts or no viable shared route, he builds his individual defenses.

The adaptive March Marshal builds from his own economy. Lords running the game’s native AI follow their castle blueprints. Their existing walls, gates and towers can contribute to the shared perimeter. The Captain pays for his additions.

For two humans against four custom lords, place the elected leader and one teammate at close starts on the enemy team. Put each of the other two more than 64 tiles away from both nearby keeps on at least one axis. All four can still trade and support each other. Both human players command their own settlements.

The leader builds his side first while the native ally builds its own castle blueprint. Where the two castles meet, the leader counts the ally’s walls, gates and towers toward the perimeter and pays for the missing sections from his own settlement. If stone runs low and a lord inside the enclosure has a quarry, the leader can ask that lord for five blocks through the game’s ally menu. The native lord decides whether to send them. This works with prebuilt castles on or off. The amount each lord contributes depends on its blueprint and the terrain.

After peace ends, the leader sizes reinforcements to his own field army and the force attacking an allied CPU keep. He reserves at least eight field fighters or a third of his field army, whichever is larger, and keeps his tower guards on duty. An approaching enemy increases the home reserve. If the reserve is away, he rallies it before sending fresh help. A direct attack on his keep can recall the whole detachment. When the attackers leave, a smaller force guards the ally while it rebuilds. The leader checks the walls, gates and towers seen near that keep before the fight and releases the troops after the defenses are back and the area has stayed quiet. During relief he offers surplus stone, wood and food through the ordinary game commands, and skips that ally when inviting lords on a siege. His available soldiers, stocks and treasury determine how much help he can give.

## Private match with a friend

Both players need the same mod and the Windows 2.8.2 game. On your friend's computer, extract the mod ZIP into a folder, exit Crusader and run **Install Captain Duel.cmd**. Launch Crusader normally on each PC and open **Private Captain 2v1** on the main menu (F8).

1. The host selects **Host private match** (F9) and shares the 12-character invite code and their reachable IPv4 address. F7 copies the code.
2. The ally enters that address and code, then selects **Join as ally** (F10). Click a field or use Tab to switch fields. Ctrl+V or **Paste in field** replaces the selected field.
3. On connection, Border Patrol loads on both PCs. The host and ally command separate settlements on one team. The host's PC runs the Captain and relays player orders.

Use the host's LAN address on the same home network, or its reachable VPN address if you're on different networks. The session uses direct TCP on port **37282**. If the connection times out, check that the host is waiting and that the host firewall permits inbound game traffic on that port from the friend's address. The game checks the invite code and map before admitting the ally. The socket is unencrypted, so use a trusted LAN or encrypted private VPN.

This version starts a fresh three-player match on Border Patrol with a fixed starting setup. Leaving or losing a connection ends the team session. It has no mid-match joining or saved-game resume. You can start another match from the main menu.

## One-on-one duel

Launch **Stronghold Crusader: Definitive Edition** normally. Open **Custom Skirmish** and choose a skirmish map such as **Border Patrol**. Add **The Captain - Local Duel** through the custom lord picker. You can also add ordinary or custom lords and choose teams. Start the match. **Local duel · The Captain** in the upper-left corner confirms the controller connected.

You command your settlement with the ordinary game controls. The Captain plays the second seat from a separate process on your PC. His player-controlled seat builds from the starting keep even when the game grants prebuilt castles to CPU lords. He chooses the position and width of a fortified front from the terrain, leaves space for the gate, and pays for stone, towers and walls. He recruits against the opposing army, sends mounted archers away from close melee troops, raids exposed production and can launch a late assault of up to 500 soldiers while keeping a home guard.

This version supports fresh local duels on the Windows 2.8.2 build. Game Options uses multiplayer timing and play continues behind the menu. To start over, quit the mission and start a new Custom Skirmish. Resuming a saved duel with the controller is unsupported.

## Play with the Terra adviser

This host already has a strategy chat configured. Selecting the Captain starts the adviser in the background when the match begins. It exits when the controller stops. To watch the decisions in a console, open **Start Terra Adviser.cmd** before the game instead.

The wrapper sends a small tactical map, unit counts, threats near the keep and the Captain’s economy to Codex. Positions and unit types come from the simulation. Each reply chooses a posture and a recruiting focus. The controller keeps moving while Terra thinks and checks the match and age of each reply before applying it. The wrapper waits at least 60 seconds between calls. Calls count towards the signed-in account’s Codex usage.

To configure Terra on another host, run `py -3 Mods/PlayerSkirmish/adviser.py --chat YOUR-CHAT-UUID` once from the extracted folder. Use the ID from a dedicated Codex chat. If the desktop app holds that chat open for writing, the wrapper forks it, prints the live chat ID and remembers the fork for subsequent turns. Configuration and the latest state for each advised match live under `%LOCALAPPDATA%\CrusaderCaptain\adviser`.

## Installation

The mod installs into the game’s BepInEx plugins folder and adds the selectable opponent to your local CustomLords folder. On this PC, once installed, just start the game. To reinstall, exit the game and run **Install Captain Duel.cmd** from the project folder. The installer verifies the game build and the BepInEx archive, then compiles the plugin and the helper against your installed game. It requires Python 3.8 or later and the Windows .NET Framework 4 compiler.

To remove it, exit the game and run **Remove Captain Duel.cmd**. The uninstaller keeps files that predated installation, modified files and the loader if other plugins need it.

The game log is in `BepInEx/LogOutput.log` inside the installation folder. A team session records `Private team match started on human seat` and periodic checks of the battlefield. The one-on-one duel records `Exact Captain connected on local seat 2`. [BepInEx release](https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.4)
