# Crusader Mod Loader

Double-click **Crusader Mod Loader.cmd** or your desktop shortcut. The library opens in its own Edge or Chrome window, with a fallback to your default browser. Its web server runs on this PC and closes after the last window disconnects. The loader finds your Steam installation. Use **Settings → Choose game folder…** to select a different one.

Close Crusader before changing mods. Select a mod, click **Enable mod** or **Disable mod**, then click **Launch Crusader**. The library shows which files are enabled for the next launch. The game records plugin startup in `BepInEx/LogOutput.log`.

| Project | Where to use it |
| --- | --- |
| Frontier Lords | One switch installs the Salt Widow, Copper Rider, Bellfounder and Orchard Keeper with their 2.4.3 controller. Each opponent runs its own strategy in a player controller. Choose them for CPU seats in Custom Skirmish or a private Steam lobby. **View guide** explores each lord's portrait and play style. |
| Large Terrain Editor | Open a saved 800 map in the editor and press F8 for the experimental terrain tools. |
| Skirmish Map Generator | Choose a layout and an optional seed under **Generate map**, then open the saved map in Custom Skirmish or Multiplayer. |
| Warden Skirmish | Click **Run skirmish** to run the separate simulator and view the resulting battle replay. |

## Installing Frontier Lords 2.0

Extract the entire **Frontier Lords.zip** or **Crusader Mod Loader - Steam.zip** into a writable folder. Both include the complete loader. Open **Crusader Mod Loader.cmd**, choose **Lords → Frontier Lords**, then **Enable mod** or **Update and enable**. Close and reopen any older loader window after extracting the release so it uses the new catalog.

The installer keeps existing Frontier profiles, castles, portraits and extra player files. Missing release files are added. Disabling parks the profiles and controller together for later use. Previous per-lord receipts and disabled locations are reused. The controller retains the old `BepInEx/plugins/CaptainDuel` directory for upgrades.

Enabling the pack moves the old Captain, March Marshal, Iron Warden, Kestrel, Sapper, Twinwall Sapper and Twinwall Marshal profiles out of the normal picker. Copies in renamed folders are detected by their profile filenames. The older Frontier Defences native-castle plugin is also retired when detected. Retired profiles, old controller binaries and their edits are backed up under `.crusader-mod-loader/frontier-migrations/<transaction>/` on the game or player-profile drive. A failed operation rolls the completed moves back. Third-party profiles and plugins keep their own entries.

The bundled 1600 scenarios retain their published maps, runtime and opponent assets. **Host 1600 through Steam** can temporarily require those scenarios' original lord profiles in the picker. Enabling Frontier Lords again archives those copies. Source assets used by Warden Skirmish and the 1600 tools are included in the release.

New custom lords require an explicit entry in the Frontier controller's roster and loader pack before receiving this strategy logic. The controller's four-lord roster is an explicit opt-in.

## Playing generated maps

**Twin Oases** (1v1) and **Four Crowns** (2v2) mirror the opposing starts. **Six Lords Crossing** (2v4) gives each defender two home resource districts and a third dry crossing for counterattacks. In the lobby, put positions 1 and 2 together against positions 3–6 for 2v4, or against positions 3 and 4 for 2v2. Choose the lords, alliances and starting goods there.

The seed controls the layout, including resource patches, river bends and crossing widths. Each 800-wide map is saved in your Crusader user Maps folder after the generator reopens it, checks walking routes and home supplies on the saved terrain, and starts a skirmish with all intended keeps. Leave the seed empty for another map. Generated files open in the ordinary map editor. For multiplayer, share the same finished `.map` file with the other players. Full-match difficulty depends on the chosen lords and lobby settings.

From the project folder, `py -3 -B Mods/LargeMaps/generate.py --preset 2v4 --seed 42` creates the same layout as the loader. Add `--maps "path to folder"` for a separate output directory.

## Adding your own mods

Open **Create your first AI** in the sidebar for the offline guide, C# starter and smoke test. The guide covers native lord profiles and custom strategy controllers, with links to the bundled API reference.

Use **Import mod** to copy a package into the project's `Mods` folder. You can also place packages in that folder and click **Refresh**. Select the imported entry and click **Enable mod**.

- **Single plugin** — a compiled BepInEx 5 plugin DLL for the Windows Mono edition of Crusader DE.
- **Plugin with assets or dependencies** — zip the DLL with its supporting files, keeping their relative paths. A ZIP with a `BepInEx/plugins/` tree also works. Use a plugin-only package when your mod has a separate installer.
- **Custom lords** — follow the editable examples in `CustomLords/The Copper Rider/`. Give each lord its own top-level folder with one `.lordjson`, its `.aivjson` castle layouts and an optional PNG portrait.

The manager recognizes the built-in mods by their existing game and profile locations. Disabling parks the selected plugin or lord folders in `.crusader-mod-loader/disabled` on the same drive. Enabling restores those exact files, including local edits. Shared BepInEx files stay installed for other plugins. **Show file locations** identifies incomplete installs and name collisions.

The launcher uses Windows Python 3, with Tk for native file pickers. Fonts and artwork are bundled for offline use. The game plugins require Crusader DE 2.8.2 and the .NET Framework 4 x64 compiler for a fresh build. The loader verifies the bundled BepInEx 5.4.23.4 runtime before installing it.

