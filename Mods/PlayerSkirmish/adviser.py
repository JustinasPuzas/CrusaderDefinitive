"""Advise a Frontier team through signed-in Codex, or use a legacy Captain chat."""
import argparse
from collections import Counter
from contextlib import contextmanager
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import sys
import tempfile
import threading
import time
import uuid
import zlib

ROOT = Path(os.environ.get("CAPTAIN_ADVISER_DIR") or Path(os.environ["LOCALAPPDATA"]) / "CrusaderCaptain/adviser")
POSTURES = ["balanced", "fortify", "raid", "assault"]
FOCUSES = ["balanced", "mobile", "ranged", "heavy"]
NAMES = {22:"archer",23:"crossbow",24:"spearman",25:"pikeman",26:"maceman",27:"swordsman",
         28:"knight",39:"catapult",40:"trebuchet",58:"siege tower",59:"ram",60:"shield",
         61:"ballista",70:"Arabian archer",71:"slave",72:"slinger",73:"assassin",74:"horse archer",
         75:"Arabian swordsman",76:"fire thrower",77:"fire ballista",78:"camel lancer",
         79:"healer",80:"eunuch",81:"ambusher",82:"skirmisher",83:"heavy camel",84:"sapper",85:"demolisher"}
PALETTE = [(66,57,51),(187,158,109),(107,146,86),(149,126,110),(58,127,241),
           (234,74,68),(218,103,212),(18,57,137),(137,28,26),(134,40,128),(255,246,178),
           (245,156,62),(162,91,15)]
SCHEMA = {"type":"object","properties":{"posture":{"type":"string","enum":POSTURES},
          "focus":{"type":"string","enum":FOCUSES},"reason":{"type":"string"}},
          "required":["posture","focus","reason"],"additionalProperties":False}
MILESTONES = ["economy", "outer_wall", "muster", "relief", "automatic"]
DEFAULT_MODELS = {"luna": "gpt-6-luna", "terra": "gpt-6.1-terra"}
MODEL_ENV_VARS = {
    "luna": "CRUSADER_ADVISER_MODEL_LUNA",
    "terra": "CRUSADER_ADVISER_MODEL_TERRA",
}


class _ModelConfig(dict):
    """Live view of adviser model slugs backed by env overrides and built-in defaults."""
    def __getitem__(self, source):
        if source not in DEFAULT_MODELS:
            raise KeyError(source)
        override = os.environ.get(MODEL_ENV_VARS[source], "").strip()
        return override or super().__getitem__(source)

    def get(self, source, default=None):
        if source not in DEFAULT_MODELS:
            return default
        return self[source]

    def items(self):
        return [(source, self[source]) for source in super().keys()]

    def values(self):
        return [self[source] for source in super().keys()]

    def copy(self):
        return {source: self[source] for source in super().keys()}


MODELS = _ModelConfig(DEFAULT_MODELS)
FRONTIER_SCHEMA = dict(SCHEMA, properties=dict(SCHEMA["properties"],
    milestone={"type": "string", "enum": MILESTONES}),
    required=["posture", "focus", "milestone", "reason"])
FRONTIER_MAX_AGE = 24000
NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)


class LockedChatError(RuntimeError):
    """Raised when the configured Codex chat is locked and --allow-fork was not enabled."""


def resolve_model(source):
    if source not in MODELS:
        raise ValueError("Unknown adviser model source: " + str(source))
    return MODELS[source]


_MAX_DIAGNOSTIC_BYTES = 65536


@contextmanager
def _open_shared_read(path):
    if os.name == "nt":
        import ctypes
        import msvcrt
        kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
        kernel32.CreateFileW.argtypes = [
            ctypes.c_wchar_p, ctypes.c_uint32, ctypes.c_uint32,
            ctypes.c_void_p, ctypes.c_uint32, ctypes.c_uint32, ctypes.c_void_p,
        ]
        kernel32.CreateFileW.restype = ctypes.c_void_p
        kernel32.CloseHandle.argtypes = [ctypes.c_void_p]
        kernel32.CloseHandle.restype = ctypes.c_int
        handle = kernel32.CreateFileW(
            os.fspath(path), 0x80000000, 0x00000007, None, 3, 0x00000080, None,
        )
        if not handle or handle == ctypes.c_void_p(-1).value:
            raise ctypes.WinError(ctypes.get_last_error())
        try:
            fd = msvcrt.open_osfhandle(handle, os.O_RDONLY)
        except OSError:
            kernel32.CloseHandle(handle)
            raise
        try:
            stream = os.fdopen(fd, "rb")
        except OSError:
            os.close(fd)
            raise
        with stream:
            yield stream
        return
    with path.open("rb") as stream:
        yield stream


