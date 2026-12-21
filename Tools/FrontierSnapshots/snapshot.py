"""Build, capture, verify and compare private Frontier diagnostic snapshots."""
import argparse
from contextlib import contextmanager
import hashlib
import json
import math
import os
from pathlib import Path, PurePosixPath
import posixpath
import re
import shutil
import signal
import socket
import struct
import subprocess
import sys
import tempfile
import time

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parents[1]))
from Shared.game import GAME_NAME, MANAGED, NATIVE_SHA256, ROOT, api_sources, default_profile, framework_dir

PLAYER = ROOT / "Mods/PlayerSkirmish"
NATIVE = "Plugins/x86_64/CrusaderDE.dll"
LORDS = [("The Iron Warden", "Iron Gate"), ("The Kestrel", "Falcon Roost"),
         ("The Sapper", "Breach Yard")]
FRONTIER = ("The Copper Rider", "The Salt Widow", "The Bellfounder", "The Orchard Keeper")
WINDOWS_SLOTS = (("MSI PC", "live-match"),)
LINUX_SLOTS = (("MSI GE72", "simulation"), ("HPS", "verification"))
DEFAULT_WINELOADER = "/usr/lib/wine/wine64"
WINE_DLL_OVERRIDES = "zlib1=n,b;mshtml=;winemenubuilder.exe=d"
if os.name == "nt":
    DEVICE, SLOT = WINDOWS_SLOTS[0]
    LOCK = Path(r"D:\CrusaderHeadless\native-slot.lock")
else:
    DEVICE, SLOT = "HPS", "verification"
    LOCK = Path.home() / ".local/share/crushader-verification/native-slot.lock"


def digest(path):
    if path.is_symlink() or not path.is_file() or not path.stat().st_size:
        raise ValueError(f"Missing, linked or empty hash input: {path}")
    sha = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            sha.update(chunk)
    return sha.hexdigest()


def check(path, expected):
    if digest(path) != expected:
        raise ValueError(f"SHA-256 hash mismatch: {path}")


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def write(path, value):
    path.write_text(json.dumps(value, sort_keys=True, indent=2, allow_nan=False) + "\n", encoding="utf-8")


@contextmanager
def publish(out):
    if out.exists():
        raise ValueError(f"Output must be new: {out}")
    if any((parent / "manifest.json").is_file() and (parent / "game.msv").exists()
           for parent in out.parents):
        raise ValueError("Cannot write inside a snapshot")
    out.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=out.parent) as tmp:
        folder = Path(tmp)
        yield folder
        folder.rename(out)