## Author an interactive mod page

Add `modpage/index.html` at the root of your mod ZIP alongside the DLL, the `BepInEx/plugins/` directory, or the lord folders. Reference your own JavaScript, CSS, images, fonts and other assets with relative paths. Use those exact lowercase names for the directory and entry point. To distribute a bare DLL with a page, put both in one ZIP.

```text
My Siege Mod.zip
├── Siege.dll
└── modpage/
    ├── index.html
    ├── guide.js
    └── images/
        └── siege.png
```

Import the ZIP and click **View guide** on its card, even while the mod is disabled. An editable custom lord uses the same `modpage/` directory beside its `.lordjson`. The Hard Lords pack has one shared page at `CustomLords/Hard Lords/modpage/`. Built-in mods keep their pages in their own source directories. The three tools in `Mods/LargeMaps` use `modpage/` for the editor, `map-generator/modpage/` for the generator and `six-keeps/modpage/` for Six Keeps Crossing. The generator's [interactive starting-position guide](../Mods/LargeMaps/map-generator/modpage/index.html) includes a canvas diagram, layout changes and a checkbox.

The loader displays the page in a sandboxed frame. Inline scripts and styles, relative scripts, and reads of packaged assets work offline. The loader owns the install, launch and generate controls. Pages stay in the local mod library. For a friend to see an imported page, share the original mod ZIP with them.

Optional browser messages connect the page to its surroundings.

- The loader sends `{type: "crusader:context", key, status, preset}` on page load. The generator also receives it when its layout changes. Check `event.source === parent` in your message handler.
- Send `parent.postMessage({type: "crusader:resize", height: 320}, "*")` to adjust the frame height. The loader accepts 120–800 pixels and the page can scroll for longer content.
- A page can send `{type: "crusader:close"}` to dismiss its own dialog, for example when Escape is pressed inside the frame.

## Play together through Steam

For a 1600 co-op map, both players extract the same **Crusader Mod Loader - Steam.zip** on Windows with Crusader DE 2.8.2. The host opens **Six Keeps Crossing → View guide → Host 1600 through Steam**. This enables the four published battlefields and their enemy lords and launches Crusader. The guest uses **Launch Crusader** in their loader, which adds the lobby map previews before the invite.

Create a private **Multiplayer → Co-op** lobby, select a 1600 user map, and invite the guest. On a fresh setup the guest clicks **Install scenario and rejoin**. The loader activates its bundled battle runtime, maps, and four lords, applies the host's other enabled lobby mods, then restarts Crusader. Keep the lobby open and wait for the guest to rejoin and ready up. Send a fresh invite if Steam refuses re-entry. Choose Iron Warden, Kestrel, Sapper, and March Marshal on the opposing side before starting. Map previews stay in the picker after the session. Exiting restores the guest's original mods and any replaced map.

1. Give your friend **Crusader Mod Loader - Steam.zip** from the release folder. Extract the entire ZIP into a writable folder and open **Crusader Mod Loader.cmd**. Both PCs need Windows Python 3.8 or later with Tk, the .NET Framework 4 x64 compiler, and the same Steam game build.
2. Choose the host's mods, then use **Launch Crusader** in the loader on **both PCs**. Launching prepares the Steam sync plugin and the list of active files for that run. The friend's library can start empty of enabled mods.
3. Create a regular **Multiplayer** lobby and invite your friend through Steam. Leave the lobby open while they rejoin. If both setups match, your friend can ready up straight away.
4. If the files differ, your friend sees your Steam name and mod list. Choose **Sync once** for this session or **Always sync with this host** to sync automatically on future joins with that Steam account. Syncing runs the host's plugins on the guest PC. Crusader restarts and rejoins the lobby after the download. If a private lobby refuses re-entry, send a fresh invite. The guest can clear remembered hosts in **Settings → Forget trusted hosts**.

The host shares active BepInEx plugin payloads and custom lord files. The guest's extra plugins and lords are parked for the session. Exiting the synced game restores the guest's original files. If that process is interrupted, close Crusader, reopen the loader and click **Restore my mods**. The sync pack limit is 256 MiB and 4,096 files. Mods that depend on external services, patchers, or configuration outside the plugin folders keep those dependencies on each PC.

Loader versions can play together when their lobby protocols overlap. Older loaders without a version field still use protocol 1 for mod sync. A compatible loader with an identical mod list can ready up immediately. **Always sync with this host** applies to mod changes on repeat joins.

When protocol ranges do not overlap, the affected player can choose **Update loader and restart** if an official catalog is configured. The loader verifies the official download before closing Crusader. Steam attempts the same lobby invite, and a failed restart restores the previous loader selection. Older versions without the update feature need a one-time manual upgrade if the lobby requires a new protocol.

For a portable release with an official feed, pass `--update-source` with the project-controlled direct HTTPS catalog address when running `ModLoader/build_releases.py`. Upload the loader update archive before its catalog. For isolated testing, `ModLoader/update-source.txt` can point to an absolute local catalog path. The peer's trust setting applies only to mod sync.

For a regular match, enable **Frontier Lords**, choose the four Frontier opponents for CPU seats, set teams and start after your friend has matching mods. Each selected Frontier opponent runs its own player controller. The host runs the strategy helpers and sends their orders over Steam. An optional host adviser uses the Frontier configuration described in the controller guide.