def _read_json_dict(path):
    try:
        with _open_shared_read(path) as handle:
            raw = handle.read(_MAX_DIAGNOSTIC_BYTES + 1)
        if len(raw) > _MAX_DIAGNOSTIC_BYTES:
            return None
        payload = json.loads(raw.decode("utf-8-sig"))
    except (OSError, UnicodeError, ValueError, RecursionError):
        return None
    return payload if isinstance(payload, dict) else None


def _win_posix_replace(src, dst):
    import ctypes
    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel32.CreateFileW.argtypes = [
        ctypes.c_wchar_p, ctypes.c_uint32, ctypes.c_uint32,
        ctypes.c_void_p, ctypes.c_uint32, ctypes.c_uint32, ctypes.c_void_p,
    ]
    kernel32.CreateFileW.restype = ctypes.c_void_p
    kernel32.SetFileInformationByHandle.argtypes = [
        ctypes.c_void_p, ctypes.c_int, ctypes.c_void_p, ctypes.c_uint32,
    ]
    kernel32.SetFileInformationByHandle.restype = ctypes.c_int
    kernel32.CloseHandle.argtypes = [ctypes.c_void_p]
    kernel32.CloseHandle.restype = ctypes.c_int

    dst_abs = os.path.abspath(os.fspath(dst))
    name_bytes = dst_abs.encode("utf-16-le")
    flags = 0x00000001 | 0x00000002  # FILE_RENAME_FLAG_REPLACE_IF_EXISTS | FILE_RENAME_FLAG_POSIX_SEMANTICS
    fmt = "<I4xQI" if ctypes.sizeof(ctypes.c_void_p) == 8 else "<III"
    header = struct.pack(fmt, flags, 0, len(name_bytes))
    raw = header + name_bytes + b"\x00\x00"
    buf = ctypes.create_string_buffer(raw, len(raw))
    handle = kernel32.CreateFileW(
        os.path.abspath(os.fspath(src)), 0x00010000, 0x00000007,
        None, 3, 0x00000080, None,
    )
    if not handle or handle == ctypes.c_void_p(-1).value:
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        if not kernel32.SetFileInformationByHandle(handle, 22, buf, len(buf)):
            raise ctypes.WinError(ctypes.get_last_error())
    finally:
        kernel32.CloseHandle(handle)


def _replace_file(src, dst):
    delay = 0.02
    for attempt in range(25):
        if os.name == "nt":
            try:
                _win_posix_replace(src, dst)
                return
            except OSError as exc:
                winerror = getattr(exc, "winerror", None)
                if winerror in (5, 32):
                    if attempt == 24:
                        raise
                    time.sleep(delay)
                    delay = min(delay * 1.4, 0.15)
                    continue
        try:
            os.replace(src, dst)
            return
        except OSError as exc:
            winerror = getattr(exc, "winerror", None)
            if os.name != "nt" or winerror not in (5, 32) or attempt == 24:
                raise
            time.sleep(delay)
            delay = min(delay * 1.4, 0.15)


def _atomic_write_json(path, payload):
    pending = path.with_name(f"{path.name}.{os.getpid()}.{uuid.uuid4().hex}.pending")
    try:
        pending.write_text(json.dumps(payload), encoding="utf-8")
        _replace_file(pending, path)
    except OSError:
        pending.unlink(missing_ok=True)
        raise


def write_launch_metadata(folder, match, parent, launch=None, allow_fork=False):
    folder.mkdir(parents=True, exist_ok=True)
    payload = {"match": match, "parent": parent, "allowFork": bool(allow_fork), "time": time.time()}
    launch_id = os.environ.get("CAPTAIN_LAUNCH_ID") if launch is None else launch
    if isinstance(launch_id, str) and launch_id.strip():
        payload["launch"] = launch_id.strip()
    _atomic_write_json(folder / "launch.json", payload)


def read_launch_metadata(folder, expected_match=None):
    payload = _read_json_dict(folder / "launch.json")
    if payload is None:
        return None, None, False
    if expected_match is not None and payload.get("match") != expected_match:
        return None, None, False
    parent = payload.get("parent")
    parent = parent if type(parent) is int else None
    launch = payload.get("launch")
    launch = launch.strip() if isinstance(launch, str) and launch.strip() else None
    allow_fork = payload.get("allowFork") is True
    return parent, launch, allow_fork


_FG_GENERIC_HEADER = (
    "An already-running foreground Terra adviser (Start Terra Adviser.cmd) owns the adviser lock "
    "and uses its own startup flags."
)
_FG_OVERRIDE_HEADER = (
    "An already-running foreground Terra adviser (Start Terra Adviser.cmd) owns the adviser lock "
    "and was started without --allow-fork, so this match's --allow-fork flag cannot override it."
)
_FG_RESTART_CMD = '& ".\\Start Terra Adviser.cmd" --allow-fork'
_FG_PLAY_CMD = "py -3 -B .\\Mods\\PlayerSkirmish\\play.py --terra --allow-fork"


