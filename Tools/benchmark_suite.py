"""Parallel 4-slot multi-map and multi-lord headless benchmark suite harness.

Runs a canonical 6-scenario Stronghold Crusader DE benchmark suite (varied 1v1
topologies + 2v2 allied skirmish) using Shared/headless.py isolated D: slots,
pre/post host cleanliness audits (F:, LocalLow, HKCU, residual processes),
unified JSON/Markdown scorecards, optional replay publication, and A/B baseline
comparison.
"""
from __future__ import annotations

import argparse
from concurrent.futures import ThreadPoolExecutor, as_completed
import ctypes
from dataclasses import dataclass, field
from datetime import datetime, timezone
import hashlib
import hmac
import io
import json
import math
import os
if os.name == "nt":
    from ctypes import wintypes
else:
    wintypes = None  # type: ignore[assignment]
from pathlib import Path, PurePosixPath
import posixpath
import re
import shlex
import stat
import struct
import subprocess
import sys
import tarfile
import tempfile
import time
import uuid
from typing import Any, Callable, Mapping, Optional, Sequence

_HOST_PATH = type(Path())
SCRIPT = _HOST_PATH(__file__).resolve()
ROOT = SCRIPT.parents[1]
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from Shared import catalog, headless
from Shared.game import (
    GAME_NAME,
    MANAGED,
    NATIVE_SHA256,
    NO_WINDOW,
    api_sources,
    default_profile,
    emit_output,
    find_game,
    framework_dir,
    game_data_dir,
    write_utf8_bootstrap,
)


SUITE_SCHEMA_VERSION = 2
MAX_SLOTS = 4
POSIX_MAX_SLOTS_1V1 = 3
POSIX_MAX_SLOTS_2V2 = 2
DEFAULT_SEED = 1234
DEFAULT_TIMEOUT_SECONDS = 1200
DEFAULT_REMOTE_DATA = "~/.local/share/crushader-verification/Data"
DEFAULT_REMOTE_WORK_ROOT = "~/.local/share/crushader-verification/headless"
DEFAULT_REMOTE_PYTHON = "python3"
HKCU_FIREFLY_SUBKEY = r"Software\Firefly Studios"
NATIVE_DLL_REL = Path("Plugins/x86_64/CrusaderDE.dll")
PROC_ROOT = Path("/proc")
PROC_CPUINFO = Path("/proc/cpuinfo")

FRONTIER_LORDS: tuple[str, ...] = (
    "The Salt Widow",
    "The Copper Rider",
    "The Bellfounder",
    "The Orchard Keeper",
)

# 0-based classic Firefly lord indices matching EngineInterface.RegisterSkirmishUser
# and AIVLoader.UploadDefaultAIV (verified against Assembly-CSharp.dll DE 2.8.2).
CLASSIC_LORDS: dict[str, int] = {
    "rat": 0,
    "the rat": 0,
    "snake": 1,
    "the snake": 1,
    "pig": 2,
    "the pig": 2,
    "wolf": 3,
    "the wolf": 3,
    "saladin": 4,
    "caliph": 5,
    "the caliph": 5,
    "sultan": 6,
    "richard": 7,
    "lionheart": 7,
    "richard the lionheart": 7,
    "frederick": 8,
    "phillip": 9,
    "philip": 9,
    "wazir": 10,
    "the wazir": 10,
    "emir": 11,
    "the emir": 11,
    "nizar": 12,
    "sheriff": 13,
    "the sheriff": 13,
    "marshal": 14,
    "the marshal": 14,
    "abbot": 15,
    "the abbot": 15,
    "jewel": 16,
    "sentinel": 17,
    "nomad": 18,
    "kahinah": 19,
    "canary": 20,
    "trader": 21,
    "sergeant": 22,
    "lioness": 23,
    "crocodile": 24,
    "baldwin": 25,
    "bullseye": 26,
    "surgeon": 27,
    "baibars": 28,
}

WATCHED_PROCESS_NAMES: frozenset[str] = frozenset({
    "benchmarkmatch.exe",
    "captain.exe",
    "captainpeer.exe",
    "frontiermatchprobe.exe",
    "stronghold crusader definitive edition.exe",
})

OUTCOME_RANK: dict[str, int] = {
    "victory": 3,
    "unresolved": 2,
    "defeat": 1,
    "failed": 0,
}

_SAFE_FILE_CHARS_RE = re.compile(r"[^A-Za-z0-9._-]+")
_SCENARIO_ID_RE = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$")
_SHA256_HEX_RE = re.compile(r"^[0-9a-f]{64}$")
_REMOTE_HOST_RE = re.compile(r"^[A-Za-z0-9._-]+(?:@[A-Za-z0-9._:-]+)?$")
_REMOTE_PYTHON_RE = re.compile(r"^[A-Za-z0-9._/+~-]+$")
_POSIX_TEMP_WATCH_PREFIXES: tuple[str, ...] = (
    ".wine-",
    "wine",
    "bench-peer-",
    "match-",
    "crusader",
    "warden-skirmish-",
    "benchmark-suite-",
)
_WIN_RESERVED_NAMES: frozenset[str] = frozenset({
    "con", "prn", "aux", "nul",
    *(f"com{i}" for i in range(1, 10)),
    *(f"lpt{i}" for i in range(1, 10)),
})


def validate_scenario_id(scenario_id: Any) -> str:
    """Validate that a scenario ID is a single safe path component with no traversal or reserved names."""
    if not isinstance(scenario_id, str) or not scenario_id.strip():
        raise ValueError("Scenario 'id' must be a non-empty string.")
    sid = scenario_id.strip()
    if sid != scenario_id:
        raise ValueError(f"Scenario id {scenario_id!r} must not have leading or trailing whitespace.")
    if ".." in sid or "/" in sid or "\\" in sid or ":" in sid or "\x00" in sid:
        raise ValueError(f"Scenario id {sid!r} must be a single path component without separators or '..'.")
    if not _SCENARIO_ID_RE.fullmatch(sid):
        raise ValueError(
            f"Scenario id {sid!r} contains unsupported characters; use 1..64 ASCII letters, digits, '.', '_', or '-' starting with alphanumeric."
        )
    if sid.endswith("."):
        raise ValueError(f"Scenario id {sid!r} must not end with '.' (Windows strips trailing dots).")
    base_stem = sid.split(".", 1)[0].casefold()
    if base_stem in _WIN_RESERVED_NAMES:
        raise ValueError(f"Scenario id {sid!r} uses a reserved Windows device name.")
    return sid


def _check_unique_scenario_ids(scenarios: Sequence[ScenarioSpec]) -> list[str]:
    """Enforce Windows case-insensitive uniqueness across scenario IDs before filtering or dispatch."""
    seen: dict[str, str] = {}
    errors: list[str] = []
    for spec in scenarios:
        key = spec.id.casefold()
        if key in seen:
            errors.append(
                f"Duplicate Windows-equivalent scenario id: '{spec.id}' conflicts with '{seen[key]}'."
            )
        else:
            seen[key] = spec.id
    return errors


def validate_castle_file(castle_path: Path) -> None:
    """Validate that a custom lord .aivjson castle file parses cleanly into AIVLoader.SaveData shape."""
    try:
        raw = _HOST_PATH(castle_path).read_text(encoding="utf-8-sig")
    except OSError as exc:
        raise ValueError(f"Could not read castle file {castle_path}: {exc}") from exc
    try:
        payload = _loads_strict_json(raw)
    except ValueError as exc:
        raise ValueError(f"Invalid JSON in castle file {castle_path}: {exc}") from exc
    if not isinstance(payload, dict):
        raise ValueError(f"Castle file {castle_path} must be a JSON object.")
    frames = payload.get("frames")
    if not isinstance(frames, list):
        raise ValueError(f"Castle file {castle_path} must contain a 'frames' list of frame objects.")
    for idx, frame in enumerate(frames):
        if not isinstance(frame, dict):
            raise ValueError(f"Castle file {castle_path} frames[{idx}] must be an object.")
        if "itemType" in frame and type(frame["itemType"]) is not int:
            raise ValueError(f"Castle file {castle_path} frames[{idx}].itemType must be an integer.")
        if "tilePositionOfsets" in frame:
            offsets = frame["tilePositionOfsets"]
            if not isinstance(offsets, list) or any(type(v) is not int for v in offsets):
                raise ValueError(
                    f"Castle file {castle_path} frames[{idx}].tilePositionOfsets must be a list of integers."
                )
        if "shouldPause" in frame and not isinstance(frame["shouldPause"], bool):
            raise ValueError(f"Castle file {castle_path} frames[{idx}].shouldPause must be a boolean.")
    misc = payload.get("miscItems")
    if misc is not None:
        if not isinstance(misc, list):
            raise ValueError(f"Castle file {castle_path} 'miscItems' must be a list of objects when present.")
        for idx, item in enumerate(misc):
            if not isinstance(item, dict):
                raise ValueError(f"Castle file {castle_path} miscItems[{idx}] must be an object.")
            for key in ("itemType", "positionOfset", "number"):
                if key in item and type(item[key]) is not int:
                    raise ValueError(f"Castle file {castle_path} miscItems[{idx}].{key} must be an integer.")
    pause_delay = payload.get("pauseDelayAmount")
    if pause_delay is not None and type(pause_delay) is not int:
        raise ValueError(f"Castle file {castle_path} 'pauseDelayAmount' must be an integer when present.")


# ---------------------------------------------------------------------------
# Exception Hierarchy
# ---------------------------------------------------------------------------

class BenchmarkSuiteError(Exception):
    """Base error for benchmark suite validation, scheduling, and audit failures."""


class ManifestValidationError(BenchmarkSuiteError, ValueError):
    """Raised when one or more suite scenarios reference missing or invalid assets."""

    def __init__(self, errors: Sequence[str]):
        self.errors = tuple(errors)
        joined = "\n".join(f"  - {err}" for err in self.errors)
        super().__init__(f"Benchmark manifest validation failed ({len(self.errors)} issue(s)):\n{joined}")


class DriveGuardrailError(BenchmarkSuiteError, ValueError):
    """Raised when scratch or output paths violate the D:-only storage layout."""


class InsufficientMemoryError(BenchmarkSuiteError, RuntimeError):
    """Raised when available physical RAM is below the 2.5 GiB headless floor."""


class HostAuditError(BenchmarkSuiteError, RuntimeError):
    """Raised when pre/post host auditing fails to inspect a required target."""


class PrebuiltRunnerError(BenchmarkSuiteError, ValueError):
    """Raised when --prebuilt-runner or --runner-sha256 fails verification."""


class RemoteOffloadError(BenchmarkSuiteError, RuntimeError):
    """Raised when remote SSH/SCP offload fails validation, execution, or verification."""


# ---------------------------------------------------------------------------
# Domain Models & Canonical 6-Scenario Suite Definition
# ---------------------------------------------------------------------------

@dataclass(frozen=True)
class SeatSpec:
    seat: int
    team: int
    kind: str  # "frontier", "custom", or "classic"
    name: str
    castle_name: Optional[str] = None
    lord_type: Optional[int] = None


# Stock maps known to contain pre-placed unit-spawning outposts (STRUCT_OUTPOST /
# STRUCT_OUTPOST_ARAB) that inflate raw peakArmy above recruited troop counts.
MAPS_WITH_PREPLACED_OUTPOSTS: frozenset[str] = frozenset({
    "mp-two falls",
})


def _normalize_map_key(map_name: str) -> str:
    cleaned = map_name.strip().replace("\\", "/")
    base = cleaned.rsplit("/", 1)[-1]
    if base.casefold().endswith(".map"):
        base = base[:-4]
    return base.strip().casefold()


def _resolve_has_preplaced_outposts(map_name: str, explicit: Optional[bool] = None) -> bool:
    if explicit is not None:
        return bool(explicit)
    return _normalize_map_key(map_name) in MAPS_WITH_PREPLACED_OUTPOSTS


@dataclass(frozen=True)
class ScenarioSpec:
    id: str
    title: str
    topology: str
    mode: str  # "1v1", "2v2", etc.
    map_name: str
    seats: tuple[SeatSpec, ...]
    peace_minutes: int
    ticks: int
    prebuilt: bool = True
    war_chest: bool = False
    seed: int = DEFAULT_SEED
    team_rules: str = "default=local"
    description: str = ""
    has_preplaced_outposts: Optional[bool] = None


@dataclass(frozen=True)
class MapHeaderInfo:
    map_type: int
    max_players: int
    balanced: bool
    keep_locations: tuple[tuple[int, int], ...]


@dataclass(frozen=True)
class ResolvedSeat:
    seat: int
    team: int
    kind: str
    name: str
    lord_type: int
    profile_path: Optional[Path] = None
    castle_path: Optional[Path] = None


@dataclass(frozen=True)
class ResolvedScenario:
    spec: ScenarioSpec
    map_path: Path
    map_source: str
    map_header: MapHeaderInfo
    seats: tuple[ResolvedSeat, ...]


@dataclass(frozen=True)
class SlotPlan:
    requested: Optional[int]
    ram_cap: int
    effective: int
    available_ram_bytes: int
    ram_floor_bytes: int
    max_slots: int
    scenario_count: int
    cpu_cores: Optional[int] = None
    cpu_cap: Optional[int] = None

    @property
    def sufficient_ram(self) -> bool:
        return self.available_ram_bytes >= self.ram_floor_bytes

    def to_dict(self) -> dict[str, Any]:
        payload: dict[str, Any] = {
            "requestedSlots": self.requested,
            "ramCapSlots": self.ram_cap,
            "effectiveSlots": self.effective,
            "maxSlots": self.max_slots,
            "scenarioCount": self.scenario_count,
            "availableRamBytes": self.available_ram_bytes,
            "availableRamGiB": round(self.available_ram_bytes / (1024 ** 3), 2),
            "ramFloorBytes": self.ram_floor_bytes,
            "sufficientRam": self.sufficient_ram,
        }
        if self.cpu_cap is not None:
            payload["cpuCores"] = self.cpu_cores
            payload["cpuCapSlots"] = self.cpu_cap
        return payload


CANONICAL_SCENARIOS: tuple[ScenarioSpec, ...] = (
    ScenarioSpec(
        id="crater_lake_1v1",
        title="Crater Lake 1v1 Baseline",
        topology="baseline-lake",
        mode="1v1",
        map_name="Crater Lake",
        seats=(
            SeatSpec(seat=1, team=1, kind="frontier", name="The Copper Rider"),
            SeatSpec(seat=2, team=2, kind="custom", name="The Iron Warden", castle_name="Iron Gate"),
        ),
        peace_minutes=30,
        ticks=160000,
        prebuilt=True,
        seed=DEFAULT_SEED,
        description="Baseline 30m peace duel: Copper Rider vs Iron Warden on Crater Lake.",
        has_preplaced_outposts=False,
    ),
    ScenarioSpec(
        id="open_desert_rush_1v1",
        title="Open Desert Fast-Rush 1v1",
        topology="open-desert",
        mode="1v1",
        map_name="Wide_Open_Plain",
        seats=(
            SeatSpec(seat=1, team=1, kind="frontier", name="The Copper Rider"),
            SeatSpec(seat=2, team=2, kind="custom", name="The Kestrel", castle_name="Falcon Roost"),
        ),
        peace_minutes=0,
        ticks=100000,
        prebuilt=True,
        seed=DEFAULT_SEED,
        description="Zero-peace fast-rush stress test on open flat desert against The Kestrel.",
        has_preplaced_outposts=False,
    ),
    ScenarioSpec(
        id="mountain_chokepoint_1v1",
        title="Mountain Chokepoint 1v1",
        topology="mountain-chokepoint",
        mode="1v1",
        map_name="Bow Ridge",
        seats=(
            SeatSpec(seat=1, team=1, kind="frontier", name="The Bellfounder"),
            SeatSpec(seat=2, team=2, kind="custom", name="The Sapper", castle_name="Breach Yard"),
        ),
        peace_minutes=15,
        ticks=130000,
        prebuilt=True,
        seed=DEFAULT_SEED,
        description="Mountain ridge chokepoint siege duel: Bellfounder vs Sapper.",
        has_preplaced_outposts=False,
    ),
    ScenarioSpec(
        id="river_crossing_1v1",
        title="River Crossing 1v1",
        topology="river-crossing",
        mode="1v1",
        map_name="The Ford Across the River",
        seats=(
            SeatSpec(seat=1, team=1, kind="frontier", name="The Salt Widow"),
            SeatSpec(seat=2, team=2, kind="custom", name="The Iron Warden", castle_name="Iron Gate"),
        ),
        peace_minutes=15,
        ticks=130000,
        prebuilt=True,
        seed=DEFAULT_SEED,
        description="Water-crossing ford defense & assault: Salt Widow vs Iron Warden.",
        has_preplaced_outposts=False,
    ),
    ScenarioSpec(
        id="orchard_vs_saladin_1v1",
        title="Alternative Frontier vs Classic Lord 1v1",
        topology="classic-skirmish",
        mode="1v1",
        map_name="Border Patrol",
        seats=(
            SeatSpec(seat=1, team=1, kind="frontier", name="The Orchard Keeper"),
            SeatSpec(seat=2, team=2, kind="classic", name="Saladin", lord_type=4),
        ),
        peace_minutes=15,
        ticks=130000,
        prebuilt=True,
        seed=DEFAULT_SEED,
        description="Alternative Frontier economy/ranged lord vs classic Firefly Saladin on Border Patrol.",
        has_preplaced_outposts=False,
    ),
    ScenarioSpec(
        id="allied_2v2_skirmish",
        title="2v2 Allied Skirmish (Shared Walls & Team Relief)",
        topology="allied-2v2",
        mode="2v2",
        map_name="MP-Two Falls",
        seats=(
            SeatSpec(seat=1, team=1, kind="frontier", name="The Copper Rider"),
            SeatSpec(seat=2, team=1, kind="frontier", name="The Bellfounder"),
            SeatSpec(seat=3, team=2, kind="custom", name="The Iron Warden", castle_name="Iron Gate"),
            SeatSpec(seat=4, team=2, kind="custom", name="The Kestrel", castle_name="Falcon Roost"),
        ),
        peace_minutes=15,
        ticks=130000,
        prebuilt=True,
        seed=DEFAULT_SEED,
        team_rules="default=local\nshared_distance=80",
        description="2v2 Frontier team coordination testing shared wall enclosures and allied relief.",
        has_preplaced_outposts=True,
    ),
)


# ---------------------------------------------------------------------------
# Pure-Python Stronghold .map Header Validation & Asset Discovery
# ---------------------------------------------------------------------------

def parse_map_header(path: Path) -> MapHeaderInfo:
    """Parse Stronghold Crusader DE .map binary header without launching the engine.

    Verifies the -2 container marker and extracts skirmish type (1 = skirmish),
    max player keep slots, balanced flag, and radar keep coordinates.
    """
    try:
        raw = _HOST_PATH(path).read_bytes()
    except OSError as exc:
        raise ValueError(f"Could not read map file {path}: {exc}") from exc

    if len(raw) < 32:
        raise ValueError(f"Map file {path} is truncated ({len(raw)} bytes).")
    magic = struct.unpack_from("<i", raw, 0)[0]
    if magic != -2:
        raise ValueError(f"Unsupported .map header magic {magic} in {path} (expected -2).")

    off = 4
    for block_idx in range(3):
        if off + 4 > len(raw):
            raise ValueError(f"Map file {path} truncated before header block {block_idx}.")
        blen = struct.unpack_from("<i", raw, off)[0]
        if blen < 0 or off + 4 + blen > len(raw):
            raise ValueError(f"Map file {path} has invalid block {block_idx} length {blen}.")
        off += 4 + blen

    if off + 4 > len(raw):
        raise ValueError(f"Map file {path} truncated before player-count metadata block.")
    blen3 = struct.unpack_from("<i", raw, off)[0]
    off += 4
    if blen3 < 28 or off + blen3 > len(raw):
        raise ValueError(f"Map file {path} metadata block too small ({blen3} bytes).")
    b3 = raw[off:off + blen3]
    off += blen3
    map_type = struct.unpack_from("<i", b3, 0)[0]
    max_players = struct.unpack_from("<i", b3, 24)[0]

    balanced = False
    keeps: list[tuple[int, int]] = []
    if off + 4 <= len(raw):
        blen4 = struct.unpack_from("<i", raw, off)[0]
        off += 4
        if 0 <= blen4 <= len(raw) - off:
            off += blen4
            if off + 4 <= len(raw):
                blen5 = struct.unpack_from("<i", raw, off)[0]
                off += 4
                if 16 <= blen5 <= len(raw) - off:
                    b5 = raw[off:off + blen5]
                    int_count = len(b5) // 4
                    ints = struct.unpack_from(f"<{int_count}i", b5, 0)
                    balanced = bool(ints[3]) if int_count > 3 else False
                    for idx in range(min(max(max_players, 0), 8)):
                        kx_i = 4 + 2 * idx
                        ky_i = 5 + 2 * idx
                        if ky_i < int_count:
                            keeps.append((ints[kx_i], ints[ky_i]))

    return MapHeaderInfo(
        map_type=map_type,
        max_players=max_players,
        balanced=balanced,
        keep_locations=tuple(keeps),
    )


