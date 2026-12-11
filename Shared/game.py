"""Locate the Windows game, its profile and the compiler used by project plugins."""
import codecs
from contextlib import contextmanager
import io
import os
from pathlib import Path
import re
import subprocess
import sys
import threading


ROOT = Path(__file__).resolve().parent.parent
GAME_NAME = "Stronghold Crusader Definitive Edition"
NATIVE_SHA256 = "fbcb93195fc7efca9bdac5204852efdd76f9818f59a6711750d77c9cef2831e2"
MANAGED = ["Assembly-CSharp", "UnityEngine.CoreModule", "Noesis.NoesisGUI"]
NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)
_LEGACY_FALLBACK = Path(r"F:\SteamLibrary")


def _is_dir(path):
    try:
        return path.is_dir()
    except OSError:
        return False


def _child_fallback_encoding(target):
    if os.name == "nt":
        import ctypes
        cp = ctypes.windll.kernel32.GetOEMCP()
        if cp:
            name = "cp" + str(cp)
            try:
                codecs.lookup(name)
                return name
            except LookupError:
                pass
    encoding = getattr(target, "encoding", None) or "utf-8"
    try:
        codecs.lookup(encoding)
        return encoding
    except LookupError:
        return "utf-8"


class _StreamDecoder:
    """Streaming UTF-8 decoder with incremental Windows OEM code-page fallback."""
    def __init__(self, fallback_encoding):
        self._pending = b""
        try:
            info = codecs.lookup(fallback_encoding or "utf-8")
        except LookupError:
            info = codecs.lookup("utf-8")
        self._fallback = (
            None if info.name == "utf-8"
            else codecs.getincrementaldecoder(info.name)(errors="replace")
        )

    def _has_fallback_pending(self):
        return self._fallback is not None and bool(self._fallback.getstate()[0])

    def decode(self, chunk, final=False):
        data = self._pending + chunk
        self._pending = b""
        out = []
        pos = 0
        length = len(data)
        while pos < length:
            if self._has_fallback_pending():
                out.append(self._fallback.decode(data[pos:pos + 1], final=False))
                pos += 1
                continue
            try:
                out.append(data[pos:].decode("utf-8", errors="strict"))
                pos = length
            except UnicodeDecodeError as err:
                start = pos + err.start
                end = pos + err.end
                if start > pos:
                    out.append(data[pos:start].decode("utf-8"))
                if not final and end == length and err.reason == "unexpected end of data":
                    self._pending = data[start:]
                    break
                if self._fallback is not None:
                    out.append(self._fallback.decode(data[start:end], final=False))
                else:
                    out.append("\ufffd")
                pos = end
        if final and self._fallback is not None:
            out.append(self._fallback.decode(b"", final=True))
        return "".join(out)


def _write_decoded(target, text):
    if not text:
        return
    try:
        target.write(text)
    except UnicodeEncodeError:
        encoding = getattr(target, "encoding", None) or "utf-8"
        target.write(text.encode(encoding, errors="replace").decode(encoding))
    if hasattr(target, "flush"):
        target.flush()


def _pump_pipe(read_fd, target):
    binary_target = isinstance(target, (io.RawIOBase, io.BufferedIOBase))
    decoder = None if binary_target else _StreamDecoder(_child_fallback_encoding(target))
    try:
        while True:
            chunk = os.read(read_fd, 4096)
            if not chunk:
                break
            try:
                if binary_target:
                    target.write(chunk)
                    if hasattr(target, "flush"):
                        target.flush()
                else:
                    _write_decoded(target, decoder.decode(chunk, final=False))
            except (OSError, ValueError):
                break
        if not binary_target:
            try:
                _write_decoded(target, decoder.decode(b"", final=True))
            except (OSError, ValueError):
                pass
    except OSError:
        pass
    finally:
        try:
            os.close(read_fd)
        except OSError:
            pass


def _is_console_handle(handle):
    if os.name != "nt":
        return False
    import ctypes
    kernel32 = ctypes.windll.kernel32
    kernel32.GetFileType.argtypes = [ctypes.c_void_p]
    kernel32.GetFileType.restype = ctypes.c_uint32
    # FILE_TYPE_CHAR (2) covers Windows console / ConPTY handles that a
    # CREATE_NO_WINDOW child cannot write to directly.
    return kernel32.GetFileType(ctypes.c_void_p(handle)) == 2