def _format_foreground_locked_chat(message, allow_fork_requested=False):
    if allow_fork_requested:
        if "cannot override" in message:
            return message
        if _FG_GENERIC_HEADER in message:
            return message.replace(_FG_GENERIC_HEADER, _FG_OVERRIDE_HEADER, 1)
        if _FG_RESTART_CMD in message and _FG_PLAY_CMD in message:
            return message + "\n" + _FG_OVERRIDE_HEADER
        header = _FG_OVERRIDE_HEADER
    else:
        if _FG_RESTART_CMD in message:
            return message
        header = _FG_GENERIC_HEADER
    return (
        message
        + "\n" + header
        + "\nRestart the foreground adviser in PowerShell:\n"
        + _FG_RESTART_CMD
        + "\nOr close it and launch this match in PowerShell:\n"
        + _FG_PLAY_CMD
    )


def write_error(folder, kind, message, match=None, parent=None, launch=None, foreground=False):
    payload = {"kind": kind, "error": str(message), "time": time.time()}
    if match is not None:
        payload["match"] = match
    if type(parent) is int:
        payload["parent"] = parent
    launch_id = launch if (launch is not None or foreground) else os.environ.get("CAPTAIN_LAUNCH_ID")
    if isinstance(launch_id, str) and launch_id.strip():
        payload["launch"] = launch_id.strip()
    if foreground:
        payload["foreground"] = True
    _atomic_write_json(folder / "error.json", payload)


def _win_posix_unlink(path):
    import ctypes
    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel32.CreateFileW.argtypes = [
        ctypes.c_wchar_p, ctypes.c_uint32, ctypes.c_uint32,
        ctypes.c_void_p, ctypes.c_uint32, ctypes.c_uint32, ctypes.c_void_p,
    ]
    kernel32.CreateFileW.restype = ctypes.c_void_p
    kernel32.SetFileInformationByHandle.argtypes = [
        ctypes.c_void_p, ctypes.c_int, ctypes.c_void_p, ctypes.c_uint32,
    ]
    kernel32.SetFileInformationByHandle.restype = ctypes.c_int
    kernel32.CloseHandle.argtypes = [ctypes.c_void_p]
    kernel32.CloseHandle.restype = ctypes.c_int

    handle = kernel32.CreateFileW(
        os.path.abspath(os.fspath(path)), 0x00010000, 0x00000007,
        None, 3, 0x00000080, None,
    )
    if not handle or handle == ctypes.c_void_p(-1).value:
        err = ctypes.get_last_error()
        if err in (2, 3):  # FILE_NOT_FOUND / PATH_NOT_FOUND
            return
        raise ctypes.WinError(err)
    try:
        # FileDispositionInfoEx (21): FILE_DISPOSITION_FLAG_DELETE | FILE_DISPOSITION_FLAG_POSIX_SEMANTICS
        buf = ctypes.create_string_buffer(struct.pack("<I", 0x00000001 | 0x00000002))
        if not kernel32.SetFileInformationByHandle(handle, 21, buf, 4):
            raise ctypes.WinError(ctypes.get_last_error())
    finally:
        kernel32.CloseHandle(handle)


def clear_error(folder):
    target = folder / "error.json"
    delay = 0.02
    for attempt in range(25):
        if os.name == "nt":
            try:
                _win_posix_unlink(target)
                return
            except OSError as exc:
                winerror = getattr(exc, "winerror", None)
                if winerror in (5, 32):
                    if attempt == 24:
                        raise
                    time.sleep(delay)
                    delay = min(delay * 1.4, 0.15)
                    continue
        try:
            target.unlink(missing_ok=True)
            return
        except OSError as exc:
            winerror = getattr(exc, "winerror", None)
            if os.name != "nt" or winerror not in (5, 32) or attempt == 24:
                raise
            time.sleep(delay)
            delay = min(delay * 1.4, 0.15)


