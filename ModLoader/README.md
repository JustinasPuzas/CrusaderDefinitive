# Crusader Mod Loader

Double-click **Crusader Mod Loader.cmd** in the project folder. The loader finds the Steam installation of Stronghold Crusader Definitive Edition. Use **Game folder…** to choose a different installation.

Close Crusader before changing mods. Select a mod, click **Enable mod** or **Disable mod**, then click **Launch Crusader**. The library shows which files are enabled for the next launch. The game records plugin startup in `BepInEx/LogOutput.log`.

| Project | Where to use it |
| --- | --- |
| Captain Duel | In a Steam multiplayer lobby or Custom Skirmish, choose **The Captain - Local Duel** from the custom lord picker. The host runs his strategy controller and can use their configured Terra adviser. |
| Hard Lords | Choose **The Iron Warden**, **The Kestrel** or **The Sapper** in the custom lord picker. |
| Large Terrain Editor | Open a saved 800 map in the editor and press F8 for the experimental terrain tools. |
| Warden Skirmish | Click **Run skirmish** to run the separate simulator and view the resulting battle replay. |

## Adding your own mods

Use **Import mod…** to copy a package into the project's `Mods` folder. You can also place packages in that folder and click **Refresh**. Select the imported entry and click **Enable mod**.

- **Single plugin** — a compiled BepInEx 5 plugin DLL for the Windows Mono edition of Crusader DE.
- **Plugin with assets or dependencies** — zip the DLL with its supporting files, keeping their relative paths. A ZIP with a `BepInEx/plugins/` tree also works. Use a plugin-only package when your mod has a separate installer.
- **Custom lords** — follow the editable examples in `CustomLords/Hard Lords/`. Give each lord its own top-level folder with one `.lordjson`, its `.aivjson` castle layouts and an optional PNG portrait.

The manager recognizes the built-in mods by their existing game and profile locations. Disabling parks the selected plugin or lord folders in `.crusader-mod-loader/disabled` on the same drive. Enabling restores those exact files, including local edits. Shared BepInEx files stay installed for other plugins. **Show file locations** identifies incomplete installs and name collisions.

The launcher uses Windows Python 3 with Tk. The two built-in game plugins require Crusader DE 2.8.2 and the .NET Framework 4 x64 compiler for a fresh build. The loader verifies the bundled BepInEx 5.4.23.4 runtime before installing it.

## Play together through Steam

1. Give your friend **Crusader Mod Loader - Steam.zip** from the release folder. Extract the entire ZIP into a writable folder and open **Crusader Mod Loader.cmd**. Both PCs need Windows Python 3.8 or later with Tk, the .NET Framework 4 x64 compiler, and the same Steam game build.
2. Choose the host's mods, then use **Launch Crusader** in the loader on **both PCs**. Launching prepares the Steam sync plugin and the list of active files for that run. The friend's library can start empty of enabled mods.
3. Create a regular **Multiplayer** lobby and invite your friend through Steam. Leave the lobby open while they rejoin. If both setups match, your friend can ready up straight away.
4. If their files differ, your friend sees the host's mod list in the lobby. **Sync mods, restart and rejoin** downloads the pack from the lobby owner through Steam, verifies the game build and file hashes, and restarts Crusader. Accepting runs the host's plugins on the guest PC, so use this with a host you trust. A private Steam lobby may require a fresh Steam invite if it refuses re-entry.

The host shares active BepInEx plugin payloads and custom lord files. The guest's extra plugins and lords are parked for the session. Exiting the synced game restores the guest's original files. If that process is interrupted, close Crusader, reopen the loader and click **Restore my mods**. The sync pack limit is 256 MiB and 4,096 files. Mods that depend on external services, patchers, or configuration outside the plugin folders keep those dependencies on each PC.

For a match against the Captain, enable **Captain Duel** in the host's loader. If it shows **Update available**, click **Update and enable Captain** before launching. In a fresh multiplayer skirmish, use the custom lord picker to add one **The Captain - Local Duel** to an AI seat and give him at least one opponent. Start once your friend has rejoined with matching mods. **Steam match · The Captain** confirms the controller is active. The host runs the configured Terra adviser. Guests receive the Captain's orders through Steam.
