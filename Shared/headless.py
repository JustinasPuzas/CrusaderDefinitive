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
import threading
import uuid

from Shared.game import NO_WINDOW, hidden_stdio


ROOT = Path(r"D:\CrusaderHeadless")
RAM_FLOOR = 5 * 1024**3 // 2


# Popen does not expose a primary thread handle to resume a suspended process.
# Gate the launch on a private pipe instead. No target code runs until the
# waiting Python process is in the job, so even its first child is accounted for.
_LAUNCH = """
import subprocess, sys, time
if sys.stdin.buffer.readline().strip() != b'go':
    sys.exit(1)
with subprocess.Popen(sys.argv[2:], stdin=subprocess.DEVNULL,
                      creationflags=subprocess.CREATE_NO_WINDOW) as target:
    start = time.monotonic_ns()
    code = target.wait()
    end = time.monotonic_ns()
if sys.argv[1]:
    with open(sys.argv[1], 'x') as timings:
        print(start, end, file=timings)
# CPython accepts a signed C int. Keep the full Windows DWORD bit pattern.
sys.exit(code if code < 2**31 else code - 2**32)
"""


@contextmanager
def _windows_job():
    from ctypes import wintypes as w

    class BasicLimits(ctypes.Structure):
        _fields_ = [("times", ctypes.c_int64 * 2), ("flags", w.DWORD),
                    ("working_set", ctypes.c_size_t * 2), ("process_limit", w.DWORD),
                    ("affinity", ctypes.c_size_t), ("priority", w.DWORD), ("scheduling", w.DWORD)]

    class ExtendedLimits(ctypes.Structure):
        _fields_ = [("basic", BasicLimits), ("io", ctypes.c_uint64 * 6),
                    ("memory", ctypes.c_size_t * 4)]

    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.CreateJobObjectW.restype = w.HANDLE
    job = w.HANDLE(kernel.CreateJobObjectW(None, None))
    if not job:
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        limits = ExtendedLimits()
        limits.basic.flags = 0x2000  # JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        if not kernel.SetInformationJobObject(job, 9, ctypes.byref(limits), ctypes.sizeof(limits)):
            raise ctypes.WinError(ctypes.get_last_error())
        yield kernel, job
    finally:
        kernel.CloseHandle(job)


def _stop_members(kernel, job):
    # A terminated process can leave the job's active count before its image
    # and working directory are unlocked. Wait on the process handles themselves.
    from ctypes import wintypes as w
    kernel.OpenProcess.restype = w.HANDLE
    handles = []
    try:
        capacity = 16
        while True:
            class Members(ctypes.Structure):
                _fields_ = [("assigned", w.DWORD), ("count", w.DWORD), ("pids", ctypes.c_size_t * capacity)]
            members = Members()
            if kernel.QueryInformationJobObject(job, 3, ctypes.byref(members), ctypes.sizeof(members), None):
                break
            if ctypes.get_last_error() != 234:  # ERROR_MORE_DATA
                raise ctypes.WinError(ctypes.get_last_error())
            capacity *= 2
        for pid in members.pids[:members.count]:
            handle = kernel.OpenProcess(0x100000, False, pid)  # SYNCHRONIZE
            if handle:
                handles.append(w.HANDLE(handle))
        if not kernel.TerminateJobObject(job, 1):
            raise ctypes.WinError(ctypes.get_last_error())
        for handle in handles:
            if kernel.WaitForSingleObject(handle, 10000) != 0:
                raise TimeoutError("Hidden process tree did not exit.")
    finally:
        for handle in handles:
            kernel.CloseHandle(handle)


@contextmanager
def hidden_process(command, *, cwd, env, stdout=subprocess.PIPE, stderr=subprocess.PIPE, timings=""):
    """Keep the entire hidden tree bounded by this context, even with inherited pipes."""
    options = dict(cwd=cwd, env=env, creationflags=NO_WINDOW, stdout=stdout, stderr=stderr,
                   encoding="utf-8", errors="replace")
    if os.name != "nt":
        with subprocess.Popen(command, stdin=subprocess.DEVNULL, **options) as child:
            try:
                yield child
            finally:
                if child.poll() is None:
                    child.kill()
        return

    with _windows_job() as (kernel, job):
        launch = [sys.executable, "-I", "-S", "-B", "-c", _LAUNCH, str(timings), *command]
        with subprocess.Popen(launch, stdin=subprocess.PIPE, **options) as child:
            errors = []
            def reap_tree():
                # communicate() can still be waiting for EOF after the root is gone.
                child.wait()
                try:
                    _stop_members(kernel, job)
                except OSError as error:
                    errors.append(error)
                    kernel.TerminateJobObject(job, 1)

            monitor = threading.Thread(target=reap_tree, daemon=True)
            try:
                if not kernel.AssignProcessToJobObject(job, ctypes.c_void_p(int(child._handle))):
                    raise ctypes.WinError(ctypes.get_last_error())
                monitor.start()
                child.stdin.write("go\n")
                child.stdin.close()
                child.stdin = None
                yield child
            finally:
                if child.poll() is None:
                    child.kill()
                if monitor.ident is not None:
                    monitor.join()
                if errors:
                    raise errors[0]