def load_manifest(manifest_path: Optional[Path] = None) -> tuple[ScenarioSpec, ...]:
    """Load scenarios from a JSON manifest file or return the canonical 6-scenario suite."""
    if manifest_path is None:
        return CANONICAL_SCENARIOS

    path = Path(manifest_path)
    try:
        raw_text = path.read_text(encoding="utf-8-sig")
    except OSError as exc:
        raise ManifestValidationError([f"Unable to read manifest file {path}: {exc}"]) from exc

    try:
        payload = _loads_strict_json(raw_text)
    except ValueError as exc:
        raise ManifestValidationError([f"Invalid JSON in manifest {path}: {exc}"]) from exc

    rows = payload.get("scenarios") if isinstance(payload, dict) else payload
    if not isinstance(rows, list) or not rows:
        raise ManifestValidationError([f"Manifest {path} must define a non-empty 'scenarios' list."])

    errors: list[str] = []
    specs: list[ScenarioSpec] = []
    seen_folded: dict[str, str] = {}
    for idx, row in enumerate(rows):
        prefix = f"scenarios[{idx}]"
        if not isinstance(row, dict):
            errors.append(f"{prefix}: expected an object.")
            continue
        raw_sid = row.get("id")
        try:
            sid = validate_scenario_id(raw_sid)
        except ValueError as exc:
            errors.append(f"{prefix}: {exc}")
            continue
        folded_sid = sid.casefold()
        if folded_sid in seen_folded:
            errors.append(
                f"{prefix}: duplicate Windows-equivalent scenario id '{sid}' conflicts with '{seen_folded[folded_sid]}'."
            )
            continue
        seen_folded[folded_sid] = sid
        map_name = row.get("map") or row.get("map_name")
        if not isinstance(map_name, str) or not map_name.strip():
            errors.append(f"{sid}: missing non-empty 'map'.")
            continue
        raw_seats = row.get("seats")
        if not isinstance(raw_seats, list) or len(raw_seats) < 2:
            errors.append(f"{sid}: 'seats' must be a list of at least 2 seats.")
            continue
        seats: list[SeatSpec] = []
        seat_bad = False
        for s_idx, s_row in enumerate(raw_seats):
            if not isinstance(s_row, dict):
                errors.append(f"{sid}.seats[{s_idx}]: expected an object.")
                seat_bad = True
                continue
            s_num = s_row.get("seat")
            s_team = s_row.get("team")
            s_kind = s_row.get("kind")
            s_name = s_row.get("name")
            if type(s_num) is not int or type(s_team) is not int:
                errors.append(f"{sid}.seats[{s_idx}]: 'seat' and 'team' must be integers.")
                seat_bad = True
                continue
            if not isinstance(s_kind, str) or not isinstance(s_name, str) or not s_name.strip():
                errors.append(f"{sid}.seats[{s_idx}]: 'kind' and 'name' must be non-empty strings.")
                seat_bad = True
                continue
            castle = s_row.get("castle") or s_row.get("castle_name")
            lord_type = s_row.get("lord_type") if "lord_type" in s_row else s_row.get("lordType")
            if lord_type is not None and type(lord_type) is not int:
                errors.append(f"{sid}.seats[{s_idx}]: 'lord_type' must be an integer when set.")
                seat_bad = True
                continue
            seats.append(SeatSpec(
                seat=s_num,
                team=s_team,
                kind=s_kind.strip().lower(),
                name=s_name.strip(),
                castle_name=castle.strip() if isinstance(castle, str) and castle.strip() else None,
                lord_type=lord_type,
            ))
        if seat_bad:
            continue

        peace = row.get("peace_minutes", row.get("peaceMinutes", 0))
        ticks = row.get("ticks", 130000)
        seed = row.get("seed", DEFAULT_SEED)
        prebuilt = row.get("prebuilt", True)
        war_chest = row.get("war_chest", row.get("warChest", False))
        has_outposts_key = "has_preplaced_outposts" in row or "hasPreplacedOutposts" in row
        has_outposts = row.get("has_preplaced_outposts", row.get("hasPreplacedOutposts"))
        if type(peace) is not int or type(ticks) is not int or type(seed) is not int:
            errors.append(f"{sid}: 'peace_minutes', 'ticks', and 'seed' must be integers.")
            continue
        if not isinstance(prebuilt, bool) or not isinstance(war_chest, bool):
            errors.append(f"{sid}: 'prebuilt' and 'war_chest' must be booleans.")
            continue
        if has_outposts_key and not isinstance(has_outposts, bool):
            errors.append(f"{sid}: 'has_preplaced_outposts' must be a boolean when set.")
            continue

        specs.append(ScenarioSpec(
            id=sid,
            title=str(row.get("title") or sid),
            topology=str(row.get("topology") or "custom"),
            mode=str(row.get("mode") or _infer_mode(seats)),
            map_name=map_name.strip(),
            seats=tuple(seats),
            peace_minutes=peace,
            ticks=ticks,
            prebuilt=prebuilt,
            war_chest=war_chest,
            seed=seed,
            team_rules=str(row.get("team_rules", row.get("teamRules", "default=local"))),
            description=str(row.get("description") or ""),
            has_preplaced_outposts=has_outposts if has_outposts_key else None,
        ))

    if errors:
        raise ManifestValidationError(errors)
    return tuple(specs)


def _infer_mode(seats: Sequence[SeatSpec]) -> str:
    team_counts: dict[int, int] = {}
    for seat in seats:
        team_counts[seat.team] = team_counts.get(seat.team, 0) + 1
    return "v".join(str(team_counts[t]) for t in sorted(team_counts))


def filter_scenarios(
    scenarios: Sequence[ScenarioSpec],
    selected_filters: Optional[Sequence[str]],
) -> tuple[ScenarioSpec, ...]:
    """Filter scenarios by comma-separated or repeated scenario IDs."""
    dup_errors = _check_unique_scenario_ids(scenarios)
    if dup_errors:
        raise ManifestValidationError(dup_errors)

    if not selected_filters:
        return tuple(scenarios)

    requested: list[str] = []
    for raw in selected_filters:
        for token in str(raw).split(","):
            cleaned = token.strip()
            if cleaned:
                requested.append(cleaned)
    if not requested:
        return tuple(scenarios)

    by_id = {s.id.casefold(): s for s in scenarios}
    unknown = [name for name in requested if name.casefold() not in by_id]
    if unknown:
        valid = ", ".join(s.id for s in scenarios)
        raise ManifestValidationError([
            f"Unknown scenario filter(s): {', '.join(unknown)}. Valid scenarios: {valid}"
        ])

    seen: set[str] = set()
    chosen: list[ScenarioSpec] = []
    for name in requested:
        spec = by_id[name.casefold()]
        if spec.id.casefold() not in seen:
            seen.add(spec.id.casefold())
            chosen.append(spec)
    return tuple(chosen)


def _expand_path(path: Path | str) -> Path:
    text = os.fspath(path).strip()
    if not text:
        raise ValueError("Path argument must not be empty.")
    if os.name != "nt" and (text == "~" or text.startswith("~/")):
        home = os.environ.get("HOME", "").strip()
        if home:
            return _HOST_PATH(home if text == "~" else posixpath.join(home, text[2:]))
    return _HOST_PATH(text).expanduser()


def _resolve_data_dir(game: Path) -> Path:
    """Resolve the Crusader _Data directory for both Windows Steam installs and direct Linux Data dirs."""
    base = _expand_path(game).resolve()
    nested = base / (GAME_NAME + "_Data")
    if nested.is_dir():
        return nested
    if (
        game_data_dir(base) == base
        or (base / NATIVE_DLL_REL).is_file()
        or ((base / "Managed").is_dir() and (base / "StreamingAssets").is_dir())
    ):
        return base
    return nested


def _discover_map_index(game: Path, profile: Optional[Path]) -> dict[str, catalog.MapFile]:
    """Index installed .map files by stem (case-insensitive), preferring stock > user > workshop."""
    priority = {"stock": 0, "user": 1, "workshop": 2}
    found: dict[str, catalog.MapFile] = {}
    if os.name == "nt":
        entries = list(catalog.map_files(game=game, profile=profile))
    else:
        entries = []
        resolved_profile = _HOST_PATH(profile) if profile is not None else default_profile()
        for source, root in (
            ("stock", _resolve_data_dir(game) / "StreamingAssets/Maps"),
            ("user", resolved_profile / "Maps"),
            ("workshop", resolved_profile / "UserWorkshopMaps"),
        ):
            if root.is_dir():
                for map_path in sorted(root.rglob("*.map")):
                    if map_path.is_file():
                        entries.append(catalog.MapFile(source, map_path))
    resolved_data = _resolve_data_dir(game)
    nested_data = _HOST_PATH(game).resolve() / (GAME_NAME + "_Data")
    if os.name == "nt" and resolved_data != nested_data:
        direct_maps = resolved_data / "StreamingAssets/Maps"
        if direct_maps.is_dir():
            for map_path in sorted(direct_maps.rglob("*.map")):
                if map_path.is_file():
                    entries.append(catalog.MapFile("stock", map_path))
    for entry in entries:
        keys = (entry.path.stem.casefold(), entry.path.name.casefold())
        for key in keys:
            existing = found.get(key)
            if existing is None or priority.get(entry.source, 9) < priority.get(existing.source, 9):
                found[key] = entry
    return found


def _load_lord_files(folder: Path) -> catalog.LordFiles:
    if os.name == "nt":
        return catalog.lord_files(folder)
    files = sorted(p for p in _HOST_PATH(folder).iterdir() if p.is_file())
    profiles = [p for p in files if p.suffix.lower() == ".lordjson"]
    if len(profiles) != 1:
        raise ValueError("Expected one .lordjson in " + str(folder))
    return catalog.LordFiles(
        profiles[0],
        tuple(p for p in files if p.suffix.lower() == ".aivjson"),
        tuple(p for p in files if p.suffix.lower() == ".png"),
    )


def _discover_lord_index(lords_roots: Sequence[Path]) -> tuple[dict[str, catalog.LordFiles], list[str]]:
    """Index editable/installed .lordjson assets and surface malformed folders cleanly."""
    index: dict[str, catalog.LordFiles] = {}
    errors: list[str] = []
    for root in lords_roots:
        if not root or not root.is_dir():
            continue
        folders = sorted({p.parent for p in root.rglob("*.lordjson") if p.is_file()})
        for folder in folders:
            try:
                lord = _load_lord_files(folder)
                raw_root = _loads_strict_json(lord.profile.read_text(encoding="utf-8-sig"))
                if not isinstance(raw_root, dict) or not isinstance(raw_root.get("lord"), dict):
                    errors.append(f"Lord profile {lord.profile} must contain an object 'lord' payload.")
                    continue
            except (OSError, ValueError, KeyError, json.JSONDecodeError) as exc:
                errors.append(f"Invalid custom lord asset in {folder}: {exc}")
                continue
            for key in (lord.profile.stem.casefold(), folder.name.casefold()):
                index.setdefault(key, lord)
    return index, errors


def _resolve_classic_lord_id(seat: SeatSpec) -> Optional[int]:
    if seat.lord_type is not None:
        return seat.lord_type if 0 <= seat.lord_type <= 28 else None
    return CLASSIC_LORDS.get(seat.name.strip().casefold())


def validate_manifest(
    scenarios: Sequence[ScenarioSpec],
    *,
    game: Path,
    profile: Optional[Path] = None,
    lords_root: Optional[Path] = None,
    seed_override: Optional[int] = None,
    ticks_override: Optional[int] = None,
) -> tuple[ResolvedScenario, ...]:
    """Validate all scenario definitions and resolve real installed .map and .lordjson assets.

    Fails fast with ManifestValidationError collecting every missing or invalid asset.
    """
    errors: list[str] = []
    if not scenarios:
        raise ManifestValidationError(["At least one scenario must be configured."])

    game = _expand_path(game).resolve()
    data_dir = _resolve_data_dir(game)
    if not data_dir.is_dir():
        errors.append(f"Game data directory not found: {data_dir}. Pass --game with a valid DE installation.")

    primary_lords = _HOST_PATH(lords_root) if lords_root is not None else (ROOT / "CustomLords")
    lord_roots = [primary_lords]
    if profile is not None:
        profile_lords = _HOST_PATH(profile) / "CustomLords"
        if profile_lords.is_dir() and profile_lords.resolve() != primary_lords.resolve():
            lord_roots.append(profile_lords)

    map_index = _discover_map_index(game, profile) if data_dir.is_dir() else {}
    lord_index, lord_errors = _discover_lord_index(lord_roots)
    errors.extend(lord_errors)

    seen_ids: dict[str, str] = {}
    resolved_list: list[ResolvedScenario] = []

    for spec in scenarios:
        effective_seed = spec.seed if seed_override is None else seed_override
        effective_ticks = spec.ticks if ticks_override is None else ticks_override
        effective_spec = ScenarioSpec(
            id=spec.id,
            title=spec.title,
            topology=spec.topology,
            mode=spec.mode,
            map_name=spec.map_name,
            seats=spec.seats,
            peace_minutes=spec.peace_minutes,
            ticks=effective_ticks,
            prebuilt=spec.prebuilt,
            war_chest=spec.war_chest,
            seed=effective_seed,
            team_rules=spec.team_rules,
            description=spec.description,
            has_preplaced_outposts=spec.has_preplaced_outposts,
        )

        folded_id = effective_spec.id.casefold()
        if folded_id in seen_ids:
            errors.append(
                f"Duplicate Windows-equivalent scenario id: '{effective_spec.id}' conflicts with '{seen_ids[folded_id]}'."
            )
            continue
        seen_ids[folded_id] = effective_spec.id

        scenario_errors: list[str] = []
        try:
            validate_scenario_id(effective_spec.id)
        except ValueError as exc:
            scenario_errors.append(str(exc))

        if effective_spec.has_preplaced_outposts is not None and not isinstance(effective_spec.has_preplaced_outposts, bool):
            scenario_errors.append(
                f"{effective_spec.id}: has_preplaced_outposts must be a boolean or None, got {effective_spec.has_preplaced_outposts!r}."
            )

        if not 0 <= effective_spec.peace_minutes <= 60:
            scenario_errors.append(f"{effective_spec.id}: peace_minutes must be 0..60, got {effective_spec.peace_minutes}.")
        if not 1 <= effective_spec.ticks <= 2147483646:
            scenario_errors.append(f"{effective_spec.id}: ticks must be 1..2147483646, got {effective_spec.ticks}.")
        if not -2147483648 <= effective_spec.seed <= 2147483647:
            scenario_errors.append(f"{effective_spec.id}: seed must be signed 32-bit int, got {effective_spec.seed}.")

        ordered_seats = tuple(sorted(effective_spec.seats, key=lambda s: s.seat))
        if not 2 <= len(ordered_seats) <= 8:
            scenario_errors.append(f"{effective_spec.id}: expected 2..8 seats, got {len(ordered_seats)}.")
        else:
            expected_nums = list(range(1, len(ordered_seats) + 1))
            actual_nums = [s.seat for s in ordered_seats]
            if actual_nums != expected_nums:
                scenario_errors.append(
                    f"{effective_spec.id}: seat numbers must be contiguous {expected_nums}, got {actual_nums}."
                )

        for s in ordered_seats:
            if type(s.team) is not int or not 1 <= s.team <= 8:
                scenario_errors.append(
                    f"{effective_spec.id} seat {s.seat}: team must be in 1..8, got {s.team!r}."
                )
            if not isinstance(s.name, str) or not s.name.strip():
                scenario_errors.append(
                    f"{effective_spec.id} seat {s.seat}: seat name must be a non-empty string."
                )

        teams = {s.team for s in ordered_seats}
        if len(teams) < 2:
            scenario_errors.append(f"{effective_spec.id}: at least 2 opposing teams are required.")
        frontier_seats = [s for s in ordered_seats if s.kind == "frontier"]
        if not frontier_seats:
            scenario_errors.append(f"{effective_spec.id}: at least one 'frontier' seat is required.")
        elif len({s.team for s in frontier_seats}) > 1:
            scenario_errors.append(f"{effective_spec.id}: all Frontier seats in a scenario must share one team.")

        # Resolve and validate .map file
        map_entry = map_index.get(effective_spec.map_name.casefold())
        if map_entry is None:
            candidate_path = _HOST_PATH(effective_spec.map_name)
            if candidate_path.is_file() and candidate_path.suffix.lower() == ".map":
                map_entry = catalog.MapFile("explicit", candidate_path.resolve())
        map_header: Optional[MapHeaderInfo] = None
        if map_entry is None:
            scenario_errors.append(
                f"{effective_spec.id}: missing map '{effective_spec.map_name}.map' in installed game/profile maps."
            )
        else:
            try:
                map_header = parse_map_header(map_entry.path)
                if map_header.map_type != 1:
                    scenario_errors.append(
                        f"{effective_spec.id}: map '{map_entry.path.name}' is not a skirmish map (map_type={map_header.map_type})."
                    )
                if map_header.max_players < len(ordered_seats):
                    scenario_errors.append(
                        f"{effective_spec.id}: map '{map_entry.path.name}' supports {map_header.max_players} players, "
                        f"but scenario requires {len(ordered_seats)}."
                    )
            except ValueError as exc:
                scenario_errors.append(f"{effective_spec.id}: {exc}")

        # Resolve and validate every seat's lord assets
        resolved_seats: list[ResolvedSeat] = []
        next_custom_slot = 30
        used_custom_slots: set[int] = set()
        for s in ordered_seats:
            if s.kind == "frontier":
                if s.name not in FRONTIER_LORDS:
                    scenario_errors.append(
                        f"{effective_spec.id} seat {s.seat}: unknown Frontier lord '{s.name}'. "
                        f"Valid: {', '.join(FRONTIER_LORDS)}."
                    )
                    continue
                lord_files = lord_index.get(s.name.casefold())
                if lord_files is None:
                    scenario_errors.append(
                        f"{effective_spec.id} seat {s.seat}: missing .lordjson asset for Frontier lord '{s.name}' "
                        f"under {primary_lords}."
                    )
                    continue
                resolved_seats.append(ResolvedSeat(
                    seat=s.seat,
                    team=s.team,
                    kind="frontier",
                    name=s.name,
                    lord_type=-1,
                    profile_path=lord_files.profile.resolve(),
                    castle_path=lord_files.castles[0].resolve() if lord_files.castles else None,
                ))
            elif s.kind == "custom":
                lord_files = lord_index.get(s.name.casefold())
                if lord_files is None:
                    scenario_errors.append(
                        f"{effective_spec.id} seat {s.seat}: missing custom lord '{s.name}.lordjson' under {primary_lords}."
                    )
                    continue
                castle_path: Optional[Path] = None
                if s.castle_name:
                    castle_path = next(
                        (c for c in lord_files.castles if c.stem.casefold() == s.castle_name.casefold()),
                        None,
                    )
                    if castle_path is None:
                        available = ", ".join(c.stem for c in lord_files.castles) or "<none>"
                        scenario_errors.append(
                            f"{effective_spec.id} seat {s.seat}: missing castle '{s.castle_name}.aivjson' "
                            f"for '{s.name}' (found: {available})."
                        )
                        continue
                elif lord_files.castles:
                    castle_path = lord_files.castles[0]
                else:
                    scenario_errors.append(
                        f"{effective_spec.id} seat {s.seat}: custom lord '{s.name}' has no .aivjson castle file."
                    )
                    continue
                try:
                    validate_castle_file(castle_path)
                except ValueError as exc:
                    scenario_errors.append(f"{effective_spec.id} seat {s.seat}: {exc}")
                    continue
                if s.lord_type is not None:
                    assigned_slot = s.lord_type
                else:
                    while next_custom_slot in used_custom_slots:
                        next_custom_slot += 1
                    assigned_slot = next_custom_slot
                    next_custom_slot += 1
                if not 30 <= assigned_slot <= 37:
                    scenario_errors.append(
                        f"{effective_spec.id} seat {s.seat}: custom lord_type must be 30..37, got {assigned_slot}."
                    )
                    continue
                if assigned_slot in used_custom_slots:
                    scenario_errors.append(
                        f"{effective_spec.id} seat {s.seat}: duplicate custom lord_type {assigned_slot}."
                    )
                    continue
                used_custom_slots.add(assigned_slot)
                resolved_seats.append(ResolvedSeat(
                    seat=s.seat,
                    team=s.team,
                    kind="custom",
                    name=s.name,
                    lord_type=assigned_slot,
                    profile_path=lord_files.profile.resolve(),
                    castle_path=castle_path.resolve(),
                ))
            elif s.kind == "classic":
                classic_id = _resolve_classic_lord_id(s)
                if classic_id is None:
                    scenario_errors.append(
                        f"{effective_spec.id} seat {s.seat}: unknown classic lord '{s.name}' (lord_type={s.lord_type})."
                    )
                    continue
                managed_dll = data_dir / "Managed/Assembly-CSharp.dll"
                if data_dir.is_dir() and not managed_dll.is_file():
                    scenario_errors.append(
                        f"{effective_spec.id} seat {s.seat}: classic lord '{s.name}' requires {managed_dll}."
                    )
                    continue
                resolved_seats.append(ResolvedSeat(
                    seat=s.seat,
                    team=s.team,
                    kind="classic",
                    name=s.name,
                    lord_type=classic_id,
                ))
            else:
                scenario_errors.append(
                    f"{effective_spec.id} seat {s.seat}: unsupported seat kind '{s.kind}' (use frontier, custom, or classic)."
                )

        if scenario_errors:
            errors.extend(scenario_errors)
        else:
            assert map_entry is not None and map_header is not None
            resolved_list.append(ResolvedScenario(
                spec=effective_spec,
                map_path=map_entry.path.resolve(),
                map_source=map_entry.source,
                map_header=map_header,
                seats=tuple(resolved_seats),
            ))

    if errors:
        raise ManifestValidationError(errors)
    return tuple(resolved_list)


# ---------------------------------------------------------------------------
# D:-Only Drive Guardrails & Adaptive Slot Concurrency
# ---------------------------------------------------------------------------

def _is_within(child: Path, parent: Path) -> bool:
    try:
        child.relative_to(parent)
        return True
    except ValueError:
        return False


def _is_reparse_node(node: Path) -> bool:
    if not isinstance(node, Path):
        return False
    if node.is_symlink():
        return True
    if os.name == "nt":
        attrs = ctypes.windll.kernel32.GetFileAttributesW(str(node)) & 0xFFFFFFFF
        if attrs != 0xFFFFFFFF and (attrs & 0x0400):  # FILE_ATTRIBUTE_REPARSE_POINT
            return True
    return False


def _check_ancestors_not_reparse(target: Path, *, context_label: str) -> None:
    text = str(target)
    abs_target = _HOST_PATH(text) if (os.name == "nt" and text.startswith("\\\\?\\")) else _HOST_PATH(os.path.abspath(text))
    chain: list[Path] = []
    cur = abs_target
    while True:
        chain.append(cur)
        if cur.parent == cur:
            break
        cur = cur.parent
    for node in reversed(chain):
        if node.parent == node:
            continue
        if _is_reparse_node(node):
            raise DriveGuardrailError(f"Refusing to write {context_label} through symlink or reparse point: {node}")


def _resolve_protected_root(path: Path) -> Path:
    return headless.strip_extended_prefix(_HOST_PATH(path).resolve())


def resolve_contained_path(base_dir: Path, *parts: str, require_d: bool = True) -> Path:
    """Resolve a descendant path strictly contained within base_dir (and on D: when require_d)."""
    try:
        resolved_base = headless.on_d(_HOST_PATH(base_dir)) if require_d else _HOST_PATH(base_dir).resolve()
    except ValueError as exc:
        raise DriveGuardrailError(str(exc)) from exc
    for part in parts:
        if (
            not isinstance(part, str)
            or not part
            or part in (".", "..")
            or "/" in part
            or "\\" in part
            or ":" in part
            or "\x00" in part
        ):
            raise DriveGuardrailError(f"Unsafe output path component {part!r} under {resolved_base}.")
    candidate = resolved_base.joinpath(*parts)
    _check_ancestors_not_reparse(candidate, context_label="benchmark output")
    try:
        resolved_candidate = headless.on_d(candidate) if require_d else candidate.resolve()
    except ValueError as exc:
        raise DriveGuardrailError(str(exc)) from exc
    _check_ancestors_not_reparse(resolved_candidate, context_label="benchmark output")
    if resolved_candidate == resolved_base or not _is_within(resolved_candidate, resolved_base):
        raise DriveGuardrailError(
            f"Resolved output path {resolved_candidate} escapes validated root {resolved_base}."
        )
    return resolved_candidate


def validate_publish_replays_dir(
    publish_dir: Path,
    *,
    game: Optional[Path] = None,
    profile: Optional[Path] = None,
    local_low_root: Optional[Path] = None,
    extra_protected: Sequence[tuple[str, Path]] = (),
) -> Path:
    """Validate that a replay publish directory is non-reparse and outside protected game/LocalLow trees."""
    abs_path = Path(os.path.abspath(str(publish_dir)))
    _check_ancestors_not_reparse(abs_path, context_label="published replays")
    resolved = abs_path.resolve()
    if resolved.parent == resolved:
        raise DriveGuardrailError(f"Replay publish directory must not be a drive root: {resolved}.")

    protected: list[tuple[str, Path]] = []
    if game is not None:
        protected.append(("game installation", Path(game).resolve()))
    if profile is not None:
        protected.append(("player profile", Path(profile).resolve()))
    if local_low_root is not None:
        protected.append(("LocalLow", Path(local_low_root).resolve()))
    for label, path in extra_protected:
        protected.append((label, Path(path).resolve()))

    for label, root in protected:
        if resolved == root or _is_within(resolved, root) or _is_within(root, resolved):
            raise DriveGuardrailError(
                f"Replay publish directory {resolved} must not overlap {label} ({root})."
            )
    return resolved


