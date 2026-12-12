"""Private Windows scratch, compilation and process lifetime for native probes."""
from contextlib import contextmanager
import ctypes
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import time
import uuid


ROOT = Path(r"D:\CrusaderHeadless")
NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)
RAM_FLOOR = 5 * 1024**3 // 2


def on_d(path):
    resolved = path.resolve()
    if resolved.drive.upper() != "D:":
        raise ValueError("Headless scratch and output must be on D: " + str(path))
    return resolved


def scratch():
    root = on_d(ROOT)
    root.mkdir(exist_ok=True, parents=True)
    return root


def available_bytes():
    class MemoryStatus(ctypes.Structure):
        _fields_ = [("length", ctypes.c_uint32), ("load", ctypes.c_uint32),
                    ("total", ctypes.c_uint64), ("available", ctypes.c_uint64),
                    ("remaining", ctypes.c_uint64 * 5)]

    status = MemoryStatus()
    status.length = ctypes.sizeof(status)
    if not ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(status)):
        raise ctypes.WinError()
    return status.available


def compile_hidden(command, *, env=None, cwd=None):
    result = subprocess.run(command, env=env, cwd=cwd, creationflags=NO_WINDOW,
                            capture_output=True, text=True, errors="replace", timeout=180)
    if result.stdout:
        print(result.stdout, end="")
    if result.stderr:
        print(result.stderr, end="", file=sys.stderr)
    result.check_returncode()


def _build_key(command):
    # Include csc, switches, ordered sources and references. Per-slot staging
    # paths change on every invocation, so identify files by name and content.
    digest = hashlib.sha256()
    for arg in command:
        if arg.startswith("/out:"):
            value = "/out:" + Path(arg[5:]).name
        elif arg.startswith("/") and not arg.startswith("/r:") and "/" not in arg[1:]:
            value = arg
        else:
            path = Path(arg.removeprefix("/r:"))
            value = path.name + ":" + hashlib.sha256(path.read_bytes()).hexdigest()
        digest.update(value.encode("utf-8") + b"\0")
    return digest.hexdigest()


@contextmanager
def temporary_slot():
    with tempfile.TemporaryDirectory(prefix="match-", dir=scratch()) as work:
        yield Slot(Path(work))


class Slot:
    def __init__(self, work, *, replays=False):
        self.work = on_d(work)
        temp = self.work / "temp"
        adviser = self.work / "adviser"
        temp.mkdir(parents=True)
        adviser.mkdir()
        self.env = dict(os.environ, TEMP=str(temp), TMP=str(temp), TMPDIR=str(temp),
                        CAPTAIN_ADVISER_DIR=str(adviser), FRONTIER_TEAM_RULES="default=local",
                        FRONTIER_SESSION=uuid.uuid4().hex,
                        FRONTIER_REPLAY_DIR=str(self.work / "replays") if replays else "off")
        for key in ("FRONTIER_ONLINE_MATCH", "FRONTIER_REPLAY_MASTER"):
            self.env.pop(key, None)

    def compile(self, command):
        output = on_d(Path(next(arg[5:] for arg in command if arg.startswith("/out:"))))
        key = _build_key(command)
        cache = on_d(scratch() / "cache" / key)
        cached = cache / output.name
        if cached.is_file():
            shutil.copyfile(cached, output)
            return
        compile_hidden(command, cwd=self.work, env=self.env)
        if key != _build_key(command):
            raise RuntimeError("Compiler inputs changed during the build. Retry after edits settle.")
        cache.mkdir(parents=True, exist_ok=True)
        # Readers only see a complete binary. Each match runs a private copy.
        with tempfile.TemporaryDirectory(dir=cache) as stage:
            pending = Path(stage) / output.name
            shutil.copyfile(output, pending)
            try:
                pending.rename(cached)
            except FileExistsError:
                pass  # Another slot published this key first on Windows.

    def run(self, command, *, timeout, cwd=None, stdout=subprocess.PIPE, stderr=subprocess.PIPE):
        if available_bytes() < RAM_FLOOR:
            raise RuntimeError("Headless slot requires at least 2.5 GiB of free physical RAM.")
        child = subprocess.Popen(command, cwd=cwd or self.work, env=self.env, creationflags=NO_WINDOW,
                                 stdin=subprocess.DEVNULL, stdout=stdout, stderr=stderr,
                                 text=True, errors="replace")
        start = time.monotonic_ns()
        try:
            out, err = child.communicate(timeout=timeout)
        except BaseException:
            if child.poll() is None:
                try:
                    subprocess.run(["taskkill", "/PID", str(child.pid), "/T", "/F"], env=self.env,
                                   creationflags=NO_WINDOW, capture_output=True, timeout=15, check=True)
                finally:
                    if child.poll() is None:
                        child.kill()
                    child.wait(timeout=10)
            raise
        if self.env.get("CRUSADER_SLOT_TIMINGS") == "1":
            print("slot-time", Path(command[0]).name, start, time.monotonic_ns(), flush=True)
        return subprocess.CompletedProcess(command, child.returncode, out, err)
