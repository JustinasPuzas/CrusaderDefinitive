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


def _normalize_encoding(encoding):
    if not encoding:
        return None
    try:
        return codecs.lookup(encoding).name
    except LookupError:
        return None


def _resolve_child_encoding(target, encoding=None):
    if encoding:
        return codecs.lookup(encoding).name
    if os.name == "nt":
        import ctypes
        cp = ctypes.windll.kernel32.GetOEMCP()
        if cp:
            name = _normalize_encoding("cp" + str(cp))
            if name:
                return name
    return _normalize_encoding(getattr(target, "encoding", None)) or "utf-8"


def native_encoding():
    """Output encoding used by a hidden Windows .NET Framework or native child."""
    return _resolve_child_encoding(None)


def emit_output(text, stream=None, *, end="", flush=False):
    """Write text to a console or redirected stream without failing on narrow strict encodings."""
    target = sys.stdout if stream is None else stream
    if target is None:
        return
    output = str(text) + end
    if not output:
        return
    try:
        target.write(output)
    except UnicodeEncodeError:
        encoding = getattr(target, "encoding", None) or "utf-8"
        target.write(output.encode(encoding, errors="replace").decode(encoding))
    if flush and hasattr(target, "flush"):
        target.flush()


def write_utf8_bootstrap(work, entry_type, *, sta=False):
    """Generate a temporary C# /main: shim enabling UTF-8 console output when CRUSADER_CONSOLE_UTF8=1."""
    work_dir = Path(work)
    work_dir.mkdir(parents=True, exist_ok=True)
    safe = re.sub(r"[^A-Za-z0-9_]", "_", entry_type)
    shim = work_dir / ("_utf8_console_main_" + safe + ".cs")
    attr = "[STAThread]\n    " if sta else ""
    shim.write_text(
        "using System;\n"
        "using System.Text;\n"
        "internal static class _CrusaderUtf8ConsoleEntry {\n"
        f"    {attr}public static int Main(string[] args) {{\n"
        "        if (Environment.GetEnvironmentVariable(\"CRUSADER_CONSOLE_UTF8\") == \"1\") {\n"
        "            try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }\n"
        "        }\n"
        f"        return global::{entry_type}.Main(args);\n"
        "    }\n"
        "}\n",
        encoding="utf-8",
    )
    return shim, "/main:_CrusaderUtf8ConsoleEntry"


def _write_decoded(target, text):
    emit_output(text, target, flush=True)


def _pump_pipe(read_fd, target, encoding=None):
    binary_target = isinstance(target, (io.RawIOBase, io.BufferedIOBase))
    decoder = None if binary_target else codecs.getincrementaldecoder(_resolve_child_encoding(target, encoding))(errors="replace")
    normalize_crlf = os.name == "nt" and isinstance(target, io.TextIOWrapper)
    pending_cr = False

    def emit(text, final=False):
        nonlocal pending_cr
        if normalize_crlf:
            if pending_cr:
                if text.startswith("\n"):
                    text = "\n" + text[1:]
                else:
                    text = "\r" + text
                pending_cr = False
            text = text.replace("\r\n", "\n")
            if not final and text.endswith("\r"):
                text = text[:-1]
                pending_cr = True
        _write_decoded(target, text)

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
                    emit(decoder.decode(chunk, final=False), final=False)
            except (OSError, ValueError):
                break
        if not binary_target:
            try:
                emit(decoder.decode(b"", final=True), final=True)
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


def _prepare_stream(stream, write_fds, threads, encoding=None):
    if stream is None:
        return subprocess.DEVNULL
    try:
        fd = stream.fileno()
    except (AttributeError, OSError, ValueError):
        fd = None
    if fd is not None and fd >= 0:
        is_console = False
        if os.name == "nt":
            import msvcrt
            try:
                handle = msvcrt.get_osfhandle(fd)
            except OSError:
                handle = -1
            if handle in (0, -1, -2):
                return subprocess.DEVNULL
            try:
                is_console = bool(stream.isatty())
            except (AttributeError, OSError, ValueError):
                is_console = False
            if not is_console and _is_console_handle(handle):
                is_console = True
        needs_relay = is_console
        if not needs_relay:
            child_enc = _resolve_child_encoding(stream, encoding)
            stream_enc = _normalize_encoding(getattr(stream, "encoding", None))
            if stream_enc is not None and child_enc != stream_enc:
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
    worker = threading.Thread(target=_pump_pipe, args=(read_fd, stream, encoding), daemon=True)
    worker.start()
    threads.append(worker)
    return write_fd


