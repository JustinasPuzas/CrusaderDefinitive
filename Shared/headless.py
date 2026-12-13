"""Private Windows/POSIX scratch, compilation and process lifetime for native probes."""
from contextlib import contextmanager
import ctypes
import hashlib
import os
from pathlib import Path, PurePosixPath
import posixpath
import shutil
import signal
import stat
import subprocess
import sys
import tempfile
import threading
import time
import uuid

from Shared.game import NO_WINDOW, hidden_stdio


_HOST_PATH = type(Path())
WINDOWS_ROOT = _HOST_PATH(r"D:\CrusaderHeadless")
POSIX_ROOT_REL = _HOST_PATH(".local/share/crushader-verification/headless")
ROOT = WINDOWS_ROOT if os.name == "nt" else (_HOST_PATH.home() / POSIX_ROOT_REL)
_INITIAL_ROOT = ROOT
RAM_FLOOR = 5 * 1024**3 // 2
PROC_MEMINFO = _HOST_PATH("/proc/meminfo")
DEFAULT_WINELOADER = "/usr/lib/wine/wine64"
WINE_DLL_OVERRIDES = "zlib1=n,b;mshtml=;winemenubuilder.exe=d"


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


def _is_executable(path):
    return os.path.isfile(path) and os.access(path, os.X_OK)


def resolve_wineloader(env=None):
    """Resolve the Wine 64-bit loader for Ubuntu 26.04 (Wine 10.0) and Ubuntu 24.04 (Wine 9.0)."""
    source = os.environ if env is None else env
    override = source.get("WINELOADER", "").strip()
    if override:
        return override
    if _is_executable(DEFAULT_WINELOADER):
        return DEFAULT_WINELOADER
    return shutil.which("wine64") or shutil.which("wine") or "wine"


def resolve_wineserver(env=None, wineloader=None):
    """Resolve wineserver prioritizing env, PATH, Ubuntu 26.04 multiarch, then legacy /usr/lib/wine."""
    source = os.environ if env is None else env
    override = source.get("WINESERVER", "").strip()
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
        loader_dir = posixpath.dirname(str(wineloader).replace("\\", "/"))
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


def _posix_expanduser(path_text):
    text = str(path_text)
    if text == "~" or text.startswith("~/"):
        home = os.environ.get("HOME", "").strip()
        if home:
            return home if text == "~" else posixpath.join(home, text[2:])
    return os.path.expanduser(text)


def to_wine_path(path):
    """Translate an absolute POSIX (or host) path to Wine Z:\\... format."""
    if path is None:
        raise ValueError("Path for Wine Z: mapping must not be None.")
    if isinstance(path, PurePosixPath) and not isinstance(path, Path):
        raw = str(path)
        if not raw.startswith("/") or "\x00" in raw:
            raise ValueError(f"Expected an absolute path for Wine Z: mapping: {path}")
        posix = posixpath.normpath(raw)
    elif isinstance(path, Path):
        raw = str(path)
        if "\x00" in raw:
            raise ValueError(f"Invalid path for Wine Z: mapping: {path!r}")
        if os.name != "nt" and raw.startswith("/"):
            posix = posixpath.normpath(os.path.realpath(raw))
        else:
            resolved = path.resolve()
            posix = resolved.as_posix()
            if resolved.drive:
                posix = "/" + posix[len(resolved.drive):].lstrip("/")
            posix = posixpath.normpath(posix)
    else:
        raw = str(path)
        if not raw or not raw.strip() or "\x00" in raw:
            raise ValueError(f"Invalid path for Wine Z: mapping: {path!r}")
        if len(raw) >= 3 and raw[0] in ("Z", "z") and raw[1] == ":" and raw[2] in ("\\", "/"):
            tail = posixpath.normpath("/" + raw[2:].replace("\\", "/"))
            tail = "/" + tail.lstrip("/")
            return "Z:" + tail.replace("/", "\\")
        if raw == "~" or raw.startswith("~/"):
            raw = _posix_expanduser(raw)
        if raw.startswith("/"):
            posix = posixpath.normpath(raw)
        else:
            text = os.path.abspath(raw).replace("\\", "/")
            if len(text) >= 2 and text[1] == ":":
                text = "/" + text[2:].lstrip("/")
            posix = posixpath.normpath(text)
    if not posix.startswith("/"):
        raise ValueError(f"Expected an absolute path for Wine Z: mapping: {path}")
    posix = "/" + posix.lstrip("/")
    return "Z:" + posix.replace("/", "\\")