class FrontierSchedule:
    """Choose bounded inference times without holding up the simulation."""
    def __init__(self, mode):
        if mode not in ("local", "luna", "terra", "both"):
            raise ValueError("Unknown Frontier adviser mode")
        self.mode = mode
        self.last_time = None
        self.last_tick = None
        self.last_terra = None
        self.retry_at = 0
        self.threats = set()
        self.stage = 0
        self.peace = None
        self.pending = set()

    def choose(self, state, now):
        threats = set(state.get("threatenedKeeps", []))
        if threats - self.threats:
            self.pending.add("a team keep is threatened")
        self.threats = threats
        stage = state.get("growthStage", 0)
        if stage > self.stage:
            self.pending.add("the team reached an outer perimeter milestone")
        self.stage = stage
        peace = state.get("peaceTicksRemaining", 0) > 0
        if self.peace is True and not peace:
            self.pending.add("peacetime ended")
        self.peace = peace
        if self.mode == "local" or not state.get("leader") or now < self.retry_at:
            return None
        if state.get("checkpoint"):
            # Only the offline benchmark pauses. Each distinct checkpoint needs its own reply.
            if self.last_tick == state["tick"]:
                return None
            return "luna" if self.mode == "luna" else "terra"
        elapsed = float("inf") if self.last_time is None else now - self.last_time
        ticks = float("inf") if self.last_tick is None else state["tick"] - self.last_tick
        if elapsed < 45 or ticks < 1200:
            return None
        if self.pending and self.mode in ("terra", "both") and (self.last_terra is None or now-self.last_terra >= 90):
            return "terra"
        if elapsed >= 180 and ticks >= 7200:
            return "terra" if self.mode == "terra" else "luna"
        return None

    def record(self, source, state, now, success):
        self.last_time, self.last_tick = now, state["tick"]
        if source == "terra":
            self.last_terra = now
            if success:
                self.pending.clear()
        if not success:
            self.retry_at = now + 120


def frontier_packet(state, source):
    fields = ("match", "tick", "seat", "team", "frontier", "adviser", "phase", "posture", "focus",
              "milestone", "growthStage", "enclosed", "alliedSeats", "threatenedKeeps", "gold", "food",
              "wood", "stone", "population", "housing", "nearKeep", "onlineMatch", "peaceMinutes", "peaceTicksRemaining",
              "sincePeaceEnded", "ironMines", "bakeries", "quarries", "oxTethers", "stoneTarget", "peasantsAvailable",
              "widenedWallTiles", "dugMoatTiles", "resourcePerimeterPlanned", "resourcePerimeterClosed", "adviceSource", "appliedTick")
    data = {key: state[key] for key in fields if key in state}
    armies = {}
    for owner, kind, x, y in state.get("units", []):
        armies.setdefault(owner, Counter())[NAMES.get(kind, "unit " + str(kind))] += 1
    data["armiesBySeat"] = armies
    data["keeps"] = [b for b in state.get("buildings", []) if 40 <= b[1] <= 44]
    job = "Review a major team decision" if source == "terra" else "Choose the next routine economic and military priority"
    peace_rule = ("Online starting troops become available when peace ends. During peace prepare supplies, empty towers, "
                  "stairs and moat sites. Assign crews, shooters and diggers once their units appear. "
                  if state.get("onlineMatch") else
                  "During offline peace the controller can post existing shooters and assign existing diggers. ")
    return (job + " for a Frontier lord team in Stronghold Crusader. You advise only this match and team. "
            "The elected leader shares the resulting plan with its teammates. The current snapshot supersedes earlier observations. "
            "Allied seats are listed explicitly. On the attached map blue is the leader, and other seats have distinct colors. "
            "Use the packet alone to identify allies and enemies. Do not use tools, read files or change anything. "
            "Choose one posture (balanced, fortify, raid, assault), recruitment focus (balanced, mobile, ranged, heavy), "
            "and milestone. economy grows sustainable food, housing and income; outer_wall extends the shared perimeter "
            "when its economy and stone permit; muster prepares the field army; relief protects a threatened ally and "
            "helps it rebuild; automatic lets the local controller choose. The local controller pays all costs, checks "
            "terrain and handles emergencies. Recruiting and combat open after peace. " + peace_rule +
            "There are 2,400 game ticks per game minute. Give one short reason based on observed resources and threats. "
            "Return only the schema JSON.\n" + json.dumps(data, separators=(",", ":")))


def run_codex(command, message, folder, stop, timeout=90):
    with subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                          text=True, encoding="utf-8", errors="replace", cwd=folder,
                          creationflags=NO_WINDOW) as child:
        deadline = time.monotonic() + timeout
        while not stop.is_set() and time.monotonic() < deadline:
            try:
                stdout, stderr = child.communicate(message, timeout=0.5)
                return subprocess.CompletedProcess(command, child.returncode, stdout, stderr)
            except subprocess.TimeoutExpired:
                message = None
        child.kill()
        child.communicate()
        raise RuntimeError("Match ended or adviser timed out.")