def _route_stream(stream, default_stream, write_fds, threads, encoding=None):
    if stream is None:
        return _prepare_stream(default_stream, write_fds, threads, encoding=encoding)
    if isinstance(stream, int):
        return stream
    return _prepare_stream(stream, write_fds, threads, encoding=encoding)


@contextmanager
def hidden_stdio(*, stdout=None, stderr=None, encoding=None):
    """Route child stdout/stderr so CREATE_NO_WINDOW preserves both terminal and piped diagnostics."""
    write_fds = []
    threads = []
    try:
        target_out = sys.stdout if stdout is None else stdout
        target_err = sys.stderr if stderr is None else stderr
        routed_out = _route_stream(stdout, sys.stdout, write_fds, threads, encoding=encoding)
        if not isinstance(target_out, int) and target_out is not None and target_err is target_out:
            routed_err = subprocess.STDOUT if isinstance(routed_out, int) and routed_out >= 0 else routed_out
        else:
            routed_err = _route_stream(stderr, sys.stderr, write_fds, threads, encoding=encoding)
        yield {"stdout": routed_out, "stderr": routed_err}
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


def _is_managed_install(game):
    data = game / (GAME_NAME + "_Data")
    return (_is_file(game / (GAME_NAME + ".exe"))
            and _is_file(data / "Managed/Assembly-CSharp.dll"))


def _is_valid_install(game, extra_managed=(), required_files=()):
    data = game / (GAME_NAME + "_Data")
    required = tuple(MANAGED) + tuple(extra_managed)
    return (_is_managed_install(game)
            and all(_is_file(data / "Managed" / (name + ".dll")) for name in required)
            and all(_is_file(game / rel) for rel in required_files)
            and _is_file(data / "Plugins/x86_64/CrusaderDE.dll"))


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


def find_game(*, extra_managed=(), required_files=()):
    first = None
    partial = None
    for library in _iter_libraries():
        candidate = library / "steamapps/common" / GAME_NAME
        if first is None:
            first = candidate
        if _is_valid_install(candidate, extra_managed=extra_managed, required_files=required_files):
            return candidate
        if partial is None and _is_managed_install(candidate):
            partial = candidate
    return partial if partial is not None else first


def find_all_games(*, require_managed=True):
    games = []
    seen = set()
    for library in _iter_libraries():
        candidate = library / "steamapps/common" / GAME_NAME
        if require_managed:
            if not _is_managed_install(candidate):
                continue
        elif not _is_dir(candidate):
            continue
        try:
            key = os.path.normcase(str(candidate.resolve()))
        except OSError:
            key = os.path.normcase(os.path.normpath(str(candidate)))
        if key not in seen:
            seen.add(key)
            games.append(candidate)
    return games


def find_game_matches(relative_files, *, require_managed=True):
    return [
        candidate for candidate in find_all_games(require_managed=require_managed)
        if any(_is_file(candidate / rel) for rel in relative_files)
    ]


_PS_SINGLE_QUOTES = ("'", "\u2018", "\u2019", "\u201a", "\u201b")


def ps_quote(value):
    """Return a PowerShell single-quoted literal preserving $, backticks, spaces, and apostrophes."""
    text = str(value)
    for ch in _PS_SINGLE_QUOTES:
        text = text.replace(ch, ch + ch)
    return "'" + text + "'"


def find_installed_game(relative_files, *, extra_managed=(), required_files=(), command_hint=None):
    matches = find_game_matches(relative_files)
    if len(matches) == 1:
        return matches[0]
    if len(matches) > 1:
        paths = ", ".join(str(p) for p in matches)
        if command_hint:
            hint = f" Run: {command_hint} --game {ps_quote(matches[0])}"
        else:
            hint = " Pass --game to choose one."
        raise ValueError(f"Multiple game installations contain this mod ({paths}).{hint}")
    return find_game(extra_managed=extra_managed, required_files=required_files)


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