def validate_work_dir(
    work_dir: Optional[Path],
    *,
    game: Optional[Path] = None,
    profile: Optional[Path] = None,
    local_low_root: Optional[Path] = None,
    extra_protected: Sequence[tuple[str, Path]] = (),
) -> Path:
    """Validate that the benchmark scratch/output folder lives strictly on D: and outside protected trees."""
    if work_dir is None:
        stamp = datetime.now(timezone.utc).strftime("%Y%m%d-%H%M%S")
        candidate = headless.scratch() / f"benchmark-suite-{stamp}-{uuid.uuid4().hex[:8]}"
    else:
        candidate = _HOST_PATH(work_dir)

    _check_ancestors_not_reparse(candidate, context_label="benchmark work directory")
    try:
        resolved = headless.on_d(candidate)
    except ValueError as exc:
        raise DriveGuardrailError(str(exc)) from exc
    _check_ancestors_not_reparse(resolved, context_label="benchmark work directory")

    if resolved.parent == resolved:
        if os.name == "nt":
            raise DriveGuardrailError(f"Benchmark work directory must be a subdirectory on D:, not drive root {resolved}.")
        raise DriveGuardrailError(f"Benchmark work directory must be a subdirectory inside headless root, not root {resolved}.")

    protected: list[tuple[str, Path]] = []
    if game is not None:
        protected.append(("game installation", _resolve_protected_root(game)))
    if profile is not None:
        protected.append(("player profile", _resolve_protected_root(profile)))
    if local_low_root is not None:
        protected.append(("LocalLow", _resolve_protected_root(local_low_root)))
    for label, path in extra_protected:
        protected.append((label, _resolve_protected_root(path)))

    for label, root in protected:
        same_target = False
        if isinstance(resolved, Path) and isinstance(root, Path) and resolved.exists() and root.exists():
            try:
                same_target = os.path.samefile(resolved, root)
            except OSError:
                same_target = False
        if same_target or resolved == root or _is_within(resolved, root) or _is_within(root, resolved):
            raise DriveGuardrailError(
                f"Benchmark work directory {resolved} must not overlap the {label} ({root})."
            )
    return resolved


def _assert_contained_path(path: Path, root: Path, *, label: str, require_d: bool = True) -> Path:
    """Verify an externally returned output path stays strictly inside root (and on D: when required)."""
    raw_path = _HOST_PATH(path)
    _check_ancestors_not_reparse(raw_path, context_label=label)
    try:
        resolved_path = headless.on_d(raw_path) if require_d else raw_path.resolve()
        resolved_root = headless.on_d(_HOST_PATH(root)) if require_d else _HOST_PATH(root).resolve()
    except ValueError as exc:
        raise DriveGuardrailError(f"Invalid {label} {path}: {exc}") from exc
    _check_ancestors_not_reparse(resolved_path, context_label=label)
    if resolved_path == resolved_root or not _is_within(resolved_path, resolved_root):
        raise DriveGuardrailError(
            f"Resolved {label} {resolved_path} escapes validated root {resolved_root}."
        )
    return resolved_path


def detect_posix_cpu_cores(cpuinfo_path: Path = PROC_CPUINFO) -> int:
    """Detect physical CPU core count from /proc/cpuinfo (falling back to os.cpu_count())."""
    try:
        text = Path(cpuinfo_path).read_text(encoding="ascii", errors="replace")
    except OSError:
        return max(1, os.cpu_count() or 1)

    physical_cores: set[tuple[str, str]] = set()
    processor_count = 0
    phys_id: Optional[str] = None
    core_id: Optional[str] = None
    saw_stanza = False

    def _flush() -> None:
        nonlocal phys_id, core_id, saw_stanza
        if not saw_stanza:
            return
        if core_id is not None:
            physical_cores.add((phys_id or "0", core_id))
        phys_id = None
        core_id = None
        saw_stanza = False

    for line in text.splitlines():
        if not line.strip():
            _flush()
            continue
        if ":" not in line:
            continue
        key, value = line.split(":", 1)
        key = key.strip().lower()
        val = value.strip()
        if key == "processor":
            if saw_stanza:
                _flush()
            processor_count += 1
            saw_stanza = True
        elif key == "physical id":
            phys_id = val
            saw_stanza = True
        elif key == "core id":
            core_id = val
            saw_stanza = True
    _flush()

    if physical_cores:
        return len(physical_cores)
    if processor_count > 0:
        return processor_count
    return max(1, os.cpu_count() or 1)