def current_frontier_reply(state, latest, modified):
    return (all(latest.get(key) == state.get(key) for key in ("match", "team", "seat", "adviser"))
            and latest.get("leader") is True
            and 0 <= latest["tick"] - state["tick"] <= FRONTIER_MAX_AGE
            and latest.get("appliedTick", -1) < state["tick"]
            and (latest.get("peaceTicksRemaining", 0) > 0) == (state.get("peaceTicksRemaining", 0) > 0)
            and (state.get("checkpoint") and latest.get("checkpoint") and latest["tick"] == state["tick"]
                 or time.time() - modified <= 60))


def relay_frontier(exe, source, state, folder, stop):
    if (source not in MODELS or not state.get("leader") or
            state.get("adviser") not in (source, "both")):
        raise ValueError("Only the elected team leader can request its configured adviser")
    session = folder / (source + "-session.txt")
    with tempfile.TemporaryDirectory(prefix=source + "-advice-", dir=folder) as work:
        stage = Path(work)
        image, schema, answer = (stage / name for name in ("map.png", "schema.json", "answer.json"))
        draw_map(state, image)
        schema.write_text(json.dumps(FRONTIER_SCHEMA), encoding="utf-8")
        # Ignore optional desktop integrations. Authentication still uses the signed-in CLI account.
        command = [exe, "exec", "--ignore-user-config", "-s", "read-only"]
        active = None
        if session.exists():
            active = str(uuid.UUID(session.read_text(encoding="ascii").strip()))
            command += ["resume"]
        command += ["--json", "--skip-git-repo-check", "-m", resolve_model(source),
                    "-c", 'model_reasoning_effort="low"', "-i", str(image),
                    "--output-schema", str(schema), "-o", str(answer)]
        if active:
            command += [active]
        command += ["-"]
        result = run_codex(command, frontier_packet(state, source), folder, stop)
        if result.returncode or not answer.is_file():
            raise RuntimeError(result.stderr[-1400:] or "Codex returned no plan")
        plan = json.loads(answer.read_text(encoding="utf-8-sig"))
        if (plan.get("posture") not in POSTURES or plan.get("focus") not in FOCUSES or
                plan.get("milestone") not in MILESTONES or not isinstance(plan.get("reason"), str)):
            raise ValueError("Unknown Frontier strategy from Codex")
        for line in result.stdout.splitlines():
            event = json.loads(line)
            if event.get("type") == "thread.started":
                session.write_text(str(uuid.UUID(event["thread_id"])), encoding="ascii")
                break
        statefile = folder / "state.json"
        latest = json.loads(statefile.read_text(encoding="utf-8-sig"))
        if stop.is_set() or not current_frontier_reply(state, latest, statefile.stat().st_mtime):
            print("Discarded an outdated team plan.", flush=True)
            return False
        plan.update(match=state["match"], team=state["team"], seat=state["seat"], tick=state["tick"], source=source)
        pending = folder / "plan.pending"
        pending.write_text(json.dumps(plan), encoding="utf-8")
        os.replace(pending, folder / "plan.json")
        clear_error(folder)
        print("Team {} | {} | tick {} | {} / {} / {}".format(
            state["team"], source, state["tick"], plan["posture"], plan["focus"], plan["milestone"]), flush=True)
        return True


def draw_map(state, path):
    scale = 8
    size = 64 * scale
    pixels = [bytearray(size) for _ in range(size)]
    for y, row in enumerate(state["terrain"]):
        strip = b"".join(bytes([{"#":0,".":1,"o":2,"^":3}[c]]) * scale for c in row)
        for dy in range(scale):
            pixels[y*scale+dy][:] = strip
    rivals = sorted({entity[0] for entity in state["buildings"]+state["units"] if entity[0] != state["seat"]})
    def draw(entity, radius, building=False):
        owner, kind, tx, ty = entity
        x = (tx-state["mapLeft"])*scale//state["tileStep"]
        y = (ty-state["mapTop"])*scale//state["tileStep"]
        team = 0 if owner == state["seat"] else min(3,1+rivals.index(owner))
        color = ((7,8,9,12) if building else (4,5,6,11))[team]
        keep = building and 40 <= kind <= 44
        for py in range(max(0,y-radius),min(size,y+radius+1)):
            for px in range(max(0,x-radius),min(size,x+radius+1)):
                edge = max(abs(px-x),abs(py-y)) == radius
                pixels[py][px] = 10 if keep and edge else color
    for x,y in state.get("walls",[]):
        draw((state["seat"],0,x,y),1,True)
    for b in state["buildings"]:
        if not 40 <= b[1] <= 44:
            draw(b,3,True)
    for u in state["units"]:
        draw(u,2)
    for b in state["buildings"]:
        if 40 <= b[1] <= 44:
            draw(b,6,True)
    def chunk(name,data):
        return struct.pack(">I",len(data))+name+data+struct.pack(">I",zlib.crc32(name+data)&0xffffffff)
    raster = b"".join(b"\0"+row for row in pixels)
    path.write_bytes(b"\x89PNG\r\n\x1a\n"+chunk(b"IHDR",struct.pack(">IIBBBBB",size,size,8,3,0,0,0))+
                     chunk(b"PLTE",bytes(v for rgb in PALETTE for v in rgb))+chunk(b"IDAT",zlib.compress(raster))+chunk(b"IEND",b""))


