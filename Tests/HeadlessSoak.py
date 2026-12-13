"""Check four hidden builds, or run the mixed native soak on a reserved Windows desktop."""
import argparse
from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager
import ctypes as c
from ctypes import wintypes as w
from itertools import product
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from Shared import headless
from Shared.game import find_game


def snapshot(root):
    """Compare names, size and last-write timestamps without opening game or save files."""
    def fail(error):
        raise error
    entries = {}
    if root.exists():
        for directory, folders, files in os.walk(root, onerror=fail):
            for name in folders + files:
                path = Path(directory) / name
                info = path.stat()
                entries[path] = (info.st_size, info.st_mtime_ns)
    return entries


def system_times():
    idle, kernel, user = c.c_ulonglong(), c.c_ulonglong(), c.c_ulonglong()
    if not c.windll.kernel32.GetSystemTimes(c.byref(idle), c.byref(kernel), c.byref(user)):
        raise c.WinError()
    return idle.value, kernel.value + user.value


def native_overlap(work):
    # Exclude setup, map generation and compilation. Wide phases are separate
    # processes, so only count time spent inside an actual probe phase.
    intervals = []
    for label, binary in (("captain1", "Captain.exe"), ("captain2", "Captain.exe"),
                          ("frontier", "FrontierMatchProbe.exe"), ("wide", "EditorProbe.exe")):
        lines = (work / label / "runner.log").read_text(errors="replace").splitlines()
        intervals.append([tuple(map(int, line.split()[2:])) for line in lines
                          if line.startswith("slot-time " + binary + " ")])
    return sum(max(0, min(end for _, end in group) - max(start for start, _ in group))
               for group in product(*intervals)) / 1e9


