# Single-PC Rush Keeper acceptance

Copper Rider siege match trials owns the launch. This stage uses a private copy of Crusader DE 2.8.2 and a fresh profile under this folder. It uses the candidate host and helper from the passing v4 fixture. The Rush Keeper DLL wraps the same strategy with a native timber and granary trace. Its picker profile uses the Orchard Keeper’s project-authored settings, castle and portrait under a separate name.

## Live case

1. Close Crusader normally. From the stage, run `& .\Launch-LocalPicker.ps1 -Case Live`. It opens the copied game and prints a unique evidence directory. Use the game window from this launch.
2. Open **Custom Skirmish** from the normal front end. Pick stock **Border Patrol**. Keep the human in seat 1. Use the normal custom lord picker to add **The Rush Keeper** as the only opponent, in seat 2 on the opposing team. Remove any default CPU seats. Assign each settlement a keep. Use normal starting goods, speed 40, five minutes of peace, and turn off prebuilt castles and autosave. Capture the selected opponent and map before clicking Play.
3. Click Play normally. Leave controls idle until the helper shows a seat 2 granary in the trace. Allow through native clock 1,800 if needed. Pause and capture the in-match settlement and controller overlay. Leave the game normally.
4. Copy `game/BepInEx/LogOutput.log` into the unique run directory before another launch. Run `py -3 -B verify.py <run-directory> <copied-LogOutput.log>` and save its JSON or its error in the same directory. Preserve `launch.json`, `Unity.log`, `rush-keeper.tsv`, screenshots, and that host log. The verifier requires the host's seat-connection entry, one native granary newly owned by the selected seat, and a timber debit close to the accepted request. The rendered granary may be anchored a few tiles from the requested coordinate.

## Stale descriptor and native fallback

The offline picker-policy probe in `picker-policy.log` exercises the production selector against registered, stale-hash, unregistered, built-in, Frontier and Vanguard menu rows. The Unity checks below can also be run as part of the same acceptance.

- Launch `& .\Launch-LocalPicker.ps1 -Case Stale`. Pick the Rush Keeper in the same lobby and press Play. Expect the start to stay in the front end with `[controller-incompatible]` for the SHA-256 mismatch. Capture the overlay after pressing Play. No Rush Keeper helper should connect or emit a trace.
- In that same front end, dismiss the message, replace the Rush Keeper with a stock Rat in seat 2, and press Play. Expect ordinary native CPU startup. Capture the match and preserve the log. It should contain no controller connection. The **Unregistered** launch case is available to check the imported Rush Keeper also starts as an ordinary native lord without an enabled descriptor.

## Fixture identity

`fixture.json` pins the engine, copied host and helper, map, redirected managed assembly, descriptors and picker assets. The stage’s profile redirect replaces the same 19 profile-path calls used by the earlier single-PC Unity fixture. The stage has no auto-match plugin. Use the normal UI for selection and start. The earlier headless private pass remains separate evidence.