def packet(state):
    seats = {}
    for owner,kind,x,y in state["units"]:
        seats.setdefault(owner,Counter())[NAMES.get(kind,"unit "+str(kind))] += 1
    fields = ("match","tick","seat","phase","posture","focus","gold","food","wood","stone","population","housing","nearKeep")
    data = {k:state[k] for k in fields}
    for key in ("peaceMinutes","peaceTicksRemaining","sincePeaceEnded","ironMines","bakeries","peasantsAvailable"):
        if key in state:
            data[key] = state[key]
    data["armiesBySeat"] = seats
    data["keeps"] = [b for b in state["buildings"] if 40 <= b[1] <= 44]
    return ("Advise the Captain in Stronghold Crusader from this single current observation. Examine the attached tactical map. "
            "Blue is your seat. Opponents, in seat order, are red, magenta and orange when present. Bright dots are troops, darker squares are buildings, "
            "yellow outlines mark keeps. Green is oasis influence, gray-brown is higher ground, dark ground is disconnected. "
            "During peace this seat can build and trade. Recruitment and military orders unlock at the end. "
            "peaceTicksRemaining and sincePeaceEnded use 2,400 ticks per game minute. "
            "nearKeep counts enemies within 75 tiles. Choose one strategic posture and recruitment focus from the schema, "
            "with one short reason grounded in this frame. The local controller handles movement, budget and emergencies. "
            "Use only the packet and map. Return JSON only.\n"+json.dumps(data,separators=(",",":")))


def relay(exe, chat, state, folder, stop, allow_fork=False):
    with tempfile.TemporaryDirectory(prefix="captain-advice-") as work:
        stage = Path(work)
        image, schema, answer = (stage / n for n in ("map.png","schema.json","answer.json"))
        draw_map(state,image)
        schema.write_text(json.dumps(SCHEMA),encoding="utf-8")
        # Desktop can retain a writer lock even while its chat is idle. Never fork
        # a user's personal chat silently; require explicit --allow-fork opt-in.
        session = ROOT / ("controller-"+chat+".txt")
        active = str(uuid.UUID(session.read_text().strip())) if session.exists() else chat
        def call(mode, thread_id):
            cmd = [exe,"exec","-s","read-only",mode,"--json","--skip-git-repo-check","-m",resolve_model("terra"),
                   "--output-schema",str(schema),"-o",str(answer),"-i",str(image),thread_id,"-"]
            return run_codex(cmd, packet(state), folder, stop, timeout=100)
        result = call("resume",active)
        if result.returncode and "already has an active writer" in (result.stderr+result.stdout):
            if not allow_fork:
                raise LockedChatError(
                    "Codex chat " + active + " already has an active writer (such as Codex Desktop). "
                    "Refusing to fork your personal chat silently. Close the other writer, pass a dedicated "
                    "--chat UUID, or re-run with --allow-fork to fork a separate live thread."
                )
            result = call("fork",active)
            if not result.returncode:
                event = next((e for e in map(json.loads,result.stdout.splitlines()) if e.get("type")=="thread.started"),None)
                if not event:
                    raise RuntimeError("Codex did not return its live chat ID")
                live_id = str(uuid.UUID(event["thread_id"]))
                session.write_text(live_id,encoding="ascii")
                print("Live Terra chat: "+live_id,flush=True)
        if result.returncode or not answer.is_file():
            raise RuntimeError(result.stderr[-1400:] or "Codex returned no plan")
        plan = json.loads(answer.read_text(encoding="utf-8-sig"))
        if plan.get("posture") not in POSTURES or plan.get("focus") not in FOCUSES:
            raise ValueError("Unknown strategy from Codex")
        statefile = folder/"state.json"
        latest = json.loads(statefile.read_text(encoding="utf-8-sig"))
        if (latest["match"] != state["match"] or latest["tick"] - state["tick"] > 3000
                or (not state.get("checkpoint") and time.time()-statefile.stat().st_mtime > 35)):
            print("Discarded an outdated plan.",flush=True)
            return False
        plan.update(match=state["match"],tick=state["tick"])
        pending = folder/"plan.pending"
        pending.write_text(json.dumps(plan),encoding="utf-8")
        os.replace(pending,folder/"plan.json")
        clear_error(folder)
        print("Tick {} | {} / {} | {}".format(state["tick"],plan["posture"],plan["focus"],plan["reason"]),flush=True)
        return True


