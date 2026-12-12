# Frontier snapshot diagnostics

This supplement to the shared remote verification runbook covers the Windows MSI PC and HPS. It uses the DE 2.8.2 offline engine. It does not open Steam or a lobby. Never submit the output to the Warden progression runner. Only a fresh full match can advance the ladder.

## Qualification status

| Device | Existing evidence | Snapshot sweep |
| --- | --- | --- |
| MSI PC | The archived `guard-breach-e665-525650` probe restored clock 525651 at 525652 and reached 545651 after 20,000 steps. | New native capture, sweep and timing pending a reserved run. |
| HPS | The archived `remote-verification-e1d0ab4/portable-yiqbl6z8/hps-result.json` reports 1.79 seconds for managed checks and replay verification after staging. | Headless Wine remains unqualified. No snapshot timing measured. The GE72 Wine receipts apply only to that machine. |

## Queue and inputs

Torin (native trials) owns the post-merge MSI PC sweep and HPS Wine pilot on MachineSpirit ticket `b98e6455-b489-40a9-9eb9-6f65430cf3bd`. The queue operator reserves the device through MachineSpirit and runs one native process at a time. Use `MSI PC` / `live-match` or `HPS` / `verification` with explicit approval for an HPS native pilot. Building and verifying hashes require no launch. Keep private Windows work, TEMP and TMP on D:. Leave game and profile directories untouched.

For a reserved run the queue operator records the actual reservation in a local JSON file outside all inputs. Supply the non-secret reservation ID as `id`, exact `device` and `slot` above, `host` from Python's `socket.gethostname()`, and `expires` as the Unix expiry time in seconds. The CLI checks this operator receipt before each launch. It cannot query or acquire a MachineSpirit reservation. Hold the reservation until the process exits. The CLI also takes a nonblocking file lock across the entire batch at `D:\CrusaderHeadless\native-slot.lock` or `~/.local/share/crushader-verification/native-slot.lock`. An expired, replaced or missing receipt stops further launches. Each helper times out at expiry.

## MSI PC

From the checkout root with Python 3.8+ and the Windows .NET Framework 4 x64 compiler, select a fresh output directory for each command.

~~~powershell
$env:TMP = $env:TEMP = 'D:\tmp'
$cli = 'Tools/FrontierSnapshots/snapshot.py'
$data = 'F:\SteamLibrary\steamapps\common\Stronghold Crusader Definitive Edition\Stronghold Crusader Definitive Edition_Data'
$run = 'D:\tmp\frontier-pilot'
$lease = 'D:\tmp\reserved-msi.json'
python -B $cli build --data $data --out "$run\build"
~~~

Record the printed controller manifest SHA-256 separately. A rebuild may have a different executable hash. Pin the exact build used for capture.

~~~powershell
$buildPin = Read-Host 'Recorded controller manifest SHA-256'
python -B $cli capture --data $data --reservation $lease --build "$run\build" --build-sha256 $buildPin --out "$run\frozen" --tick 1200 --map 'Crater Lake' --frontier 'The Copper Rider' --opponents 1 --seed 1234
$pin = Read-Host 'Snapshot manifest SHA-256 printed at capture'
$inputs = @('--data', $data, '--snapshot', "$run\frozen", '--sha256', $pin)
python -B $cli verify @inputs
python -B $cli resume @inputs --reservation $lease --out "$run\one" --ticks 600 --posture raid --focus mobile
python -B $cli sweep @inputs --reservation $lease --out "$run\pair" --ticks 600 --variants Tools/FrontierSnapshots/variants.json
python -B $cli verify @inputs
~~~

Stop on a nonzero exit. Store the printed snapshot digest with the ticket evidence, separately from the snapshot. Never derive a replacement pin from a suspect copy. The snapshot contains the native `game.msv`, `state.json` with clock and identities, the controller executable and source hash inventory, rival lord/castle files and a versioned manifest pinning these files, map and game binaries. The older lab save is a reference for the restore sequence and lacks this manifest.

