"""Manage isolated headless local skirmish runs on D: and atomic replay publication."""
from dataclasses import dataclass
from datetime import datetime, timezone
import os
from pathlib import Path
import re
import secrets
import shutil
import subprocess
import sys
import threading
import time

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from Shared import headless
from Shared.game import GAME_NAME, ROOT
from manager import check_game
from packages import FRONTIER_LORDS
from replays import ReplayError, publish_replay_html


SKIRMISH_MAPS = ("Border Patrol", "Crater Lake")
SKIRMISH_LORDS = (*FRONTIER_LORDS.keys(), "The Captain")
SKIRMISH_OPPONENTS = {
    1: "The Iron Warden",
    2: "The Iron Warden + The Kestrel",
    3: "The Iron Warden + The Kestrel + The Sapper",
}
SKIRMISH_STARTING_GOLD = (2000, 10000)
MIN_PEACE_MINUTES = 0
MAX_PEACE_MINUTES = 60
MIN_SEED = -2147483648
MAX_SEED = 2147483647
DEFAULT_TICKS = 160000
MIN_TICKS = 1000
MAX_TICKS = 500000
DEFAULT_TIMEOUT_SECONDS = 960
DEFAULT_SCRATCH_ROOT = Path(r"D:\tmp\modloader-skirmish")
MAX_LOG_LINES = 40
MAX_LOG_LINE_LEN = 300

_SAFE_NAME_RE = re.compile(r"[^A-Za-z0-9 -]+")
_SEED_TEXT_RE = re.compile(r"^-?[0-9]{1,10}$")


class SkirmishError(ValueError):
    """Base error for local skirmish validation and execution failures."""


class SkirmishBusyError(SkirmishError):
    """Raised when a second skirmish launch is requested while one is active."""


@dataclass(frozen=True)
class SkirmishConfig:
    map_name: str
    frontier_lord: str
    opponents: int
    starting_gold: int
    peace_minutes: int
    seed: int
    ticks: int = DEFAULT_TICKS
    prebuilt: bool = True

    def to_dict(self):
        return {
            "map": self.map_name,
            "frontierLord": self.frontier_lord,
            "opponents": self.opponents,
            "opponentsLabel": SKIRMISH_OPPONENTS[self.opponents],
            "startingGold": self.starting_gold,
            "peaceMinutes": self.peace_minutes,
            "seed": self.seed,
            "ticks": self.ticks,
            "prebuilt": self.prebuilt,
        }


def skirmish_options_payload():
    """Return static allowlisted skirmish launcher options for the web UI."""
    return {
        "maps": list(SKIRMISH_MAPS),
        "lords": list(SKIRMISH_LORDS),
        "opponents": [
            {"count": count, "label": f"{count} · {label}"}
            for count, label in SKIRMISH_OPPONENTS.items()
        ],
        "startingGold": [
            {"value": 2000, "label": "2,000 (Standard)"},
            {"value": 10000, "label": "10,000 (War Chest)"},
        ],
        "peaceRange": {"min": MIN_PEACE_MINUTES, "max": MAX_PEACE_MINUTES, "default": 0},
        "defaults": {
            "map": SKIRMISH_MAPS[0],
            "frontierLord": SKIRMISH_LORDS[0],
            "opponents": 1,
            "startingGold": 2000,
            "peaceMinutes": 0,
            "seed": "",
            "prebuilt": True,
        },
        "scratchRoot": str(DEFAULT_SCRATCH_ROOT),
    }


def _parse_strict_int(raw, field_name):
    if isinstance(raw, bool):
        raise SkirmishError(f"Invalid {field_name}.")
    if isinstance(raw, int):
        return raw
    if isinstance(raw, str):
        text = raw.strip()
        if not text or not text.isascii() or not re.fullmatch(r"-?[0-9]{1,12}", text):
            raise SkirmishError(f"Invalid {field_name}.")
        return int(text)
    raise SkirmishError(f"Invalid {field_name}.")


