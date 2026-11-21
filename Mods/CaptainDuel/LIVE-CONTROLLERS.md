# Register a live custom controller

This candidate adds an opt-in route for an independently compiled C# controller on Crusader DE 2.8.2. It is based on the Frontier Vanguard 2.4.6 candidate. Use a fresh Custom Skirmish or an invite-only Steam skirmish with matching candidate builds.

## Register the Rush Keeper sample

1. Create a custom lord named **The Rush Keeper** in the game editor. Import that profile through the normal custom-lord flow on each PC. The picker name binds the controller to the profile. Use a unique name and select the registered lord on an opposing CPU seat.
2. Compile [LiveGranary.cs](../../Shared/FirstAI/LiveGranary.cs) as `sample.rush-keeper.dll` against the candidate `CaptainPeer.exe` and the game's managed references using the Windows x64 .NET Framework compiler. [The fixture builder](../../Tests/build_live_controller_fixture.py) contains the exact compilation and digest steps.
3. On each participating PC, put a reviewed copy of the DLL in `BepInEx/config/FrontierControllers` and add an entry to `enabled.tsv` in the same directory. Restart the game after editing the file. The four tab-separated fields are the stable lowercase ID, API version, lowercase SHA-256 of the DLL, and exact picker name. A line beginning with `#` is a comment.

```text
sample.rush-keeper	1	<lowercase SHA-256 of sample.rush-keeper.dll>	The Rush Keeper
```

Register only code you trust to run as your user. The normal profile import installs lord assets. Code execution requires local enabling, and the DLL directory is outside the BepInEx plugin scan. Steam exchanges the manifest fingerprint and selected identities. Each participant supplies their own approved files.

Profile imports continue to use the native CPU when no local registration claims that name. Frontier and Vanguard still use their bundled controllers. The private LAN/VPN menu retains its fixed Border Patrol roster.

## Controller API 1

- Export a public `CrusaderController` class implementing `Crusader.Controllers.ILiveController` with a public parameterless constructor. The helper creates one instance for its own seat. Avoid initialization side effects in the constructor and use the callback for per-match state.
- `Decide(ControllerFrame)` runs once per advancing, unpaused tick while the local lord is alive. The frame carries the seat, map size, economy snapshot and battlefield reader. Return null or one `BuildRequest` with a name from `BuildOption.Catalog` and a tile in native 800-wide coordinates. Even a 400-wide map can report building coordinates above 399. The helper submits requests through `PlayerOrders` and the game applies terrain, footprint, ownership and resource rules. Check a later battlefield snapshot for completion.
- The picker still gives the seat and team to the existing Frontier setup hooks. They register the controlled lord as a remote player on the human replicas, and the helper registers that seat as local. Each helper sends native orders through the existing ordered frame exchange. Other replicas apply them under the sender's seat.
- The exact enabled manifest must match when a registered controller is selected in Steam. Line order and comments are irrelevant. Each selected seat carries the stable ID and DLL hash. A helper validates its own manifest and the full binding before startup, then loads the approved bytes only for its seat. Controller manifests and the helper protocol version are distinct from the Frontier package version check.

| Message | Action |
| --- | --- |
| `controller-duplicate` | Remove the repeated ID or picker name. Choose a name outside the built-in controller roster. |
| `controller-unavailable` | Check that the declared DLL is present and enabled locally, including on the named Steam peer. |
| `controller-incompatible` | Check API version 1, controller type, matching helper, SHA-256 and matching enabled manifests. |

API 1 starts fresh matches. It has no controller-state restore contract. The native fixture checks the actual helper and synchronized order delivery with a headless host and guest. The in-game Steam lobby and picker startup require separate UI verification.
