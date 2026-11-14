# Crusader Mod Loader

Double-click **Crusader Mod Loader.cmd** or your desktop shortcut. The library opens in its own Edge or Chrome window, with a fallback to your default browser. Its web server runs on this PC and closes after the last window disconnects. The loader finds your Steam installation. Use **Settings → Choose game folder…** to select a different one.

Close Crusader before changing mods. Select a mod, click **Enable mod** or **Disable mod**, then click **Launch Crusader**. The library shows which files are enabled for the next launch. The game records plugin startup in `BepInEx/LogOutput.log`.

| Project | Where to use it |
| --- | --- |
| Captain Duel | In a Steam multiplayer lobby or Custom Skirmish, choose **The Captain - Local Duel** from the custom lord picker. The host runs his strategy controller and can use their configured Terra adviser. |
| The March Marshal | Pick him for an AI seat in Custom Skirmish or a regular private lobby. His adaptive strategy starts automatically and you keep your settlement. The same loader entry supplies the F5 LAN 2v1 and optional F6 player-seat takeover. |
| Frontier Lords | Enable the pack and choose the Salt Widow, Copper Rider, Bellfounder or Orchard Keeper as ordinary same-team opponents. Nearby pairs test a shared courtyard on the selected map. Each lord builds its own wing and gate. Starts too far apart or without a usable perimeter keep their original castles. |
| Large Terrain Editor | Open a saved 800 map in the editor and press F8 for the experimental terrain tools. |
| Skirmish Map Generator | Choose a layout and an optional seed under **Generate map**, then open the saved map in Custom Skirmish or Multiplayer. |
| Warden Skirmish | Click **Run skirmish** to run the separate simulator and view the resulting battle replay. |

## Playing generated maps

**Twin Oases** (1v1) and **Four Crowns** (2v2) mirror the opposing starts. **Six Lords Crossing** (2v4) gives each defender two home resource districts and a third dry crossing for counterattacks. In the lobby, put positions 1 and 2 together against positions 3–6 for 2v4, or against positions 3 and 4 for 2v2. Choose the lords, alliances and starting goods there.

The seed controls the layout, including resource patches, river bends and crossing widths. Each 800-wide map is saved in your Crusader user Maps folder after the generator reopens it, checks walking routes and home supplies on the saved terrain, and starts a skirmish with all intended keeps. Leave the seed empty for another map. Generated files open in the ordinary map editor. For multiplayer, share the same finished `.map` file with the other players. Full-match difficulty depends on the chosen lords and lobby settings.

From the project folder, `py -3 -B Mods/LargeMaps/generate.py --preset 2v4 --seed 42` creates the same layout as the loader. Add `--maps "path to folder"` for a separate output directory.

## Adding your own mods

Use **Import mod** to copy a package into the project's `Mods` folder. You can also place packages in that folder and click **Refresh**. Select the imported entry and click **Enable mod**.

- **Single plugin** — a compiled BepInEx 5 plugin DLL for the Windows Mono edition of Crusader DE.
- **Plugin with assets or dependencies** — zip the DLL with its supporting files, keeping their relative paths. A ZIP with a `BepInEx/plugins/` tree also works. Use a plugin-only package when your mod has a separate installer.
- **Custom lords** — follow the editable examples in `CustomLords/The Copper Rider/`. Give each lord its own top-level folder with one `.lordjson`, its `.aivjson` castle layouts and an optional PNG portrait.

The manager recognizes the built-in mods by their existing game and profile locations. Disabling parks the selected plugin or lord folders in `.crusader-mod-loader/disabled` on the same drive. Enabling restores those exact files, including local edits. Shared BepInEx files stay installed for other plugins. **Show file locations** identifies incomplete installs and name collisions.

The launcher uses Windows Python 3, with Tk for native file pickers. Fonts and artwork are bundled for offline use. The two built-in game plugins require Crusader DE 2.8.2 and the .NET Framework 4 x64 compiler for a fresh build. The loader verifies the bundled BepInEx 5.4.23.4 runtime before installing it.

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

For a match against the Captain, enable **Captain Duel** in the host's loader. If it shows **Update available**, click **Update and enable Captain** before launching. In a fresh multiplayer skirmish, use the custom lord picker to add one **The Captain - Local Duel** to an AI seat and give him at least one opponent. Start once your friend has rejoined with matching mods. **Steam match · The Captain** confirms the controller is active. The host runs the configured Terra adviser. Guests receive the Captain's orders through Steam.

For a private **Co-op** or **Co-op Extreme** skirmish, leave both human seats available and put the Captain on the enemy side. To give him the adaptive Marshal as an ally, choose **The March Marshal** and choose a map with at least four starting positions. [Captain co-op setup](../Mods/CaptainDuel/README.md#co-op-and-co-op-extreme)