def verify_wine_prefix(wineprefix):
    """Verify a configured WINEPREFIX exists and its dosdevices/z: resolves to /."""
    prefix = os.fspath(wineprefix).strip() if wineprefix is not None else ""
    if not prefix or "\x00" in prefix:
        raise ValueError("Headless Wine execution requires a dedicated WINEPREFIX.")
    if os.name != "nt" and (prefix == "~" or prefix.startswith("~/")):
        prefix = _posix_expanduser(prefix)
    z_drive = posixpath.join(prefix, "dosdevices", "z:")
    try:
        target = os.path.realpath(z_drive)
    except OSError as error:
        raise ValueError(f"Wine prefix dosdevices/z: must resolve to /: {z_drive}") from error
    if target != "/":
        raise ValueError(f"Wine prefix dosdevices/z: must resolve to /: {z_drive} -> {target}")
    return prefix


def _terminate_posix_process_group(proc, *, term_wait=2.0, group_wait=0.2, reap_wait=5.0):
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
                proc.wait(timeout=term_wait)
            except subprocess.TimeoutExpired:
                pass
        if group_alive:
            deadline = time.monotonic() + (group_wait if proc.poll() is not None else 0.0)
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
        proc.wait(timeout=reap_wait)
    except (OSError, subprocess.SubprocessError):
        pass


def _run_wineserver(env, wineloader, flag, *, wineprefix=None, timeout=5):
    """Run a scoped wineserver control command (-k or -w). Returns False only if timed out."""
    prefix = (wineprefix if wineprefix is not None else env.get("WINEPREFIX", "")).strip()
    if not prefix:
        return True
    wineserver = resolve_wineserver(env, wineloader)
    if not wineserver:
        return True
    ws_env = {
        "WINEPREFIX": prefix,
        "WINEDEBUG": "-all",
        "DISPLAY": "",
        "WAYLAND_DISPLAY": "",
        "LC_ALL": "C.UTF-8",
    }
    for key in ("PATH", "HOME", "USER", "LOGNAME", "XDG_RUNTIME_DIR", "WINEARCH", "TMPDIR"):
        if key in env:
            ws_env[key] = env[key]
    try:
        subprocess.run(
            [wineserver, flag],
            env=ws_env,
            stdin=subprocess.DEVNULL,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            creationflags=0,
            check=False,
            timeout=timeout,
        )
        return True
    except subprocess.TimeoutExpired:
        return False
    except (OSError, subprocess.SubprocessError):
        return True


def _ignore_special_files(directory, names):
    ignored = []
    for name in names:
        full = os.path.join(directory, name)
        try:
            mode = os.lstat(full).st_mode
        except OSError:
            continue
        if stat.S_ISFIFO(mode) or stat.S_ISSOCK(mode) or stat.S_ISBLK(mode) or stat.S_ISCHR(mode):
            ignored.append(name)
    return ignored