@contextmanager
def observe_desktop():
    """Count top-level SHOW events, including windows gone before event delivery."""
    user = c.windll.user32
    user.GetProcessWindowStation.restype = w.HANDLE
    user.GetThreadDesktop.restype = w.HANDLE
    desktop = user.GetThreadDesktop(c.windll.kernel32.GetCurrentThreadId())
    names = []
    for handle in (user.GetProcessWindowStation(), desktop):
        name = c.create_unicode_buffer(256)
        if not user.GetUserObjectInformationW(w.HANDLE(handle), 2, name, c.sizeof(name), None):
            raise c.WinError()
        names.append(name.value)

    events = []
    callback = c.WINFUNCTYPE(None, w.HANDLE, w.DWORD, w.HWND, w.LONG, w.LONG, w.DWORD, w.DWORD)
    user.GetAncestor.restype = w.HWND

    @callback
    def shown(hook, event, hwnd, obj, child, thread, timestamp):
        if hwnd and obj == 0 and child == 0 and user.GetAncestor(w.HWND(hwnd), 2) in (None, hwnd):
            events.append(timestamp)

    def pump():
        msg = w.MSG()
        while user.PeekMessageW(c.byref(msg), None, 0, 0, 1):
            user.TranslateMessage(c.byref(msg))
            user.DispatchMessageW(c.byref(msg))

    user.SetWinEventHook.restype = w.HANDLE
    hook = user.SetWinEventHook(0x8002, 0x8002, None, shown, 0, 0, 0)  # EVENT_OBJECT_SHOW
    if not hook:
        raise c.WinError()
    try:
        yield "\\".join(names), events, pump
    finally:
        pump()
        user.UnhookWinEvent(w.HANDLE(hook))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--native", action="store_true",
                        help="Start live matches. Use only during the dev:native-trials reservation.")
    args = parser.parse_args()
    work = Path(tempfile.mkdtemp(dir=headless.scratch(), prefix="soak-"))
    print(work, flush=True)
    protected = {"install": find_game(), "LocalLow": Path(os.environ["USERPROFILE"]) / "AppData/LocalLow",
                 "CrusaderCaptain": Path(os.environ["LOCALAPPDATA"]) / "CrusaderCaptain"}
    before = {name: snapshot(path) for name, path in protected.items()}
    captain = ["Mods/PlayerSkirmish/play.py", "--lockstep", "--seed", "1234", "--ticks", "16000"]
    frontier = ["Tests/FrontierMatchProbe.py", "--teams", "split", "--prebuilt", "off",
                "--lockstep", "--seed", "1234", "--ticks", "8000"]
    wide = ["Mods/LargeMaps/probe.py", "--match", "--size", "1600", "--timeout", "120"]

    def run(label, command):
        slot = headless.Slot(work / label)
        slot.env["CRUSADER_SLOT_TIMINGS"] = "1"
        argv = [sys.executable, "-B", str(ROOT / command[0]), *command[1:]]
        if not args.native:
            argv.append("--build-only")
        start = time.monotonic()
        with (slot.work / "runner.log").open("wb") as log:
            result = slot.run(argv, timeout=600, stdout=log, stderr=subprocess.STDOUT)
        return start, time.monotonic(), result.returncode

    with observe_desktop() as (desktop, events, pump), ThreadPoolExecutor(max_workers=4) as pool:
        if args.native and desktop.lower() != r"winsta0\default":
            raise RuntimeError(r"Native flash verification requires WinSta0\Default, found " + desktop)

        def collect(jobs):
            while not all(job.done() for job in jobs.values()):
                pump()
                time.sleep(0.02)
            return {label: job.result() for label, job in jobs.items()}

        if args.native:
            # Use identical map bytes for the repeat and keep generation outside the K=4 interval.
            from Mods.LargeMaps.generate import generate
            fixture = pool.submit(generate, protected["install"], work / "maps", "2v4", 42,
                                  title="Frontier native test", slot=headless.Slot(work / "generator"))
            map_path, _ = collect({"map": fixture})["map"]
            frontier.extend(["--map", str(map_path)])
        commands = {"captain1": captain + ["--report", str(work / "first.json")],
                    "captain2": captain + ["--report", str(work / "second.json")],
                    "frontier": frontier + ["--work", str(work / "first")], "wide": wide}
        idle, total = system_times()
        results = collect({label: pool.submit(run, label, cmd) for label, cmd in commands.items()})
        end_idle, end_total = system_times()
        overlap = min(r[1] for r in results.values()) - max(r[0] for r in results.values())
        if args.native and all(r[2] == 0 for r in results.values()):
            # Repeat both seeded cases after the mixed run, across a wall-clock second.
            time.sleep(1.1)
            results.update(collect({
                "repeat": pool.submit(run, "repeat", frontier + ["--work", str(work / "second")]),
                "control": pool.submit(run, "control", captain + ["--report", str(work / "control.json")])}))
    changed = {}
    for name, path in protected.items():
        after = snapshot(path)
        changed[name] = sum(before[name].get(k) != after.get(k) for k in before[name].keys() | after.keys())
    cpu_idle = 100 * (end_idle - idle) / (end_total - total)
    report = dict(native=args.native, desktop=desktop, windowShows=len(events), changes=changed,
                  idlePercent=cpu_idle, fourRunnerOverlapSeconds=overlap,
                  exits={name: row[2] for name, row in results.items()})
    passed = not any(report["exits"].values()) and overlap > 0 and not events and not any(changed.values())
    if args.native and not any(report["exits"].values()):
        def read(name):
            return json.loads((work / name).read_text(encoding="utf-8-sig"))
        report["captainEqual"] = read("first.json") == read("second.json") == read("control.json")
        report["frontierEqual"] = read("first/results.json") == read("second/results.json")
        report["fourNativeOverlapSeconds"] = native_overlap(work)
        passed &= report["fourNativeOverlapSeconds"] > 0
        passed &= report["captainEqual"] and report["frontierEqual"] and cpu_idle >= 15
    report["passed"] = passed
    summary = json.dumps(report, indent=2)
    (work / "summary.json").write_text(summary, encoding="utf-8")
    print(summary)
    return int(not passed)


if __name__ == "__main__":
    sys.exit(main())