def validate_skirmish_config(body):
    """Strictly validate and normalize skirmish request parameters against allowlists."""
    if not isinstance(body, dict):
        raise SkirmishError("Expected skirmish configuration object.")

    map_name = body.get("map", SKIRMISH_MAPS[0])
    if not isinstance(map_name, str) or map_name not in SKIRMISH_MAPS:
        raise SkirmishError(f"Choose a supported map: {', '.join(SKIRMISH_MAPS)}.")

    frontier_lord = body.get("frontierLord", SKIRMISH_LORDS[0])
    if not isinstance(frontier_lord, str) or frontier_lord not in SKIRMISH_LORDS:
        raise SkirmishError("Choose a supported Frontier Lord.")

    opponents = _parse_strict_int(body.get("opponents", 1), "opponents")
    if opponents not in SKIRMISH_OPPONENTS:
        raise SkirmishError("Choose 1, 2, or 3 opponents.")

    starting_gold = _parse_strict_int(body.get("startingGold", 2000), "starting gold")
    if starting_gold not in SKIRMISH_STARTING_GOLD:
        raise SkirmishError("Starting gold must be 2,000 or 10,000.")

    peace_minutes = _parse_strict_int(body.get("peaceMinutes", 0), "peace time")
    if not MIN_PEACE_MINUTES <= peace_minutes <= MAX_PEACE_MINUTES:
        raise SkirmishError(f"Peace time must be between {MIN_PEACE_MINUTES} and {MAX_PEACE_MINUTES} minutes.")

    raw_seed = body.get("seed", "")
    if raw_seed is None or (isinstance(raw_seed, str) and not raw_seed.strip()):
        seed = secrets.randbelow(MAX_SEED - 1) + 1
    elif isinstance(raw_seed, bool):
        raise SkirmishError("Enter a 32-bit integer seed or leave it blank.")
    elif isinstance(raw_seed, int):
        seed = raw_seed
    elif isinstance(raw_seed, str):
        text = raw_seed.strip()
        if not text.isascii() or not _SEED_TEXT_RE.fullmatch(text):
            raise SkirmishError("Enter a 32-bit integer seed or leave it blank.")
        seed = int(text)
    else:
        raise SkirmishError("Enter a 32-bit integer seed or leave it blank.")
    if not MIN_SEED <= seed <= MAX_SEED:
        raise SkirmishError(f"Seed must be between {MIN_SEED} and {MAX_SEED}.")

    raw_ticks = body.get("ticks", DEFAULT_TICKS)
    ticks = _parse_strict_int(raw_ticks, "tick limit")
    if not MIN_TICKS <= ticks <= MAX_TICKS:
        raise SkirmishError(f"Tick limit must be between {MIN_TICKS} and {MAX_TICKS}.")

    raw_prebuilt = body.get("prebuilt", True)
    if not isinstance(raw_prebuilt, bool):
        raise SkirmishError("Prebuilt castle setting must be a boolean.")

    return SkirmishConfig(
        map_name=map_name,
        frontier_lord=frontier_lord,
        opponents=opponents,
        starting_gold=starting_gold,
        peace_minutes=peace_minutes,
        seed=seed,
        ticks=ticks,
        prebuilt=raw_prebuilt,
    )


def resolve_python_exe():
    exe = Path(sys.executable)
    candidate = exe.with_name("python.exe")
    return candidate if candidate.is_file() else exe


def _safe_filename_segment(text, fallback="match"):
    cleaned = _SAFE_NAME_RE.sub(" ", str(text or "")).strip()
    cleaned = re.sub(r"\s+", " ", cleaned)[:40].strip(" .")
    return cleaned or fallback


def _build_publish_filename(config, run_id, *, now_utc=None):
    stamp = (now_utc or datetime.now(timezone.utc)).strftime("%Y-%m-%d_%H-%M-%S")
    map_seg = _safe_filename_segment(config.map_name, "Skirmish")
    lord_seg = _safe_filename_segment(config.frontier_lord, "Lord")
    seed_seg = f"seed-{config.seed}"
    return f"{stamp}_{map_seg}_{lord_seg}_{seed_seg}_r{run_id[:8]}.html"


def _infer_stage_from_line(line, current_stage):
    lower = line.lower()
    if "replay saved" in lower:
        return "Publishing replay"
    if "frontier authority" in lower or " vs " in lower:
        return "Simulating match"
    if "error" in lower and current_stage == "Preparing build":
        return "Build failed"
    return current_stage