def prepare_wine_prefix(dest, *, template=None, env=None, timeout=120):
    """Create an isolated per-slot WINEPREFIX via template clone or headless wineboot --init."""
    target = on_d(dest)
    target_path = _HOST_PATH(target)
    if template is not None and str(template).strip():
        template_str = verify_wine_prefix(template)
        template_path = _HOST_PATH(template_str)
        if not template_path.is_dir():
            raise FileNotFoundError(f"Wine prefix template directory not found: {template_path}")
        target_path.parent.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(prefix=".wineprefix-stage-", dir=target_path.parent) as stage:
            staged = _HOST_PATH(stage) / "prefix"
            shutil.copytree(
                template_path,
                staged,
                symlinks=True,
                ignore=_ignore_special_files,
                ignore_dangling_symlinks=True,
            )
            staged.rename(target_path)
        verify_wine_prefix(target_path)
        return target_path

    source_env = dict(os.environ if env is None else env)
    target_path.mkdir(parents=True, exist_ok=True)
    wineloader = resolve_wineloader(source_env)
    boot_env = dict(source_env)
    boot_env.update(
        WINEPREFIX=str(target_path),
        DISPLAY="",
        WAYLAND_DISPLAY="",
        WINEDEBUG="-all",
        WINEDLLOVERRIDES=WINE_DLL_OVERRIDES,
        LC_ALL="C.UTF-8",
    )
    if boot_env.get("WINELOADER", "").strip() or "/" in wineloader or os.path.sep in wineloader:
        boot_env["WINELOADER"] = wineloader
    else:
        boot_env.pop("WINELOADER", None)
    with hidden_process(
        [wineloader, "wineboot", "--init"],
        cwd=target_path,
        env=boot_env,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        wine_prefix=str(target_path),
        wineloader=wineloader,
        private_wineprefix=True,
    ) as child:
        out, err = child.communicate(timeout=timeout)
    if child.returncode != 0:
        detail = (err or out or "").strip()
        raise RuntimeError(f"wineboot --init failed for {target_path} (exit {child.returncode}): {detail}")
    verify_wine_prefix(target_path)
    return target_path


@contextmanager
def hidden_process(command, *, cwd, env, stdout=subprocess.PIPE, stderr=subprocess.PIPE, timings="",
                   wine_prefix=None, wineloader=None, private_wineprefix=False):
    """Keep the entire hidden tree bounded by this context, even with inherited pipes."""
    if os.name != "nt":
        posix_options = dict(
            cwd=cwd,
            env=env,
            creationflags=0,
            start_new_session=True,
            stdout=stdout,
            stderr=stderr,
            encoding="utf-8",
            errors="replace",
        )
        aborted = False
        child = subprocess.Popen(command, stdin=subprocess.DEVNULL, **posix_options)
        try:
            yield child
        except BaseException:
            aborted = True
            raise
        finally:
            try:
                still_running = child.poll() is None
                failed = aborted or still_running or (child.returncode is not None and child.returncode != 0)
                if failed:
                    _terminate_posix_process_group(child)
                    if wine_prefix:
                        _run_wineserver(env, wineloader, "-k", wineprefix=wine_prefix, timeout=5)
                elif wine_prefix:
                    if private_wineprefix:
                        if not _run_wineserver(env, wineloader, "-w", wineprefix=wine_prefix, timeout=10):
                            _run_wineserver(env, wineloader, "-k", wineprefix=wine_prefix, timeout=5)
                else:
                    # Sweep any lingering non-Wine descendants left in the child's process group.
                    killpg = getattr(os, "killpg", None)
                    pid = getattr(child, "pid", None)
                    if killpg is not None and isinstance(pid, int) and pid > 0:
                        try:
                            killpg(pid, 0)
                        except (ProcessLookupError, OSError):
                            pass
                        else:
                            _terminate_posix_process_group(child)
            finally:
                for stream in (child.stdin, child.stdout, child.stderr):
                    if stream is not None:
                        try:
                            stream.close()
                        except OSError:
                            pass
        return

    options = dict(cwd=cwd, env=env, creationflags=NO_WINDOW, stdout=stdout, stderr=stderr,
                   encoding="utf-8", errors="replace")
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
    resolved = _HOST_PATH(resolved)
    if os.name != "nt":
        return resolved
    text = str(resolved)
    if not text.startswith("\\\\?\\"):
        return resolved
    tail = text[4:]
    if tail[:4].upper() == "UNC\\":
        return _HOST_PATH("\\\\" + tail[4:])
    if len(tail) >= 3 and tail[0].isascii() and tail[0].isalpha() and tail[1:3] == ":\\":
        candidate = _HOST_PATH(tail)
        if (
            not _windows_component_changes_without_extended_prefix(candidate)
            and _same_windows_destination(resolved, candidate)
        ):
            return candidate
    return resolved