def _prepare_stream(stream, write_fds, threads):
    if stream is None:
        return subprocess.DEVNULL
    try:
        fd = stream.fileno()
    except (AttributeError, OSError, ValueError):
        fd = None
    if fd is not None and fd >= 0:
        needs_relay = False
        if os.name == "nt":
            import msvcrt
            try:
                handle = msvcrt.get_osfhandle(fd)
            except OSError:
                handle = -1
            if handle in (0, -1, -2):
                return subprocess.DEVNULL
            try:
                needs_relay = bool(stream.isatty())
            except (AttributeError, OSError, ValueError):
                needs_relay = False
            if not needs_relay and _is_console_handle(handle):
                needs_relay = True
        if not needs_relay:
            try:
                stream.flush()
            except (AttributeError, OSError, ValueError):
                pass
            return stream
    elif not hasattr(stream, "write"):
        return subprocess.DEVNULL

    try:
        if hasattr(stream, "flush"):
            stream.flush()
    except (OSError, ValueError):
        pass
    read_fd, write_fd = os.pipe()
    write_fds.append(write_fd)
    worker = threading.Thread(target=_pump_pipe, args=(read_fd, stream), daemon=True)
    worker.start()
    threads.append(worker)
    return write_fd


@contextmanager
def hidden_stdio(*, stdout=None, stderr=None):
    """Route child stdout/stderr so CREATE_NO_WINDOW preserves both terminal and piped diagnostics."""
    write_fds = []
    threads = []
    try:
        routed = {
            "stdout": _prepare_stream(sys.stdout, write_fds, threads) if stdout is None else stdout,
            "stderr": _prepare_stream(sys.stderr, write_fds, threads) if stderr is None else stderr,
        }
        yield routed
    finally:
        for write_fd in write_fds:
            try:
                os.close(write_fd)
            except OSError:
                pass
        for worker in threads:
            worker.join(timeout=2.0)


def _is_file(path):
    try:
        return path.is_file()
    except OSError:
        return False


def _is_valid_install(game):
    data = game / (GAME_NAME + "_Data")
    return (_is_file(game / (GAME_NAME + ".exe"))
            and _is_file(data / "Managed/Assembly-CSharp.dll"))


def _steam_registry_roots():
    if os.name != "nt":
        return
    import winreg
    locations = (
        (winreg.HKEY_CURRENT_USER, r"Software\Valve\Steam", "SteamPath"),
        (winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
        (winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\Valve\Steam", "InstallPath"),
    )
    for hive, subkey, value_name in locations:
        try:
            with winreg.OpenKey(hive, subkey) as key:
                value, _ = winreg.QueryValueEx(key, value_name)
        except OSError:
            continue
        if isinstance(value, str) and value.strip():
            yield Path(value)


def _library_folders_from_vdf(steam_root):
    vdf = steam_root / "steamapps/libraryfolders.vdf"
    try:
        manifest = vdf.read_text(encoding="utf-8-sig")
    except (OSError, UnicodeError):
        return []
    return [Path(path.replace("\\\\", "\\")) for path in re.findall(r'"path"\s*"([^"]+)"', manifest) if path.strip()]


def _default_steam_root():
    return Path(os.environ.get("ProgramFiles(x86)") or r"C:\Program Files (x86)") / "Steam"


def _iter_libraries():
    seen = set()

    def fresh(library):
        key = os.path.normcase(os.path.normpath(str(library)))
        if key in seen:
            return False
        seen.add(key)
        return True

    for steam in _steam_registry_roots():
        if fresh(steam):
            yield steam
        for library in _library_folders_from_vdf(steam):
            if fresh(library):
                yield library

    default_steam = _default_steam_root()
    if fresh(default_steam):
        yield default_steam
    for library in _library_folders_from_vdf(default_steam):
        if fresh(library):
            yield library

    if _is_dir(_LEGACY_FALLBACK) and fresh(_LEGACY_FALLBACK):
        yield _LEGACY_FALLBACK


def find_game():
    first = None
    for library in _iter_libraries():
        candidate = library / "steamapps/common" / GAME_NAME
        if first is None:
            first = candidate
        if _is_valid_install(candidate):
            return candidate
    return first


def default_profile():
    return Path(os.environ["USERPROFILE"]) / "AppData/LocalLow/Firefly Studios" / GAME_NAME


def framework_dir():
    return Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319"


def api_sources(*, offline=False, online=False, steam=False):
    """C# sources to compile into a Windows x64 mod or its simulation helper."""
    shared = ROOT / "Shared"
    sources = [shared / "Battlefield.cs", *sorted((shared / "Game").glob("*.cs"))]
    if offline:
        sources.extend(sorted((shared / "Offline").glob("*.cs")))
    if online:
        sources.append(shared / "Online/OrderBatch.cs")
    if steam:
        sources.append(shared / "Online/SteamLobby.cs")
    return sources