def posix_slot_cap(cpu_cores: int, *, has_multi_frontier: bool = False) -> int:
    """Enforce safe Linux/Wine concurrency caps (1v1 <= min(cores, 3); 2v2 <= 2 on 4C, 1 on 2C)."""
    if type(cpu_cores) is not int or cpu_cores < 1:
        raise ValueError(f"cpu_cores must be a positive integer, got {cpu_cores!r}.")
    if has_multi_frontier:
        return max(1, min(cpu_cores // 2, POSIX_MAX_SLOTS_2V2))
    return max(1, min(cpu_cores, POSIX_MAX_SLOTS_1V1))


def compute_slot_plan(
    requested_slots: Optional[int],
    available_ram_bytes: int,
    scenario_count: int,
    *,
    ram_floor_bytes: int = headless.RAM_FLOOR,
    max_slots: int = MAX_SLOTS,
    enforce_ram_floor: bool = True,
    cpu_cores: Optional[int] = None,
    has_multi_frontier: bool = False,
    posix_mode: Optional[bool] = None,
) -> SlotPlan:
    """Compute adaptive concurrency capped at 4 slots (or safe POSIX CPU caps) respecting 2.5 GiB RAM floor."""
    if requested_slots is not None:
        if type(requested_slots) is not int or not 1 <= requested_slots <= max_slots:
            raise ValueError(f"--slots must be an integer between 1 and {max_slots}, got {requested_slots!r}.")
    if available_ram_bytes < 0:
        raise ValueError(f"available_ram_bytes cannot be negative: {available_ram_bytes}.")
    if scenario_count < 0:
        raise ValueError(f"scenario_count cannot be negative: {scenario_count}.")

    is_posix = (os.name != "nt") if posix_mode is None else bool(posix_mode)
    resolved_cores: Optional[int] = None
    cpu_cap: Optional[int] = None
    if is_posix:
        resolved_cores = detect_posix_cpu_cores() if cpu_cores is None else cpu_cores
        cpu_cap = posix_slot_cap(resolved_cores, has_multi_frontier=has_multi_frontier)

    ram_cap = min(max_slots, available_ram_bytes // ram_floor_bytes) if ram_floor_bytes > 0 else max_slots
    if enforce_ram_floor and scenario_count > 0 and ram_cap < 1:
        avail_gib = available_ram_bytes / (1024 ** 3)
        floor_gib = ram_floor_bytes / (1024 ** 3)
        raise InsufficientMemoryError(
            f"Headless benchmark requires at least {floor_gib:.1f} GiB free physical RAM per slot; "
            f"only {avail_gib:.2f} GiB is currently available."
        )

    if scenario_count == 0:
        effective = 0
    elif ram_cap < 1:
        effective = 0
    else:
        target = max_slots if requested_slots is None else requested_slots
        slot_cap = min(max_slots, cpu_cap) if cpu_cap is not None else max_slots
        effective = max(1, min(target, ram_cap, slot_cap, scenario_count))

    return SlotPlan(
        requested=requested_slots,
        ram_cap=int(ram_cap),
        effective=int(effective),
        available_ram_bytes=int(available_ram_bytes),
        ram_floor_bytes=int(ram_floor_bytes),
        max_slots=max_slots,
        scenario_count=scenario_count,
        cpu_cores=resolved_cores,
        cpu_cap=cpu_cap,
    )


# ---------------------------------------------------------------------------
# Clean Pre/Post Host Audit (F:, LocalLow, HKCU, Residual Processes)
# ---------------------------------------------------------------------------

_DIR_METADATA_SENTINEL: tuple[int, int] = (-1, 0)


def _is_plain_directory(info: os.stat_result) -> bool:
    """Return True only for a real directory (not a symlink or Windows reparse point/junction)."""
    if not stat.S_ISDIR(info.st_mode) or stat.S_ISLNK(info.st_mode):
        return False
    reparse_flag = getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0x0400)
    if getattr(info, "st_file_attributes", 0) & reparse_flag:
        return False
    return True


def snapshot_directory(
    root: Optional[Path],
    *,
    ignore_dir_metadata: bool = False,
) -> dict[str, tuple[int, int]]:
    """Capture relative paths -> (st_size, st_mtime_ns) without opening any file.

    When ignore_dir_metadata is True, plain directories record a constant sentinel so
    created/deleted directories and dir<->file/reparse replacements are still caught,
    while transient NTFS metadata/mtime bumps on unchanged pre-existing directories do
    not trigger false audit failures.
    """
    if root is None:
        return {}
    root_path = _HOST_PATH(root)
    if not root_path.exists():
        return {}

    def _on_error(err: OSError) -> None:
        raise HostAuditError(f"Failed walking audited directory {root_path}: {err}") from err

    entries: dict[str, tuple[int, int]] = {}
    for directory, folders, files in os.walk(root_path, onerror=_on_error):
        dir_path = _HOST_PATH(directory)
        for name in folders + files:
            full = dir_path / name
            try:
                info = full.lstat()
            except OSError as exc:
                raise HostAuditError(f"Failed stat on audited path {full}: {exc}") from exc
            rel = full.relative_to(root_path).as_posix()
            if ignore_dir_metadata and _is_plain_directory(info):
                entries[rel] = _DIR_METADATA_SENTINEL
            else:
                entries[rel] = (info.st_size, info.st_mtime_ns)
    return entries


def snapshot_hkcu_tree(subkey: str = HKCU_FIREFLY_SUBKEY) -> dict[str, dict[str, tuple[int, str]]]:
    """Read-only snapshot of HKCU\\<subkey> subkeys and values via Windows winreg."""
    if os.name != "nt":
        return {}
    import winreg

    tree: dict[str, dict[str, tuple[int, str]]] = {}

    def _encode_value(val: Any) -> str:
        if isinstance(val, bytes):
            return val.hex()
        if isinstance(val, list):
            return json.dumps(val, ensure_ascii=True)
        return repr(val)

    def _walk(rel_path: str) -> None:
        full_key = f"{subkey}\\{rel_path}" if rel_path else subkey
        try:
            with winreg.OpenKey(winreg.HKEY_CURRENT_USER, full_key, 0, winreg.KEY_READ) as key:
                subkey_count, value_count, _ = winreg.QueryInfoKey(key)
                values: dict[str, tuple[int, str]] = {}
                for idx in range(value_count):
                    vname, vdata, vtype = winreg.EnumValue(key, idx)
                    values[str(vname)] = (int(vtype), _encode_value(vdata))
                tree[rel_path] = values
                child_names = [winreg.EnumKey(key, idx) for idx in range(subkey_count)]
        except FileNotFoundError:
            return
        except OSError as exc:
            raise HostAuditError(f"Failed reading HKCU\\{full_key}: {exc}") from exc

        for child in child_names:
            child_rel = f"{rel_path}\\{child}" if rel_path else child
            _walk(child_rel)

    _walk("")
    return tree


_WIN_DRIVE_EXE_RE = re.compile(r"^[A-Za-z]:[\\/][^\x00]*?\.exe(?=$|\s)", re.IGNORECASE)


def _proc_basename(token: str) -> str:
    cleaned = token.replace("\\", "/").rstrip("/")
    if not cleaned:
        return ""
    return cleaned.rsplit("/", 1)[-1]


def _first_cmdline_executable(raw_cmdline: str) -> str:
    """Extract the executable basename from a Wine single-string space-separated /proc cmdline."""
    text = raw_cmdline.lstrip()
    if not text:
        return ""
    if text.startswith('"'):
        end = text.find('"', 1)
        token = text[1:end] if end > 1 else text[1:]
        return _proc_basename(token)
    drive_match = _WIN_DRIVE_EXE_RE.match(text)
    if drive_match is not None:
        return _proc_basename(drive_match.group(0))
    return _proc_basename(text.split(None, 1)[0])


def snapshot_posix_watched_processes(
    proc_root: Path = PROC_ROOT,
    watched_names: frozenset[str] = WATCHED_PROCESS_NAMES,
    *,
    ignore_pids: frozenset[int] = frozenset(),
) -> tuple[tuple[int, str], ...]:
    """Scan Linux /proc for stray wine* or Crusader .exe processes without false-matching host shells."""
    proc_path = _HOST_PATH(proc_root)
    try:
        entries = list(os.scandir(proc_path))
    except OSError as exc:
        raise HostAuditError(f"Failed scanning POSIX process table {proc_path}: {exc}") from exc

    self_pid = os.getpid()
    skipped_pids = ignore_pids | {self_pid}
    truncated_watched = frozenset(name[:15] for name in watched_names)
    matches: list[tuple[int, str]] = []

    for entry in entries:
        if not entry.name.isdigit():
            continue
        pid = int(entry.name)
        if pid in skipped_pids:
            continue
        pid_dir = _HOST_PATH(entry.path)
        comm = ""
        try:
            comm = (pid_dir / "comm").read_text(encoding="utf-8", errors="replace").strip()
        except OSError:
            pass
        argv: list[str] = []
        try:
            raw_cmd = (pid_dir / "cmdline").read_bytes()
            if raw_cmd:
                argv = [part.decode("utf-8", errors="replace") for part in raw_cmd.split(b"\x00") if part]
        except OSError:
            pass

        if not comm and not argv:
            continue

        comm_cf = comm.casefold()
        if len(argv) == 1:
            argv0_base = _first_cmdline_executable(argv[0])
        elif argv:
            argv0_base = _proc_basename(argv[0])
        else:
            argv0_base = ""
        argv0_cf = argv0_base.casefold()
        is_wine = argv0_cf.startswith("wine") or comm_cf.startswith("wine")

        if is_wine:
            matched_exe: Optional[str] = None
            for arg in argv[1:]:
                base = _proc_basename(arg)
                if base.casefold() in watched_names:
                    matched_exe = base
                    break
            label = matched_exe or argv0_base or comm
            matches.append((pid, label))
        elif argv0_cf in watched_names:
            matches.append((pid, argv0_base))
        elif comm_cf in watched_names or comm_cf in truncated_watched:
            matches.append((pid, comm))

    return tuple(sorted(matches))


def snapshot_posix_temp_dir(root: Optional[Path]) -> dict[str, tuple[int, int]]:
    """Snapshot a POSIX temp directory cleanly (scoping shared /tmp to Wine/Crusader artifacts)."""
    if root is None:
        return {}
    root_path = _HOST_PATH(root)
    if not root_path.exists():
        return {}

    norm_root = str(root_path).replace("\\", "/").rstrip("/")
    is_shared_tmp = norm_root in ("/tmp", "/var/tmp")

    try:
        top_entries = list(os.scandir(root_path))
    except OSError as exc:
        raise HostAuditError(f"Failed scanning audited temp directory {root_path}: {exc}") from exc

    entries: dict[str, tuple[int, int]] = {}

    def _record_tree(base_entry: os.DirEntry[str], *, skip_root_dir: bool = False) -> None:
        entry_path = _HOST_PATH(base_entry.path)
        try:
            info = entry_path.lstat()
            is_dir = base_entry.is_dir(follow_symlinks=False)
        except OSError:
            return
        if not (skip_root_dir and is_dir):
            rel = entry_path.relative_to(root_path).as_posix()
            entries[rel] = (info.st_size, info.st_mtime_ns)
        if not is_dir:
            return
        for directory, folders, files in os.walk(entry_path, followlinks=False):
            dir_path = _HOST_PATH(directory)
            for child_name in folders + files:
                full = dir_path / child_name
                try:
                    cinfo = full.lstat()
                except OSError:
                    continue
                crel = full.relative_to(root_path).as_posix()
                entries[crel] = (cinfo.st_size, cinfo.st_mtime_ns)

    for entry in top_entries:
        lowered = entry.name.casefold()
        if is_shared_tmp:
            if not any(lowered.startswith(prefix) for prefix in _POSIX_TEMP_WATCH_PREFIXES):
                continue
        try:
            is_wine_container = lowered.startswith(".wine-") and entry.is_dir(follow_symlinks=False)
        except OSError:
            continue
        _record_tree(entry, skip_root_dir=is_wine_container)
    return entries


def snapshot_watched_processes(
    watched_names: frozenset[str] = WATCHED_PROCESS_NAMES,
) -> tuple[tuple[int, str], ...]:
    """List running processes matching watched_names using Win32 Toolhelp32 on Windows or /proc on POSIX."""
    if os.name != "nt":
        return snapshot_posix_watched_processes(watched_names=watched_names)

    from ctypes import wintypes as _wintypes

    TH32CS_SNAPPROCESS = 0x00000002
    INVALID_HANDLE_VALUE = ctypes.c_void_p(-1).value

    class PROCESSENTRY32W(ctypes.Structure):
        _fields_ = [
            ("dwSize", _wintypes.DWORD),
            ("cntUsage", _wintypes.DWORD),
            ("th32ProcessID", _wintypes.DWORD),
            ("th32DefaultHeapID", ctypes.c_void_p),
            ("th32ModuleID", _wintypes.DWORD),
            ("cntThreads", _wintypes.DWORD),
            ("th32ParentProcessID", _wintypes.DWORD),
            ("pcPriClassBase", _wintypes.LONG),
            ("dwFlags", _wintypes.DWORD),
            ("szExeFile", _wintypes.WCHAR * 260),
        ]

    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.CreateToolhelp32Snapshot.argtypes = [_wintypes.DWORD, _wintypes.DWORD]
    kernel.CreateToolhelp32Snapshot.restype = _wintypes.HANDLE
    kernel.Process32FirstW.argtypes = [_wintypes.HANDLE, ctypes.POINTER(PROCESSENTRY32W)]
    kernel.Process32FirstW.restype = _wintypes.BOOL
    kernel.Process32NextW.argtypes = [_wintypes.HANDLE, ctypes.POINTER(PROCESSENTRY32W)]
    kernel.Process32NextW.restype = _wintypes.BOOL
    kernel.CloseHandle.argtypes = [_wintypes.HANDLE]
    kernel.CloseHandle.restype = _wintypes.BOOL

    snap = kernel.CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0)
    if not snap or snap == INVALID_HANDLE_VALUE:
        raise HostAuditError(f"CreateToolhelp32Snapshot failed (WinError {ctypes.get_last_error()}).")

    matches: list[tuple[int, str]] = []
    try:
        entry = PROCESSENTRY32W()
        entry.dwSize = ctypes.sizeof(entry)
        ok = kernel.Process32FirstW(snap, ctypes.byref(entry))
        while ok:
            exe_name = entry.szExeFile
            if exe_name.casefold() in watched_names:
                matches.append((int(entry.th32ProcessID), exe_name))
            ok = kernel.Process32NextW(snap, ctypes.byref(entry))
    finally:
        kernel.CloseHandle(snap)

    return tuple(sorted(matches))


@dataclass(frozen=True)
class HostAuditSnapshot:
    captured_at: str
    install_files: Mapping[str, tuple[int, int]]
    local_low_files: Mapping[str, tuple[int, int]]
    captain_files: Mapping[str, tuple[int, int]]
    hkcu_tree: Mapping[str, Mapping[str, tuple[int, str]]]
    watched_processes: tuple[tuple[int, str], ...]
    temp_files: Mapping[str, tuple[int, int]] = field(default_factory=dict)


def _diff_file_maps(
    before: Mapping[str, tuple[int, int]],
    after: Mapping[str, tuple[int, int]],
    *,
    ignore_paths: frozenset[str] = frozenset(),
) -> dict[str, Any]:
    before_keys = {k for k in before if k not in ignore_paths}
    after_keys = {k for k in after if k not in ignore_paths}
    added = sorted(after_keys - before_keys)
    removed = sorted(before_keys - after_keys)
    modified = sorted(k for k in (before_keys & after_keys) if before[k] != after[k])
    total = len(added) + len(removed) + len(modified)
    return {
        "clean": total == 0,
        "changeCount": total,
        "added": added[:25],
        "removed": removed[:25],
        "modified": modified[:25],
    }


def _diff_hkcu(
    before: Mapping[str, Mapping[str, tuple[int, str]]],
    after: Mapping[str, Mapping[str, tuple[int, str]]],
) -> dict[str, Any]:
    added: list[str] = []
    removed: list[str] = []
    modified: list[str] = []
    for key_path in sorted(set(before.keys()) | set(after.keys())):
        b_vals = before.get(key_path)
        a_vals = after.get(key_path)
        if b_vals is None:
            added.append(key_path or "<root>")
            continue
        if a_vals is None:
            removed.append(key_path or "<root>")
            continue
        prefix = (key_path + "\\") if key_path else ""
        for vname in sorted(set(b_vals.keys()) | set(a_vals.keys())):
            if vname not in b_vals:
                added.append(prefix + vname)
            elif vname not in a_vals:
                removed.append(prefix + vname)
            elif b_vals[vname] != a_vals[vname]:
                modified.append(prefix + vname)
    total = len(added) + len(removed) + len(modified)
    return {
        "clean": total == 0,
        "changeCount": total,
        "added": added[:25],
        "removed": removed[:25],
        "modified": modified[:25],
    }


class HostAuditor:
    """Captures pre/post host state across install, LocalLow/profile, HKCU (Windows) or temp + /proc (linux-wine)."""

    def __init__(
        self,
        *,
        install_root: Optional[Path] = None,
        local_low_root: Optional[Path] = None,
        captain_root: Optional[Path] = None,
        temp_root: Optional[Path] = None,
        hkcu_subkey: str = HKCU_FIREFLY_SUBKEY,
        platform: Optional[str] = None,
        proc_root: Optional[Path] = None,
        dir_snapshot_fn: Callable[[Optional[Path]], dict[str, tuple[int, int]]] = snapshot_directory,
        temp_snapshot_fn: Optional[Callable[[Optional[Path]], dict[str, tuple[int, int]]]] = None,
        hkcu_snapshot_fn: Optional[Callable[[str], dict[str, dict[str, tuple[int, str]]]]] = None,
        process_snapshot_fn: Optional[Callable[[], tuple[tuple[int, str], ...]]] = None,
    ):
        self.is_linux_wine = (platform == "linux-wine") if platform is not None else (os.name != "nt")
        self.platform = "linux-wine" if self.is_linux_wine else platform
        self.proc_root = _HOST_PATH(proc_root) if proc_root is not None else PROC_ROOT

        self.install_root = _HOST_PATH(install_root) if install_root is not None else None
        if local_low_root is not None:
            self.local_low_root: Optional[Path] = _HOST_PATH(local_low_root)
        elif not self.is_linux_wine and os.environ.get("USERPROFILE"):
            self.local_low_root = _HOST_PATH(os.environ["USERPROFILE"]) / "AppData/LocalLow"
        else:
            self.local_low_root = None

        if captain_root is not None:
            self.captain_root: Optional[Path] = _HOST_PATH(captain_root)
        elif not self.is_linux_wine and os.environ.get("LOCALAPPDATA"):
            self.captain_root = _HOST_PATH(os.environ["LOCALAPPDATA"]) / "CrusaderCaptain"
        else:
            self.captain_root = None

        if temp_root is not None:
            self.temp_root: Optional[Path] = _HOST_PATH(temp_root)
        elif self.is_linux_wine:
            self.temp_root = _HOST_PATH(os.environ.get("TMPDIR") or tempfile.gettempdir())
        else:
            self.temp_root = None

        self.hkcu_subkey = hkcu_subkey
        self._dir_snapshot_fn = dir_snapshot_fn
        self._temp_snapshot_fn = temp_snapshot_fn or snapshot_posix_temp_dir
        if hkcu_snapshot_fn is not None:
            self._hkcu_snapshot_fn = hkcu_snapshot_fn
        elif self.is_linux_wine:
            self._hkcu_snapshot_fn = lambda _sub: {}
        else:
            self._hkcu_snapshot_fn = snapshot_hkcu_tree

        if process_snapshot_fn is not None:
            self._process_snapshot_fn = process_snapshot_fn
        elif self.is_linux_wine:
            self._process_snapshot_fn = lambda: snapshot_posix_watched_processes(proc_root=self.proc_root)
        else:
            self._process_snapshot_fn = snapshot_watched_processes

    def capture(self) -> HostAuditSnapshot:
        captain_files = (
            snapshot_directory(self.captain_root, ignore_dir_metadata=True)
            if self._dir_snapshot_fn is snapshot_directory
            else self._dir_snapshot_fn(self.captain_root)
        )
        return HostAuditSnapshot(
            captured_at=_utc_now_iso(),
            install_files=self._dir_snapshot_fn(self.install_root),
            local_low_files=self._dir_snapshot_fn(self.local_low_root),
            captain_files=captain_files,
            hkcu_tree={} if self.is_linux_wine else self._hkcu_snapshot_fn(self.hkcu_subkey),
            watched_processes=self._process_snapshot_fn(),
            temp_files=self._temp_snapshot_fn(self.temp_root) if self.temp_root is not None else {},
        )

    def compare(
        self,
        before: HostAuditSnapshot,
        after: HostAuditSnapshot,
        *,
        published_replay_paths: Sequence[Path] = (),
        allowed_captain_dirs: Sequence[Path] = (),
    ) -> dict[str, Any]:
        allowed_captain_rel: set[str] = set()
        if self.captain_root is not None and (published_replay_paths or allowed_captain_dirs):
            cap_resolved = self.captain_root.resolve()
            for allowed in (*published_replay_paths, *allowed_captain_dirs):
                try:
                    rel_path = Path(allowed).resolve().relative_to(cap_resolved)
                except ValueError:
                    continue
                # Allow the published replay file and any parent directories created under CrusaderCaptain.
                cur = rel_path
                while str(cur) not in ("", "."):
                    allowed_captain_rel.add(cur.as_posix())
                    cur = cur.parent

        install_diff = _diff_file_maps(before.install_files, after.install_files)
        local_low_diff = _diff_file_maps(before.local_low_files, after.local_low_files)
        captain_diff = _diff_file_maps(
            before.captain_files,
            after.captain_files,
            ignore_paths=frozenset(allowed_captain_rel),
        )

        before_procs = {(pid, name.casefold()) for pid, name in before.watched_processes}
        residual = [
            {"pid": pid, "name": name}
            for pid, name in after.watched_processes
            if (pid, name.casefold()) not in before_procs
        ]

        if self.is_linux_wine:
            hkcu_diff: dict[str, Any] = {
                "clean": True,
                "skipped": True,
                "reason": "Windows HKCU registry probe skipped on linux-wine host.",
                "changeCount": 0,
                "added": [],
                "removed": [],
                "modified": [],
            }
            temp_diff = _diff_file_maps(before.temp_files, after.temp_files)
            stray_after = [{"pid": pid, "name": name} for pid, name in after.watched_processes]
            procs_report: dict[str, Any] = {
                "clean": len(residual) == 0 and len(stray_after) == 0,
                "probe": "procfs",
                "preExistingCount": len(before.watched_processes),
                "residualCount": len(residual),
                "residual": residual,
                "strayCount": len(stray_after),
                "stray": stray_after,
            }
            passed = (
                install_diff["clean"]
                and local_low_diff["clean"]
                and captain_diff["clean"]
                and temp_diff["clean"]
                and hkcu_diff["clean"]
                and procs_report["clean"]
            )
            return {
                "platform": "linux-wine",
                "passed": passed,
                "capturedBefore": before.captured_at,
                "capturedAfter": after.captured_at,
                "targets": {
                    "gameInstall": str(self.install_root) if self.install_root else None,
                    "localLow": str(self.local_low_root) if self.local_low_root else None,
                    "crusaderCaptain": str(self.captain_root) if self.captain_root else None,
                    "tempDir": str(self.temp_root) if self.temp_root else None,
                    "hkcu": None,
                },
                "gameInstall": install_diff,
                "localLow": local_low_diff,
                "crusaderCaptain": captain_diff,
                "tempDir": temp_diff,
                "hkcu": hkcu_diff,
                "processes": procs_report,
            }

        hkcu_diff = _diff_hkcu(before.hkcu_tree, after.hkcu_tree)
        procs_report = {
            "clean": len(residual) == 0,
            "preExistingCount": len(before.watched_processes),
            "residualCount": len(residual),
            "residual": residual,
        }

        passed = (
            install_diff["clean"]
            and local_low_diff["clean"]
            and captain_diff["clean"]
            and hkcu_diff["clean"]
            and procs_report["clean"]
        )
        return {
            "passed": passed,
            "capturedBefore": before.captured_at,
            "capturedAfter": after.captured_at,
            "targets": {
                "gameInstall": str(self.install_root) if self.install_root else None,
                "localLow": str(self.local_low_root) if self.local_low_root else None,
                "crusaderCaptain": str(self.captain_root) if self.captain_root else None,
                "hkcu": f"HKCU\\{self.hkcu_subkey}",
            },
            "gameInstall": install_diff,
            "localLow": local_low_diff,
            "crusaderCaptain": captain_diff,
            "hkcu": hkcu_diff,
            "processes": procs_report,
        }


# ---------------------------------------------------------------------------
# Compilation & Worker Execution via Shared/headless.py
# ---------------------------------------------------------------------------

def benchmark_cs_sources() -> list[Path]:
    """Return the ordered C# sources required to build Tools/BenchmarkMatch.exe."""
    return [
        *api_sources(offline=True, online=True),
        *sorted((ROOT / "Mods/PlayerSkirmish").glob("*.cs")),
        *(ROOT / "Mods/CaptainDuel" / f"{name}.cs" for name in ("DuelWire", "DuelState", "TeamMatch", "LobbyFrames")),
        ROOT / "Tools/BenchmarkMatch.cs",
    ]


def compute_file_sha256(path: Path) -> str:
    """Return the lowercase 64-character SHA-256 hex digest of a file."""
    digest = hashlib.sha256()
    with Path(path).open("rb") as handle:
        for chunk in iter(lambda: handle.read(65536), b""):
            digest.update(chunk)
    return digest.hexdigest()


def normalize_sha256(hex_digest: Any, *, label: str = "--runner-sha256") -> str:
    """Validate and normalize a 64-character SHA-256 hex digest."""
    if not isinstance(hex_digest, str):
        raise PrebuiltRunnerError(f"{label} must be a 64-character hex string.")
    normalized = hex_digest.strip().lower()
    if not _SHA256_HEX_RE.fullmatch(normalized):
        raise PrebuiltRunnerError(
            f"Invalid {label} digest {hex_digest!r}; expected exactly 64 hexadecimal characters."
        )
    return normalized


def _read_verified_prebuilt_runner(
    runner_path: Path,
    expected_sha256: Optional[str] = None,
) -> tuple[Path, bytes, str]:
    expected = normalize_sha256(expected_sha256) if expected_sha256 is not None else None
    try:
        resolved = _expand_path(runner_path)
    except ValueError as exc:
        raise PrebuiltRunnerError(f"Invalid --prebuilt-runner path: {exc}") from exc
    if not resolved.is_file():
        raise FileNotFoundError(f"Prebuilt runner executable not found: {runner_path}")
    raw_bytes = resolved.read_bytes()
    actual = hashlib.sha256(raw_bytes).hexdigest()
    if expected is not None and not hmac.compare_digest(actual, expected):
        raise PrebuiltRunnerError(
            f"SHA-256 mismatch for prebuilt runner {resolved}: expected {expected}, got {actual}."
        )
    return resolved.resolve(), raw_bytes, actual


def verify_prebuilt_runner(
    runner_path: Path,
    expected_sha256: Optional[str] = None,
) -> tuple[Path, str]:
    """Verify a prebuilt BenchmarkMatch.exe exists and matches expected_sha256 (fail closed)."""
    resolved, _raw_bytes, actual = _read_verified_prebuilt_runner(runner_path, expected_sha256)
    return resolved, actual


def stage_prebuilt_runner(
    runner_path: Path,
    stage: Path,
    *,
    expected_sha256: Optional[str] = None,
    verified_payload: Optional[tuple[Path, bytes, str]] = None,
) -> tuple[Path, str]:
    """Stage SHA-256 verified prebuilt runner bytes into stage/BenchmarkMatch.exe without TOCTOU."""
    _src, raw_bytes, actual = (
        verified_payload
        if verified_payload is not None
        else _read_verified_prebuilt_runner(runner_path, expected_sha256)
    )
    exe = resolve_contained_path(stage, "BenchmarkMatch.exe", require_d=True)
    exe.parent.mkdir(parents=True, exist_ok=True)
    fd, tmp_name = tempfile.mkstemp(prefix="BenchmarkMatch.", suffix=".tmp", dir=str(exe.parent))
    tmp_path = _HOST_PATH(tmp_name)
    try:
        with os.fdopen(fd, "wb") as handle:
            handle.write(raw_bytes)
        os.replace(tmp_path, exe)
    finally:
        if tmp_path.exists():
            try:
                tmp_path.unlink()
            except OSError:
                pass
    return exe, actual


def verify_native_engine(game: Path) -> Path:
    """Validate that the game installation contains the supported DE 2.8.2 native DLL."""
    data = _resolve_data_dir(game)
    native = data / NATIVE_DLL_REL
    if not native.is_file():
        raise ManifestValidationError([f"Native simulation DLL not found: {native}."])
    digest = hashlib.sha256(native.read_bytes()).hexdigest()
    if digest != NATIVE_SHA256:
        raise ManifestValidationError([
            f"Unsupported CrusaderDE.dll hash ({digest[:16]}...); benchmark suite requires DE 2.8.2 ({NATIVE_SHA256[:16]}...)."
        ])
    return data


def compile_benchmark_runner(
    data: Path,
    stage: Path,
    *,
    slot: headless.Slot,
    lockstep: bool = False,
) -> Path:
    """Compile Tools/BenchmarkMatch.cs once into stage/BenchmarkMatch.exe via D: build cache."""
    fw = framework_dir()
    exe = resolve_contained_path(stage, "BenchmarkMatch.exe", require_d=True)
    refs = [fw / "System.Web.Extensions.dll"] + [data / "Managed" / (name + ".dll") for name in MANAGED]
    shim, main_flag = write_utf8_bootstrap(stage, "BenchmarkMatch")
    command = [
        str(fw / "csc.exe"),
        "/nologo",
        "/utf8output",
        "/unsafe",
        "/platform:x64",
        "/optimize+",
        main_flag,
        "/out:" + str(exe),
    ]
    if lockstep:
        command.append("/define:HEADLESS_LOCKSTEP")
    command.extend("/r:" + str(ref) for ref in refs)
    command.extend(str(src) for src in benchmark_cs_sources() + [shim])
    slot.compile(command)
    return exe


def build_scenario_request_payload(
    resolved: ResolvedScenario,
    *,
    report_path: Path,
    lockstep: bool,
    record_replay: bool,
    wine_paths: Optional[bool] = None,
) -> dict[str, Any]:
    """Serialize a resolved scenario into the JSON payload consumed by BenchmarkMatch.exe."""
    use_wine = (os.name != "nt") if wine_paths is None else bool(wine_paths)
    fmt_path: Callable[[Any], str] = headless.to_wine_path if use_wine else str

    seats_payload: list[dict[str, Any]] = []
    for seat in resolved.seats:
        entry: dict[str, Any] = {
            "seat": seat.seat,
            "team": seat.team,
            "kind": seat.kind,
            "name": seat.name,
            "lordType": seat.lord_type,
        }
        if seat.profile_path is not None:
            entry["profilePath"] = fmt_path(seat.profile_path)
        if seat.castle_path is not None:
            entry["castlePath"] = fmt_path(seat.castle_path)
        seats_payload.append(entry)

    return {
        "scenarioId": resolved.spec.id,
        "mapPath": fmt_path(resolved.map_path),
        "mapName": resolved.map_path.stem,
        "ticks": resolved.spec.ticks,
        "seed": resolved.spec.seed,
        "peaceMinutes": resolved.spec.peace_minutes,
        "prebuilt": resolved.spec.prebuilt,
        "warChest": resolved.spec.war_chest,
        "lockstep": lockstep,
        "recordReplay": record_replay,
        "reportPath": fmt_path(report_path),
        "seats": seats_payload,
    }


def _safe_filename_stem(value: str) -> str:
    cleaned = _SAFE_FILE_CHARS_RE.sub("_", value.strip()).strip("._-")
    return cleaned[:64] or "scenario"


def default_publish_replays_dir() -> Path:
    if os.name != "nt":
        return _HOST_PATH(headless.headless_root()) / "replays"
    local_app_data = os.environ.get("LOCALAPPDATA")
    base = _HOST_PATH(local_app_data) if local_app_data else (_HOST_PATH.home() / "AppData/Local")
    return base / "CrusaderCaptain/Replays"


def _ensure_non_reparse_directory(target: Path) -> Path:
    target = Path(os.path.abspath(str(target)))
    chain: list[Path] = []
    cur = target
    while True:
        chain.append(cur)
        if cur.parent == cur:
            break
        cur = cur.parent
    for node in reversed(chain):
        if node.parent == node:
            continue
        if _is_reparse_node(node):
            raise ValueError(f"Refusing to publish replays through symlink or reparse point: {node}")
        if not node.exists():
            try:
                node.mkdir()
            except FileExistsError:
                pass
        if _is_reparse_node(node):
            raise ValueError(f"Refusing to publish replays through symlink or reparse point: {node}")
        if not node.is_dir():
            raise ValueError(f"Replay publish path component is not a directory: {node}")
    return target


def write_replay_html(
    report_path: Path,
    dest_html: Path,
    *,
    template_path: Optional[Path] = None,
) -> Path:
    """Render a self-contained Replay Theater HTML file atomically from a JSON match report."""
    tpl_path = template_path or (ROOT / "Mods/PlayerSkirmish/replay.html")
    template = tpl_path.read_text(encoding="utf-8")
    if "__MATCH_DATA__" not in template:
        raise ValueError(f"Replay template {tpl_path} does not contain __MATCH_DATA__ slot.")
    raw_json = Path(report_path).read_text(encoding="utf-8-sig").strip()
    # Validate strict JSON and escape '<' so inline script tag cannot be closed early.
    _loads_strict_json(raw_json)
    html_text = template.replace("__MATCH_DATA__", raw_json.replace("<", "\\u003c"))
    _atomic_write_text(dest_html, html_text)
    return dest_html


def _exclusive_publish_file(pending: Path, dest: Path) -> None:
    """Atomically move pending to dest without overwriting an existing published replay."""
    if os.name == "nt":
        # On Windows, os.rename invokes MoveFileExW without MOVEFILE_REPLACE_EXISTING,
        # raising FileExistsError atomically if dest already exists.
        os.rename(pending, dest)
    else:
        os.link(pending, dest)
        pending.unlink()


def publish_replay_file(
    local_html: Path,
    scenario: ResolvedScenario,
    publish_dir: Path,
    *,
    stamp: Optional[str] = None,
    actual_seed: Optional[int] = None,
) -> Path:
    """Atomically publish a completed benchmark HTML replay to a unique non-colliding path."""
    verified_dir = _ensure_non_reparse_directory(publish_dir)
    ts = stamp or datetime.now(timezone.utc).strftime("%Y-%m-%d_%H-%M-%S")
    seed_val = scenario.spec.seed if actual_seed is None else actual_seed
    id_stem = _safe_filename_stem(scenario.spec.id)
    map_stem = _safe_filename_stem(scenario.map_path.stem)
    data = Path(local_html).read_bytes()

    fd, pending_name = tempfile.mkstemp(prefix=f"{ts}_benchmark_{id_stem}.", suffix=".pending", dir=str(verified_dir))
    pending = Path(pending_name)
    try:
        with os.fdopen(fd, "wb") as handle:
            handle.write(data)
        for _attempt in range(32):
            nonce = uuid.uuid4().hex[:8]
            name = f"{ts}_benchmark_{id_stem}_{map_stem}_{nonce}_seed-{seed_val}.html"
            dest = resolve_contained_path(verified_dir, name, require_d=False)
            try:
                _exclusive_publish_file(pending, dest)
                return dest
            except FileExistsError:
                continue
        raise FileExistsError(f"Could not allocate unique replay filename in {verified_dir} after 32 attempts.")
    finally:
        if pending.exists():
            try:
                pending.unlink()
            except OSError:
                pass


def run_scenario_worker(
    resolved: ResolvedScenario,
    *,
    work_root: Path,
    data_dir: Path,
    runner_exe: Path,
    lockstep: bool,
    record_replay: bool,
    timeout: int,
    wineprefix_template: Optional[Path] = None,
) -> tuple[int, Path, Path, float]:
    """Execute one scenario inside its own isolated Shared/headless.py Slot (with private WINEPREFIX on POSIX)."""
    scenarios_root = resolve_contained_path(work_root, "scenarios", require_d=True)
    scenarios_root.mkdir(parents=True, exist_ok=True)
    scenario_dir = resolve_contained_path(scenarios_root, resolved.spec.id, require_d=True)
    scenario_dir.mkdir(parents=True, exist_ok=True)

    is_posix = os.name != "nt"
    if is_posix:
        slot = headless.Slot(
            scenario_dir,
            replays=False,
            wineprefix_template=wineprefix_template,
            isolate_wineprefix=True,
        )
        slot.env["LC_ALL"] = "C.UTF-8"
        has_template_source = bool(
            (wineprefix_template is not None and str(wineprefix_template).strip())
            or slot.env.get("CRUSADER_WINEPREFIX_TEMPLATE", "").strip()
            or slot.env.get("WINEPREFIX", "").strip()
        )
        slot_prefix = resolve_contained_path(scenario_dir, "wineprefix", require_d=True)
        if not has_template_source and not slot_prefix.is_dir():
            headless.prepare_wine_prefix(slot_prefix, env=slot.env)
    else:
        slot = headless.Slot(scenario_dir, replays=False)

    slot.env["FRONTIER_TEAM_RULES"] = resolved.spec.team_rules
    slot.env["CRUSADER_SLOT_TIMINGS"] = "1"

    report_path = resolve_contained_path(scenario_dir, "report.json", require_d=True)
    request_path = resolve_contained_path(scenario_dir, "request.json", require_d=True)
    log_path = resolve_contained_path(scenario_dir, "runner.log", require_d=True)
    request_payload = build_scenario_request_payload(
        resolved,
        report_path=report_path,
        lockstep=lockstep,
        record_replay=record_replay,
        wine_paths=is_posix,
    )
    _atomic_write_json(request_path, request_payload)

    if is_posix:
        command = [
            str(runner_exe),
            headless.to_wine_path(data_dir),
            headless.to_wine_path(request_path),
        ]
    else:
        command = [str(runner_exe), str(data_dir), str(request_path)]

    start = time.monotonic()
    with log_path.open("wb") as log_handle:
        completed = slot.run(
            command,
            cwd=scenario_dir,
            timeout=timeout,
            stdout=log_handle,
            stderr=subprocess.STDOUT,
        )
    elapsed = round(time.monotonic() - start, 3)
    return int(completed.returncode), report_path, log_path, elapsed


# ---------------------------------------------------------------------------
# Scorecard Extraction, Aggregation, Comparison, & Markdown Reporting
# ---------------------------------------------------------------------------

def _normalize_outcome(raw_outcome: Any) -> str:
    text = str(raw_outcome or "").strip().lower()
    if text in ("victory", "won", "win") or "victorious" in text:
        return "victory"
    if text in ("defeat", "lost", "loss") or "defeated" in text or "eliminated" in text:
        return "defeat"
    if text in ("unresolved", "timeout", "draw") or "time limit" in text or "stopped" in text:
        return "unresolved"
    return "unresolved"


def _safe_int(value: Any, default: int = 0) -> int:
    if isinstance(value, bool) or value is None:
        return default
    if isinstance(value, int):
        return value
    if isinstance(value, float) and math.isfinite(value):
        return int(value)
    return default


def _optional_positive_int(value: Any) -> Optional[int]:
    if isinstance(value, bool) or value is None:
        return None
    if isinstance(value, (int, float)) and math.isfinite(value) and int(value) > 0:
        return int(value)
    return None


def _extract_legacy_wall_seal_tick(report: Mapping[str, Any]) -> Optional[int]:
    layers = report.get("castleLayerChanges")
    if isinstance(layers, list):
        sealed_ticks = [
            _safe_int(entry.get("tick"), 0)
            for entry in layers
            if isinstance(entry, dict)
            and entry.get("gap") is False
            and _safe_int(entry.get("tier"), 0) >= 1
            and _safe_int(entry.get("tick"), 0) > 0
        ]
        if sealed_ticks:
            return min(sealed_ticks)
    events = report.get("events")
    if isinstance(events, list):
        for entry in events:
            if not isinstance(entry, dict):
                continue
            msg = str(entry.get("message") or "")
            if "assigned perimeter complete" in msg.lower():
                t = _safe_int(entry.get("tick"), 0)
                if t > 0:
                    return t
    return None


def _extract_legacy_stone_iron(report: Mapping[str, Any]) -> tuple[int, int]:
    stone = report.get("stoneProduced")
    iron = report.get("ironProduced")
    eco = report.get("economy")
    if (stone is None or iron is None) and isinstance(eco, dict):
        samples = eco.get("samples")
        if isinstance(samples, list) and samples:
            last = samples[-1]
            if isinstance(last, dict) and isinstance(last.get("counters"), dict):
                counters = last["counters"]
                if stone is None:
                    stone = counters.get("stoneProduced")
                if iron is None:
                    iron = counters.get("ironProduced")
    return _safe_int(stone, 0), _safe_int(iron, 0)


def extract_scenario_metrics(
    report: Mapping[str, Any],
    *,
    wall_clock_seconds: float,
) -> dict[str, Any]:
    """Extract normalized scorecard metrics from BenchmarkMatch.exe or legacy Captain.Finish JSON."""
    bench = report.get("benchmark")
    if isinstance(bench, dict):
        return {
            "outcome": _normalize_outcome(bench.get("outcome") or report.get("outcome")),
            "outcomeDetail": str(bench.get("outcomeDetail") or report.get("outcome") or ""),
            "survivalTick": _safe_int(bench.get("survivalTick"), _safe_int(report.get("tick"), 0)),
            "peakArmy": _safe_int(bench.get("peakArmy"), _safe_int(report.get("peakArmy"), 0)),
            "totalRecruits": _safe_int(bench.get("totalRecruits"), _safe_int(report.get("captainRecruited"), 0)),
            "rivalRecruits": _safe_int(bench.get("rivalRecruits"), _safe_int(report.get("wardenRecruited"), 0)),
            "stoneMined": _safe_int(bench.get("stoneMined"), 0),
            "ironMined": _safe_int(bench.get("ironMined"), 0),
            "wallSealTick": _optional_positive_int(bench.get("wallSealTick")),
            "buildingsLost": _safe_int(bench.get("buildingsLost"), _safe_int(report.get("captainBuildingsLost"), 0)),
            "rivalBuildingsLost": _safe_int(bench.get("rivalBuildingsLost"), _safe_int(report.get("wardenBuildingsLost"), 0)),
            "wallClockSeconds": round(float(wall_clock_seconds), 3),
            "sharedWallAdopted": bool(bench.get("sharedWallAdopted", False)),
            "teamReliefEvents": _safe_int(bench.get("teamReliefEvents"), 0),
            "allyGiftEvents": _safe_int(bench.get("allyGiftEvents"), 0),
            "seats": bench.get("seats") if isinstance(bench.get("seats"), list) else [],
        }

    # Backward-compatible extraction for standard Captain.Finish / play.py reports.
    stone, iron = _extract_legacy_stone_iron(report)
    scores = report.get("scores") if isinstance(report.get("scores"), list) else []
    recruits = report.get("captainRecruited")
    buildings_lost = report.get("captainBuildingsLost")
    rival_recruits = report.get("wardenRecruited")
    rival_lost = report.get("wardenBuildingsLost")
    if scores:
        seat1 = next((s for s in scores if isinstance(s, dict) and s.get("seat") == 1), None)
        others = [s for s in scores if isinstance(s, dict) and s.get("seat") != 1]
        if seat1 is not None:
            if recruits is None:
                recruits = seat1.get("recruits")
            if buildings_lost is None:
                buildings_lost = seat1.get("buildingsLost")
        if others:
            if rival_recruits is None:
                rival_recruits = sum(_safe_int(s.get("recruits"), 0) for s in others)
            if rival_lost is None:
                rival_lost = sum(_safe_int(s.get("buildingsLost"), 0) for s in others)

    return {
        "outcome": _normalize_outcome(report.get("outcome")),
        "outcomeDetail": str(report.get("outcome") or ""),
        "survivalTick": _safe_int(report.get("tick"), 0),
        "peakArmy": _safe_int(report.get("peakArmy"), 0),
        "totalRecruits": _safe_int(recruits, 0),
        "rivalRecruits": _safe_int(rival_recruits, 0),
        "stoneMined": stone,
        "ironMined": iron,
        "wallSealTick": _extract_legacy_wall_seal_tick(report),
        "buildingsLost": _safe_int(buildings_lost, 0),
        "rivalBuildingsLost": _safe_int(rival_lost, 0),
        "wallClockSeconds": round(float(wall_clock_seconds), 3),
        "sharedWallAdopted": False,
        "teamReliefEvents": 0,
        "allyGiftEvents": 0,
        "seats": [],
    }


def _scenario_is_1v1(row: Mapping[str, Any]) -> bool:
    mode = row.get("mode")
    return isinstance(mode, str) and mode.strip().casefold() == "1v1"


def _scenario_has_preplaced_outposts(row: Mapping[str, Any]) -> bool:
    explicit = row.get("hasPreplacedOutposts")
    if isinstance(explicit, bool):
        return explicit
    raw_map = row.get("map")
    return isinstance(raw_map, str) and _normalize_map_key(raw_map) in MAPS_WITH_PREPLACED_OUTPOSTS


def _avg_peak_army_for(rows: Sequence[Mapping[str, Any]]) -> Optional[float]:
    completed_rows = [
        r for r in rows
        if isinstance(r, Mapping)
        and r.get("status") == "completed"
        and isinstance(r.get("metrics"), Mapping)
    ]
    if not completed_rows:
        return None
    total = sum(_safe_int(r["metrics"].get("peakArmy"), 0) for r in completed_rows)
    return round(total / len(completed_rows), 1)


def _resolve_aggregate_1v1_peak_army(suite: Mapping[str, Any]) -> Optional[float]:
    agg = suite.get("aggregate")
    if isinstance(agg, Mapping) and "avg1v1PeakArmy" in agg:
        val = agg["avg1v1PeakArmy"]
        if not isinstance(val, bool) and isinstance(val, (int, float)) and math.isfinite(val):
            return float(val)
        return None
    raw_scenarios = suite.get("scenarios")
    if not isinstance(raw_scenarios, list):
        return None
    return _avg_peak_army_for([
        r for r in raw_scenarios
        if isinstance(r, Mapping) and _scenario_is_1v1(r)
    ])


def _resolve_aggregate_non_outpost_peak_army(suite: Mapping[str, Any]) -> Optional[float]:
    agg = suite.get("aggregate")
    if isinstance(agg, Mapping) and "avgNonOutpostPeakArmy" in agg:
        val = agg["avgNonOutpostPeakArmy"]
        if not isinstance(val, bool) and isinstance(val, (int, float)) and math.isfinite(val):
            return float(val)
        return None
    raw_scenarios = suite.get("scenarios")
    if not isinstance(raw_scenarios, list):
        return None
    return _avg_peak_army_for([
        r for r in raw_scenarios
        if isinstance(r, Mapping) and not _scenario_has_preplaced_outposts(r)
    ])


def aggregate_suite_summary(
    *,
    scenario_results: Sequence[Mapping[str, Any]],
    slot_plan: SlotPlan,
    work_dir: Path,
    game: Path,
    lockstep: bool,
    dry_run: bool,
    publish_replays: bool,
    suite_wall_clock_seconds: float,
    host_audit: Mapping[str, Any],
    comparison: Optional[Mapping[str, Any]] = None,
    run_dir: Optional[Path] = None,
    setup_error: Optional[str] = None,
    prebuilt_runner_sha256: Optional[str] = None,
) -> dict[str, Any]:
    """Assemble the unified machine-readable suite-summary.json structure."""
    normalized_scenarios: list[dict[str, Any]] = []
    for row in scenario_results:
        copied = dict(row)
        if not isinstance(copied.get("hasPreplacedOutposts"), bool):
            copied["hasPreplacedOutposts"] = _scenario_has_preplaced_outposts(row)
        normalized_scenarios.append(copied)

    completed = [r for r in normalized_scenarios if r.get("status") == "completed"]
    failed = [r for r in normalized_scenarios if r.get("status") == "failed"]
    dry_items = [r for r in normalized_scenarios if r.get("status") == "dry_run"]

    victories = sum(1 for r in completed if r.get("metrics", {}).get("outcome") == "victory")
    defeats = sum(1 for r in completed if r.get("metrics", {}).get("outcome") == "defeat")
    unresolved = sum(1 for r in completed if r.get("metrics", {}).get("outcome") == "unresolved")
    win_rate = round(victories / len(completed), 4) if completed else 0.0

    def _sum_metric(key: str) -> int:
        return sum(_safe_int(r.get("metrics", {}).get(key), 0) for r in completed)

    def _avg_metric(key: str) -> float:
        if not completed:
            return 0.0
        return round(_sum_metric(key) / len(completed), 1)

    completed_1v1 = [r for r in completed if _scenario_is_1v1(r)]
    completed_non_outpost = [r for r in completed if not _scenario_has_preplaced_outposts(r)]

    sealed_ticks = [
        r["metrics"]["wallSealTick"]
        for r in completed
        if isinstance(r.get("metrics", {}).get("wallSealTick"), int)
    ]

    aggregate = {
        "totalScenarios": len(normalized_scenarios),
        "completedScenarios": len(completed),
        "failedScenarios": len(failed),
        "dryRunScenarios": len(dry_items),
        "victories": victories,
        "defeats": defeats,
        "unresolved": unresolved,
        "winRate": win_rate,
        "avgSurvivalTick": _avg_metric("survivalTick"),
        "avgPeakArmy": _avg_metric("peakArmy"),
        "avg1v1PeakArmy": _avg_peak_army_for(completed_1v1),
        "avgNonOutpostPeakArmy": _avg_peak_army_for(completed_non_outpost),
        "totalRecruits": _sum_metric("totalRecruits"),
        "totalStoneMined": _sum_metric("stoneMined"),
        "totalIronMined": _sum_metric("ironMined"),
        "totalBuildingsLost": _sum_metric("buildingsLost"),
        "wallSealedScenarios": len(sealed_ticks),
        "avgWallSealTick": round(sum(sealed_ticks) / len(sealed_ticks), 1) if sealed_ticks else None,
        "suiteWallClockSeconds": round(float(suite_wall_clock_seconds), 3),
        "sumScenarioWallClockSeconds": round(
            sum(float(r.get("metrics", {}).get("wallClockSeconds", r.get("wallClockSeconds", 0.0)))
                for r in normalized_scenarios),
            3,
        ),
    }

    passed = (
        setup_error is None
        and len(failed) == 0
        and bool(host_audit.get("passed", False))
        and (dry_run or len(completed) == len(normalized_scenarios))
    )

    summary: dict[str, Any] = {
        "schemaVersion": SUITE_SCHEMA_VERSION,
        "generatedAt": _utc_now_iso(),
        "passed": passed,
        "dryRun": dry_run,
        "lockstep": lockstep,
        "publishReplays": publish_replays,
        "workDir": str(work_dir),
        "gameDir": str(game),
        "slots": slot_plan.to_dict(),
        "aggregate": aggregate,
        "hostAudit": dict(host_audit),
        "scenarios": normalized_scenarios,
    }
    if run_dir is not None:
        summary["runDir"] = str(run_dir)
    if prebuilt_runner_sha256 is not None:
        summary["prebuiltRunnerSha256"] = prebuilt_runner_sha256
    if setup_error is not None:
        summary["setupError"] = setup_error
    if comparison is not None:
        summary["comparison"] = dict(comparison)
    return summary


def load_baseline_summary(path: Path) -> dict[str, Any]:
    """Load and validate a prior suite-summary.json file for --compare A/B diffing."""
    baseline_path = Path(path)
    try:
        raw_text = baseline_path.read_text(encoding="utf-8-sig")
    except OSError as exc:
        raise ValueError(f"Could not read baseline summary {baseline_path}: {exc}") from exc

    data = _loads_strict_json(raw_text)
    if not isinstance(data, dict) or not isinstance(data.get("scenarios"), list):
        raise ValueError(f"Baseline summary {baseline_path} must be a JSON object containing a 'scenarios' list.")
    return data


def _num_delta(current: Any, baseline: Any) -> Optional[float | int]:
    if isinstance(current, bool) or isinstance(baseline, bool):
        return None
    if current is None or baseline is None:
        return None
    if isinstance(current, int) and isinstance(baseline, int):
        return current - baseline
    if isinstance(current, (int, float)) and isinstance(baseline, (int, float)):
        if math.isfinite(current) and math.isfinite(baseline):
            return round(float(current) - float(baseline), 3)
    return None


def _normalize_resolved_seats(
    raw_seats: Any,
    *,
    side: str,
) -> tuple[Optional[list[dict[str, Any]]], list[str]]:
    """Validate and normalize resolved per-seat worker inputs (including lordType & castle)."""
    issues: list[str] = []
    if not isinstance(raw_seats, list) or len(raw_seats) < 2:
        return None, [f"{side} missing resolved seats list"]

    normalized: list[dict[str, Any]] = []
    for idx, entry in enumerate(raw_seats):
        if not isinstance(entry, dict):
            issues.append(f"{side} seat[{idx}] is not an object")
            continue
        seat = entry.get("seat")
        team = entry.get("team")
        kind = entry.get("kind")
        name = entry.get("name")
        if type(seat) is not int or type(team) is not int or not isinstance(kind, str) or not isinstance(name, str) or not name.strip():
            issues.append(f"{side} seat[{idx}] missing seat/team/kind/name")
            continue
        kind_norm = kind.strip().casefold()
        name_norm = name.strip().casefold()

        raw_lord_type = entry.get("lordType")
        lord_type: Optional[int] = raw_lord_type if type(raw_lord_type) is int else None
        raw_castle = entry.get("castle")
        castle: Optional[str] = (
            raw_castle.strip().casefold()
            if isinstance(raw_castle, str) and raw_castle.strip()
            else None
        )
        raw_profile = entry.get("profile")
        profile: Optional[str] = (
            raw_profile.strip().casefold()
            if isinstance(raw_profile, str) and raw_profile.strip()
            else None
        )
        castle_hash = entry.get("castleSha256") if isinstance(entry.get("castleSha256"), str) else None
        profile_hash = entry.get("profileSha256") if isinstance(entry.get("profileSha256"), str) else None

        if kind_norm == "classic":
            if lord_type is None or not 0 <= lord_type <= 28:
                issues.append(f"{side} classic seat {seat} missing resolved lordType")
                continue
        elif kind_norm == "custom":
            if lord_type is None or not 30 <= lord_type <= 37:
                issues.append(f"{side} custom seat {seat} missing resolved lordType")
                continue
            if castle is None:
                issues.append(f"{side} custom seat {seat} missing resolved castle")
                continue
        elif kind_norm == "frontier":
            if lord_type is None:
                lord_type = -1
            castle = None
            castle_hash = None
            profile = None
            profile_hash = None

        normalized.append({
            "seat": seat,
            "team": team,
            "kind": kind_norm,
            "name": name_norm,
            "lordType": lord_type,
            "castle": castle,
            "castleSha256": castle_hash,
            "profile": profile,
            "profileSha256": profile_hash,
        })

    if issues:
        return None, issues
    normalized.sort(key=lambda item: item["seat"])
    return normalized, []


def _extract_verified_setup(
    row: Mapping[str, Any],
    suite: Mapping[str, Any],
    *,
    side: str,
) -> tuple[dict[str, Any], list[str]]:
    """Extract and validate required resolved setup inputs and actual seed provenance."""
    issues: list[str] = []
    sig: dict[str, Any] = {}

    raw_map = row.get("map")
    if isinstance(raw_map, str) and raw_map.strip():
        sig["map"] = raw_map.strip().casefold()
    else:
        issues.append(f"{side} missing map")

    if isinstance(row.get("mapSha256"), str) and row["mapSha256"].strip():
        sig["mapSha256"] = row["mapSha256"].strip().casefold()

    raw_mode = row.get("mode")
    if isinstance(raw_mode, str) and raw_mode.strip():
        sig["mode"] = raw_mode.strip().casefold()
    else:
        issues.append(f"{side} missing mode")

    raw_seed = row.get("seed")
    if type(raw_seed) is int:
        sig["seed"] = raw_seed
    else:
        issues.append(f"{side} missing seed")

    schema_ver = suite.get("schemaVersion")
    seed_verified = row.get("seedVerified")
    if seed_verified is not True:
        if seed_verified is False:
            issues.append(f"{side} actual seed is unverified (seedVerified=False)")
        elif type(schema_ver) is not int or schema_ver < 2:
            issues.append(f"{side} legacy schemaVersion={schema_ver!r} lacks verified actual seed provenance")
        else:
            issues.append(f"{side} missing seedVerified provenance")

    for int_field in ("peaceMinutes", "ticksLimit"):
        val = row.get(int_field)
        if type(val) is int:
            sig[int_field] = val
        else:
            issues.append(f"{side} missing {int_field}")

    for bool_field in ("prebuilt", "warChest"):
        val = row.get(bool_field)
        if isinstance(val, bool):
            sig[bool_field] = val
        else:
            issues.append(f"{side} missing {bool_field}")

    lockstep_val = row.get("lockstep") if "lockstep" in row else suite.get("lockstep")
    if isinstance(lockstep_val, bool):
        sig["lockstep"] = lockstep_val
    else:
        issues.append(f"{side} missing lockstep")

    raw_rules = row.get("teamRules")
    if isinstance(raw_rules, str):
        sig["teamRules"] = raw_rules.replace("\r\n", "\n").strip()
    else:
        issues.append(f"{side} missing teamRules")

    seats_norm, seat_issues = _normalize_resolved_seats(row.get("seats"), side=side)
    if seat_issues:
        issues.extend(seat_issues)
    else:
        sig["seats"] = seats_norm

    return sig, issues


def _compare_seat_lists(
    base_seats: Sequence[Mapping[str, Any]],
    cur_seats: Sequence[Mapping[str, Any]],
) -> list[str]:
    mismatches: list[str] = []
    if len(base_seats) != len(cur_seats):
        return [f"seat count ({len(base_seats)} -> {len(cur_seats)})"]
    for b_seat, c_seat in zip(base_seats, cur_seats):
        seat_num = c_seat["seat"]
        for key in ("seat", "team", "kind", "name", "lordType", "castle"):
            if b_seat.get(key) != c_seat.get(key):
                mismatches.append(f"seat {seat_num} {key} ({b_seat.get(key)!r} -> {c_seat.get(key)!r})")
        for opt_key in ("profile", "castleSha256", "profileSha256"):
            b_val = b_seat.get(opt_key)
            c_val = c_seat.get(opt_key)
            if b_val is not None and c_val is not None and b_val != c_val:
                mismatches.append(f"seat {seat_num} {opt_key} ({b_val!r} -> {c_val!r})")
    return mismatches


def _compare_scenario_inputs(
    cur_row: Mapping[str, Any],
    current: Mapping[str, Any],
    base_row: Mapping[str, Any],
    baseline: Mapping[str, Any],
) -> list[str]:
    """Return mismatch descriptions whenever required setup/seed provenance is missing or differs."""
    cur_sig, cur_issues = _extract_verified_setup(cur_row, current, side="current")
    base_sig, base_issues = _extract_verified_setup(base_row, baseline, side="baseline")
    mismatches: list[str] = [*base_issues, *cur_issues]

    for field in ("map", "mode", "seed", "peaceMinutes", "ticksLimit", "prebuilt", "warChest", "lockstep", "teamRules"):
        if field in cur_sig and field in base_sig and cur_sig[field] != base_sig[field]:
            mismatches.append(f"{field} ({base_sig[field]!r} -> {cur_sig[field]!r})")
    if "mapSha256" in cur_sig and "mapSha256" in base_sig and cur_sig["mapSha256"] != base_sig["mapSha256"]:
        mismatches.append(f"mapSha256 ({base_sig['mapSha256']!r} -> {cur_sig['mapSha256']!r})")
    if "seats" in cur_sig and "seats" in base_sig:
        mismatches.extend(_compare_seat_lists(base_sig["seats"], cur_sig["seats"]))
    return mismatches


def compare_suite_summaries(
    current: Mapping[str, Any],
    baseline: Mapping[str, Any],
    *,
    baseline_label: str = "baseline",
) -> dict[str, Any]:
    """Compute per-scenario and aggregate A/B metric deltas between current and baseline suites."""
    if not isinstance(baseline.get("scenarios"), list):
        raise ValueError("Baseline summary is missing a valid 'scenarios' list.")

    base_by_id = {
        str(row["id"]): row
        for row in baseline["scenarios"]
        if isinstance(row, dict) and isinstance(row.get("id"), str)
    }
    cur_by_id = {
        str(row["id"]): row
        for row in current.get("scenarios", [])
        if isinstance(row, dict) and isinstance(row.get("id"), str)
    }

    scenario_diffs: list[dict[str, Any]] = []
    improved_count = 0
    regressed_count = 0
    unchanged_count = 0
    mixed_count = 0
    non_comparable_count = 0

    for sid, cur_row in cur_by_id.items():
        base_row = base_by_id.get(sid)
        if base_row is None:
            scenario_diffs.append({
                "id": sid,
                "status": "added",
                "comparable": False,
                "verdict": "new",
                "notes": ["Not present in baseline."],
            })
            continue

        cur_ok = cur_row.get("status") == "completed" and isinstance(cur_row.get("metrics"), dict)
        base_ok = base_row.get("status") == "completed" and isinstance(base_row.get("metrics"), dict)
        if not (cur_ok and base_ok):
            verdict = "incomplete"
            notes = []
            if not cur_ok:
                notes.append(f"current status={cur_row.get('status')}")
            if not base_ok:
                notes.append(f"baseline status={base_row.get('status')}")
            scenario_diffs.append({
                "id": sid,
                "status": "matched",
                "comparable": False,
                "verdict": verdict,
                "notes": notes,
            })
            continue

        input_mismatches = _compare_scenario_inputs(cur_row, current, base_row, baseline)
        if input_mismatches:
            non_comparable_count += 1
            scenario_diffs.append({
                "id": sid,
                "status": "matched",
                "comparable": False,
                "verdict": "non_comparable",
                "inputMismatches": input_mismatches,
                "notes": [f"Match inputs differ: {'; '.join(input_mismatches)}"],
            })
            continue

        cm = cur_row["metrics"]
        bm = base_row["metrics"]
        c_out = _normalize_outcome(cm.get("outcome"))
        b_out = _normalize_outcome(bm.get("outcome"))

        deltas = {
            "survivalTick": _num_delta(cm.get("survivalTick"), bm.get("survivalTick")),
            "peakArmy": _num_delta(cm.get("peakArmy"), bm.get("peakArmy")),
            "totalRecruits": _num_delta(cm.get("totalRecruits"), bm.get("totalRecruits")),
            "stoneMined": _num_delta(cm.get("stoneMined"), bm.get("stoneMined")),
            "ironMined": _num_delta(cm.get("ironMined"), bm.get("ironMined")),
            "wallSealTick": _num_delta(cm.get("wallSealTick"), bm.get("wallSealTick")),
            "buildingsLost": _num_delta(cm.get("buildingsLost"), bm.get("buildingsLost")),
            "wallClockSeconds": _num_delta(cm.get("wallClockSeconds"), bm.get("wallClockSeconds")),
        }

        positives: list[str] = []
        negatives: list[str] = []

        if OUTCOME_RANK[c_out] > OUTCOME_RANK[b_out]:
            positives.append(f"outcome {b_out}->{c_out}")
        elif OUTCOME_RANK[c_out] < OUTCOME_RANK[b_out]:
            negatives.append(f"outcome {b_out}->{c_out}")

        # Wall seal transitions: sealing where baseline never sealed is positive; earlier tick is positive.
        c_seal = cm.get("wallSealTick")
        b_seal = bm.get("wallSealTick")
        if c_seal is not None and b_seal is None:
            positives.append(f"wall sealed at {c_seal} (baseline unsealed)")
        elif c_seal is None and b_seal is not None:
            negatives.append(f"wall unsealed (baseline {b_seal})")
        elif isinstance(deltas["wallSealTick"], int) and deltas["wallSealTick"] != 0:
            if deltas["wallSealTick"] < 0:
                positives.append(f"wallSealTick {deltas['wallSealTick']:+d}")
            else:
                negatives.append(f"wallSealTick {deltas['wallSealTick']:+d}")

        # Higher-is-better metrics (except survivalTick on victory, where winning faster is not a regression!)
        if isinstance(deltas["survivalTick"], int) and deltas["survivalTick"] != 0:
            if c_out == "victory" and b_out == "victory":
                if deltas["survivalTick"] < 0:
                    positives.append(f"faster victory ({deltas['survivalTick']:+d} ticks)")
                else:
                    negatives.append(f"slower victory ({deltas['survivalTick']:+d} ticks)")
            elif deltas["survivalTick"] > 0:
                positives.append(f"survivalTick {deltas['survivalTick']:+d}")
            else:
                negatives.append(f"survivalTick {deltas['survivalTick']:+d}")

        for metric_key in ("peakArmy", "totalRecruits", "stoneMined", "ironMined"):
            dval = deltas[metric_key]
            if isinstance(dval, int) and dval != 0:
                if dval > 0:
                    positives.append(f"{metric_key} {dval:+d}")
                else:
                    negatives.append(f"{metric_key} {dval:+d}")

        # Lower-is-better: buildingsLost
        if isinstance(deltas["buildingsLost"], int) and deltas["buildingsLost"] != 0:
            if deltas["buildingsLost"] < 0:
                positives.append(f"buildingsLost {deltas['buildingsLost']:+d}")
            else:
                negatives.append(f"buildingsLost {deltas['buildingsLost']:+d}")

        if OUTCOME_RANK[c_out] > OUTCOME_RANK[b_out]:
            verdict = "improved"
        elif OUTCOME_RANK[c_out] < OUTCOME_RANK[b_out]:
            verdict = "regressed"
        elif positives and not negatives:
            verdict = "improved"
        elif negatives and not positives:
            verdict = "regressed"
        elif positives and negatives:
            verdict = "mixed"
        else:
            verdict = "unchanged"

        if verdict == "improved":
            improved_count += 1
        elif verdict == "regressed":
            regressed_count += 1
        elif verdict == "mixed":
            mixed_count += 1
        else:
            unchanged_count += 1

        scenario_diffs.append({
            "id": sid,
            "status": "matched",
            "comparable": True,
            "verdict": verdict,
            "hasPreplacedOutposts": _scenario_has_preplaced_outposts(cur_row) or _scenario_has_preplaced_outposts(base_row),
            "baselineOutcome": b_out,
            "currentOutcome": c_out,
            "outcomeChanged": c_out != b_out,
            "deltas": deltas,
            "improvements": positives,
            "regressions": negatives,
        })

    for sid in base_by_id:
        if sid not in cur_by_id:
            scenario_diffs.append({
                "id": sid,
                "status": "removed",
                "comparable": False,
                "verdict": "missing",
                "notes": ["Present in baseline but not in current run."],
            })

    cur_agg = current.get("aggregate") if isinstance(current.get("aggregate"), Mapping) else {}
    base_agg = baseline.get("aggregate") if isinstance(baseline.get("aggregate"), Mapping) else {}
    aggregate_deltas = {
        "victories": _num_delta(cur_agg.get("victories"), base_agg.get("victories")),
        "defeats": _num_delta(cur_agg.get("defeats"), base_agg.get("defeats")),
        "unresolved": _num_delta(cur_agg.get("unresolved"), base_agg.get("unresolved")),
        "winRate": _num_delta(cur_agg.get("winRate"), base_agg.get("winRate")),
        "avgSurvivalTick": _num_delta(cur_agg.get("avgSurvivalTick"), base_agg.get("avgSurvivalTick")),
        "avgPeakArmy": _num_delta(cur_agg.get("avgPeakArmy"), base_agg.get("avgPeakArmy")),
        "avg1v1PeakArmy": _num_delta(
            _resolve_aggregate_1v1_peak_army(current),
            _resolve_aggregate_1v1_peak_army(baseline),
        ),
        "avgNonOutpostPeakArmy": _num_delta(
            _resolve_aggregate_non_outpost_peak_army(current),
            _resolve_aggregate_non_outpost_peak_army(baseline),
        ),
        "totalRecruits": _num_delta(cur_agg.get("totalRecruits"), base_agg.get("totalRecruits")),
        "totalStoneMined": _num_delta(cur_agg.get("totalStoneMined"), base_agg.get("totalStoneMined")),
        "totalIronMined": _num_delta(cur_agg.get("totalIronMined"), base_agg.get("totalIronMined")),
        "totalBuildingsLost": _num_delta(cur_agg.get("totalBuildingsLost"), base_agg.get("totalBuildingsLost")),
        "suiteWallClockSeconds": _num_delta(
            cur_agg.get("suiteWallClockSeconds"),
            base_agg.get("suiteWallClockSeconds"),
        ),
    }

    return {
        "baseline": baseline_label,
        "baselineGeneratedAt": baseline.get("generatedAt"),
        "matchedScenarios": sum(1 for d in scenario_diffs if d["status"] == "matched"),
        "comparableScenarios": sum(1 for d in scenario_diffs if d.get("comparable")),
        "improved": improved_count,
        "regressed": regressed_count,
        "mixed": mixed_count,
        "unchanged": unchanged_count,
        "nonComparable": non_comparable_count,
        "aggregateDeltas": aggregate_deltas,
        "scenarios": scenario_diffs,
    }


def _fmt_delta(value: Any, *, suffix: str = "") -> str:
    if value is None:
        return "n/a"
    if isinstance(value, int):
        return f"{value:+d}{suffix}"
    if isinstance(value, float):
        return f"{value:+.2f}{suffix}"
    return str(value)


def render_suite_report_markdown(summary: Mapping[str, Any]) -> str:
    """Render a human-readable SuiteReport.md scorecard from suite-summary.json."""
    agg = summary.get("aggregate", {})
    slots = summary.get("slots", {})
    audit = summary.get("hostAudit", {})
    scenarios = summary.get("scenarios", [])

    slots_detail = (
        f"- **Slots:** `{slots.get('effectiveSlots', 0)}` effective "
        f"(requested `{slots.get('requestedSlots')}`, RAM cap `{slots.get('ramCapSlots', 0)}`"
        + (
            f", CPU cap `{slots.get('cpuCapSlots')}` on `{slots.get('cpuCores')}` cores"
            if slots.get("cpuCapSlots") is not None
            else ""
        )
        + f", free RAM `{slots.get('availableRamGiB', 0)} GiB`)"
    )
    lines: list[str] = [
        "# Frontier Lords Multi-Map Benchmark Suite Report",
        "",
        f"- **Generated (UTC):** `{summary.get('generatedAt', '')}`",
        f"- **Status:** `{'PASS' if summary.get('passed') else 'FAIL'}`"
        + (" (`DRY RUN`)" if summary.get("dryRun") else ""),
        f"- **Lockstep:** `{summary.get('lockstep')}` | **Publish Replays:** `{summary.get('publishReplays')}`",
        slots_detail,
        f"- **Work Dir:** `{summary.get('workDir', '')}`",
    ]
    if summary.get("runDir"):
        lines.append(f"- **Run Dir:** `{summary.get('runDir')}`")
    if summary.get("prebuiltRunnerSha256"):
        lines.append(f"- **Prebuilt Runner SHA-256:** `{summary.get('prebuiltRunnerSha256')}`")
    if isinstance(summary.get("remoteOffload"), dict):
        ro = summary["remoteOffload"]
        lines.append(
            f"- **Remote Offload:** `{ro.get('host', '')}` (`{ro.get('remoteRunDir', '')}`)"
        )
    if summary.get("setupError"):
        lines.extend([
            "",
            "## Suite Setup Failure",
            "",
            f"- `{summary.get('setupError')}`",
        ])

    avg_1v1_peak = _resolve_aggregate_1v1_peak_army(summary)
    avg_1v1_cell = "n/a" if avg_1v1_peak is None else str(avg_1v1_peak)
    lines.extend([
        "",
        "## Executive Summary",
        "",
        "| Completed | Failed | Victories | Defeats | Unresolved | Win Rate | Avg Survival | Avg Peak Army | Avg 1v1 Peak Army | Total Recruits | Stone Mined | Iron Mined | Bldgs Lost | Wall Clock |",
        "| ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |",
        (
            f"| {agg.get('completedScenarios', 0)}/{agg.get('totalScenarios', 0)} "
            f"| {agg.get('failedScenarios', 0)} "
            f"| {agg.get('victories', 0)} "
            f"| {agg.get('defeats', 0)} "
            f"| {agg.get('unresolved', 0)} "
            f"| {agg.get('winRate', 0.0) * 100:.1f}% "
            f"| {agg.get('avgSurvivalTick', 0)} "
            f"| {agg.get('avgPeakArmy', 0)} "
            f"| {avg_1v1_cell} "
            f"| {agg.get('totalRecruits', 0)} "
            f"| {agg.get('totalStoneMined', 0)} "
            f"| {agg.get('totalIronMined', 0)} "
            f"| {agg.get('totalBuildingsLost', 0)} "
            f"| {agg.get('suiteWallClockSeconds', 0.0):.2f}s |"
        ),
        "",
        "## Scenario Scorecard",
        "",
        "| Scenario | Mode | Topology | Map | Peace | Status / Outcome | Survival Tick | Peak Army | Recruits | Stone | Iron | Wall Seal Tick | Bldgs Lost | Runtime |",
        "| --- | --- | --- | --- | ---: | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |",
    ])

    has_completed_outpost_scenario = False
    for row in scenarios:
        status = row.get("status", "unknown")
        metrics = row.get("metrics") if isinstance(row.get("metrics"), dict) else {}
        row_has_outposts = isinstance(row, Mapping) and _scenario_has_preplaced_outposts(row)
        if status == "completed":
            if row_has_outposts:
                has_completed_outpost_scenario = True
            outcome_cell = str(metrics.get("outcome", "unresolved"))
            survival = str(metrics.get("survivalTick", 0))
            peak = f"{metrics.get('peakArmy', 0)}*" if row_has_outposts else str(metrics.get("peakArmy", 0))
            recruits = str(metrics.get("totalRecruits", 0))
            stone = str(metrics.get("stoneMined", 0))
            iron = str(metrics.get("ironMined", 0))
            seal = str(metrics["wallSealTick"]) if metrics.get("wallSealTick") is not None else "unsealed"
            lost = str(metrics.get("buildingsLost", 0))
            runtime = f"{float(metrics.get('wallClockSeconds', 0.0)):.2f}s"
        else:
            outcome_cell = status.upper()
            survival = peak = recruits = stone = iron = seal = lost = "-"
            runtime = f"{float(row.get('wallClockSeconds', 0.0)):.2f}s"

        lines.append(
            f"| `{row.get('id', '')}` | {row.get('mode', '')} | {row.get('topology', '')} "
            f"| {row.get('map', '')} | {row.get('peaceMinutes', 0)}m | {outcome_cell} "
            f"| {survival} | {peak} | {recruits} | {stone} | {iron} | {seal} | {lost} | {runtime} |"
        )

    if has_completed_outpost_scenario:
        avg_non_outpost = _resolve_aggregate_non_outpost_peak_army(summary)
        non_outpost_cell = "n/a" if avg_non_outpost is None else str(avg_non_outpost)
        lines.extend([
            "",
            f"> *`*` Indicates a scenario with pre-placed map outposts that inflate raw `Peak Army`; use `Avg 1v1 Peak Army` (`{avg_1v1_cell}`) or `avgNonOutpostPeakArmy` (`{non_outpost_cell}`) for unskewed aggregate comparisons.*",
        ])

    allied_rows = [r for r in scenarios if r.get("mode") == "2v2" and r.get("status") == "completed"]
    if allied_rows:
        lines.extend([
            "",
            "## 2v2 Allied Coordination Checks",
            "",
            "| Scenario | Shared Wall Adopted | Team Relief Events | Ally Resource Gifts |",
            "| --- | --- | ---: | ---: |",
        ])
        for row in allied_rows:
            m = row["metrics"]
            lines.append(
                f"| `{row['id']}` | {'yes' if m.get('sharedWallAdopted') else 'no'} "
                f"| {m.get('teamReliefEvents', 0)} | {m.get('allyGiftEvents', 0)} |"
            )

    is_linux_wine_audit = audit.get("platform") == "linux-wine"
    hkcu_section = audit.get("hkcu", {})
    hkcu_clean_cell = (
        "skipped (linux-wine)"
        if hkcu_section.get("skipped")
        else ("yes" if hkcu_section.get("clean") else "no")
    )
    audit_header = (
        f"Overall host audit: **`{'PASS' if audit.get('passed') else 'FAIL'}`**"
        + (" (`platform: linux-wine`)" if is_linux_wine_audit else "")
    )
    lines.extend([
        "",
        "## Pre/Post Host Cleanliness Audit",
        "",
        audit_header,
        "",
        "| Surface | Clean | Changes / Residuals |",
        "| --- | --- | ---: |",
        f"| Game Install (`F:`) | {'yes' if audit.get('gameInstall', {}).get('clean') else 'no'} "
        f"| {audit.get('gameInstall', {}).get('changeCount', 0)} |",
        f"| `LocalLow` | {'yes' if audit.get('localLow', {}).get('clean') else 'no'} "
        f"| {audit.get('localLow', {}).get('changeCount', 0)} |",
        f"| `CrusaderCaptain` | {'yes' if audit.get('crusaderCaptain', {}).get('clean') else 'no'} "
        f"| {audit.get('crusaderCaptain', {}).get('changeCount', 0)} |",
    ])
    if "tempDir" in audit:
        lines.append(
            f"| Temp Dir | {'yes' if audit.get('tempDir', {}).get('clean') else 'no'} "
            f"| {audit.get('tempDir', {}).get('changeCount', 0)} |"
        )
    proc_section = audit.get("processes", {})
    proc_issue_count = proc_section.get("strayCount", proc_section.get("residualCount", 0))
    lines.extend([
        f"| `HKCU` (`Software\\Firefly Studios`) | {hkcu_clean_cell} "
        f"| {hkcu_section.get('changeCount', 0)} |",
        f"| Residual Processes | {'yes' if proc_section.get('clean') else 'no'} "
        f"| {proc_issue_count} |",
    ])
    audit_surfaces = [
        ("gameInstall", "Game Install (`F:`)"),
        ("localLow", "`LocalLow`"),
        ("crusaderCaptain", "`CrusaderCaptain`"),
    ]
    if "tempDir" in audit:
        audit_surfaces.append(("tempDir", "Temp Dir"))
    audit_surfaces.append(("hkcu", "`HKCU`"))
    for surface_key, surface_label in audit_surfaces:
        section = audit.get(surface_key, {})
        if not section.get("clean", True):
            for change_kind in ("added", "modified", "removed"):
                items = section.get(change_kind) or []
                if items:
                    lines.append(f"- {surface_label} {change_kind}: " + ", ".join(f"`{item}`" for item in items[:5]))
    residual_procs = proc_section.get("residual") or []
    stray_procs = proc_section.get("stray") or []
    reported_procs = stray_procs if (is_linux_wine_audit and stray_procs) else residual_procs
    if reported_procs:
        lines.append(
            "- Residual processes: "
            + ", ".join(f"`{p.get('name')}` (PID {p.get('pid')})" for p in reported_procs[:10])
        )

    comparison = summary.get("comparison")
    if isinstance(comparison, dict):
        agg_deltas = comparison.get("aggregateDeltas") if isinstance(comparison.get("aggregateDeltas"), Mapping) else {}
        peak_delta_parts = [
            f"all `{_fmt_delta(agg_deltas.get('avgPeakArmy'))}`",
            f"1v1 `{_fmt_delta(agg_deltas.get('avg1v1PeakArmy'))}`",
        ]
        if agg_deltas.get("avgNonOutpostPeakArmy") != agg_deltas.get("avg1v1PeakArmy"):
            peak_delta_parts.append(f"non-outpost `{_fmt_delta(agg_deltas.get('avgNonOutpostPeakArmy'))}`")
        lines.extend([
            "",
            f"## Baseline Comparison (`{comparison.get('baseline', 'baseline')}`)",
            "",
            f"- **Improved:** {comparison.get('improved', 0)} | **Regressed:** {comparison.get('regressed', 0)} "
            f"| **Mixed:** {comparison.get('mixed', 0)} | **Unchanged:** {comparison.get('unchanged', 0)} "
            f"| **Non-comparable:** {comparison.get('nonComparable', 0)}",
            f"- **Aggregate Peak Army Δ:** {' | '.join(peak_delta_parts)}",
            "",
            "| Scenario | Verdict | Outcome | Survival Δ | Peak Army Δ | Recruits Δ | Stone Δ | Iron Δ | Wall Seal Δ | Bldgs Lost Δ | Runtime Δ |",
            "| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |",
        ])
        for diff in comparison.get("scenarios", []):
            if diff.get("status") != "matched" or "deltas" not in diff:
                notes = "; ".join(diff.get("notes", [])) or diff.get("status", "")
                lines.append(f"| `{diff.get('id', '')}` | **{diff.get('verdict', '')}** | {notes} | - | - | - | - | - | - | - | - |")
                continue
            d = diff["deltas"]
            out_str = (
                f"{diff.get('baselineOutcome')} -> {diff.get('currentOutcome')}"
                if diff.get("outcomeChanged")
                else str(diff.get("currentOutcome"))
            )
            lines.append(
                f"| `{diff['id']}` | **{diff['verdict']}** | {out_str} "
                f"| {_fmt_delta(d.get('survivalTick'))} "
                f"| {_fmt_delta(d.get('peakArmy'))} "
                f"| {_fmt_delta(d.get('totalRecruits'))} "
                f"| {_fmt_delta(d.get('stoneMined'))} "
                f"| {_fmt_delta(d.get('ironMined'))} "
                f"| {_fmt_delta(d.get('wallSealTick'))} "
                f"| {_fmt_delta(d.get('buildingsLost'))} "
                f"| {_fmt_delta(d.get('wallClockSeconds'), suffix='s')} |"
            )

    failures = [r for r in scenarios if r.get("status") == "failed"]
    if failures:
        lines.extend(["", "## Scenario Failures", ""])
        for row in failures:
            lines.append(f"- **`{row['id']}`**: {row.get('error', 'Unknown error')} (exit `{row.get('exitCode')}`, log `{row.get('logPath')}`)")

    lines.append("")
    return "\n".join(lines)


# ---------------------------------------------------------------------------
# Suite Orchestration
# ---------------------------------------------------------------------------

def _utc_now_iso() -> str:
    return datetime.now(timezone.utc).isoformat()


def _loads_strict_json(raw_text: str) -> Any:
    def _bad_constant(token: str) -> Any:
        raise ValueError(f"Unsupported non-finite JSON constant: {token}")

    return json.loads(raw_text, parse_constant=_bad_constant)


def _atomic_write_text(path: Path, text: str) -> None:
    target = _HOST_PATH(path)
    target.parent.mkdir(parents=True, exist_ok=True)
    fd, tmp_name = tempfile.mkstemp(prefix=target.name + ".", suffix=".tmp", dir=str(target.parent))
    tmp_path = _HOST_PATH(tmp_name)
    try:
        with os.fdopen(fd, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(text)
        os.replace(tmp_path, target)
    finally:
        if tmp_path.exists():
            try:
                tmp_path.unlink()
            except OSError:
                pass


def _atomic_write_json(path: Path, payload: Any) -> None:
    text = json.dumps(payload, indent=2, sort_keys=False, allow_nan=False) + "\n"
    _atomic_write_text(path, text)


def _file_sha256_short(path: Optional[Path]) -> Optional[str]:
    if path is None:
        return None
    try:
        return hashlib.sha256(_HOST_PATH(path).read_bytes()).hexdigest()[:16]
    except OSError:
        return None


def _scenario_base_record(resolved: ResolvedScenario, *, lockstep: bool = False) -> dict[str, Any]:
    seats_records: list[dict[str, Any]] = []
    for s in resolved.seats:
        seat_entry: dict[str, Any] = {
            "seat": s.seat,
            "team": s.team,
            "kind": s.kind,
            "name": s.name,
            "lordType": s.lord_type,
        }
        if s.kind == "custom":
            if s.profile_path is not None:
                seat_entry["profile"] = s.profile_path.stem
                profile_hash = _file_sha256_short(s.profile_path)
                if profile_hash is not None:
                    seat_entry["profileSha256"] = profile_hash
            if s.castle_path is not None:
                seat_entry["castle"] = s.castle_path.stem
                castle_hash = _file_sha256_short(s.castle_path)
                if castle_hash is not None:
                    seat_entry["castleSha256"] = castle_hash
        seats_records.append(seat_entry)

    record: dict[str, Any] = {
        "id": resolved.spec.id,
        "title": resolved.spec.title,
        "topology": resolved.spec.topology,
        "mode": resolved.spec.mode,
        "map": resolved.map_path.stem,
        "mapPath": str(resolved.map_path),
        "mapSource": resolved.map_source,
        "peaceMinutes": resolved.spec.peace_minutes,
        "ticksLimit": resolved.spec.ticks,
        "seed": resolved.spec.seed,
        "seedVerified": False,
        "prebuilt": resolved.spec.prebuilt,
        "warChest": resolved.spec.war_chest,
        "lockstep": lockstep,
        "teamRules": resolved.spec.team_rules,
        "hasPreplacedOutposts": _resolve_has_preplaced_outposts(
            resolved.map_path.stem,
            resolved.spec.has_preplaced_outposts,
        ),
        "seats": seats_records,
    }
    map_hash = _file_sha256_short(resolved.map_path)
    if map_hash is not None:
        record["mapSha256"] = map_hash
    return record


def run_suite(
    *,
    scenarios: Optional[Sequence[ScenarioSpec]] = None,
    scenario_filters: Optional[Sequence[str]] = None,
    requested_slots: Optional[int] = None,
    work_dir: Optional[Path] = None,
    game: Optional[Path] = None,
    profile: Optional[Path] = None,
    lords_root: Optional[Path] = None,
    lockstep: bool = False,
    dry_run: bool = False,
    build_only: bool = False,
    prebuilt_runner: Optional[Path] = None,
    runner_sha256: Optional[str] = None,
    wineprefix_template: Optional[Path] = None,
    publish_replays: bool = False,
    publish_replays_dir: Optional[Path] = None,
    compare_path: Optional[Path] = None,
    seed_override: Optional[int] = None,
    ticks_override: Optional[int] = None,
    timeout: int = DEFAULT_TIMEOUT_SECONDS,
    available_ram_fn: Callable[[], int] = headless.available_bytes,
    verify_engine_fn: Callable[[Path], Path] = verify_native_engine,
    compiler_fn: Optional[Callable[..., Path]] = None,
    worker_runner_fn: Optional[Callable[..., tuple[int, Path, Path, float]]] = None,
    auditor: Optional[HostAuditor] = None,
    replay_html_fn: Callable[..., Path] = write_replay_html,
    replay_publish_fn: Callable[..., Path] = publish_replay_file,
    cpu_cores: Optional[int] = None,
) -> dict[str, Any]:
    """Validate, schedule, execute, audit, and score a multi-scenario benchmark suite."""
    if timeout < 1:
        raise ValueError(f"--timeout must be positive, got {timeout}.")
    if runner_sha256 is not None and prebuilt_runner is None:
        raise PrebuiltRunnerError("--runner-sha256 requires --prebuilt-runner.")
    if build_only and dry_run:
        raise ValueError("--build-only cannot be combined with --dry-run.")
    if build_only and prebuilt_runner is not None:
        raise ValueError("--build-only cannot be combined with --prebuilt-runner.")

    prebuilt_verified = (
        _read_verified_prebuilt_runner(prebuilt_runner, runner_sha256)
        if prebuilt_runner is not None
        else None
    )
    prebuilt_sha256 = prebuilt_verified[2] if prebuilt_verified is not None else None

    if (
        os.name != "nt"
        and not dry_run
        and not build_only
        and prebuilt_verified is None
        and compiler_fn is None
    ):
        raise PrebuiltRunnerError(
            "POSIX/Wine execution requires --prebuilt-runner <BenchmarkMatch.exe> compiled on Windows."
        )

    resolved_game = _expand_path(game).resolve() if game is not None else find_game().resolve()
    resolved_profile = _expand_path(profile).resolve() if profile is not None else default_profile().resolve()

    if build_only:
        resolved_work = validate_work_dir(
            work_dir,
            game=resolved_game,
            profile=resolved_profile,
        )
        data_dir = verify_engine_fn(resolved_game)
        resolved_work.mkdir(parents=True, exist_ok=True)
        build_stage = resolve_contained_path(resolved_work, "build", require_d=True)
        build_stage.mkdir(parents=True, exist_ok=True)
        build_slot = headless.Slot(build_stage, replays=False)
        compile_impl = compiler_fn or compile_benchmark_runner
        runner_exe = headless.on_d(compile_impl(data_dir, build_stage, slot=build_slot, lockstep=lockstep))
        built_sha256 = compute_file_sha256(runner_exe)
        build_summary: dict[str, Any] = {
            "schemaVersion": SUITE_SCHEMA_VERSION,
            "generatedAt": _utc_now_iso(),
            "passed": True,
            "buildOnly": True,
            "lockstep": lockstep,
            "workDir": str(resolved_work),
            "gameDir": str(resolved_game),
            "runnerPath": str(runner_exe),
            "runnerSha256": built_sha256,
        }
        manifest_out = resolve_contained_path(resolved_work, "build-manifest.json", require_d=True)
        _atomic_write_json(manifest_out, build_summary)
        return build_summary

    all_scenarios = tuple(scenarios) if scenarios is not None else CANONICAL_SCENARIOS
    selected = filter_scenarios(all_scenarios, scenario_filters)
    resolved_scenarios = validate_manifest(
        selected,
        game=resolved_game,
        profile=resolved_profile,
        lords_root=lords_root,
        seed_override=seed_override,
        ticks_override=ticks_override,
    )

    baseline_summary = load_baseline_summary(compare_path) if compare_path is not None else None

    if auditor is not None:
        host_auditor = auditor
    else:
        if resolved_profile.parent.parent.name.casefold() == "locallow":
            inferred_local_low: Optional[Path] = resolved_profile.parent.parent
        elif profile is not None:
            inferred_local_low = resolved_profile
        else:
            inferred_local_low = None
        host_auditor = HostAuditor(
            install_root=resolved_game,
            local_low_root=inferred_local_low,
        )

    extra_protected: list[tuple[str, Path]] = []
    if host_auditor.install_root is not None:
        extra_protected.append(("audited game installation", host_auditor.install_root))
    if host_auditor.local_low_root is not None:
        extra_protected.append(("audited LocalLow", host_auditor.local_low_root))

    work_extra_protected = list(extra_protected)
    if host_auditor.captain_root is not None:
        work_extra_protected.append(("audited CrusaderCaptain", host_auditor.captain_root))

    resolved_work = validate_work_dir(
        work_dir,
        game=resolved_game,
        profile=resolved_profile,
        local_low_root=host_auditor.local_low_root,
        extra_protected=work_extra_protected,
    )

    replay_target_dir: Optional[Path] = None
    if publish_replays or publish_replays_dir is not None:
        raw_replay_dir = _expand_path(publish_replays_dir) if publish_replays_dir is not None else default_publish_replays_dir()
        replay_target_dir = validate_publish_replays_dir(
            raw_replay_dir,
            game=resolved_game,
            profile=resolved_profile,
            local_low_root=host_auditor.local_low_root,
            extra_protected=extra_protected,
        )

    has_multi_frontier = any(
        sum(1 for seat in res.seats if seat.kind == "frontier") >= 2 or res.spec.mode == "2v2"
        for res in resolved_scenarios
    )
    avail_ram = int(available_ram_fn())
    slot_plan = compute_slot_plan(
        requested_slots,
        avail_ram,
        len(resolved_scenarios),
        enforce_ram_floor=not dry_run,
        cpu_cores=cpu_cores,
        has_multi_frontier=has_multi_frontier,
    )

    pre_audit = host_auditor.capture()
    suite_start = time.monotonic()
    published_paths: list[Path] = []
    allowed_captain_dirs: list[Path] = []
    results_by_id: dict[str, dict[str, Any]] = {}
    setup_error: Optional[str] = None
    run_root: Optional[Path] = None

    try:
        if dry_run:
            for res in resolved_scenarios:
                rec = _scenario_base_record(res, lockstep=lockstep)
                preview_report = resolve_contained_path(
                    resolved_work, "scenarios", res.spec.id, "report.json", require_d=True,
                )
                rec.update({
                    "status": "dry_run",
                    "wallClockSeconds": 0.0,
                    "requestPreview": build_scenario_request_payload(
                        res,
                        report_path=preview_report,
                        lockstep=lockstep,
                        record_replay=publish_replays,
                    ),
                })
                results_by_id[res.spec.id] = rec
        else:
            data_dir = verify_engine_fn(resolved_game)
            resolved_work.mkdir(parents=True, exist_ok=True)
            runs_root = resolve_contained_path(resolved_work, "runs", require_d=True)
            runs_root.mkdir(parents=True, exist_ok=True)
            run_id = f"run-{datetime.now(timezone.utc).strftime('%Y%m%d-%H%M%S')}-{uuid.uuid4().hex[:8]}"
            run_root = resolve_contained_path(runs_root, run_id, require_d=True)
            run_root.mkdir(parents=True, exist_ok=False)
            scenarios_root = resolve_contained_path(run_root, "scenarios", require_d=True)
            scenarios_root.mkdir(parents=True, exist_ok=False)

            build_stage = resolve_contained_path(run_root, "build", require_d=True)
            build_stage.mkdir(parents=True, exist_ok=False)
            if prebuilt_verified is not None:
                runner_exe, _staged_sha = stage_prebuilt_runner(
                    prebuilt_verified[0],
                    build_stage,
                    verified_payload=prebuilt_verified,
                )
            else:
                build_slot = headless.Slot(build_stage, replays=False)
                compile_impl = compiler_fn or compile_benchmark_runner
                runner_exe = headless.on_d(compile_impl(data_dir, build_stage, slot=build_slot, lockstep=lockstep))

            if publish_replays:
                assert replay_target_dir is not None
                replay_target_dir = _ensure_non_reparse_directory(replay_target_dir)
                allowed_captain_dirs.append(replay_target_dir)

            worker_impl = worker_runner_fn or run_scenario_worker

            effective_wineprefix_template: Optional[Path] = None
            if os.name != "nt" and worker_impl is run_scenario_worker:
                raw_template = (
                    os.fspath(wineprefix_template).strip()
                    if wineprefix_template is not None
                    else (
                        os.environ.get("CRUSADER_WINEPREFIX_TEMPLATE", "").strip()
                        or os.environ.get("WINEPREFIX", "").strip()
                    )
                )
                if raw_template:
                    effective_wineprefix_template = _HOST_PATH(headless.verify_wine_prefix(raw_template))
                else:
                    boot_template = resolve_contained_path(run_root, "wineprefix-template", require_d=True)
                    effective_wineprefix_template = headless.prepare_wine_prefix(boot_template)

            def _execute_one(res: ResolvedScenario) -> tuple[str, dict[str, Any], Optional[Path]]:
                rec = _scenario_base_record(res, lockstep=lockstep)
                pub_path: Optional[Path] = None
                start_ts = time.monotonic()
                default_log = scenarios_root / res.spec.id / "runner.log"
                try:
                    default_log = resolve_contained_path(scenarios_root, res.spec.id, "runner.log", require_d=True)
                    if worker_impl is run_scenario_worker:
                        exit_code, raw_report_path, raw_log_path, elapsed = run_scenario_worker(
                            res,
                            work_root=run_root,
                            data_dir=data_dir,
                            runner_exe=runner_exe,
                            lockstep=lockstep,
                            record_replay=publish_replays,
                            timeout=timeout,
                            wineprefix_template=effective_wineprefix_template,
                        )
                    else:
                        exit_code, raw_report_path, raw_log_path, elapsed = worker_impl(
                            res,
                            work_root=run_root,
                            data_dir=data_dir,
                            runner_exe=runner_exe,
                            lockstep=lockstep,
                            record_replay=publish_replays,
                            timeout=timeout,
                        )
                    report_path = _assert_contained_path(raw_report_path, run_root, label="report path", require_d=True)
                    log_path = _assert_contained_path(raw_log_path, run_root, label="log path", require_d=True)
                    rec["exitCode"] = exit_code
                    rec["logPath"] = str(log_path)
                    rec["reportPath"] = str(report_path)
                    rec["wallClockSeconds"] = round(float(elapsed), 3)
                    if exit_code != 0:
                        rec["status"] = "failed"
                        rec["error"] = f"Benchmark worker exited with code {exit_code}."
                        return res.spec.id, rec, None
                    if not report_path.is_file():
                        rec["status"] = "failed"
                        rec["error"] = f"Expected report JSON missing: {report_path}."
                        return res.spec.id, rec, None

                    report_data = _loads_strict_json(report_path.read_text(encoding="utf-8-sig"))
                    if not isinstance(report_data, dict):
                        raise ValueError("Worker report payload is not a JSON object.")

                    bench_obj = report_data.get("benchmark") if isinstance(report_data.get("benchmark"), dict) else {}
                    actual_seed = bench_obj.get("seed")
                    if type(actual_seed) is not int:
                        actual_seed = report_data.get("seed")
                    seed_verified_flag = bench_obj.get("seedVerified")
                    if type(actual_seed) is int:
                        if actual_seed != res.spec.seed:
                            rec["requestedSeed"] = res.spec.seed
                        rec["seed"] = actual_seed
                        rec["seedVerified"] = seed_verified_flag is not False
                    else:
                        rec["seedVerified"] = False

                    rec["status"] = "completed"
                    rec["metrics"] = extract_scenario_metrics(report_data, wall_clock_seconds=elapsed)

                    if publish_replays:
                        assert replay_target_dir is not None
                        local_html = resolve_contained_path(
                            report_path.parent,
                            report_path.stem + ".html",
                            require_d=True,
                        )
                        _assert_contained_path(local_html, run_root, label="local replay HTML", require_d=True)
                        replay_html_fn(report_path, local_html)
                        rec["localReplayPath"] = str(local_html)
                        if replay_publish_fn is publish_replay_file:
                            pub_raw = publish_replay_file(
                                local_html,
                                res,
                                replay_target_dir,
                                actual_seed=rec["seed"],
                            )
                        else:
                            pub_raw = replay_publish_fn(local_html, res, replay_target_dir)
                        pub_path = _assert_contained_path(
                            Path(pub_raw),
                            replay_target_dir,
                            label="published replay",
                            require_d=False,
                        )
                        rec["publishedReplayPath"] = str(pub_path)

                    return res.spec.id, rec, pub_path
                except subprocess.TimeoutExpired as exc:
                    rec["status"] = "failed"
                    rec["exitCode"] = -1
                    rec["wallClockSeconds"] = round(time.monotonic() - start_ts, 3)
                    rec["error"] = f"Scenario timed out after {exc.timeout}s."
                    rec["logPath"] = str(default_log)
                    return res.spec.id, rec, None
                except Exception as exc:  # Isolate partial failures so sibling slots still complete.
                    rec["status"] = "failed"
                    rec.setdefault("exitCode", -1)
                    rec["wallClockSeconds"] = round(time.monotonic() - start_ts, 3)
                    rec["error"] = f"{type(exc).__name__}: {exc}"
                    rec.setdefault("logPath", str(default_log))
                    return res.spec.id, rec, None

            with ThreadPoolExecutor(max_workers=max(1, slot_plan.effective)) as pool:
                futures = [pool.submit(_execute_one, res) for res in resolved_scenarios]
                for future in as_completed(futures):
                    sid, rec, pub_path = future.result()
                    results_by_id[sid] = rec
                    if pub_path is not None:
                        published_paths.append(pub_path)
    except Exception as exc:
        setup_error = f"{type(exc).__name__}: {exc}"
        for res in resolved_scenarios:
            if res.spec.id not in results_by_id:
                rec = _scenario_base_record(res, lockstep=lockstep)
                rec.update({
                    "status": "failed",
                    "exitCode": -1,
                    "wallClockSeconds": 0.0,
                    "error": f"Suite setup failed before scenario launch: {setup_error}",
                })
                results_by_id[res.spec.id] = rec
    finally:
        post_audit = host_auditor.capture()

    ordered_results = [results_by_id[res.spec.id] for res in resolved_scenarios]
    audit_report = host_auditor.compare(
        pre_audit,
        post_audit,
        published_replay_paths=published_paths,
        allowed_captain_dirs=allowed_captain_dirs,
    )
    suite_elapsed = round(time.monotonic() - suite_start, 3)

    preliminary = aggregate_suite_summary(
        scenario_results=ordered_results,
        slot_plan=slot_plan,
        work_dir=resolved_work,
        game=resolved_game,
        lockstep=lockstep,
        dry_run=dry_run,
        publish_replays=publish_replays,
        suite_wall_clock_seconds=suite_elapsed,
        host_audit=audit_report,
        run_dir=run_root,
        setup_error=setup_error,
        prebuilt_runner_sha256=prebuilt_sha256,
    )

    comparison = (
        compare_suite_summaries(preliminary, baseline_summary, baseline_label=str(compare_path))
        if baseline_summary is not None
        else None
    )
    summary = (
        aggregate_suite_summary(
            scenario_results=ordered_results,
            slot_plan=slot_plan,
            work_dir=resolved_work,
            game=resolved_game,
            lockstep=lockstep,
            dry_run=dry_run,
            publish_replays=publish_replays,
            suite_wall_clock_seconds=suite_elapsed,
            host_audit=audit_report,
            comparison=comparison,
            run_dir=run_root,
            setup_error=setup_error,
            prebuilt_runner_sha256=prebuilt_sha256,
        )
        if comparison is not None
        else preliminary
    )

    # Write unified scorecards when executing or when an explicit D: work-dir was provided.
    if not dry_run or work_dir is not None:
        resolved_work.mkdir(parents=True, exist_ok=True)
        summary_out = resolve_contained_path(resolved_work, "suite-summary.json", require_d=True)
        report_out = resolve_contained_path(resolved_work, "SuiteReport.md", require_d=True)
        _atomic_write_json(summary_out, summary)
        _atomic_write_text(report_out, render_suite_report_markdown(summary))

    return summary


# ---------------------------------------------------------------------------
# Remote Linux/Wine SSH Offload (MSI PC -> MSI GE72 / msip)
# ---------------------------------------------------------------------------

def validate_remote_host(host: str) -> str:
    """Validate an SSH host alias or user@host without option injection or whitespace."""
    if not isinstance(host, str) or not host.strip():
        raise ValueError("--remote-host must be a non-empty SSH host alias or user@host.")
    cleaned = host.strip()
    if cleaned != host or cleaned.startswith("-") or not _REMOTE_HOST_RE.fullmatch(cleaned):
        raise ValueError(
            f"Unsafe --remote-host value {host!r}; use an SSH host alias or user@host without leading '-' or whitespace."
        )
    return cleaned


def validate_remote_posix_path(path_text: str, *, label: str) -> str:
    """Validate a remote POSIX path (~, ~/..., or /...) with no NUL, control chars, or '..' segments."""
    if not isinstance(path_text, str) or not path_text.strip():
        raise ValueError(f"{label} must be a non-empty remote POSIX path.")
    cleaned = path_text.strip()
    if cleaned != path_text or any(ord(ch) < 32 or ch == "\x7f" for ch in cleaned) or "\\" in cleaned:
        raise ValueError(f"Invalid {label} {path_text!r}: must be a clean POSIX path.")
    if not (cleaned == "~" or cleaned.startswith("~/") or cleaned.startswith("/")):
        raise ValueError(f"{label} {path_text!r} must be an absolute POSIX path ('/...') or start with '~/'.")
    tail = cleaned[2:] if cleaned.startswith("~/") else cleaned
    parts = [p for p in tail.split("/") if p]
    if any(p == ".." for p in parts):
        raise ValueError(f"{label} {path_text!r} must not contain '..' traversal segments.")
    if cleaned == "~":
        return "~"
    if cleaned.startswith("~/"):
        norm_tail = posixpath.normpath(tail).lstrip("/")
        if norm_tail in ("", "."):
            return "~"
        return "~/" + norm_tail
    return posixpath.normpath(cleaned)


def validate_remote_python(python_cmd: str) -> str:
    """Validate a remote Python interpreter executable name or POSIX path."""
    if not isinstance(python_cmd, str) or not python_cmd.strip():
        raise ValueError("--remote-python must be a non-empty executable name or path.")
    cleaned = python_cmd.strip()
    if cleaned != python_cmd or cleaned.startswith("-") or not _REMOTE_PYTHON_RE.fullmatch(cleaned):
        raise ValueError(f"Unsafe --remote-python value {python_cmd!r}.")
    return cleaned


def _remote_shell_path_expr(path_text: str) -> str:
    """Return a POSIX shell expression expanding leading ~/ safely while single-quoting the remainder."""
    if path_text == "~":
        return '"$HOME"'
    if path_text.startswith("~/"):
        return '"$HOME"/' + shlex.quote(path_text[2:])
    return shlex.quote(path_text)


def _remote_scp_target(host: str, path_text: str) -> str:
    """Format an scp remote target (mapping ~/rel to host:rel for OpenSSH SFTP and legacy scp compatibility)."""
    if path_text == "~":
        return f"{host}:."
    if path_text.startswith("~/"):
        return f"{host}:{path_text[2:]}"
    return f"{host}:{path_text}"


def scenario_spec_to_manifest_dict(
    spec: ScenarioSpec,
    *,
    seed_override: Optional[int] = None,
    ticks_override: Optional[int] = None,
) -> dict[str, Any]:
    """Serialize a ScenarioSpec to a load_manifest()-compatible JSON dictionary."""
    seats_rows: list[dict[str, Any]] = []
    for seat in spec.seats:
        row: dict[str, Any] = {
            "seat": seat.seat,
            "team": seat.team,
            "kind": seat.kind,
            "name": seat.name,
        }
        if seat.castle_name is not None:
            row["castle"] = seat.castle_name
        if seat.lord_type is not None:
            row["lord_type"] = seat.lord_type
        seats_rows.append(row)
    return {
        "id": spec.id,
        "title": spec.title,
        "topology": spec.topology,
        "mode": spec.mode,
        "map": spec.map_name,
        "seats": seats_rows,
        "peace_minutes": spec.peace_minutes,
        "ticks": spec.ticks if ticks_override is None else ticks_override,
        "prebuilt": spec.prebuilt,
        "war_chest": spec.war_chest,
        "seed": spec.seed if seed_override is None else seed_override,
        "team_rules": spec.team_rules,
        "description": spec.description,
        "has_preplaced_outposts": _resolve_has_preplaced_outposts(spec.map_name, spec.has_preplaced_outposts),
    }


def collect_offload_bundle_entries(
    scenarios: Sequence[ScenarioSpec],
    *,
    lords_root: Optional[Path] = None,
    include_replay_template: bool = True,
) -> list[tuple[str, Path]]:
    """Collect the minimal Python suite bundle and CustomLords assets needed by remote scenarios."""
    code_root = ROOT if (ROOT / "Tools/benchmark_suite.py").is_file() else SCRIPT.parents[1]
    core_rel_paths = [
        "Tools/benchmark_suite.py",
        "Shared/game.py",
        "Shared/headless.py",
        "Shared/catalog.py",
    ]
    if include_replay_template:
        core_rel_paths.append("Mods/PlayerSkirmish/replay.html")

    entries: dict[str, Path] = {}
    for rel in core_rel_paths:
        src = (code_root / rel).resolve()
        if not src.is_file():
            raise RemoteOffloadError(f"Required offload bundle file missing: {src}")
        entries[rel] = src

    primary_lords = (
        _expand_path(lords_root).resolve()
        if lords_root is not None
        else ((ROOT / "CustomLords").resolve() if (ROOT / "CustomLords").is_dir() else (code_root / "CustomLords").resolve())
    )
    lord_index, lord_errors = _discover_lord_index([primary_lords])
    if lord_errors:
        raise ManifestValidationError(lord_errors)

    missing_errors: list[str] = []
    for spec in scenarios:
        for seat in spec.seats:
            if seat.kind not in ("frontier", "custom"):
                continue
            lord_files = lord_index.get(seat.name.casefold())
            if lord_files is None:
                missing_errors.append(
                    f"{spec.id} seat {seat.seat}: missing lord asset '{seat.name}' under {primary_lords} for offload bundle."
                )
                continue
            asset_paths = [lord_files.profile, *lord_files.castles]
            for asset in asset_paths:
                resolved_asset = asset.resolve()
                try:
                    rel_asset = resolved_asset.relative_to(primary_lords).as_posix()
                except ValueError as exc:
                    raise RemoteOffloadError(
                        f"Lord asset {resolved_asset} is outside CustomLords root {primary_lords}."
                    ) from exc
                entries["CustomLords/" + rel_asset] = resolved_asset

    if missing_errors:
        raise ManifestValidationError(missing_errors)

    return sorted(entries.items(), key=lambda item: item[0])


def create_offload_bundle_archive(
    dest_tar: Path,
    scenarios: Sequence[ScenarioSpec],
    *,
    lords_root: Optional[Path] = None,
    include_replay_template: bool = True,
    seed_override: Optional[int] = None,
    ticks_override: Optional[int] = None,
) -> list[str]:
    """Create a deterministic tar.gz containing the minimal Python suite, lord inputs, and manifest.json."""
    entries = collect_offload_bundle_entries(
        scenarios,
        lords_root=lords_root,
        include_replay_template=include_replay_template,
    )
    manifest_payload = {
        "scenarios": [
            scenario_spec_to_manifest_dict(
                spec,
                seed_override=seed_override,
                ticks_override=ticks_override,
            )
            for spec in scenarios
        ]
    }
    manifest_bytes = (json.dumps(manifest_payload, indent=2, sort_keys=False, allow_nan=False) + "\n").encode("utf-8")

    target = Path(dest_tar)
    target.parent.mkdir(parents=True, exist_ok=True)
    fd, tmp_name = tempfile.mkstemp(prefix=target.name + ".", suffix=".tmp", dir=str(target.parent))
    tmp_path = Path(tmp_name)
    members: list[str] = []
    try:
        os.close(fd)
        with tarfile.open(tmp_path, "w:gz") as archive:
            manifest_info = tarfile.TarInfo(name="manifest.json")
            manifest_info.size = len(manifest_bytes)
            manifest_info.mode = 0o644
            manifest_info.mtime = 0
            archive.addfile(manifest_info, fileobj=io.BytesIO(manifest_bytes))
            members.append("manifest.json")

            for arcname, src_path in entries:
                raw_bytes = src_path.read_bytes()
                info = tarfile.TarInfo(name=arcname)
                info.size = len(raw_bytes)
                info.mode = 0o644
                info.mtime = 0
                archive.addfile(info, fileobj=io.BytesIO(raw_bytes))
                members.append(arcname)

        os.replace(tmp_path, target)
    finally:
        if tmp_path.exists():
            try:
                tmp_path.unlink()
            except OSError:
                pass
    return members


def build_remote_offload_commands(
    *,
    remote_host: str,
    remote_data: str,
    remote_work_root: str,
    remote_run_dir: str,
    local_runner: Path,
    local_bundle: Path,
    local_work_dir: Path,
    runner_sha256: str,
    requested_slots: Optional[int] = None,
    lockstep: bool = False,
    publish_replays: bool = False,
    timeout: int = DEFAULT_TIMEOUT_SECONDS,
    remote_python: str = DEFAULT_REMOTE_PYTHON,
    remote_wineprefix: Optional[str] = None,
    ssh_bin: str = "ssh",
    scp_bin: str = "scp",
) -> dict[str, list[str]]:
    """Construct strict, non-interactive ssh/scp argv commands for Linux/Wine benchmark offload."""
    host = validate_remote_host(remote_host)
    data_path = validate_remote_posix_path(remote_data, label="--remote-data")
    work_root = validate_remote_posix_path(remote_work_root, label="--remote-work-root")
    run_dir = validate_remote_posix_path(remote_run_dir, label="remote_run_dir")
    py_cmd = validate_remote_python(remote_python)
    wineprefix_path = (
        validate_remote_posix_path(remote_wineprefix, label="--remote-wineprefix")
        if remote_wineprefix is not None
        else None
    )

    ssh_opts = [
        "-o", "BatchMode=yes",
        "-o", "StrictHostKeyChecking=yes",
        "-o", "ConnectTimeout=15",
    ]
    remote_bundle_dir = posixpath.join(run_dir, "bundle")
    remote_work_dir = posixpath.join(run_dir, "work")
    remote_replays_dir = posixpath.join(run_dir, "replays")
    remote_runner = posixpath.join(run_dir, "BenchmarkMatch.exe")
    remote_bundle_tar = posixpath.join(run_dir, "offload-bundle.tar.gz")
    remote_script = posixpath.join(remote_bundle_dir, "Tools/benchmark_suite.py")
    remote_manifest = posixpath.join(remote_bundle_dir, "manifest.json")

    mkdir_targets = [
        _remote_shell_path_expr(remote_bundle_dir),
        _remote_shell_path_expr(remote_work_dir),
    ]
    if publish_replays:
        mkdir_targets.append(_remote_shell_path_expr(remote_replays_dir))
    mkdir_shell = "mkdir -p " + " ".join(mkdir_targets)

    env_prefix = [
        f"CRUSADER_HEADLESS_ROOT={_remote_shell_path_expr(work_root)}",
        "LC_ALL=C.UTF-8",
    ]
    if wineprefix_path is not None:
        env_prefix.append(f"CRUSADER_WINEPREFIX_TEMPLATE={_remote_shell_path_expr(wineprefix_path)}")

    remote_py_args = [
        _remote_shell_path_expr(py_cmd),
        "-B",
        _remote_shell_path_expr(remote_script),
        "--prebuilt-runner",
        _remote_shell_path_expr(remote_runner),
        "--runner-sha256",
        shlex.quote(runner_sha256),
        "--game",
        _remote_shell_path_expr(data_path),
        "--manifest",
        _remote_shell_path_expr(remote_manifest),
        "--work-dir",
        _remote_shell_path_expr(remote_work_dir),
        "--timeout",
        str(int(timeout)),
    ]
    if requested_slots is not None:
        remote_py_args.extend(["--slots", str(int(requested_slots))])
    if lockstep:
        remote_py_args.append("--lockstep")
    if publish_replays:
        remote_py_args.extend([
            "--publish-replays",
            "--publish-replays-dir",
            _remote_shell_path_expr(remote_replays_dir),
        ])

    exec_shell = (
        f"tar -xzf {_remote_shell_path_expr(remote_bundle_tar)} -C {_remote_shell_path_expr(remote_bundle_dir)}"
        f" && {' '.join(env_prefix)} {' '.join(remote_py_args)}"
    )

    local_summary = Path(local_work_dir) / "suite-summary.json"
    local_report = Path(local_work_dir) / "SuiteReport.md"

    commands: dict[str, list[str]] = {
        "mkdir": [ssh_bin, *ssh_opts, "--", host, mkdir_shell],
        "upload": [
            scp_bin, *ssh_opts, "--",
            str(local_runner),
            str(local_bundle),
            _remote_scp_target(host, run_dir) + "/",
        ],
        "execute": [ssh_bin, *ssh_opts, "--", host, exec_shell],
        "downloadSummary": [
            scp_bin, *ssh_opts, "--",
            _remote_scp_target(host, posixpath.join(remote_work_dir, "suite-summary.json")),
            str(local_summary),
        ],
        "downloadReport": [
            scp_bin, *ssh_opts, "--",
            _remote_scp_target(host, posixpath.join(remote_work_dir, "SuiteReport.md")),
            str(local_report),
        ],
    }
    if publish_replays:
        commands["downloadReplays"] = [
            scp_bin, "-r", *ssh_opts, "--",
            _remote_scp_target(host, remote_replays_dir),
            str(Path(local_work_dir)),
        ]
    return commands


def verify_remote_summary(
    summary: Mapping[str, Any],
    *,
    expected_scenario_ids: Sequence[str],
) -> list[str]:
    """Verify a pulled remote suite-summary.json passed with seedVerified=True on all scenarios."""
    violations: list[str] = []
    if not isinstance(summary, Mapping):
        return ["Remote suite-summary.json is not a JSON object."]
    if summary.get("dryRun") is True:
        violations.append("Remote summary reports dryRun=True instead of an executed suite.")
    if summary.get("passed") is not True:
        violations.append(f"Remote summary passed={summary.get('passed')!r} (expected True).")
    host_audit = summary.get("hostAudit")
    if not isinstance(host_audit, Mapping) or host_audit.get("passed") is not True:
        violations.append("Remote hostAudit did not pass.")

    raw_scenarios = summary.get("scenarios")
    if not isinstance(raw_scenarios, list):
        violations.append("Remote summary is missing 'scenarios' list.")
        return violations

    by_id = {
        str(row["id"]): row
        for row in raw_scenarios
        if isinstance(row, Mapping) and isinstance(row.get("id"), str)
    }
    for sid in expected_scenario_ids:
        row = by_id.get(sid)
        if row is None:
            violations.append(f"Scenario '{sid}' missing from remote suite-summary.json.")
            continue
        if row.get("status") != "completed":
            violations.append(f"Scenario '{sid}' status={row.get('status')!r} (expected 'completed').")
        if row.get("seedVerified") is not True:
            violations.append(f"Scenario '{sid}' seedVerified={row.get('seedVerified')!r} (expected True).")
    return violations


def _default_offload_command_runner(
    argv: Sequence[str],
    *,
    timeout: int,
) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        list(argv),
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        creationflags=NO_WINDOW,
        check=False,
        timeout=timeout,
    )


def _default_offload_work_dir(stamp: str, nonce: str) -> Path:
    if os.name == "nt" and Path("D:/").is_dir():
        return Path(r"D:\tmp") / f"benchmark-offload-{stamp}-{nonce}"
    return Path(headless.scratch()) / f"benchmark-offload-{stamp}-{nonce}"


def render_remote_offload_dry_run_markdown(plan: Mapping[str, Any]) -> str:
    """Render a concise Markdown plan for --remote-host --dry-run."""
    lines = [
        "# Frontier Lords Remote SSH Offload Plan (`DRY RUN`)",
        "",
        f"- **Generated (UTC):** `{plan.get('generatedAt', '')}`",
        f"- **Status:** `{'PASS' if plan.get('passed') else 'FAIL'}` (`DRY RUN`)",
        f"- **Remote Host:** `{plan.get('remoteHost', '')}`",
        f"- **Remote Data:** `{plan.get('remoteData', '')}`",
        f"- **Remote Run Dir:** `{plan.get('remoteRunDir', '')}`",
        f"- **Local Work Dir:** `{plan.get('localWorkDir', '')}`",
        f"- **Runner SHA-256:** `{plan.get('runnerSha256', '')}`",
        f"- **Scenarios:** {', '.join(f'`{s}`' for s in plan.get('scenarioIds', []))}",
        f"- **Bundle Files:** `{len(plan.get('bundleFiles', []))}` files",
        "",
        "## Planned SSH / SCP Commands",
        "",
    ]
    for step_name, argv in (plan.get("commands") or {}).items():
        lines.append(f"- **`{step_name}`:** `{subprocess.list2cmdline(argv) if os.name == 'nt' else ' '.join(shlex.quote(a) for a in argv)}`")
    lines.append("")
    return "\n".join(lines)


def run_remote_offload(
    *,
    remote_host: str,
    remote_data: str = DEFAULT_REMOTE_DATA,
    remote_work_root: str = DEFAULT_REMOTE_WORK_ROOT,
    remote_python: str = DEFAULT_REMOTE_PYTHON,
    remote_wineprefix: Optional[str] = None,
    ssh_bin: str = "ssh",
    scp_bin: str = "scp",
    scenarios: Optional[Sequence[ScenarioSpec]] = None,
    scenario_filters: Optional[Sequence[str]] = None,
    requested_slots: Optional[int] = None,
    work_dir: Optional[Path] = None,
    game: Optional[Path] = None,
    lords_root: Optional[Path] = None,
    lockstep: bool = False,
    dry_run: bool = False,
    prebuilt_runner: Optional[Path] = None,
    runner_sha256: Optional[str] = None,
    publish_replays: bool = False,
    compare_path: Optional[Path] = None,
    seed_override: Optional[int] = None,
    ticks_override: Optional[int] = None,
    timeout: int = DEFAULT_TIMEOUT_SECONDS,
    verify_engine_fn: Callable[[Path], Path] = verify_native_engine,
    compiler_fn: Optional[Callable[..., Path]] = None,
    command_runner_fn: Optional[Callable[..., subprocess.CompletedProcess[str]]] = None,
) -> dict[str, Any]:
    """Build locally, scp runner + minimal suite bundle to Linux/Wine host, execute via ssh, and pull back results."""
    if timeout < 1:
        raise ValueError(f"--timeout must be positive, got {timeout}.")
    if requested_slots is not None and (type(requested_slots) is not int or not 1 <= requested_slots <= MAX_SLOTS):
        raise ValueError(f"--slots must be an integer between 1 and {MAX_SLOTS}, got {requested_slots!r}.")
    if runner_sha256 is not None and prebuilt_runner is None:
        raise PrebuiltRunnerError("--runner-sha256 requires --prebuilt-runner.")

    host = validate_remote_host(remote_host)
    norm_remote_data = validate_remote_posix_path(remote_data, label="--remote-data")
    norm_remote_root = validate_remote_posix_path(remote_work_root, label="--remote-work-root")
    norm_remote_py = validate_remote_python(remote_python)
    norm_remote_prefix = (
        validate_remote_posix_path(remote_wineprefix, label="--remote-wineprefix")
        if remote_wineprefix is not None
        else None
    )

    prebuilt_verified = (
        _read_verified_prebuilt_runner(prebuilt_runner, runner_sha256)
        if prebuilt_runner is not None
        else None
    )
    baseline_summary = load_baseline_summary(compare_path) if compare_path is not None else None

    all_scenarios = tuple(scenarios) if scenarios is not None else CANONICAL_SCENARIOS
    selected = filter_scenarios(all_scenarios, scenario_filters)
    if not selected:
        raise ManifestValidationError(["At least one scenario must be selected for remote offload."])

    stamp = datetime.now(timezone.utc).strftime("%Y%m%d-%H%M%S")
    nonce = uuid.uuid4().hex[:8]
    raw_local_work = work_dir if work_dir is not None else _default_offload_work_dir(stamp, nonce)
    resolved_game = _expand_path(game).resolve() if game is not None else (find_game().resolve() if prebuilt_verified is None and not dry_run else None)
    local_work = validate_work_dir(raw_local_work, game=resolved_game)

    offload_id = f"offload-{stamp}-{nonce}"
    remote_run_dir = posixpath.join(norm_remote_root.rstrip("/"), offload_id)

    bundle_entries = collect_offload_bundle_entries(
        selected,
        lords_root=lords_root,
        include_replay_template=publish_replays,
    )
    bundle_members = ["manifest.json", *(arcname for arcname, _src in bundle_entries)]

    if dry_run:
        stage_preview = resolve_contained_path(local_work, "stage", require_d=True)
        preview_runner = (
            prebuilt_verified[0]
            if prebuilt_verified is not None
            else resolve_contained_path(stage_preview, "BenchmarkMatch.exe", require_d=True)
        )
        preview_bundle = resolve_contained_path(stage_preview, "offload-bundle.tar.gz", require_d=True)
        preview_sha = prebuilt_verified[2] if prebuilt_verified is not None else "<computed-after-local-build>"
        commands = build_remote_offload_commands(
            remote_host=host,
            remote_data=norm_remote_data,
            remote_work_root=norm_remote_root,
            remote_run_dir=remote_run_dir,
            local_runner=preview_runner,
            local_bundle=preview_bundle,
            local_work_dir=local_work,
            runner_sha256=preview_sha,
            requested_slots=requested_slots,
            lockstep=lockstep,
            publish_replays=publish_replays,
            timeout=timeout,
            remote_python=norm_remote_py,
            remote_wineprefix=norm_remote_prefix,
            ssh_bin=ssh_bin,
            scp_bin=scp_bin,
        )
        plan: dict[str, Any] = {
            "schemaVersion": SUITE_SCHEMA_VERSION,
            "generatedAt": _utc_now_iso(),
            "passed": True,
            "dryRun": True,
            "mode": "remote-offload",
            "remoteHost": host,
            "remoteData": norm_remote_data,
            "remoteWorkRoot": norm_remote_root,
            "remoteRunDir": remote_run_dir,
            "localWorkDir": str(local_work),
            "runnerSource": "prebuilt" if prebuilt_verified is not None else "local-compile",
            "runnerPath": str(preview_runner),
            "runnerSha256": preview_sha,
            "lockstep": lockstep,
            "publishReplays": publish_replays,
            "requestedSlots": requested_slots,
            "scenarioIds": [s.id for s in selected],
            "bundleFiles": bundle_members,
            "commands": commands,
        }
        if work_dir is not None:
            local_work.mkdir(parents=True, exist_ok=True)
            plan_out = resolve_contained_path(local_work, "offload-plan.json", require_d=True)
            _atomic_write_json(plan_out, plan)
        return plan

    local_work.mkdir(parents=True, exist_ok=True)
    local_stage = resolve_contained_path(local_work, "stage", require_d=True)
    local_stage.mkdir(parents=True, exist_ok=True)

    if prebuilt_verified is not None:
        local_runner, actual_sha256 = stage_prebuilt_runner(
            prebuilt_verified[0],
            local_stage,
            verified_payload=prebuilt_verified,
        )
    else:
        assert resolved_game is not None
        data_dir = verify_engine_fn(resolved_game)
        build_slot = headless.Slot(local_stage, replays=False)
        compile_impl = compiler_fn or compile_benchmark_runner
        local_runner = headless.on_d(compile_impl(data_dir, local_stage, slot=build_slot, lockstep=lockstep))
        actual_sha256 = compute_file_sha256(local_runner)

    local_bundle = resolve_contained_path(local_stage, "offload-bundle.tar.gz", require_d=True)
    create_offload_bundle_archive(
        local_bundle,
        selected,
        lords_root=lords_root,
        include_replay_template=publish_replays,
        seed_override=seed_override,
        ticks_override=ticks_override,
    )

    commands = build_remote_offload_commands(
        remote_host=host,
        remote_data=norm_remote_data,
        remote_work_root=norm_remote_root,
        remote_run_dir=remote_run_dir,
        local_runner=local_runner,
        local_bundle=local_bundle,
        local_work_dir=local_work,
        runner_sha256=actual_sha256,
        requested_slots=requested_slots,
        lockstep=lockstep,
        publish_replays=publish_replays,
        timeout=timeout,
        remote_python=norm_remote_py,
        remote_wineprefix=norm_remote_prefix,
        ssh_bin=ssh_bin,
        scp_bin=scp_bin,
    )

    runner = command_runner_fn or _default_offload_command_runner

    def _run_step(step_key: str, step_timeout: int, *, required: bool = True) -> subprocess.CompletedProcess[str]:
        res = runner(commands[step_key], timeout=step_timeout)
        if required and res.returncode != 0:
            detail = (res.stderr or res.stdout or "").strip()
            raise RemoteOffloadError(
                f"Remote offload step '{step_key}' on {host} failed (exit {res.returncode})"
                + (f": {detail}" if detail else ".")
            )
        return res

    _run_step("mkdir", 60)
    _run_step("upload", 180)
    exec_timeout = max(timeout * len(selected) + 180, timeout + 180)
    exec_res = _run_step("execute", exec_timeout, required=False)
    if exec_res.returncode != 0:
        # Best-effort diagnostic retrieval before failing closed.
        try:
            _run_step("downloadSummary", 60, required=False)
            _run_step("downloadReport", 60, required=False)
        except Exception:
            pass
        detail = (exec_res.stderr or exec_res.stdout or "").strip()
        raise RemoteOffloadError(
            f"Remote benchmark offload on {host} exited with code {exec_res.returncode}"
            + (f": {detail}" if detail else ".")
        )

    _run_step("downloadSummary", 120)
    _run_step("downloadReport", 120, required=False)

    pulled_replays_dir: Optional[Path] = None
    if publish_replays:
        _run_step("downloadReplays", 300)
        pulled_replays_dir = resolve_contained_path(local_work, "replays", require_d=True)

    local_summary_path = resolve_contained_path(local_work, "suite-summary.json", require_d=True)
    if not local_summary_path.is_file():
        raise RemoteOffloadError(f"Expected pulled suite-summary.json missing at {local_summary_path}.")

    try:
        summary = _loads_strict_json(local_summary_path.read_text(encoding="utf-8-sig"))
    except (OSError, ValueError) as exc:
        raise RemoteOffloadError(f"Failed reading pulled remote suite-summary.json: {exc}") from exc

    violations = verify_remote_summary(summary, expected_scenario_ids=[s.id for s in selected])
    if violations:
        raise RemoteOffloadError(
            f"Remote benchmark offload on {host} failed verification: " + "; ".join(violations)
        )

    if baseline_summary is not None:
        summary["comparison"] = compare_suite_summaries(
            summary,
            baseline_summary,
            baseline_label=str(compare_path),
        )

    summary["remoteOffload"] = {
        "host": host,
        "remoteData": norm_remote_data,
        "remoteWorkRoot": norm_remote_root,
        "remoteRunDir": remote_run_dir,
        "runnerSha256": actual_sha256,
        "localWorkDir": str(local_work),
        "replaysDir": str(pulled_replays_dir) if pulled_replays_dir is not None else None,
    }

    local_report_path = resolve_contained_path(local_work, "SuiteReport.md", require_d=True)
    _atomic_write_json(local_summary_path, summary)
    _atomic_write_text(local_report_path, render_suite_report_markdown(summary))
    return summary


# ---------------------------------------------------------------------------
# CLI Entry Point
# ---------------------------------------------------------------------------

def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--slots",
        type=int,
        default=None,
        help="Concurrent headless slots (1..4; defaults to adaptive up to 4 on Windows or safe CPU/RAM caps on Linux).",
    )
    parser.add_argument(
        "--scenarios",
        action="append",
        default=None,
        help="Scenario ID filter (comma-separated or repeatable). Defaults to all 6 canonical scenarios.",
    )
    parser.add_argument(
        "--work-dir",
        type=_HOST_PATH,
        default=None,
        help="Scratch and scorecard output directory (must be on D: on Windows or inside headless root on POSIX).",
    )
    parser.add_argument(
        "--manifest",
        type=_HOST_PATH,
        default=None,
        help="Optional custom scenario manifest JSON overriding the canonical 6-scenario suite.",
    )
    parser.add_argument(
        "--game",
        type=_HOST_PATH,
        default=None,
        help="Stronghold Crusader DE installation or Linux Data directory (auto-detected by default).",
    )
    parser.add_argument(
        "--lockstep",
        action="store_true",
        help="Enable synchronized deterministic headless lockstep mode.",
    )
    parser.add_argument(
        "--dry-run",
        action="store_true",
        help="Validate manifest, assets, guardrails, RAM/CPU slots, and host audit (or remote offload plan) without running matches.",
    )
    parser.add_argument(
        "--build-only",
        action="store_true",
        help="Compile BenchmarkMatch.exe locally on Windows, record its SHA-256, and exit without running scenarios.",
    )
    parser.add_argument(
        "--prebuilt-runner",
        type=_HOST_PATH,
        default=None,
        help="Path to a prebuilt BenchmarkMatch.exe (skips Windows csc.exe; required on POSIX/Wine hosts).",
    )
    parser.add_argument(
        "--runner-sha256",
        type=str,
        default=None,
        help="Expected 64-character SHA-256 hex digest for --prebuilt-runner (fails closed on mismatch).",
    )
    parser.add_argument(
        "--wineprefix-template",
        type=_HOST_PATH,
        default=None,
        help="POSIX template WINEPREFIX cloned per concurrent slot so Wine slots never share a wineserver.",
    )
    parser.add_argument(
        "--publish-replays",
        action="store_true",
        help="Capture self-contained HTML replays and atomically publish them to Replay Theater.",
    )
    parser.add_argument(
        "--publish-replays-dir",
        type=_HOST_PATH,
        default=None,
        help="Override target directory for --publish-replays (defaults to %%LOCALAPPDATA%%\\CrusaderCaptain\\Replays).",
    )
    parser.add_argument(
        "--compare",
        type=_HOST_PATH,
        default=None,
        help="Prior suite-summary.json file to diff against in suite-summary.json and SuiteReport.md.",
    )
    parser.add_argument(
        "--seed",
        type=int,
        default=None,
        help="Override scenario RNG seed (signed 32-bit int).",
    )
    parser.add_argument(
        "--ticks",
        type=int,
        default=None,
        help="Override scenario simulation tick limit.",
    )
    parser.add_argument(
        "--timeout",
        type=int,
        default=DEFAULT_TIMEOUT_SECONDS,
        help=f"Per-scenario worker timeout in seconds (default {DEFAULT_TIMEOUT_SECONDS}).",
    )
    parser.add_argument(
        "--remote-host",
        type=str,
        default=None,
        help="Offload execution to a Linux/Wine host over SSH (e.g. msip).",
    )
    parser.add_argument(
        "--remote-data",
        type=str,
        default=DEFAULT_REMOTE_DATA,
        help=f"Remote POSIX path to the Crusader DE Data directory (default {DEFAULT_REMOTE_DATA}).",
    )
    parser.add_argument(
        "--remote-work-root",
        type=str,
        default=DEFAULT_REMOTE_WORK_ROOT,
        help=f"Remote POSIX CRUSADER_HEADLESS_ROOT base directory (default {DEFAULT_REMOTE_WORK_ROOT}).",
    )
    parser.add_argument(
        "--remote-python",
        type=str,
        default=DEFAULT_REMOTE_PYTHON,
        help=f"Remote Python 3 interpreter command (default {DEFAULT_REMOTE_PYTHON}).",
    )
    parser.add_argument(
        "--remote-wineprefix",
        type=str,
        default=None,
        help="Optional remote POSIX template WINEPREFIX path passed to remote Linux/Wine slots.",
    )
    return parser