Capture uses the player skirmish roster, one to three allied rivals and an installed map basename. Options include `--open` for castles built from scratch, `--war-chest`, `--peace-minutes 0..60` and repeated `--track SERIAL` for specific soldiers in addition to lords and keeps. Use a live step with the local lord and keep present. Capture occurs after the requested engine step, before the next controller order. A match ending early fails capture.

Each resume starts a fresh local controller with the saved seat, absolute step and peace endpoint. It restores native state without starting or reseeding a match. Managed controller history and pending decisions are intentionally reset. Before the first step, the helper checks keep locations and the identity and position of each tracked unit within two tiles. The first HUD clock must be within 0 to 3 ticks of the captured clock before any orders. A casualty during that step is valid. The clock must advance. The cap of 1 to 40,000 additional steps includes that first frame. Lord elimination can end a run earlier.

For the combat regression, capture immediately before a known casualty with `--track SERIAL`. Confirm the unit is present at load and absent from the first resumed frame. Also check a loss between the last regular tactical sample and the cap. Scrub to the final native tick. The "Sampled units" count in the viewer includes living lords. Exclude each lord when comparing that seat's combat troops with `seats[].troops` in `comparison.json`. A lone surviving lord counts as one sampled unit and zero troops. Scrub back to confirm the earlier observation is intact.

## Compare strategies

Extend [variants.json](../../Tools/FrontierSnapshots/variants.json) with uniquely named rows. Choose posture from `balanced/fortify/raid/assault`, focus from `balanced/mobile/ranged/heavy` and milestone from `automatic/economy/outer_wall/muster/relief`. To swap the controller, include both `build` (directory relative to the invocation or absolute) and `buildSha256` (trusted digest of that build's `controller.json`). Build compatible variants using the same build command in their respective source checkouts. Single resumes accept `--build` and `--build-sha256`.

Check `comparison.json` for the common snapshot and save hashes, scenario, capture clock, cap, device, strategy and executable hashes, elapsed process seconds, first and last clocks, seat-one economy, surviving troops excluding lords, buildings, recruits, losses and lord survival. Totals include the saved history. Open each referenced self-contained HTML replay and check both ends of the timeline against its JSON. Reports carry `diagnosticOnly=true`, `progressionEligible=false` and no winner flags. A failed batch publishes no comparison. Recheck a changed byte on a **disposable copy** of each of the save, manifest and controller with the original pin. Each verification should exit nonzero.

## HPS headless Wine pilot

After queue approval, stage a private copy under the HPS verification directory using the pinned `hps` alias and strict host key checking. Preserve the relative paths of `Tools/FrontierSnapshots/{snapshot.py,variants.json}`, `Shared/game.py` and `Mods/PlayerSkirmish/replay.html`. Copy the frozen directory byte-for-byte, including its Windows executable. Use the same private DE data layout with the pinned map, Managed and Plugins files. Keep game binaries and saves out of Git. Require an isolated initialized Win64 Wine prefix, Wine Mono with System.Web.Extensions, and the Z: mapping to /. Use the pilot's Wine environment and set WINELOADER if Wine is outside PATH.

~~~bash
set -eu
umask 077
export WINEPREFIX="$HOME/.local/share/crushader-verification/prefix-snapshot"
cli=Tools/FrontierSnapshots/snapshot.py
: "${PIN:?set the recorded capture SHA-256}" "${LEASE:?set the HPS receipt path}"
"${WINELOADER:-wine}" --version
python3 -B "$cli" verify --data "$PWD/Data" --snapshot frozen --sha256 "$PIN"
time python3 -B "$cli" sweep --data "$PWD/Data" --snapshot frozen --sha256 "$PIN" --reservation "$LEASE" --out pair-hps --ticks 600 --variants Tools/FrontierSnapshots/variants.json
python3 -B "$cli" verify --data "$PWD/Data" --snapshot frozen --sha256 "$PIN"
~~~

The launcher clears DISPLAY for Wine. Record Wine and Mono versions, device, revision, receipt window, before/after hashes, exit status, total elapsed time and per-variant seconds. Return the comparison and replays for review. Require both variants to load and pass the same identity and replay checks before qualifying HPS. Note timing or simulation differences separately. Release the reservation after checking the slot is idle.