def find_codex():
    exe = shutil.which("codex.exe")
    if exe:
        return exe
    bins = (Path(os.environ["LOCALAPPDATA"]) / "OpenAI/Codex/bin").glob("*/codex.exe")
    return next((str(p) for p in sorted(bins, key=lambda p: p.stat().st_mtime, reverse=True)), None)


def watch_parent(parent, stop):
    import ctypes
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.OpenProcess.restype = ctypes.c_void_p
    handle = kernel.OpenProcess(0x00100000, False, parent)
    if not handle:
        stop.set()
        return

    def watch():
        try:
            kernel.WaitForSingleObject(ctypes.c_void_p(handle), 0xffffffff)
        finally:
            stop.set()
            kernel.CloseHandle(ctypes.c_void_p(handle))
    threading.Thread(target=watch, daemon=True).start()


def run_frontier(exe, match, team, mode, parent, once=False):
    if mode == "local":
        return
    import msvcrt
    folder = ROOT / match / ("team-" + str(team))
    folder.mkdir(parents=True, exist_ok=True)
    # Each team owns its lock and its two CLI sessions. Other matches and teams can run concurrently.
    with (folder / "wrapper.lock").open("a+b") as lock:
        lock.seek(0)
        try:
            msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
        except OSError:
            return
        stop = threading.Event()
        watch_parent(parent, stop)
        lease = folder / "listening"

        def heartbeat():
            while not stop.is_set():
                lease.touch()
                stop.wait(10)
        thread = threading.Thread(target=heartbeat, daemon=True)
        thread.start()
        schedule = FrontierSchedule(mode)
        statefile = folder / "state.json"
        started = time.time()
        try:
            print("Frontier team {} adviser ready ({})".format(team, mode), flush=True)
            while not stop.is_set():
                if statefile.exists() and statefile.stat().st_mtime >= max(started-1, time.time()-60):
                    try:
                        state = json.loads(statefile.read_text(encoding="utf-8-sig"))
                        if (state.get("match") != match or state.get("team") != team or
                                state.get("adviser") != mode or not state.get("leader")):
                            stop.wait(1)
                            continue
                        source = schedule.choose(state, time.monotonic())
                        if source:
                            success = False
                            try:
                                success = relay_frontier(exe, source, state, folder, stop)
                            finally:
                                schedule.record(source, state, time.monotonic(), success)
                            if once and success:
                                return
                    except (OSError, ValueError, RuntimeError, subprocess.SubprocessError) as error:
                        try:
                            write_error(folder, "adviser_error", str(error), match=match, parent=parent)
                        except OSError:
                            pass
                        print("Team {} adviser unavailable: {}".format(team, error), flush=True)
                        if once:
                            raise SystemExit(1)
                stop.wait(1)
        finally:
            stop.set()
            thread.join()
            lease.unlink(missing_ok=True)


def build_parser():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--chat",help="Codex chat UUID to use and remember on this PC")
    parser.add_argument("--once",action="store_true",help="Exit after one decision")
    parser.add_argument("--allow-fork",action="store_true",
                        help="Allow legacy Terra relay to fork a locked Codex chat into a new live thread")
    parser.add_argument("--match",help=argparse.SUPPRESS)
    parser.add_argument("--parent",type=int,help=argparse.SUPPRESS)
    parser.add_argument("--frontier", action="store_true", help="Advise one elected Frontier team leader")
    parser.add_argument("--team", type=int, help=argparse.SUPPRESS)
    parser.add_argument("--mode", choices=("local", "luna", "terra", "both"), default="both",
                        help="Frontier adviser selection (default: both)")
    return parser


