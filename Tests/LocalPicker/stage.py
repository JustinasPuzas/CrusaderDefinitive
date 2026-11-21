"""Prepare a private Unity game and profile for manual Custom Skirmish acceptance."""

import argparse
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parents[1]))
from Shared.game import GAME_NAME, MANAGED, NATIVE_SHA256, ROOT, find_game, framework_dir


def sha(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("out", type=Path)
    parser.add_argument("--game", type=Path, default=find_game())
    parser.add_argument("--frozen", type=Path, default=ROOT / "fixture-v4")
    args = parser.parse_args()
    source, out, frozen = (p.resolve() for p in (args.game, args.out, args.frozen))
    if out == source or source in out.parents or out in source.parents or out.exists():
        parser.error("Use a new fixture directory independent of the installed game.")
    data_name = GAME_NAME + "_Data"
    source_data = source / data_name
    rel_native = Path(data_name) / "Plugins/x86_64/CrusaderDE.dll"
    rel_managed = Path(data_name) / "Managed/Assembly-CSharp.dll"
    rel_map = Path(data_name) / "StreamingAssets/Maps/Border Patrol.map"
    if sha(source / rel_native) != NATIVE_SHA256:
        parser.error("The game must match the verified Windows x64 engine.")

    plugin_path = Path("BepInEx/plugins/CaptainDuel")
    frozen_plugin = frozen / plugin_path
    binaries = ("CaptainDuel.dll", "CaptainPeer.exe", "replay.html")
    baseline = json.loads((ROOT / "native-acceptance-v4/verified-inputs.json").read_text("utf-8"))
    if sha(frozen_plugin / "CaptainPeer.exe") != baseline[(plugin_path / "CaptainPeer.exe").as_posix()]:
        parser.error("Frozen helper differs from the v4 native acceptance.")

    out.mkdir(parents=True)
    game = out / "game"
    game.mkdir()
    profile = out / "profile"
    profile.mkdir()
    work = out / "stage-tools"
    work.mkdir()
    compiler = [str(framework_dir() / "csc.exe"), "/nologo", "/optimize+", "/platform:x64"]

    def compile_to(path, sources, refs=(), switches=()):
        subprocess.run(compiler + ["/out:" + str(path), *switches] +
                       ["/r:" + str(ref) for ref in refs] + [str(p) for p in sources], check=True)

    # Copy every game directory the fixture will touch. No junctions into Steam or
    # the regular game profile, and only candidate plugins are placed in the copy.
    for name in (GAME_NAME + ".exe", "UnityPlayer.dll", "UnityCrashHandler64.exe", "winhttp.dll", "doorstop_config.ini"):
        shutil.copy2(source / name, game / name)
    for name in ("Assets", "MonoBleedingEdge", data_name, "BepInEx/core"):
        shutil.copytree(source / name, game / name)

    source_hashes = {p.as_posix(): sha(source / p) for p in (rel_native, rel_managed, rel_map)}
    cecil = work / "Mono.Cecil.dll"
    shutil.copy2(game / "BepInEx/core/Mono.Cecil.dll", cecil)
    redirect = work / "ProfileRedirect.exe"
    compile_to(redirect, [HERE / "ProfileRedirect.cs"], [cecil])
    private_assembly = work / "Assembly-CSharp.private.dll"
    with (out / "profile-redirect.log").open("w", encoding="utf-8") as log:
        subprocess.run([str(redirect), str(game / rel_managed), str(private_assembly), str(profile)],
                       check=True, stdout=log, stderr=subprocess.STDOUT)
    shutil.copy2(private_assembly, game / rel_managed)
    (game / "steam_appid.txt").write_text("3024040\n", encoding="ascii")

    for name in ("Saves", "Maps", "CustomTrails", "TrailMaker", "CustomMedia", "ExtendedLords"):
        (profile / name).mkdir()
    # Slot identity comes from the normal custom-lord folder/profile name. Reuse
    # project-authored Orchard Keeper descriptor and castle as picker assets.
    template = ROOT / "CustomLords/The Orchard Keeper"
    lord = profile / "CustomLords/The Rush Keeper"
    lord.mkdir(parents=True)
    shutil.copy2(template / "The Orchard Keeper.lordjson", lord / "The Rush Keeper.lordjson")
    shutil.copy2(template / "Citrus Court.aivjson", lord / "River Camp.aivjson")
    shutil.copy2(template / "avatar.png", lord / "avatar.png")
    for path in (lord / "The Rush Keeper.lordjson", lord / "River Camp.aivjson"):
        json.loads(path.read_text(encoding="utf-8-sig"))

    plugin = game / plugin_path
    plugin.mkdir(parents=True)
    for name in binaries:
        shutil.copy2(frozen_plugin / name, plugin / name)
    strategy = (ROOT / "Shared/FirstAI/LiveGranary.cs").read_text(encoding="utf-8")
    declaration = "public sealed class CrusaderController : ILiveController"
    if strategy.count(declaration) != 1:
        raise ValueError("Update the fixture's strategy alias for the current sample.")
    renamed = work / "RushKeeperStrategy.cs"
    renamed.write_text(strategy.replace(declaration, declaration.replace("CrusaderController", "RushKeeperStrategy")),
                       encoding="utf-8")
    config = game / "BepInEx/config/FrontierControllers"
    config.mkdir(parents=True)
    sample = config / "sample.rush-keeper.dll"
    refs = [source_data / "Managed" / (name + ".dll") for name in MANAGED]
    compile_to(sample, [renamed, HERE / "PaidGranaryTrace.cs"], [plugin / "CaptainPeer.exe", *refs], ["/target:library"])

    cases = out / "descriptors"
    cases.mkdir()
    live, stale = cases / "Live.tsv", cases / "Stale.tsv"
    for path, digest in ((live, sha(sample)), (stale, "0" * 64)):
        path.write_text(f"sample.rush-keeper\t1\t{digest}\tThe Rush Keeper\n", encoding="utf-8")

    policy = work / "PickerPolicyProbe.exe"
    compile_to(policy, [HERE / "PickerPolicyProbe.cs", ROOT / "Mods/CaptainDuel/PickerSeats.cs",
                       ROOT / "Mods/CaptainDuel/ControllerRegistry.cs", ROOT / "Shared/Game/FrontierLords.cs"],
               switches=["/define:LIVE_CONTROLLERS"])
    with tempfile.TemporaryDirectory(prefix="local-picker-policy-", dir=work) as sandbox:
        with (out / "picker-policy.log").open("w", encoding="utf-8") as log:
            subprocess.run([str(policy), str(Path(sandbox) / plugin_path / "CaptainPeer.exe"),
                            str(sample), str(live), str(stale)], check=True, stdout=log, stderr=subprocess.STDOUT)

    for name in ("Launch-LocalPicker.ps1", "verify.py", "RUNBOOK.md"):
        shutil.copy2(HERE / name, out / name)
    files = [game / p for p in (rel_native, rel_managed, rel_map)] + [plugin / name for name in binaries]
    files.extend([sample, renamed, live, stale, *(p for p in lord.iterdir() if p.is_file())])
    manifest = {
        "mode": "manual-local-custom-skirmish",
        "frozenRuntime": str(frozen),
        "installedSource": str(source),
        "installedHashes": source_hashes,
        "fixtureHashes": {p.relative_to(out).as_posix(): sha(p) for p in files},
        "sourceChecks": (out / "picker-policy.log").read_text(encoding="utf-8").strip(),
        "nativeGameLaunched": False,
    }
    if any(sha(source / p) != digest for p, digest in source_hashes.items()):
        raise RuntimeError("Installed input changed during staging.")
    (out / "fixture.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    print(out / "fixture.json")


if __name__ == "__main__":
    main()