def build(data, out):
    check(data / NATIVE, NATIVE_SHA256)
    fw = framework_dir()
    sources = api_sources(offline=True) + sorted(PLAYER.glob("*.cs")) + [HERE / "Snapshot.cs"]
    refs = [fw / "System.Web.Extensions.dll"] + [data / "Managed" / (n + ".dll") for n in MANAGED]
    hashes = {p.relative_to(ROOT).as_posix(): digest(p) for p in sources}
    with publish(out) as folder:
        exe = folder / "controller.exe"
        subprocess.run([str(fw / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/optimize+",
                        "/main:Snapshot", "/out:" + str(exe), *["/r:" + str(p) for p in refs],
                        *map(str, sources)], check=True)
        for name, value in hashes.items():
            check(ROOT / name, value)
        write(folder / "controller.json", {"version": 1, "exe": digest(exe), "sources": hashes})
    print("Controller manifest SHA-256", digest(out / "controller.json"))


def controller(folder, pin):
    path = folder / "controller.json"
    check(path, pin)
    metadata = read(path)
    sources = metadata["sources"]
    if metadata["version"] != 1 or not isinstance(sources, dict) or not sources or not all(
            re.fullmatch("[a-f0-9]{64}", s) for s in sources.values()):
        raise ValueError("Invalid controller source hashes")
    check(folder / "controller.exe", metadata["exe"])
    return metadata


def assets(rivals):
    for lord, castle in LORDS[:rivals]:
        root = ROOT / "CustomLords/Hard Lords" / lord
        yield root / (lord + ".lordjson")
        yield root / (castle + ".aivjson")


def binaries(data, scenario):
    names = [NATIVE, "StreamingAssets/Maps/" + scenario["map"] + ".map"]
    names.extend("Managed/" + name + ".dll" for name in MANAGED)
    hashes = {name: digest(data / name) for name in names}
    if hashes[NATIVE] != NATIVE_SHA256:
        raise ValueError("Unsupported native hash. Expected DE 2.8.2")
    return hashes


def verify(folder, pin, data):
    path = folder / "manifest.json"
    check(path, pin)
    manifest = read(path)
    if manifest["version"] != 1 or manifest["diagnosticOnly"] is not True:
        raise ValueError("Unsupported snapshot")
    scenario = manifest["scenario"]
    if binaries(data, scenario) != manifest["binaries"]:
        raise ValueError("Game binary or map hash mismatch")
    files = manifest["files"]
    required = {"game.msv", "controller.json", "controller.exe", "state.json",
                *(p.name for p in assets(scenario["rivals"]))}
    if set(files) != required or {p.name for p in folder.iterdir()} != required | {"manifest.json"}:
        raise ValueError("Unexpected snapshot contents")
    for name in required:
        check(folder / name, files[name])
    controller(folder, files["controller.json"])
    state = read(folder / "state.json")
    serials = [u["Serial"] for u in state["units"]]
    if (state["tick"] != scenario["tick"] or state["clock"] < 0 or not 1 <= state["mapSize"] <= 800
            or not state["keeps"] or not serials or len(serials) != len(set(serials))):
        raise ValueError("Invalid snapshot clock, map or tracked identities")
    return manifest


def _allowed_slots():
    if os.name == "nt":
        return ((DEVICE, SLOT),)
    return LINUX_SLOTS


@contextmanager
def reserve(receipt):
    # MachineSpirit owns the reservation. The queue operator supplies its local receipt.
    lease = read(receipt)
    if not isinstance(lease, dict):
        raise ValueError("Expected an active reservation for this host and slot")
    lease_id = lease.get("id")
    expires = lease.get("expires")
    if (not lease_id or isinstance(lease_id, bool)
            or (isinstance(lease_id, str) and not lease_id.strip())
            or lease.get("host") != socket.gethostname()
            or (lease.get("device"), lease.get("slot")) not in _allowed_slots()
            or not isinstance(expires, (int, float)) or isinstance(expires, bool)
            or not math.isfinite(expires) or not time.time() < expires):
        raise ValueError("Expected an active reservation for this host and slot")
    LOCK.parent.mkdir(parents=True, exist_ok=True)
    with LOCK.open("a+b") as lock:
        lock.seek(0)
        if os.name == "nt":
            import msvcrt
            msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
        else:
            import fcntl
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        yield lease


def _is_executable(path):
    return os.path.isfile(path) and os.access(path, os.X_OK)


def _resolve_wineloader(env):
    override = env.get("WINELOADER", "").strip()
    if override:
        return override
    if _is_executable(DEFAULT_WINELOADER):
        return DEFAULT_WINELOADER
    return shutil.which("wine64") or shutil.which("wine") or "wine"


def _resolve_wineserver(env, wineloader=None):
    override = env.get("WINESERVER", "").strip()
    if override:
        return override
    found = shutil.which("wineserver64") or shutil.which("wineserver")
    if found:
        return found
    candidates = [
        "/usr/lib/x86_64-linux-gnu/wine/wineserver",
        "/usr/lib/wine/wineserver64",
        "/usr/lib/wine/wineserver",
    ]
    if wineloader:
        loader_dir = posixpath.dirname(wineloader.replace("\\", "/"))
        if loader_dir:
            candidates.extend([
                posixpath.join(loader_dir, "wineserver64"),
                posixpath.join(loader_dir, "wineserver"),
            ])
    seen = set()
    for candidate in candidates:
        if candidate in seen:
            continue
        seen.add(candidate)
        if _is_executable(candidate):
            return candidate
    return None


def _wine_z_path(path):
    if isinstance(path, PurePosixPath) and not isinstance(path, Path):
        posix = posixpath.normpath(str(path))
    elif isinstance(path, Path):
        resolved = path.resolve()
        posix = resolved.as_posix()
        if resolved.drive:
            posix = "/" + posix[len(resolved.drive):].lstrip("/")
    else:
        text = os.path.abspath(str(path)).replace("\\", "/")
        if len(text) >= 2 and text[1] == ":":
            text = "/" + text[2:].lstrip("/")
        posix = posixpath.normpath(text)
    if not posix.startswith("/"):
        raise ValueError(f"Expected an absolute path for Wine Z: mapping: {path}")
    return "Z:" + posix.replace("/", "\\")


def _verify_wine_z_drive(wineprefix):
    z_drive = posixpath.join(wineprefix, "dosdevices", "z:")
    try:
        target = os.path.realpath(z_drive)
    except OSError as error:
        raise ValueError(f"Wine prefix dosdevices/z: must resolve to /: {z_drive}") from error
    if target != "/":
        raise ValueError(f"Wine prefix dosdevices/z: must resolve to /: {z_drive} -> {target}")


def _terminate_process_group(proc):
    killpg = getattr(os, "killpg", None)
    pid = getattr(proc, "pid", None)
    sigterm = getattr(signal, "SIGTERM", None)
    sigkill = getattr(signal, "SIGKILL", None)
    if killpg is not None and isinstance(pid, int) and pid > 0 and sigterm is not None:
        group_alive = False
        try:
            killpg(pid, sigterm)
            group_alive = True
        except (ProcessLookupError, OSError):
            group_alive = False
        if proc.poll() is None:
            try:
                proc.wait(timeout=2)
            except subprocess.TimeoutExpired:
                pass
        if group_alive:
            deadline = time.monotonic() + (0.2 if proc.poll() is not None else 0.0)
            while True:
                try:
                    killpg(pid, 0)
                except ProcessLookupError:
                    group_alive = False
                    break
                except OSError:
                    break
                if time.monotonic() >= deadline:
                    break
                time.sleep(0.02)
        if (group_alive or proc.poll() is None) and sigkill is not None:
            try:
                killpg(pid, sigkill)
            except (ProcessLookupError, OSError):
                pass
    if proc.poll() is None:
        try:
            proc.kill()
        except OSError:
            pass
    try:
        proc.wait(timeout=5)
    except (OSError, subprocess.SubprocessError):
        pass


def _stop_wineserver(env, wineloader):
    wineprefix = env.get("WINEPREFIX", "").strip()
    if not wineprefix:
        return
    wineserver = _resolve_wineserver(env, wineloader)
    if not wineserver:
        return
    ws_env = {
        "WINEPREFIX": wineprefix,
        "WINEDEBUG": "-all",
        "DISPLAY": "",
        "WAYLAND_DISPLAY": "",
    }
    for key in ("PATH", "HOME", "USER", "LOGNAME", "XDG_RUNTIME_DIR", "WINEARCH"):
        if key in env:
            ws_env[key] = env[key]
    try:
        subprocess.run(
            [wineserver, "-k"],
            env=ws_env,
            stdin=subprocess.DEVNULL,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            check=False,
            timeout=5,
        )
    except (OSError, subprocess.SubprocessError):
        pass


def _run_wine(command, *, cwd, env, timeout, stdout, wineloader):
    proc = subprocess.Popen(
        command,
        cwd=cwd,
        env=env,
        stdin=subprocess.DEVNULL,
        stdout=stdout,
        stderr=subprocess.STDOUT,
        start_new_session=True,
    )
    failed = False
    try:
        returncode = proc.wait(timeout=timeout)
        if returncode != 0:
            raise subprocess.CalledProcessError(returncode, command)
    except BaseException:
        failed = True
        raise
    finally:
        if failed:
            _terminate_process_group(proc)
            _stop_wineserver(env, wineloader)


def run(work, args, request, lease):
    data = args.data
    write(work / "request.json", request)
    command = [str(work / "controller.exe"), str(data)]
    env = {k: v for k, v in os.environ.items() if not k.startswith(("FRONTIER_", "CAPTAIN_"))}
    env.update(FRONTIER_TEAM_RULES="default=local", FRONTIER_REPLAY_DIR="off")
    wineloader = None
    if os.name != "nt":
        wineprefix = env.get("WINEPREFIX", "").strip()
        if not wineprefix:
            raise ValueError("Set the reserved private WINEPREFIX")
        _verify_wine_z_drive(wineprefix)
        env["WINEPREFIX"] = wineprefix
        wineloader = _resolve_wineloader(env)
        if env.get("WINELOADER", "").strip() or "/" in wineloader or os.path.sep in wineloader:
            env["WINELOADER"] = wineloader
        else:
            env.pop("WINELOADER", None)
        wine_tmp = work / "tmp"
        wine_tmp.mkdir(parents=True, exist_ok=True)
        wine_tmp_z = _wine_z_path(wine_tmp)
        env.update(
            DISPLAY="",
            WAYLAND_DISPLAY="",
            WINEDEBUG="-all",
            WINEDLLOVERRIDES=WINE_DLL_OVERRIDES,
            TEMP=wine_tmp_z,
            TMP=wine_tmp_z,
        )
        command = [wineloader, command[0], _wine_z_path(data)]
    if read(args.reservation) != lease:
        raise ValueError("Reservation changed during the run")
    remaining = lease["expires"] - time.time()
    if remaining <= 0:
        raise ValueError("Expired reservation")
    start = time.monotonic()
    log_path = work / "native.log"
    try:
        with log_path.open("wb") as log:
            if os.name == "nt":
                subprocess.run(command, cwd=work, env=env, check=True, timeout=remaining,
                               stdout=log, stderr=subprocess.STDOUT)
            else:
                _run_wine(command, cwd=work, env=env, timeout=remaining, stdout=log,
                          wineloader=wineloader)
    except subprocess.SubprocessError as error:
        with log_path.open("rb") as log:
            log.seek(max(0, log_path.stat().st_size - 2048))
            tail = log.read().decode("utf-8", errors="replace")
        raise ValueError(f"Failed native {request['mode']}: {error}\n{tail}") from error
    return round(time.monotonic() - start, 3)


def capture(args, lease):
    scenario = dict(tick=args.tick, map=args.map, rivals=args.opponents, seed=args.seed,
                    frontier=args.frontier, peaceMinutes=args.peace_minutes, prebuilt=not args.open,
                    warChest=args.war_chest, track=args.track)
    if not re.fullmatch(r"[\w ()'-]+", args.map) or not 1 <= args.tick <= 2147443646:
        raise ValueError("Invalid map name or capture tick")
    if not -2147483648 <= args.seed <= 2147483647 or not 0 <= args.peace_minutes <= 60:
        raise ValueError("Invalid seed or peace minutes")
    game = binaries(args.data, scenario)
    controller(args.build, args.build_sha256)
    with publish(args.out) as folder:
        inputs = [args.build / "controller.exe", args.build / "controller.json", *assets(args.opponents)]
        files = {path.name: digest(path) for path in inputs}
        with tempfile.TemporaryDirectory(dir=folder.parent) as tmp:
            work = Path(tmp)
            for path in inputs:
                shutil.copyfile(path, work / path.name)
                check(work / path.name, files[path.name])
            controller(work, args.build_sha256)
            seconds = run(work, args, dict(scenario, mode="capture"), lease)
            for name in [*files, "game.msv", "state.json"]:
                shutil.copyfile(work / name, folder / name)
        for name in ("game.msv", "state.json"):
            files[name] = digest(folder / name)
        write(folder / "manifest.json", dict(version=1, diagnosticOnly=True, scenario=scenario,
                                             files=files, binaries=game, seconds=seconds, device=lease["device"]))
        pin = digest(folder / "manifest.json")
        verify(folder, pin, args.data)
    print("Snapshot manifest SHA-256", pin)


CHOICES = {"posture": ("balanced", "fortify", "raid", "assault"),
           "focus": ("balanced", "mobile", "ranged", "heavy"),
           "milestone": ("automatic", "economy", "outer_wall", "muster", "relief")}
POLICY_WEIGHT_COUNT = 56
LEGACY_POLICY_WEIGHT_COUNT = 52


def canonicalize_policy_weights(weights):
    """Validate and round-trip a diagnostic policyWeights vector to 56 IEEE-754 float32s.

    Accepts 56-float vectors directly, or legacy 52-float vectors padded with neutral 0.0f
    for w[52..55] (ReserveScale, SiegeReserveBias, TowerGarrisonUrgency, MeleeScreenUrgency).
    """
    if not isinstance(weights, list) or len(weights) not in (POLICY_WEIGHT_COUNT, LEGACY_POLICY_WEIGHT_COUNT):
        raise ValueError(
            f"policyWeights must be a JSON list of {POLICY_WEIGHT_COUNT} "
            f"(or legacy {LEGACY_POLICY_WEIGHT_COUNT}) finite numbers"
        )
    canonical = []
    for index, raw in enumerate(weights):
        if isinstance(raw, bool) or not isinstance(raw, (int, float)):
            raise ValueError(f"policyWeights[{index}] must be a finite number")
        val = float(raw)
        if not math.isfinite(val):
            raise ValueError(f"policyWeights[{index}] must be finite")
        try:
            packed = struct.pack("<f", val)
        except OverflowError as error:
            raise ValueError(f"policyWeights[{index}] overflows float32") from error
        f32 = struct.unpack("<f", packed)[0]
        if not math.isfinite(f32):
            raise ValueError(f"policyWeights[{index}] overflows float32")
        canonical.append(0.0 if f32 == 0.0 else f32)
    while len(canonical) < POLICY_WEIGHT_COUNT:
        canonical.append(0.0)
    return canonical


def policy_weights_sha256(weights):
    """Compute canonical SHA-256 hex digest over packed little-endian IEEE-754 float32 weights."""
    canonical = canonicalize_policy_weights(weights)
    payload = struct.pack("<" + "f" * POLICY_WEIGHT_COUNT, *canonical)
    return hashlib.sha256(payload).hexdigest()


def _load_policy_weights_file(path):
    raw = read(path)
    if isinstance(raw, dict):
        if "best_candidate" in raw and isinstance(raw["best_candidate"], dict) and "weights" in raw["best_candidate"]:
            raw = raw["best_candidate"]["weights"]
        elif "policyWeights" in raw:
            raw = raw["policyWeights"]
        elif "weights" in raw:
            raw = raw["weights"]
        else:
            raise ValueError(
                "Policy weights JSON object must contain 'policyWeights', 'weights', or 'best_candidate.weights'"
            )
    return canonicalize_policy_weights(raw)


def variants(args, manifest):
    default_folder, default_pin = args.snapshot, manifest["files"]["controller.json"]
    cli_build = getattr(args, "build", None)
    cli_build_sha = getattr(args, "build_sha256", None)
    if bool(cli_build) != bool(cli_build_sha):
        raise ValueError("Pass both --build and --build-sha256 together")
    if cli_build and cli_build_sha:
        default_folder, default_pin = Path(cli_build).resolve(), cli_build_sha
        controller(default_folder, default_pin)
    if args.command == "resume":
        rows = [dict(name="resume", **{k: getattr(args, k) for k in CHOICES})]
        policy_file = getattr(args, "policy_weights", None)
        if policy_file is not None:
            rows[0]["policyWeights"] = _load_policy_weights_file(policy_file)
    else:
        rows = read(args.variants)
    if not isinstance(rows, list) or not rows:
        raise ValueError("Provide a non-empty JSON list of strategies")
    seen = set()
    allowed_keys = {"name", "build", "buildSha256", "policyWeights", *CHOICES}
    for row in rows:
        if (not isinstance(row, dict) or set(row) - allowed_keys
                or not isinstance(row.get("name"), str) or not row["name"].strip() or row["name"] in seen
                or any(row.get(k) not in choices for k, choices in CHOICES.items())):
            raise ValueError("Invalid strategy or duplicate name")
        seen.add(row["name"])
        folder, pin = default_folder, default_pin
        if "build" in row or "buildSha256" in row:
            if not row.get("build") or not row.get("buildSha256"):
                raise ValueError("Variant must specify both build and buildSha256")
            folder, pin = Path(row["build"]).resolve(), row["buildSha256"]
        controller(folder, pin)
        raw_weights = row.get("policyWeights")
        if raw_weights is not None:
            canon_weights = canonicalize_policy_weights(raw_weights)
            weights_sha = policy_weights_sha256(canon_weights)
        else:
            canon_weights = None
            weights_sha = None
        strategy = {key: row[key] for key in ("name", *CHOICES)}
        if weights_sha is not None:
            strategy["policyWeightsSha256"] = weights_sha
        yield strategy, folder, pin, canon_weights, weights_sha


def report_iteration(work, out, number, request, pin, strategy, seconds):
    report = read(work / "diagnostic.json")
    end = report["tick"]
    frames = report["frames"]
    if (not request["tick"] < end <= request["tick"] + request["ticks"] or not frames
            or frames[0]["tick"] != request["tick"] + 1 or frames[-1]["tick"] != end
            or frames[-1]["nativeTick"] != report["nativeTick"]):
        raise ValueError("Missing or out-of-window replay frames")
    frame = frames[-1]
    clock = request["captureClock"]
    first = frames[0]["nativeTick"]
    if (not clock <= first <= clock + 3 or frame["nativeTick"] <= clock
            or (end > request["tick"] + 1 and frame["nativeTick"] <= first)):
        raise ValueError("Invalid restored clock or no native progress")
    seats = []
    for score in report["scores"]:
        seat = score["seat"]
        seats.append(dict(seat=seat, alive=score["alive"], recruits=score["recruits"],
                          buildingsLost=score["buildingsLost"],
                          troops=sum(u[0] == seat and u[1] != 55 for u in frame["troops"]),
                          buildings=sum(b[0] == seat for b in frame["buildings"])))
        score["winner"] = 0
    if [s["seat"] for s in seats] != list(range(1, request["rivals"] + 2)):
        raise ValueError("Missing or mismatched score seats")
    outcome = ("local lord eliminated" if not seats[0]["alive"] else
               "opponents eliminated" if not any(s["alive"] for s in seats[1:]) else "unresolved")
    if outcome == "unresolved" and end != request["tick"] + request["ticks"]:
        raise ValueError("Premature diagnostic stop")
    original = report["outcome"]
    report.update(diagnosticOnly=True, progressionEligible=False, snapshotSha256=pin,
                  strategy=strategy, outcome="Snapshot diagnostic: " + outcome)
    if report.get("events"):
        last = report["events"][-1]
        if isinstance(last, dict) and last.get("tick") == end and last.get("message", "").startswith(original + "."):
            last["message"] = report["outcome"] + last["message"][len(original):]
    stem = f"iteration-{number:04d}"
    write(out / (stem + ".json"), report)
    template = (PLAYER / "replay.html").read_text(encoding="utf-8")
    payload = json.dumps(report, allow_nan=False, separators=(",", ":")).replace("<", "\\u003c")
    (out / (stem + ".html")).write_text(template.replace("__MATCH_DATA__", payload), encoding="utf-8")
    return dict(strategy=strategy, seconds=seconds, steps=end - request["tick"], outcome=outcome,
                firstClock=frames[0]["nativeTick"], finalClock=frame["nativeTick"], seats=seats,
                economy={key: frame[key] for key in ("gold", "food", "population", "housing", "popularity")
                         if key in frame}, report=stem + ".json", replay=stem + ".html")


def sweep(args, lease):
    if not 1 <= args.ticks <= 40000:
        raise ValueError("Resume cap must be 1..40000 ticks")
    frozen = args.snapshot.resolve()
    if frozen == args.out or frozen in args.out.parents:
        raise ValueError("Output must be outside the frozen snapshot")
    manifest = verify(frozen, args.sha256, args.data)
    capture_clock = read(frozen / "state.json")["clock"]
    jobs = list(variants(args, manifest))
    results = []
    with publish(args.out) as out:
        for number, (strategy, folder, pin, canon_weights, weights_sha) in enumerate(jobs, 1):
            with tempfile.TemporaryDirectory(dir=out.parent) as tmp:
                work = Path(tmp)
                for name, value in manifest["files"].items():
                    if name in ("controller.exe", "controller.json"):
                        shutil.copyfile(folder / name, work / name)
                    else:
                        shutil.copyfile(frozen / name, work / name)
                        check(work / name, value)
                identity = controller(work, pin)
                request = dict(manifest["scenario"], mode="resume", ticks=args.ticks,
                               captureClock=capture_clock,
                               **{key: strategy[key] for key in ("name", *CHOICES)})
                if canon_weights is not None:
                    request["policyWeights"] = canon_weights
                seconds = run(work, args, request, lease)
                verify(frozen, args.sha256, args.data)
                row = report_iteration(work, out, number, request, args.sha256, strategy, seconds)
                row.update(buildSha256=pin, controllerSha256=identity["exe"],
                           policyWeightsSha256=weights_sha)
                results.append(row)
        write(out / "comparison.json", dict(version=1, diagnosticOnly=True, progressionEligible=False,
              device=lease["device"], host=lease["host"], slot=lease["slot"], snapshotSha256=args.sha256,
              saveSha256=manifest["files"]["game.msv"], captureClock=capture_clock,
              scenario=manifest["scenario"], tickCap=args.ticks, iterations=results))
    print("Comparison", args.out / "comparison.json")


def main(argv=None):
    cli = argparse.ArgumentParser(description=__doc__)
    commands = cli.add_subparsers(dest="command", required=True)
    for name in ("build", "capture", "verify", "resume", "sweep"):
        parser = commands.add_parser(name)
        parser.add_argument("--data", type=Path, required=True, help="Absolute game _Data directory")
        if name != "verify":
            parser.add_argument("--out", type=Path, required=True)
        if name in ("verify", "resume", "sweep"):
            parser.add_argument("--snapshot", type=Path, required=True)
            parser.add_argument("--sha256", required=True)
        if name in ("capture", "resume", "sweep"):
            parser.add_argument("--reservation", type=Path, required=True)
        if name in ("capture", "resume", "sweep"):
            parser.add_argument("--build", type=Path, required=name == "capture")
            parser.add_argument("--build-sha256", required=name == "capture")
        if name in ("resume", "sweep"):
            parser.add_argument("--ticks", type=int, required=True)
        if name == "resume":
            for key, choices in CHOICES.items():
                parser.add_argument("--" + key, choices=choices, default=choices[0])
            parser.add_argument("--policy-weights", type=Path, default=None,
                                help="Optional JSON file containing diagnostic policyWeights array")
        if name == "sweep":
            parser.add_argument("--variants", type=Path, required=True)
        if name == "capture":
            parser.add_argument("--tick", type=int, required=True)
            parser.add_argument("--map", default="Border Patrol")
            parser.add_argument("--opponents", type=int, choices=(1, 2, 3), default=1)
            parser.add_argument("--frontier", choices=FRONTIER, default=FRONTIER[0])
            parser.add_argument("--seed", type=int, default=1234)
            parser.add_argument("--open", action="store_true", help="Build castles from scratch")
            parser.add_argument("--peace-minutes", type=int, default=0)
            parser.add_argument("--war-chest", action="store_true")
            parser.add_argument("--track", type=int, action="append", default=[], help="Additional unit serial")
    args = cli.parse_args(argv)
    args.data = args.data.resolve()
    if args.command == "verify":
        verify(args.snapshot, args.sha256, args.data)
        print("Verified", args.sha256)
        return
    args.out = args.out.resolve()
    protected = [args.data]
    if args.data.name.casefold() == (GAME_NAME + "_Data").casefold():
        protected.append(args.data.parent)
    if os.name == "nt":
        if args.out.drive.upper() != LOCK.drive.upper():
            raise ValueError("Use a private output folder on D: on MSI PC")
        protected.append(default_profile().resolve())
    if any(p == args.out or p in args.out.parents for p in protected):
        raise ValueError("Use a private output folder outside the game installation and player profile")
    if args.command == "build":
        return build(args.data, args.out)
    with reserve(args.reservation) as lease:
        if args.command == "capture":
            capture(args, lease)
        else:
            sweep(args, lease)


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, TypeError, KeyError, subprocess.SubprocessError) as error:
        sys.exit(f"Snapshot error: {error}")