def main():
    parser = build_parser()
    args = parser.parse_args()
    if bool(args.match)!=bool(args.parent):
        parser.error("Match and parent are required together.")
    match=uuid.UUID(args.match).hex if args.match else None
    ROOT.mkdir(parents=True,exist_ok=True)
    if args.frontier:
        if not match or args.team is None or args.team < 0 or args.team > 8:
            parser.error("A Frontier match, team (0-8) and parent process are required.")
        if args.mode == "local":
            return
        exe = find_codex()
        if not exe:
            print("Codex CLI unavailable. The Frontier team continues with local decisions.", flush=True)
            return
        run_frontier(exe, match, args.team, args.mode, args.parent, args.once)
        return
    match_folder = ROOT / match if match else None
    match_launch_id = os.environ.get("CAPTAIN_LAUNCH_ID", "").strip() or None
    match_allow_fork = bool(args.allow_fork or os.environ.get("CAPTAIN_ADVISER_ALLOW_FORK") == "1")
    if match:
        try:
            write_launch_metadata(
                match_folder, match, args.parent,
                launch=match_launch_id, allow_fork=match_allow_fork,
            )
        except OSError:
            pass
    config = ROOT/"terra-thread.txt"
    if args.chat:
        config.write_text(str(uuid.UUID(args.chat)),encoding="ascii")
    if not config.is_file():
        parser.error("Pass --chat followed by the UUID of your Captain strategy chat on this PC.")
    chat = str(uuid.UUID(config.read_text().strip()))
    exe = find_codex()
    if not exe:
        parser.error("Sign in to Codex and add its CLI to PATH on the host PC.")
    # An OS lock also releases if the adviser is forcibly closed.
    import msvcrt
    with (ROOT/"wrapper.lock").open("a+b") as lock:
        lock.seek(0)
        try:
            msvcrt.locking(lock.fileno(),msvcrt.LK_NBLCK,1)
        except OSError:
            if match:
                return
            parser.error("The Captain adviser is already running.")
        stop = threading.Event()
        folder=ROOT/match if match else ROOT
        folder.mkdir(exist_ok=True)
        lease = folder/"listening"
        if match:
            import ctypes
            kernel=ctypes.WinDLL("kernel32",use_last_error=True)
            kernel.OpenProcess.restype=ctypes.c_void_p
            handle=kernel.OpenProcess(0x00100000,False,args.parent)
            if not handle:
                return
            def watch_parent():
                try:
                    kernel.WaitForSingleObject(ctypes.c_void_p(handle),0xffffffff)
                finally:
                    stop.set()
                    kernel.CloseHandle(ctypes.c_void_p(handle))
            threading.Thread(target=watch_parent,daemon=True).start()
        def heartbeat():
            while not stop.is_set():
                lease.touch()
                stop.wait(10)
        thread = threading.Thread(target=heartbeat,daemon=True)
        started = time.time()
        thread.start()
        try:
            print("Terra adviser ready. Start or continue a Captain match. Close this window to stop.",flush=True)
            last = None
            while not stop.is_set():
                candidates=folder.glob("state.json") if match else ROOT.glob("*/state.json")
                files = [p for p in candidates if p.stat().st_mtime >= (started-1 if match else max(started-1,time.time()-35))]
                if files:
                    statefile = max(files,key=lambda p:p.stat().st_mtime)
                    state = None
                    try:
                        state = json.loads(statefile.read_text(encoding="utf-8-sig"))
                        key = (state["match"],state["tick"])
                        if key != last and (state.get("checkpoint") or time.time()-statefile.stat().st_mtime<35):
                            last = key
                            allow_fork = args.allow_fork or (bool(match) and os.environ.get("CAPTAIN_ADVISER_ALLOW_FORK") == "1")
                            if relay(exe,chat,state,statefile.parent,stop,allow_fork=allow_fork) and args.once:
                                for _ in range(100):
                                    time.sleep(.25)
                                    newest = json.loads(statefile.read_text(encoding="utf-8-sig"))
                                    if newest.get("appliedTick") == state["tick"]:
                                        print("Captain applied the plan.",flush=True)
                                        return
                                raise RuntimeError("Plan published, game acknowledgement timed out.")
                            if not state.get("checkpoint"):
                                stop.wait(60)
                    except (OSError,ValueError,RuntimeError,subprocess.SubprocessError) as error:
                        kind = "locked_chat" if isinstance(error, LockedChatError) else "adviser_error"
                        state_match = state.get("match") if isinstance(state, dict) else match
                        err_parent = args.parent
                        err_launch = None
                        err_msg = str(error)
                        if not match:
                            err_parent, err_launch, allow_fork_req = read_launch_metadata(
                                statefile.parent, expected_match=state_match,
                            )
                            if isinstance(error, LockedChatError):
                                err_msg = _format_foreground_locked_chat(
                                    err_msg, allow_fork_requested=allow_fork_req,
                                )
                        try:
                            write_error(
                                statefile.parent, kind, err_msg,
                                match=state_match,
                                parent=err_parent,
                                launch=err_launch,
                                foreground=not match,
                            )
                        except OSError:
                            pass
                        print(err_msg, file=sys.stderr, flush=True)
                        if args.once or (match and isinstance(error, LockedChatError)):
                            raise SystemExit(1)
                        if not (not match and isinstance(error, LockedChatError)):
                            stop.wait(60)
                stop.wait(1)
        finally:
            stop.set()
            thread.join()
            lease.unlink(missing_ok=True)


if __name__ == "__main__":
    try:
        main()
    except KeyboardInterrupt:
        pass