class SkirmishManager:
    """Single-active headless local skirmish runner with Job Object cancellation and atomic publish."""

    def __init__(
        self,
        replay_library,
        *,
        scratch_root=DEFAULT_SCRATCH_ROOT,
        process_runner=None,
        ram_checker=None,
        python_exe=None,
        play_script=None,
        timeout_seconds=DEFAULT_TIMEOUT_SECONDS,
    ):
        self._replay_library = replay_library
        self._scratch_root = Path(scratch_root)
        self._process_runner = process_runner or headless.hidden_process
        self._ram_checker = ram_checker if ram_checker is not None else headless.available_bytes
        self._python_exe = Path(python_exe) if python_exe is not None else resolve_python_exe()
        self._play_script = Path(play_script) if play_script is not None else (ROOT / "Mods" / "PlayerSkirmish" / "play.py")
        self._timeout_seconds = float(timeout_seconds)

        self._lock = threading.Lock()
        self._state = "idle"
        self._run_id = None
        self._config = None
        self._stage = "Idle"
        self._started_mono = None
        self._finished_mono = None
        self._started_at = None
        self._finished_at = None
        self._error = None
        self._last_output = ""
        self._published_replay = None
        self._cancel_requested = False
        self._timed_out = False
        self._active_proc = None
        self._active_thread = None

    def _validated_scratch_root(self):
        root = self._scratch_root
        if os.name == "nt":
            root = headless.on_d(root)
        else:
            root = root.resolve()
        root.mkdir(parents=True, exist_ok=True)
        return root

    def _build_command(self, game_dir, config, *, scratch_replay, scratch_report):
        cmd = [
            str(self._python_exe),
            "-B",
            str(self._play_script),
            "--game",
            str(game_dir),
            "--headless",
            "--lockstep",
            "--map",
            config.map_name,
            "--opponents",
            str(config.opponents),
            "--peace-minutes",
            str(config.peace_minutes),
            "--seed",
            str(config.seed),
            "--ticks",
            str(config.ticks),
            "--replay",
            str(scratch_replay),
            "--report",
            str(scratch_report),
        ]
        if config.frontier_lord != "The Captain":
            cmd.extend(["--frontier", config.frontier_lord])
        if config.starting_gold == 10000:
            cmd.append("--war-chest")
        if not config.prebuilt:
            cmd.append("--build-from-scratch")
        return cmd

    def _build_env(self, run_dir):
        temp_dir = run_dir / "temp"
        temp_dir.mkdir(parents=True, exist_ok=True)
        env = dict(os.environ)
        env["TEMP"] = str(temp_dir)
        env["TMP"] = str(temp_dir)
        env["TMPDIR"] = str(temp_dir)
        env["CRUSADER_CONSOLE_UTF8"] = "1"
        env["FRONTIER_REPLAY_DIR"] = "off"
        env["FRONTIER_TEAM_RULES"] = "default=local"
        for key in ("FRONTIER_ONLINE_MATCH", "FRONTIER_REPLAY_MASTER"):
            env.pop(key, None)
        return env

    def _status_locked(self):
        elapsed = 0.0
        if self._started_mono is not None:
            end = self._finished_mono if self._finished_mono is not None else time.monotonic()
            elapsed = max(0.0, round(end - self._started_mono, 1))
        active = self._state in ("running", "cancelling")
        return {
            "status": self._state,
            "active": active,
            "runId": self._run_id,
            "stage": self._stage,
            "elapsedSeconds": elapsed,
            "startedAt": self._started_at,
            "finishedAt": self._finished_at,
            "config": self._config.to_dict() if self._config is not None else None,
            "lastOutput": self._last_output,
            "error": self._error,
            "publishedReplay": dict(self._published_replay) if isinstance(self._published_replay, dict) else None,
            "options": skirmish_options_payload(),
        }

    def status(self):
        with self._lock:
            return self._status_locked()

    def start(self, game_dir, body):
        """Validate config, enforce single-active guard, and start a headless skirmish thread."""
        config = validate_skirmish_config(body)
        game_path = Path(game_dir).resolve()
        check_game(game_path)
        native_dll = game_path / (GAME_NAME + "_Data") / "Plugins" / "x86_64" / "CrusaderDE.dll"
        if not native_dll.is_file():
            raise SkirmishError("CrusaderDE.dll was not found in the selected game folder.")
        if not self._play_script.is_file():
            raise SkirmishError("Skirmish runner script (Mods/PlayerSkirmish/play.py) is missing.")

        if self._ram_checker is not None:
            try:
                avail = self._ram_checker()
            except OSError:
                avail = None
            if avail is not None and avail < headless.RAM_FLOOR:
                raise SkirmishError("Headless skirmish requires at least 2.5 GiB of free physical RAM.")

        prev_thread = None
        with self._lock:
            if self._state in ("running", "cancelling"):
                raise SkirmishBusyError("A local skirmish is already running. Wait for it to complete or cancel it first.")
            if self._active_thread is not None and self._active_thread.is_alive():
                prev_thread = self._active_thread
        if prev_thread is not None:
            prev_thread.join(timeout=1.0)

        with self._lock:
            if self._state in ("running", "cancelling") or (
                self._active_thread is not None and self._active_thread.is_alive()
            ):
                raise SkirmishBusyError("A local skirmish is already running. Wait for it to complete or cancel it first.")

            scratch_root = self._validated_scratch_root()
            run_id = secrets.token_hex(8)
            run_dir = scratch_root / f"run-{run_id}"
            run_dir.mkdir(parents=True, exist_ok=True)

            self._state = "running"
            self._run_id = run_id
            self._config = config
            self._stage = "Preparing headless simulation"
            self._started_mono = time.monotonic()
            self._finished_mono = None
            self._started_at = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
            self._finished_at = None
            self._error = None
            self._last_output = ""
            self._published_replay = None
            self._cancel_requested = False
            self._timed_out = False
            self._active_proc = None

            worker = threading.Thread(
                target=self._run_worker,
                args=(run_id, game_path, config, run_dir),
                name=f"modloader-skirmish-{run_id}",
                daemon=True,
            )
            self._active_thread = worker
            try:
                worker.start()
            except BaseException:
                self._state = "failed"
                self._active_thread = None
                shutil.rmtree(run_dir, ignore_errors=True)
                raise

        return self.status()

    def _kill_active_proc(self, proc):
        if proc is None:
            return
        try:
            if proc.poll() is None:
                proc.kill()
        except OSError:
            pass

    def _on_timeout(self, run_id):
        proc = None
        with self._lock:
            if self._run_id != run_id or self._state not in ("running", "cancelling"):
                return
            self._timed_out = True
            self._stage = "Timed out; terminating headless job"
            proc = self._active_proc
        self._kill_active_proc(proc)

    def cancel(self):
        """Request clean cancellation and terminate the active Job Object process tree."""
        proc = None
        with self._lock:
            if self._state not in ("running", "cancelling"):
                return self._status_locked()
            self._cancel_requested = True
            self._state = "cancelling"
            self._stage = "Cancelling headless match"
            proc = self._active_proc
        self._kill_active_proc(proc)
        return self.status()

    def shutdown(self, timeout=5.0):
        """Cancel any active skirmish and wait briefly for Job Object and scratch cleanup."""
        self.cancel()
        with self._lock:
            worker = self._active_thread
        if worker is not None and worker.is_alive():
            worker.join(timeout=timeout)

    def _finish_state_locked(self, run_id, *, state, stage, error=None, published=None):
        if self._run_id != run_id:
            return
        self._state = state
        self._stage = stage
        self._error = error
        self._published_replay = published
        self._finished_mono = time.monotonic()
        self._finished_at = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
        self._active_proc = None

    def _finish_state(self, run_id, *, state, stage, error=None, published=None):
        with self._lock:
            self._finish_state_locked(run_id, state=state, stage=stage, error=error, published=published)

    def _find_published_entry(self, scan_payload, filename):
        for entry in scan_payload.get("replays", []):
            if entry.get("filename") == filename:
                return {
                    "id": entry["id"],
                    "watchUrl": entry["watchUrl"],
                    "filename": filename,
                    "title": entry.get("title"),
                    "map": entry.get("map"),
                    "outcome": entry.get("outcome"),
                    "outcomeTone": entry.get("outcomeTone"),
                    "ticks": entry.get("ticks"),
                    "durationSeconds": entry.get("durationSeconds"),
                }
            for seat in entry.get("seats", []):
                if seat.get("filename") == filename:
                    return {
                        "id": entry["id"],
                        "watchUrl": entry["watchUrl"],
                        "filename": filename,
                        "title": entry.get("title"),
                        "map": entry.get("map"),
                        "outcome": entry.get("outcome"),
                        "outcomeTone": entry.get("outcomeTone"),
                        "ticks": entry.get("ticks"),
                        "durationSeconds": entry.get("durationSeconds"),
                    }
        return None

    def _run_worker(self, run_id, game_path, config, run_dir):
        scratch_replay = run_dir / "replay.html"
        scratch_report = run_dir / "report.json"
        timeout_timer = None
        output_tail = []
        final_state = "failed"
        final_stage = "Failed"
        final_error = "Local skirmish ended unexpectedly."
        final_published = None

        try:
            with self._lock:
                if self._cancel_requested:
                    final_state, final_stage, final_error = "cancelled", "Cancelled", None
                    return

            command = self._build_command(
                game_path,
                config,
                scratch_replay=scratch_replay,
                scratch_report=scratch_report,
            )
            env = self._build_env(run_dir)
            timeout_timer = threading.Timer(self._timeout_seconds, self._on_timeout, args=(run_id,))
            timeout_timer.daemon = True
            timeout_timer.start()

            returncode = None
            with self._process_runner(
                command,
                cwd=run_dir,
                env=env,
                stdout=subprocess.PIPE,
                stderr=subprocess.STDOUT,
            ) as child:
                should_kill = False
                with self._lock:
                    self._active_proc = child
                    self._stage = "Compiling & starting simulation"
                    if self._cancel_requested or self._timed_out:
                        should_kill = True
                if should_kill:
                    self._kill_active_proc(child)

                stream = getattr(child, "stdout", None)
                if stream is not None:
                    try:
                        for raw_line in stream:
                            line = raw_line.decode("utf-8", errors="replace") if isinstance(raw_line, bytes) else str(raw_line)
                            cleaned = line.strip()
                            if not cleaned:
                                continue
                            trimmed = cleaned[:MAX_LOG_LINE_LEN]
                            output_tail.append(trimmed)
                            if len(output_tail) > MAX_LOG_LINES:
                                del output_tail[:-MAX_LOG_LINES]
                            with self._lock:
                                if self._run_id == run_id and not self._cancel_requested and not self._timed_out:
                                    self._last_output = trimmed
                                    self._stage = _infer_stage_from_line(trimmed, self._stage)
                    except (OSError, ValueError):
                        pass

                returncode = child.wait()

            with self._lock:
                cancelled = self._cancel_requested
                timed_out = self._timed_out

            if cancelled:
                final_state, final_stage, final_error = "cancelled", "Cancelled cleanly", None
                return
            if timed_out:
                final_state = "failed"
                final_stage = "Timed out"
                final_error = f"Local skirmish exceeded the {int(self._timeout_seconds)}s time limit and was terminated."
                return
            if returncode != 0:
                detail = output_tail[-1] if output_tail else f"Headless skirmish exited with code {returncode}."
                final_state, final_stage, final_error = "failed", "Failed", detail
                return
            if not scratch_replay.is_file():
                final_state, final_stage, final_error = "failed", "Failed", "Skirmish finished without producing a replay file."
                return

            with self._lock:
                if self._cancel_requested:
                    final_state, final_stage, final_error = "cancelled", "Cancelled cleanly", None
                    return
                self._stage = "Publishing Replay Theater HTML"

            publish_name = _build_publish_filename(config, run_id)
            publish_replay_html(scratch_replay, self._replay_library.live_dir, filename=publish_name)
            scan_payload = self._replay_library.scan()
            published_entry = self._find_published_entry(scan_payload, publish_name)
            if published_entry is None:
                published_entry = {
                    "id": None,
                    "watchUrl": None,
                    "filename": publish_name,
                    "title": config.map_name,
                    "map": config.map_name,
                    "outcome": "Completed",
                    "outcomeTone": "neutral",
                    "ticks": 0,
                    "durationSeconds": 0,
                }
            final_state = "completed"
            final_stage = "Replay published"
            final_error = None
            final_published = published_entry
        except (ReplayError, SkirmishError, OSError, RuntimeError, ValueError, subprocess.SubprocessError) as exc:
            with self._lock:
                cancelled = self._cancel_requested
            if cancelled:
                final_state, final_stage, final_error = "cancelled", "Cancelled cleanly", None
            else:
                final_state, final_stage, final_error = "failed", "Failed", str(exc)
        finally:
            if timeout_timer is not None:
                timeout_timer.cancel()
            shutil.rmtree(run_dir, ignore_errors=True)
            with self._lock:
                self._finish_state_locked(
                    run_id,
                    state=final_state,
                    stage=final_stage,
                    error=final_error,
                    published=final_published,
                )