def _posix_root_str():
    override = os.environ.get("CRUSADER_HEADLESS_ROOT", "").strip()
    if override:
        return _posix_expanduser(override)
    if ROOT != _INITIAL_ROOT:
        return os.fspath(ROOT)
    home = os.environ.get("HOME", "").strip()
    if home:
        return posixpath.join(home, ".local/share/crushader-verification/headless")
    try:
        return os.fspath(_HOST_PATH.home() / POSIX_ROOT_REL)
    except RuntimeError as error:
        raise ValueError("Set HOME or CRUSADER_HEADLESS_ROOT for POSIX headless scratch.") from error


def headless_root():
    """Return the active headless scratch root (D:\\CrusaderHeadless on Windows; POSIX root otherwise)."""
    if os.name == "nt":
        return _HOST_PATH(ROOT)
    root_text = _posix_root_str()
    if root_text.startswith("/") and os.path.sep != "/":
        return PurePosixPath(root_text)
    return _HOST_PATH(root_text)


def _is_path_within(candidate_str, root_str):
    if os.name != "nt" and candidate_str.startswith("/") and root_str.startswith("/"):
        root_p = PurePosixPath(posixpath.normpath(root_str))
        if root_p.parent == root_p:
            return False
        cand_p = PurePosixPath(posixpath.normpath(candidate_str))
        try:
            cand_p.relative_to(root_p)
            return True
        except ValueError:
            return False
    root_p = _HOST_PATH(root_str)
    if root_p.parent == root_p:
        return False
    cand_p = _HOST_PATH(candidate_str)
    try:
        cand_p.relative_to(root_p)
        return True
    except ValueError:
        return False


def _posix_contained_path(path):
    raw_text = os.fspath(path)
    if not isinstance(raw_text, str) or not raw_text.strip() or "\x00" in raw_text:
        raise ValueError("Headless scratch and output must stay inside the POSIX headless root: " + str(path))
    if raw_text == "~" or raw_text.startswith("~/"):
        raw_text = _posix_expanduser(raw_text)
    root_raw = _posix_root_str()
    if not root_raw or "\x00" in root_raw:
        raise ValueError("Invalid POSIX headless root: " + str(root_raw))
    try:
        resolved_root = os.path.realpath(root_raw)
        resolved = os.path.realpath(raw_text)
    except OSError as error:
        raise ValueError("Headless scratch and output must stay inside the POSIX headless root: " + str(path)) from error
    if not _is_path_within(resolved, resolved_root):
        raise ValueError(f"Headless scratch and output must stay inside {resolved_root}: {path}")
    if resolved.startswith("/") and os.path.sep != "/":
        return PurePosixPath(resolved)
    return _HOST_PATH(resolved)


def on_d(path):
    if os.name != "nt":
        return _posix_contained_path(path)
    raw = _HOST_PATH(path)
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
        or resolved.root != "\\"
        or _windows_component_changes_without_extended_prefix(resolved)
    ):
        raise ValueError("Headless scratch and output must be on D: " + str(path))
    return resolved


def scratch():
    root = on_d(headless_root())
    root.mkdir(exist_ok=True, parents=True)
    return root


_MEMINFO_UNITS = {
    "b": 1,
    "kb": 1024,
    "kib": 1024,
    "mb": 1024**2,
    "mib": 1024**2,
    "gb": 1024**3,
    "gib": 1024**3,
}


def _parse_proc_meminfo_bytes(text):
    mem_available = None
    mem_free = None
    for line in text.splitlines():
        if ":" not in line:
            continue
        key, rest = line.split(":", 1)
        key = key.strip()
        if key not in ("MemAvailable", "MemFree"):
            continue
        parts = rest.split()
        if not parts:
            continue
        try:
            amount = int(parts[0])
        except ValueError:
            continue
        if amount < 0:
            continue
        unit = parts[1].lower() if len(parts) > 1 else "kb"
        multiplier = _MEMINFO_UNITS.get(unit)
        if multiplier is None:
            continue
        value_bytes = amount * multiplier
        if key == "MemAvailable":
            mem_available = value_bytes
            break
        if key == "MemFree" and mem_free is None:
            mem_free = value_bytes
    if mem_available is not None:
        return mem_available
    if mem_free is not None:
        return mem_free
    raise RuntimeError("Could not determine available memory from /proc/meminfo.")