def main(argv: Optional[Sequence[str]] = None) -> int:
    parser = build_parser()
    args = parser.parse_args(argv)
    try:
        if args.remote_host is not None and args.build_only:
            raise ValueError("--build-only cannot be combined with --remote-host.")
        scenarios = load_manifest(args.manifest)
        if args.remote_host is not None:
            summary = run_remote_offload(
                remote_host=args.remote_host,
                remote_data=args.remote_data,
                remote_work_root=args.remote_work_root,
                remote_python=args.remote_python,
                remote_wineprefix=args.remote_wineprefix,
                scenarios=scenarios,
                scenario_filters=args.scenarios,
                requested_slots=args.slots,
                work_dir=args.work_dir,
                game=args.game,
                lockstep=args.lockstep,
                dry_run=args.dry_run,
                prebuilt_runner=args.prebuilt_runner,
                runner_sha256=args.runner_sha256,
                publish_replays=args.publish_replays,
                compare_path=args.compare,
                seed_override=args.seed,
                ticks_override=args.ticks,
                timeout=args.timeout,
            )
            if args.dry_run:
                emit_output(render_remote_offload_dry_run_markdown(summary), sys.stdout, flush=True)
                return 0
        else:
            summary = run_suite(
                scenarios=scenarios,
                scenario_filters=args.scenarios,
                requested_slots=args.slots,
                work_dir=args.work_dir,
                game=args.game,
                lockstep=args.lockstep,
                dry_run=args.dry_run,
                build_only=args.build_only,
                prebuilt_runner=args.prebuilt_runner,
                runner_sha256=args.runner_sha256,
                wineprefix_template=args.wineprefix_template,
                publish_replays=args.publish_replays,
                publish_replays_dir=args.publish_replays_dir,
                compare_path=args.compare,
                seed_override=args.seed,
                ticks_override=args.ticks,
                timeout=args.timeout,
            )
            if args.build_only:
                emit_output(json.dumps(summary, indent=2) + "\n", sys.stdout, flush=True)
                return 0
    except (BenchmarkSuiteError, ValueError, RuntimeError, OSError, subprocess.SubprocessError) as exc:
        emit_output(f"Benchmark suite error: {exc}", sys.stderr, end="\n", flush=True)
        return 2

    emit_output(render_suite_report_markdown(summary), sys.stdout, flush=True)
    return 0 if summary.get("passed") else 1


if __name__ == "__main__":
    sys.exit(main())