_WINDOWS_RESERVED_NAMES = frozenset({
    "con", "prn", "aux", "nul",
    *(f"com{i}" for i in range(1, 10)),
    *(f"lpt{i}" for i in range(1, 10)),
})


def _windows_component_changes_without_extended_prefix(candidate):
    cur = candidate
    while cur.parent != cur:
        name = cur.name
        if not name or name[-1] in (" ", ".") or ":" in name:
            return True
        if name.split(".", 1)[0].rstrip(" ").casefold() in _WINDOWS_RESERVED_NAMES:
            return True
        if os.path.abspath(str(cur)) != str(cur):
            return True
        cur = cur.parent
    return False


def _same_windows_destination(ext_path, plain_path):
    import ntpath

    getfinal = getattr(ntpath, "_getfinalpathname", None)
    ext_cur = ext_path
    plain_cur = plain_path
    while True:
        try:
            ext_stat = os.stat(ext_cur)
        except FileNotFoundError:
            ext_stat = None
        except OSError:
            return False

        if ext_stat is not None:
            try:
                plain_stat = os.stat(plain_cur)
            except OSError:
                return False
            if not os.path.samestat(ext_stat, plain_stat):
                return False
            if getfinal is not None:
                try:
                    if getfinal(str(plain_cur)) != getfinal(str(ext_cur)):
                        return False
                except OSError:
                    return False
            return True

        try:
            plain_stat = os.stat(plain_cur)
        except FileNotFoundError:
            plain_stat = None
        except OSError:
            return False

        if plain_stat is not None:
            # A sibling slot may have created this exact directory between the two stats.
            try:
                ext_retry = os.stat(ext_cur)
            except OSError:
                return False
            if not os.path.samestat(ext_retry, plain_stat):
                return False
            if getfinal is not None:
                try:
                    if getfinal(str(plain_cur)) != getfinal(str(ext_cur)):
                        return False
                except OSError:
                    return False
            return True

        try:
            ext_lstat = os.lstat(ext_cur)
        except FileNotFoundError:
            ext_lstat = None
        except OSError:
            return False
        try:
            plain_lstat = os.lstat(plain_cur)
        except FileNotFoundError:
            plain_lstat = None
        except OSError:
            return False
        if plain_lstat is not None and ext_lstat is None:
            try:
                ext_lstat = os.lstat(ext_cur)
            except OSError:
                return False
        if (ext_lstat is None) != (plain_lstat is None):
            return False
        if ext_lstat is not None and not os.path.samestat(ext_lstat, plain_lstat):
            return False

        if plain_cur.parent == plain_cur or ext_cur.parent == ext_cur:
            return False
        ext_cur = ext_cur.parent
        plain_cur = plain_cur.parent


def strip_extended_prefix(resolved):
    resolved = Path(resolved)
    if os.name != "nt":
        return resolved
    text = str(resolved)
    if not text.startswith("\\\\?\\"):
        return resolved
    tail = text[4:]
    if tail[:4].upper() == "UNC\\":
        return Path("\\\\" + tail[4:])
    if len(tail) >= 3 and tail[0].isascii() and tail[0].isalpha() and tail[1:3] == ":\\":
        candidate = Path(tail)
        if (
            not _windows_component_changes_without_extended_prefix(candidate)
            and _same_windows_destination(resolved, candidate)
        ):
            return candidate
    return resolved


def on_d(path):
    raw = Path(path)
    if os.name == "nt":
        raw_text = str(raw)
        if raw_text.startswith("\\\\?\\") and ".." in raw.parts:
            raise ValueError("Headless scratch and output must be on D: " + str(path))
        for part in raw.parts:
            if part in ("", ".", "..") or part == raw.anchor or part == raw.drive:
                continue
            if part[-1] in (" ", ".") or ":" in part:
                raise ValueError("Headless scratch and output must be on D: " + str(path))
    resolved = strip_extended_prefix(raw.resolve())
    if (
        resolved.drive.upper() != "D:"
        or (os.name == "nt" and (resolved.root != "\\" or _windows_component_changes_without_extended_prefix(resolved)))
    ):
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
    with hidden_stdio(encoding="utf-8") as stdio:
        subprocess.run(command, env=env, cwd=cwd, creationflags=NO_WINDOW,
                       check=True, timeout=180, **stdio)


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
            path = Path(arg[3:] if arg.startswith("/r:") else arg)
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
                        CRUSADER_CONSOLE_UTF8="1",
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
        # Measure just the target lifetime, excluding gate startup and job cleanup.
        timings = ""
        if os.name == "nt" and self.env.get("CRUSADER_SLOT_TIMINGS") == "1":
            timings = self.work / "temp" / (uuid.uuid4().hex + ".times")
        with hidden_process(command, cwd=cwd or self.work, env=self.env, stdout=stdout, stderr=stderr,
                            timings=timings) as child:
            out, err = child.communicate(timeout=timeout)
        if timings and timings.exists():
            print("slot-time", Path(command[0]).name, timings.read_text().strip(), flush=True)
            timings.unlink()
        return subprocess.CompletedProcess(command, child.returncode, out, err)