def available_bytes():
    if os.name != "nt":
        text = _HOST_PATH(PROC_MEMINFO).read_text(encoding="ascii", errors="replace")
        return _parse_proc_meminfo_bytes(text)

    class MemoryStatus(ctypes.Structure):
        _fields_ = [("length", ctypes.c_uint32), ("load", ctypes.c_uint32),
                    ("total", ctypes.c_uint64), ("available", ctypes.c_uint64),
                    ("remaining", ctypes.c_uint64 * 5)]

    status = MemoryStatus()
    status.length = ctypes.sizeof(status)
    if not ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(status)):
        raise ctypes.WinError()
    return status.available


def free_ram_gib():
    """Return currently available physical RAM in GiB."""
    return available_bytes() / (1024 ** 3)


def max_concurrent_slots(max_slots=4, *, ram_floor=RAM_FLOOR):
    """Return how many headless slots fit within available physical RAM, capped at max_slots."""
    if isinstance(max_slots, bool) or not isinstance(max_slots, int) or max_slots < 0:
        raise ValueError(f"max_slots must be a non-negative integer, got {max_slots!r}")
    if isinstance(ram_floor, bool) or not isinstance(ram_floor, int) or ram_floor <= 0:
        raise ValueError(f"ram_floor must be a positive integer, got {ram_floor!r}")
    return min(max_slots, int(available_bytes() // ram_floor))


def compile_hidden(command, *, env=None, cwd=None):
    with hidden_stdio(encoding="utf-8") as stdio:
        subprocess.run(command, env=env, cwd=cwd, creationflags=NO_WINDOW if os.name == "nt" else 0,
                       check=True, timeout=180, **stdio)


def _path_basename(raw):
    return PurePosixPath(str(raw).replace("\\", "/")).name


def _hash_file_token(path):
    return _path_basename(path) + ":" + hashlib.sha256(_HOST_PATH(path).read_bytes()).hexdigest()


def _resolve_compiler_binary(executable):
    candidate = _HOST_PATH(executable)
    if candidate.is_file():
        return candidate
    located = shutil.which(str(executable))
    if located:
        resolved = _HOST_PATH(located)
        if resolved.is_file():
            return resolved
    return None


def _build_key(command):
    # Include compiler/prebuilt binary, switches, ordered sources and references.
    # Per-slot staging paths change on every invocation, so identify files by
    # basename and content without POSIX /path vs /switch collisions.
    if not command:
        raise ValueError("Compile command must not be empty.")
    digest = hashlib.sha256()
    for idx, raw_arg in enumerate(command):
        arg = os.fspath(raw_arg) if isinstance(raw_arg, os.PathLike) else str(raw_arg)
        if idx == 0:
            binary = _resolve_compiler_binary(arg)
            if binary is not None:
                kind, value = "tool", _hash_file_token(binary)
            elif "/" in arg or "\\" in arg or (len(arg) >= 2 and arg[1] == ":"):
                kind, value = "tool", _hash_file_token(_HOST_PATH(arg))
            else:
                kind, value = "tool-name", arg
        elif arg.startswith(("/out:", "-out:")):
            kind, value = "out", _path_basename(arg[5:])
        elif arg.startswith(("/r:", "-r:")):
            kind, value = "ref", _hash_file_token(_HOST_PATH(arg[3:]))
        elif arg.startswith(("/reference:", "-reference:")):
            kind, value = "ref", _hash_file_token(_HOST_PATH(arg[11:]))
        else:
            candidate = _HOST_PATH(arg)
            if candidate.is_file():
                kind, value = "file", _hash_file_token(candidate)
            elif arg.startswith("-"):
                kind, value = "switch", arg
            elif arg.startswith("/"):
                if "/" in arg[1:]:
                    kind, value = "file", _hash_file_token(candidate)
                else:
                    kind, value = "switch", arg
            else:
                kind, value = "file", _hash_file_token(candidate)
        digest.update(kind.encode("utf-8") + b"\0" + value.encode("utf-8") + b"\0")
    return digest.hexdigest()


def _is_posix_path_arg(text):
    if not text.startswith("/"):
        return False
    if "/" in text[1:] or text == "/":
        return True
    return os.path.exists(text)


def _translate_wine_arg(arg, slot_work=None):
    if isinstance(arg, os.PathLike):
        return to_wine_path(arg)
    text = str(arg)
    if not text:
        return text
    if len(text) >= 3 and text[0] in ("Z", "z") and text[1] == ":" and text[2] in ("\\", "/"):
        return to_wine_path(text)
    if _is_posix_path_arg(text):
        return to_wine_path(text)
    work_str = os.fspath(slot_work) if slot_work is not None else None
    if text.startswith("-") and "=" in text:
        flag, value = text.split("=", 1)
        if _is_posix_path_arg(value) or (
            work_str is not None and (value == work_str or value.startswith(work_str + os.sep) or value.startswith(work_str + "/"))
        ):
            return flag + "=" + to_wine_path(value)
    if work_str is not None:
        if text == work_str or text.startswith(work_str + os.sep) or text.startswith(work_str + "/"):
            return to_wine_path(text)
    return text


def _is_wine_command(command):
    if os.name == "nt" or not command:
        return False
    first = os.fspath(command[0]) if isinstance(command[0], os.PathLike) else str(command[0])
    return first.lower().endswith(".exe")


@contextmanager
def temporary_slot(*, replays=False, wineprefix=None, wineprefix_template=None, isolate_wineprefix=False):
    with tempfile.TemporaryDirectory(prefix="match-", dir=scratch()) as work:
        yield Slot(
            _HOST_PATH(work),
            replays=replays,
            wineprefix=wineprefix,
            wineprefix_template=wineprefix_template,
            isolate_wineprefix=isolate_wineprefix,
        )


class Slot:
    def __init__(self, work, *, replays=False, wineprefix=None, wineprefix_template=None, isolate_wineprefix=False):
        self.work = on_d(work)
        temp = self.work / "temp"
        adviser = self.work / "adviser"
        temp.mkdir(parents=True, exist_ok=True)
        adviser.mkdir(exist_ok=True)
        self._wineprefix = os.fspath(wineprefix).strip() if wineprefix is not None else None
        self._wineprefix_template = os.fspath(wineprefix_template).strip() if wineprefix_template is not None else None
        self._isolate_wineprefix = bool(isolate_wineprefix)
        self.wineprefix = self._wineprefix
        self.private_wineprefix = False
        self.env = dict(os.environ, TEMP=str(temp), TMP=str(temp), TMPDIR=str(temp),
                        CRUSADER_CONSOLE_UTF8="1",
                        CAPTAIN_ADVISER_DIR=str(adviser), FRONTIER_TEAM_RULES="default=local",
                        FRONTIER_SESSION=uuid.uuid4().hex,
                        FRONTIER_REPLAY_DIR=str(self.work / "replays") if replays else "off")
        for key in ("FRONTIER_ONLINE_MATCH", "FRONTIER_REPLAY_MASTER"):
            self.env.pop(key, None)

    def _is_within_work(self, prefix):
        try:
            return _is_path_within(os.path.realpath(prefix), os.path.realpath(os.fspath(self.work)))
        except OSError:
            return False

    def _resolve_slot_wine_prefix(self):
        if self._wineprefix:
            prefix = verify_wine_prefix(self._wineprefix)
            is_private = self._is_within_work(prefix)
            self.wineprefix = prefix
            self.private_wineprefix = is_private
            return prefix, is_private

        template = self._wineprefix_template or self.env.get("CRUSADER_WINEPREFIX_TEMPLATE", "").strip()
        isolate_env = self.env.get("CRUSADER_WINEPREFIX_ISOLATE", "").strip().lower() in ("1", "true", "yes")
        configured = self.env.get("WINEPREFIX", "").strip()
        if not template and (self._isolate_wineprefix or isolate_env) and configured:
            template = configured

        if template:
            slot_prefix = self.work / "wineprefix"
            if not slot_prefix.exists():
                prepare_wine_prefix(slot_prefix, template=template, env=self.env)
            prefix = verify_wine_prefix(slot_prefix)
            self.wineprefix = prefix
            self.private_wineprefix = True
            return prefix, True

        if configured:
            prefix = verify_wine_prefix(configured)
            is_private = self._is_within_work(prefix)
            self.wineprefix = prefix
            self.private_wineprefix = is_private
            return prefix, is_private

        slot_prefix = self.work / "wineprefix"
        if slot_prefix.is_dir():
            prefix = verify_wine_prefix(slot_prefix)
            self.wineprefix = prefix
            self.private_wineprefix = True
            return prefix, True

        raise ValueError("Headless Wine execution requires a dedicated WINEPREFIX or CRUSADER_WINEPREFIX_TEMPLATE.")

    def _prepare_wine_invocation(self, command):
        wineprefix, private_wineprefix = self._resolve_slot_wine_prefix()
        wineloader = resolve_wineloader(self.env)
        wine_env = dict(self.env)
        wine_env["WINEPREFIX"] = wineprefix
        if wine_env.get("WINELOADER", "").strip() or "/" in wineloader or os.path.sep in wineloader:
            wine_env["WINELOADER"] = wineloader
        else:
            wine_env.pop("WINELOADER", None)
        temp_dir = _HOST_PATH(self.env.get("TEMP") or (self.work / "temp"))
        temp_dir.mkdir(parents=True, exist_ok=True)
        wine_temp = to_wine_path(temp_dir)
        wine_env.update(
            DISPLAY="",
            WAYLAND_DISPLAY="",
            WINEDEBUG="-all",
            WINEDLLOVERRIDES=WINE_DLL_OVERRIDES,
            LC_ALL="C.UTF-8",
            TEMP=wine_temp,
            TMP=wine_temp,
            TMPDIR=str(temp_dir),
        )
        adviser = wine_env.get("CAPTAIN_ADVISER_DIR", "").strip()
        if adviser:
            wine_env["CAPTAIN_ADVISER_DIR"] = to_wine_path(adviser)
        replay_dir = wine_env.get("FRONTIER_REPLAY_DIR", "").strip()
        if replay_dir and replay_dir.lower() != "off":
            wine_env["FRONTIER_REPLAY_DIR"] = to_wine_path(replay_dir)
        exe = os.fspath(command[0]) if isinstance(command[0], os.PathLike) else str(command[0])
        translated = [_translate_wine_arg(arg, self.work) for arg in command[1:]]
        return [wineloader, exe, *translated], wine_env, wineprefix, wineloader, private_wineprefix

    def compile(self, command):
        out_arg = next((str(arg) for arg in command if str(arg).startswith(("/out:", "-out:"))), None)
        if out_arg is None:
            raise ValueError("Compile command must include /out:<path> or -out:<path>.")
        output = on_d(_HOST_PATH(out_arg[5:]))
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
            pending = _HOST_PATH(stage) / output.name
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
        run_command = command
        run_env = self.env
        wine_prefix = None
        wineloader = None
        private_wineprefix = False
        if _is_wine_command(command):
            run_command, run_env, wine_prefix, wineloader, private_wineprefix = self._prepare_wine_invocation(command)
        with hidden_process(run_command, cwd=cwd or self.work, env=run_env, stdout=stdout, stderr=stderr,
                            timings=timings, wine_prefix=wine_prefix, wineloader=wineloader,
                            private_wineprefix=private_wineprefix) as child:
            out, err = child.communicate(timeout=timeout)
        if timings and timings.exists():
            print("slot-time", _HOST_PATH(command[0]).name, timings.read_text().strip(), flush=True)
            timings.unlink()
        return subprocess.CompletedProcess(command, child.returncode, out, err)
