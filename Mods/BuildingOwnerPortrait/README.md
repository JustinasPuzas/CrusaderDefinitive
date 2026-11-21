# Building Owner Portrait

Isolated BepInEx candidate for the world-building ownership label in Windows x64 Crusader DE 2.8.2. The plugin substitutes the active custom lord's portrait into the existing face layer. Team color, border, shield, text, timing and native fallback remain in the stock view.

## Why this hook

- The installed game's `sharedassets1.assets` contains the Noesis `CrusaderDE.MainHUD` view. Its building-ownership grid binds visibility and opacity to `OST_WhoOwns_Vis` and `OST_WhoOwns_Opacity`. It stacks three same-position 72 × 72 images for `OST_WhoOwns_FaceBackground`, `OST_WhoOwns_Face` and `Face Border`, next to `OST_WhoOwns_Building`. The background is the colored banner. The face is the image above it. The view starts at byte 916862588 in the inspected asset. The UTF-8 XML slice has SHA-256 `dd22f6f6daf45f682ffaff2a32c4690ddce186bd77d3a469e58c776345e8dec5`.
- `GameMap.processTestMap` decodes native render records of type 14. An `OST_WHO_OWNS` entry (21) carries the world-building owner seat in `data1`, AI register in `data2`, and structure type in `data5`. A removal record or an invalid owner record clears the entry. `OnScreenText.updateOST` uses these fields for player color, face, team shield and localized building name. The build-palette rollover in `HUD_Main.UpdateRollover` and its type-based tooltip cache are separate.
- The active **Custom Skirmish** roster stores `aivs[seat - 1]` and saves its exact `lordName`, custom configuration, and any in-use portrait. The equivalent native **multiplayer** roster stores its known custom name and optional face in `restartMPInfo.LordNames[seat - 1]` and `images[seat - 1]`. The patch requires the owner event's custom AI register to match the live register for that seat. It prefers the active roster face, then queries the already loaded `CustomisationFileManager` with the exact key. If the record or image is missing, it calls the stock renderer. It does not resolve by color, building type, display name, or a remembered portrait.
- The Harmony patch locates only the ownership branch call to `getAIFace` and passes that branch's seat and structure type to the resolver. Static readback of the pinned managed assembly found two calls that feed `OST_WhoOwns_Face`. The incoming lord-message call at IL `0x1192` uses another source, and the world-owner call at `0x1456` loads `WhoOwns_Data2`. The plugin requires a unique match and a verified managed assembly hash before applying.

## Build and acceptance

Compile from the repository root with Python 3.11 or later, installed DE 2.8.2 managed assemblies, and the existing BepInEx compiler references on Windows:

```powershell
python -B Mods/BuildingOwnerPortrait/build.py (Join-Path $env:TEMP 'building-owner-portrait-candidate')
```

The build emits one DLL in a new private directory, with no installer. Use the project's sole runner for any native acceptance. On one frozen private match with two custom AI lords with different portraits, a human and a custom AI whose portrait is missing:

1. Put matching ordinary buildings in view. Hover back and forth while the ownership panel stays up. The face must follow the actual owner and update without waiting for the building type to change. Color, border and building label must follow the stock view.
2. Move from a named building to empty ground, then to another owner's building. Compare timing and fade against stock. Open and close a building panel, move between world hover and the build palette, and leave the match. Check that no portrait remains visible after the stock ownership panel clears.
3. Hover a human, a built-in AI, and a custom AI with no loaded or saved image. Each must retain the same stock face and banner as the unpatched game. Trigger an incoming lord message and check that its face remains stock.
4. Compare before/after save and observed resources, building ownership and native orders. The plugin's input is the existing ownership event and its output is a Noesis image source. It sends no game orders.

Compiled against the pinned build. Native rendering and transitions await the private acceptance run. This candidate does not introduce an ownership panel where the stock game does not show one.
