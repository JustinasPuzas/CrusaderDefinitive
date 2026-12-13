"""Discover, group, and safely render recorded Crusader matches in Replay Theater."""
from bisect import bisect_right
from dataclasses import dataclass
from datetime import datetime, timezone
import hashlib
import json
import math
import os
from pathlib import Path
import re
import threading

from manager import is_reparse_point, open_locked_readonly_stream
from packages import ROOT, safe_parts


REPLAY_EXTENSIONS = frozenset({".html", ".htm", ".json"})
IGNORED_SUFFIXES = (".pending", ".tmp", ".part")
MAX_REPLAY_FILE_BYTES = 64 * 1024 * 1024
MAX_COMBINED_RENDER_BYTES = 96 * 1024 * 1024
MAX_TEMPLATE_BYTES = 4 * 1024 * 1024
MAX_FILES_PER_ROOT = 500
MAX_SCAN_DEPTH = 2
CHUNK_BYTES = 64 * 1024
TICKS_PER_SECOND = 40

REPLAY_ID_RE = re.compile(r"^(?:match|rec)-(?:live|battles)-[0-9a-f]{16}$")
_SCRIPT_OPEN_RE = re.compile(r"<script\b([^>]{0,512})>", re.IGNORECASE)
_ID_DATA_RE = re.compile(r"""\bid\s*=\s*(?:"data"|'data')""", re.IGNORECASE)
_TYPE_JSON_RE = re.compile(r"""\btype\s*=\s*(?:"application/json"|'application/json')""", re.IGNORECASE)
_SCRIPT_CLOSE_RE = re.compile(r"</script\s*>", re.IGNORECASE)
_FILENAME_SEAT_RE = re.compile(r"_seat-(\d+)_([^_]+?)(?:_[0-9a-f]{32})?$", re.IGNORECASE)


class ReplayError(ValueError):
    """Base exception for replay discovery, confinement, and rendering errors."""


class ReplayNotFoundError(ReplayError):
    """Raised when a requested replay entry or file cannot be found."""


class ReplayPathError(ReplayError):
    """Raised when a replay path escapes its allowed root or traverses a link/junction."""


class ReplayTooLargeError(ReplayError):
    """Raised when a replay file or combined render exceeds allowed size limits."""


class ReplayFormatError(ReplayError):
    """Raised when a replay file lacks a valid inert JSON match payload."""


def default_live_replays_dir():
    local_app_data = os.environ.get("LOCALAPPDATA")
    base = Path(local_app_data) if local_app_data else (Path.home() / "AppData" / "Local")
    return base / "CrusaderCaptain" / "Replays"


def default_battles_dir():
    return ROOT / "Mods" / "PlayerSkirmish" / "Battles"


def default_template_path():
    return ROOT / "Mods" / "PlayerSkirmish" / "replay.html"


def _is_within(child, parent):
    try:
        child.relative_to(parent)
        return True
    except ValueError:
        return False


def _is_ignored_filename(name):
    lower = name.lower()
    if any(lower.endswith(suffix) for suffix in IGNORED_SUFFIXES):
        return True
    return Path(name).suffix.lower() not in REPLAY_EXTENSIONS


def resolve_confined_replay_path(root_dir, relative_path, *, max_depth=MAX_SCAN_DEPTH):
    """Validate and resolve a replay file strictly inside root_dir without following links."""
    if not isinstance(relative_path, str) or not relative_path:
        raise ReplayPathError("Replay path is empty.")
    if "\\" in relative_path or relative_path.startswith("/") or "\x00" in relative_path:
        raise ReplayPathError("Unsupported replay path: " + relative_path)
    try:
        parts = safe_parts(relative_path)
    except ValueError as exc:
        raise ReplayPathError(str(exc)) from exc
    if not 1 <= len(parts) <= max_depth:
        raise ReplayPathError("Replay path depth is outside allowed limits.")
    if _is_ignored_filename(parts[-1]):
        raise ReplayPathError("Unsupported or pending replay file: " + parts[-1])

    root_path = Path(root_dir)
    if not root_path.exists() or not root_path.is_dir() or is_reparse_point(root_path):
        raise ReplayPathError("Replay root is unavailable or linked.")
    root_real = root_path.resolve()
    if is_reparse_point(root_real):
        raise ReplayPathError("Replay root is linked.")

    current = root_real
    for part in parts:
        current = current / part
        if is_reparse_point(current):
            raise ReplayPathError("Linked replay paths are not allowed.")
        try:
            resolved = current.resolve()
        except OSError as exc:
            raise ReplayPathError("Could not resolve replay path.") from exc
        if resolved != current or not _is_within(resolved, root_real):
            raise ReplayPathError("Replay path escapes its allowed folder.")
    if not current.is_file():
        raise ReplayNotFoundError("Replay file not found.")
    return current


def _read_bounded_bytes(path, max_bytes):
    try:
        with open_locked_readonly_stream(path) as stream:
            try:
                st = os.fstat(stream.fileno())
                if st.st_size > max_bytes:
                    raise ReplayTooLargeError("Replay file exceeds the maximum allowed size.")
            except (OSError, AttributeError, ValueError):
                pass
            chunks = []
            total = 0
            while True:
                chunk = stream.read(min(CHUNK_BYTES, max_bytes - total + 1))
                if not chunk:
                    break
                total += len(chunk)
                if total > max_bytes:
                    raise ReplayTooLargeError("Replay file exceeds the maximum allowed size.")
                chunks.append(chunk)
            return b"".join(chunks)
    except ReplayError:
        raise
    except FileNotFoundError as exc:
        raise ReplayNotFoundError("Replay file not found.") from exc
    except OSError as exc:
        raise ReplayPathError("Could not safely open replay file: " + str(exc)) from exc


def _read_bounded_text(path, max_bytes):
    raw = _read_bounded_bytes(path, max_bytes)
    try:
        return raw.decode("utf-8-sig")
    except UnicodeDecodeError as exc:
        raise ReplayFormatError("Replay file is not valid UTF-8.") from exc


def extract_replay_payload(source_text, *, is_json_file=False):
    """Extract inert JSON replay payload from HTML or raw JSON without executing markup."""
    if not isinstance(source_text, str):
        raise ReplayFormatError("Replay content must be text.")
    stripped = source_text.lstrip()
    if is_json_file or stripped.startswith("{"):
        if not stripped.startswith("{"):
            raise ReplayFormatError("Replay JSON must start with an object.")
        raw_json = stripped
    else:
        data_tag = None
        for match in _SCRIPT_OPEN_RE.finditer(source_text):
            attrs = match.group(1)
            if _ID_DATA_RE.search(attrs) and _TYPE_JSON_RE.search(attrs):
                data_tag = match
                break
        if data_tag is None:
            raise ReplayFormatError("Missing replay data element.")
        close_match = _SCRIPT_CLOSE_RE.search(source_text, data_tag.end())
        if close_match is None:
            raise ReplayFormatError("Incomplete replay data element.")
        raw_json = source_text[data_tag.end():close_match.start()].strip()
        if not raw_json or raw_json == "__MATCH_DATA__" or not raw_json.startswith("{"):
            raise ReplayFormatError("Replay data element is empty or unpopulated.")
    try:
        payload = json.loads(raw_json)
    except json.JSONDecodeError as exc:
        raise ReplayFormatError("Replay payload is not valid JSON.") from exc
    return payload


def extract_records(payload):
    """Validate replay payload shape and return (records_list, is_multi_container)."""
    if not isinstance(payload, dict):
        raise ReplayFormatError("Replay payload must be a JSON object.")
    is_container = isinstance(payload.get("recordings"), list)
    records = payload["recordings"] if is_container else [payload]
    if not records:
        raise ReplayFormatError("Replay contains no recordings.")
    for rec in records:
        if not isinstance(rec, dict):
            raise ReplayFormatError("Replay recording entry must be an object.")
        has_frames = isinstance(rec.get("frames"), list)
        has_tactical = isinstance(rec.get("tactical"), dict) and bool(rec.get("tactical"))
        has_economy = isinstance(rec.get("economy"), dict) and bool(rec.get("economy"))
        if not (has_frames or has_tactical or has_economy):
            raise ReplayFormatError("No supported replay payload found.")
    return records, is_container


def _is_finite_number(value):
    return isinstance(value, (int, float)) and not isinstance(value, bool) and math.isfinite(value)


def _as_native(record, tick):
    anchors = record.get("clockMap")
    if not isinstance(anchors, list) or not anchors:
        return tick
    valid = [row for row in anchors if isinstance(row, list) and len(row) >= 2 and _is_finite_number(row[0]) and _is_finite_number(row[1])]
    if not valid:
        return tick
    steps = [row[0] for row in valid]
    idx = bisect_right(steps, tick) - 1
    step, native = valid[max(0, idx)]
    return native + tick - step


def _source_seat(record):
    seat = record.get("recordingSeat")
    if isinstance(seat, int) and not isinstance(seat, bool) and seat > 0:
        return seat
    scores = record.get("scores")
    if isinstance(scores, list) and scores and isinstance(scores[0], dict):
        first_seat = scores[0].get("seat")
        if isinstance(first_seat, int) and not isinstance(first_seat, bool) and first_seat > 0:
            return first_seat
    return 1


def _filename_seat_hint(filename):
    stem = Path(filename).stem
    match = _FILENAME_SEAT_RE.search(stem)
    if not match:
        return None, None
    try:
        seat = int(match.group(1))
    except ValueError:
        seat = None
    lord = match.group(2).strip() or None
    return seat, lord


def _record_has_world(record):
    tactical = record.get("tactical")
    if isinstance(tactical, dict):
        chunks = tactical.get("chunks")
        if isinstance(chunks, list) and chunks:
            return True
    frames = record.get("frames")
    if isinstance(frames, list):
        for frame in frames:
            if not isinstance(frame, dict):
                continue
            if frame.get("worldRecorded") is False:
                continue
            if isinstance(frame.get("troops"), list) or isinstance(frame.get("buildings"), list):
                return True
    return False


def _record_ticks(record, is_native):
    def clock(t):
        return _as_native(record, t) if is_native else t

    def frame_tick(frame):
        if is_native and _is_finite_number(frame.get("nativeTick")):
            return frame["nativeTick"]
        raw = frame.get("tick")
        return clock(raw) if _is_finite_number(raw) else None

    frames = record.get("frames") if isinstance(record.get("frames"), list) else []
    eco = record.get("economy") if isinstance(record.get("economy"), dict) else {}
    eco_samples = eco.get("samples") if isinstance(eco.get("samples"), list) else []
    tactical = record.get("tactical") if isinstance(record.get("tactical"), dict) else {}
    chunks = tactical.get("chunks") if isinstance(tactical.get("chunks"), list) else []

    start_candidates = []
    if frames and isinstance(frames[0], dict):
        t0 = frame_tick(frames[0])
        if _is_finite_number(t0):
            start_candidates.append(t0)
    if eco_samples and isinstance(eco_samples[0], dict) and _is_finite_number(eco_samples[0].get("tick")):
        start_candidates.append(eco_samples[0]["tick"])
    if chunks and isinstance(chunks[0], dict) and _is_finite_number(chunks[0].get("tick")):
        start_candidates.append(chunks[0]["tick"])

    end_candidates = [0]
    if is_native and _is_finite_number(record.get("nativeTick")):
        end_candidates.append(record["nativeTick"])
    elif _is_finite_number(record.get("tick")):
        end_candidates.append(clock(record["tick"]))
    if eco_samples and isinstance(eco_samples[-1], dict) and _is_finite_number(eco_samples[-1].get("tick")):
        end_candidates.append(eco_samples[-1]["tick"])
    if frames and isinstance(frames[-1], dict):
        tl = frame_tick(frames[-1])
        if _is_finite_number(tl):
            end_candidates.append(tl)
    if chunks and isinstance(chunks[-1], dict):
        last_chunk = chunks[-1]
        chunk_samples = last_chunk.get("samples") if isinstance(last_chunk.get("samples"), list) else []
        if chunk_samples and isinstance(chunk_samples[-1], dict) and _is_finite_number(chunk_samples[-1].get("tick")):
            end_candidates.append(chunk_samples[-1]["tick"])
        elif _is_finite_number(last_chunk.get("tick")):
            end_candidates.append(last_chunk["tick"])

    first_tick = int(min(start_candidates)) if start_candidates else 0
    last_tick = int(max(end_candidates)) if end_candidates else 0
    if last_tick < first_tick:
        last_tick = first_tick
    return first_tick, last_tick


def _outcome_tone(outcome_text):
    lower = (outcome_text or "").strip().lower()
    if not lower:
        return "neutral"
    if "victorious" in lower or lower.startswith("won by "):
        return "victory"
    if "defeated" in lower or "eliminated" in lower:
        return "defeat"
    if lower == "recording":
        return "recording"
    return "neutral"


def _merged_outcome(lords, outcomes):
    winners = [p["name"] for p in lords if p.get("winner") or p.get("outcome") == "Frontier lord victorious"]
    if winners:
        return "Won by " + ", ".join(winners)
    eliminated = [p["name"] for p in lords if p.get("outcome") == "Frontier lord eliminated"]
    if eliminated:
        return ", ".join(eliminated) + " eliminated"
    non_empty = [o for o in outcomes if o]
    if non_empty and all(o == non_empty[0] for o in non_empty) and len(non_empty) == len(outcomes):
        return non_empty[0]
    if len(outcomes) > 1:
        return "Partial seat recordings"
    return non_empty[0] if non_empty else "Outcome unrecorded"


@dataclass(frozen=True)
class _RecordSummary:
    record_index: int
    schema_version: object
    is_native: bool
    map_name: str
    match_id: object
    seat: int
    lord_name: str
    outcome: object
    first_tick: int
    last_tick: int
    peace_minutes: object
    has_world: bool
    scores: tuple  # tuple of (seat, name, winner_bool, eliminated_bool, outcome_str_or_None)


@dataclass(frozen=True)
class _FileSummary:
    root_key: str
    relative_path: str
    filename: str
    stem: str
    file_size: int
    mtime: float
    mtime_ns: int
    is_container: bool
    records: tuple  # tuple of _RecordSummary


@dataclass(frozen=True)
class _SeatSelection:
    root_key: str
    relative_path: str
    filename: str
    file_size: int
    mtime: float
    mtime_ns: int
    is_container: bool
    record_index: int
    summary: _RecordSummary


@dataclass(frozen=True)
class _RenderTarget:
    replay_id: str
    is_combined: bool
    is_native: bool
    selections: tuple  # tuple of (root_key, relative_path, record_index)


def _summarize_record(rec, record_index, filename):
    sv = rec.get("schemaVersion")
    is_native = _is_finite_number(sv) and sv >= 3
    raw_map = rec.get("map")
    map_name = raw_map.strip() if isinstance(raw_map, str) and raw_map.strip() else "Unknown map"
    raw_match_id = rec.get("matchId")
    match_id = raw_match_id.strip() if isinstance(raw_match_id, str) and raw_match_id.strip() else None
    seat = _source_seat(rec)
    raw_outcome = rec.get("outcome")
    outcome = raw_outcome.strip() if isinstance(raw_outcome, str) and raw_outcome.strip() else None
    peace = rec.get("peaceMinutes")
    peace_minutes = int(peace) if _is_finite_number(peace) else None
    first_tick, last_tick = _record_ticks(rec, is_native)
    has_world = _record_has_world(rec)

    parsed_scores = []
    lord_name = None
    if isinstance(rec.get("scores"), list):
        for entry in rec["scores"]:
            if not isinstance(entry, dict):
                continue
            p_seat = entry.get("seat")
            if not (isinstance(p_seat, int) and not isinstance(p_seat, bool) and p_seat > 0):
                continue
            raw_name = entry.get("name")
            p_name = raw_name.strip() if isinstance(raw_name, str) and raw_name.strip() else f"Seat {p_seat}"
            p_winner = entry.get("winner") in (1, True)
            p_elim = bool(_is_finite_number(entry.get("eliminationTick")) and entry.get("eliminationTick") > 0)
            p_out = entry.get("outcome") if isinstance(entry.get("outcome"), str) and entry.get("outcome").strip() else None
            parsed_scores.append((p_seat, p_name, p_winner, p_elim, p_out))
            if p_seat == seat:
                lord_name = p_name
    if not lord_name:
        hint_seat, hint_lord = _filename_seat_hint(filename)
        if hint_lord and (hint_seat is None or hint_seat == seat):
            lord_name = hint_lord
        else:
            lord_name = f"Seat {seat}"
    return _RecordSummary(
        record_index=record_index,
        schema_version=int(sv) if _is_finite_number(sv) else None,
        is_native=is_native,
        map_name=map_name,
        match_id=match_id,
        seat=seat,
        lord_name=lord_name,
        outcome=outcome,
        first_tick=first_tick,
        last_tick=last_tick,
        peace_minutes=peace_minutes,
        has_world=has_world,
        scores=tuple(parsed_scores),
    )


def _deterministic_id(prefix, root_key, key_material):
    digest = hashlib.sha256(f"{prefix}:{root_key}:{key_material}".encode("utf-8")).hexdigest()[:16]
    return f"{prefix}-{root_key}-{digest}"


def _format_seat_coverage(recorded_seats, total_seats, *, is_legacy, source_key):
    count = len(recorded_seats)
    if count > 1:
        if total_seats > count:
            return f"{count} of {total_seats} seats recorded"
        return f"{count} seats combined"
    if source_key == "battles":
        if total_seats > 0:
            return f"{total_seats} lords · Legacy skirmish" if is_legacy else f"{total_seats} lords"
        return "Skirmish battle"
    seat_num = recorded_seats[0]
    if total_seats > 1:
        return f"Seat {seat_num} of {total_seats} recorded"
    return f"Seat {seat_num} recorded"


def _duration_seconds(first_tick, last_tick):
    return int(round(max(0, last_tick - first_tick) / float(TICKS_PER_SECOND)))


def _display_ticks(first_tick, last_tick):
    return max(0, last_tick - (0 if first_tick == 1 else first_tick))


def _iso_utc(timestamp):
    return datetime.fromtimestamp(timestamp, tz=timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def _safe_json_for_script(payload):
    return (
        json.dumps(payload, ensure_ascii=False, separators=(",", ":"))
        .replace("<", "\\u003c")
        .replace("\u2028", "\\u2028")
        .replace("\u2029", "\\u2029")
    )


def open_replays_folder(folder):
    """Ensure the live replays directory exists without crossing links and open it in Explorer."""
    target = Path(folder)
    # Verify no existing parent inside the CrusaderCaptain subtree is a reparse point.
    ancestors = []
    cur = target
    for _ in range(3):
        ancestors.append(cur)
        if cur.parent == cur:
            break
        cur = cur.parent
    for path in reversed(ancestors):
        if path.exists() and is_reparse_point(path):
            raise ReplayPathError("Refusing to open a linked replays folder.")
    target.mkdir(parents=True, exist_ok=True)
    if not target.is_dir() or is_reparse_point(target):
        raise ReplayPathError("Replays folder is not an ordinary directory.")
    if hasattr(os, "startfile"):
        os.startfile(str(target.resolve()))
    else:
        raise ReplayError("Opening folders is only supported on Windows.")
    return target.resolve()


class ReplayLibrary:
    """Thread-safe confined replay discovery, grouping, and Replay Theater renderer."""

    def __init__(self, *, live_dir=None, battles_dir=None, template_path=None):
        self.live_dir = Path(live_dir) if live_dir is not None else default_live_replays_dir()
        self.battles_dir = Path(battles_dir) if battles_dir is not None else default_battles_dir()
        self.template_path = Path(template_path) if template_path is not None else default_template_path()
        self._lock = threading.Lock()
        self._metadata_cache = {}
        self._targets = {}

    def _root_for(self, root_key):
        if root_key == "live":
            return self.live_dir
        if root_key == "battles":
            return self.battles_dir
        raise ReplayPathError("Unknown replay root: " + str(root_key))

    def _scan_root_files(self, root_key, root_dir, *, allow_subdirs):
        discovered = []
        skipped = 0
        issues = []
        if not root_dir.exists():
            return discovered, skipped, issues
        if not root_dir.is_dir() or is_reparse_point(root_dir):
            issues.append(f"Skipped {root_key} replay folder because it is linked or unreadable.")
            return discovered, skipped, issues
        root_real = root_dir.resolve()
        if is_reparse_point(root_real):
            issues.append(f"Skipped {root_key} replay folder because it is linked.")
            return discovered, skipped, issues

        candidates = []

        def walk_dir(directory, rel_prefix, depth):
            try:
                entries = sorted(os.scandir(directory), key=lambda e: e.name.casefold())
            except OSError:
                return
            for entry in entries:
                if len(candidates) >= MAX_FILES_PER_ROOT:
                    return
                name = entry.name
                if name.startswith(".") or name == "__pycache__":
                    continue
                rel = f"{rel_prefix}/{name}" if rel_prefix else name
                path = Path(entry.path)
                if is_reparse_point(path):
                    continue
                if entry.is_dir(follow_symlinks=False):
                    if allow_subdirs and depth + 1 < MAX_SCAN_DEPTH:
                        walk_dir(path, rel, depth + 1)
                    continue
                if not entry.is_file(follow_symlinks=False):
                    continue
                if _is_ignored_filename(name):
                    continue
                candidates.append(rel)

        walk_dir(root_real, "", 0)

        for rel in candidates:
            try:
                resolved = resolve_confined_replay_path(root_real, rel, max_depth=MAX_SCAN_DEPTH if allow_subdirs else 1)
                st = resolved.stat()
            except (ReplayError, OSError):
                skipped += 1
                continue
            if st.st_size == 0 or st.st_size > MAX_REPLAY_FILE_BYTES:
                skipped += 1
                continue
            cache_key = (str(resolved), st.st_mtime_ns, st.st_size)
            cached = self._metadata_cache.get(cache_key)
            if cached is not None:
                discovered.append(cached)
                continue
            try:
                text = _read_bounded_text(resolved, MAX_REPLAY_FILE_BYTES)
                payload = extract_replay_payload(text, is_json_file=resolved.suffix.lower() == ".json")
                records, is_container = extract_records(payload)
                summaries = tuple(_summarize_record(rec, idx, resolved.name) for idx, rec in enumerate(records))
                summary = _FileSummary(
                    root_key=root_key,
                    relative_path=rel,
                    filename=resolved.name,
                    stem=resolved.stem,
                    file_size=st.st_size,
                    mtime=st.st_mtime,
                    mtime_ns=st.st_mtime_ns,
                    is_container=is_container,
                    records=summaries,
                )
                self._metadata_cache[cache_key] = summary
                discovered.append(summary)
            except ReplayError:
                skipped += 1
                continue
        return discovered, skipped, issues

    def _build_match_entry(self, *, root_key, group_key_material, title, seat_selections, has_whole_match_file, targets):
        ordered = sorted(seat_selections, key=lambda item: item.summary.seat)
        is_combined = len(ordered) > 1
        is_native = all(item.summary.is_native for item in ordered)
        is_legacy = not is_native
        first_summary = ordered[0].summary
        map_name = first_summary.map_name
        match_id = first_summary.match_id if all(item.summary.match_id == first_summary.match_id for item in ordered) else None

        # Merge scores across all recorded seats (matching replay.html's prepareReplay seat-authoritative logic).
        people = {}
        score_map = {}
        seat_outcomes = {}
        recorded_set = {item.summary.seat for item in ordered}
        for item in ordered:
            rec = item.summary
            if rec.is_native and rec.outcome:
                seat_outcomes[rec.seat] = rec.outcome
                people.setdefault(rec.seat, rec.lord_name)
            for p_seat, p_name, p_winner, p_elim, p_out in rec.scores:
                existing = score_map.get(p_seat)
                if existing is None or p_seat == rec.seat:
                    score_map[p_seat] = {
                        "seat": p_seat,
                        "name": p_name,
                        "winner": p_winner,
                        "eliminated": p_elim,
                        "outcome": p_out,
                    }
                if p_name and (p_seat not in people or p_seat == rec.seat or re.fullmatch(r"Seat \d+", people[p_seat])):
                    people[p_seat] = p_name
            if rec.seat not in people or re.fullmatch(r"Seat \d+", people[rec.seat]):
                people[rec.seat] = rec.lord_name

        lords = []
        for p_seat in sorted(people):
            info = score_map.get(p_seat, {})
            p_outcome = seat_outcomes.get(p_seat) or info.get("outcome")
            lords.append({
                "seat": p_seat,
                "name": people[p_seat],
                "recorded": p_seat in recorded_set,
                "winner": bool(info.get("winner")) or p_outcome == "Frontier lord victorious",
                "eliminated": bool(info.get("eliminated")) or p_outcome == "Frontier lord eliminated",
                "outcome": p_outcome,
            })

        first_tick = min(item.summary.first_tick for item in ordered)
        last_tick = max(item.summary.last_tick for item in ordered)
        ticks = _display_ticks(first_tick, last_tick)
        duration_seconds = _duration_seconds(first_tick, last_tick)

        if is_combined:
            outcome = _merged_outcome(lords, [item.summary.outcome for item in ordered])
        else:
            winners = [p["name"] for p in lords if p["winner"]]
            if winners and first_summary.is_native:
                outcome = "Won by " + ", ".join(winners)
            else:
                outcome = first_summary.outcome or ("Won by " + ", ".join(winners) if winners else "Outcome unrecorded")

        # Unique source file sizes represented in this match (avoid double-counting container file).
        unique_files = {}
        for item in ordered:
            unique_files[(item.root_key, item.relative_path)] = item.file_size
        total_file_size = sum(unique_files.values())
        latest_mtime = max(item.mtime for item in ordered)
        peace_minutes = next((item.summary.peace_minutes for item in ordered if item.summary.peace_minutes is not None), None)

        seat_entries = []
        for item in ordered:
            seat_id = _deterministic_id("rec", item.root_key, f"{item.relative_path}#{item.record_index}")
            targets[seat_id] = _RenderTarget(
                replay_id=seat_id,
                is_combined=False,
                is_native=item.summary.is_native,
                selections=((item.root_key, item.relative_path, item.record_index),),
            )
            s_ticks = _display_ticks(item.summary.first_tick, item.summary.last_tick)
            seat_entries.append({
                "id": seat_id,
                "watchUrl": "replays/" + seat_id,
                "seat": item.summary.seat,
                "lord": people.get(item.summary.seat, item.summary.lord_name),
                "filename": item.filename,
                "relativePath": item.relative_path,
                "outcome": item.summary.outcome or "Outcome unrecorded",
                "outcomeTone": _outcome_tone(item.summary.outcome),
                "ticks": s_ticks,
                "durationSeconds": _duration_seconds(item.summary.first_tick, item.summary.last_tick),
                "fileSize": item.file_size,
                "hasWorld": item.summary.has_world,
                "fromWholeMatch": item.is_container,
            })

        if is_combined:
            match_token = _deterministic_id("match", root_key, group_key_material)
            targets[match_token] = _RenderTarget(
                replay_id=match_token,
                is_combined=True,
                is_native=is_native,
                selections=tuple((item.root_key, item.relative_path, item.record_index) for item in ordered),
            )
            primary_id = match_token
        else:
            primary_id = seat_entries[0]["id"]

        recorded_seats = [item.summary.seat for item in ordered]
        seat_coverage = _format_seat_coverage(
            recorded_seats,
            len(lords),
            is_legacy=is_legacy,
            source_key=root_key,
        )

        return {
            "id": primary_id,
            "watchUrl": "replays/" + primary_id,
            "source": root_key,
            "sourceLabel": "Live match" if root_key == "live" else "Skirmish battle",
            "title": title,
            "map": map_name,
            "matchId": match_id,
            "schemaVersion": first_summary.schema_version,
            "isLegacy": is_legacy,
            "isCombined": is_combined,
            "hasWholeMatchFile": has_whole_match_file,
            "recordedAt": _iso_utc(latest_mtime),
            "timestampEpoch": latest_mtime,
            "outcome": outcome,
            "outcomeTone": _outcome_tone(outcome),
            "ticks": ticks,
            "durationSeconds": duration_seconds,
            "fileSize": total_file_size,
            "peaceMinutes": peace_minutes,
            "seatCoverage": seat_coverage,
            "recordedSeatCount": len(ordered),
            "totalSeatCount": len(lords),
            "recordingLabel": None if (is_combined or root_key == "battles") else f"Seat {ordered[0].summary.seat} · {seat_entries[0]['lord']}",
            "filename": ordered[0].filename if not is_combined else None,
            "lords": lords,
            "seats": seat_entries,
        }

    def scan(self):
        """Scan allowed replay roots, group multi-seat matches, and return API payload."""
        with self._lock:
            live_files, live_skipped, live_issues = self._scan_root_files("live", self.live_dir, allow_subdirs=True)
            battles_files, battles_skipped, battles_issues = self._scan_root_files("battles", self.battles_dir, allow_subdirs=False)

            # Evict stale metadata cache entries no longer on disk.
            active_keys = set()
            for f in live_files + battles_files:
                try:
                    resolved = resolve_confined_replay_path(self._root_for(f.root_key), f.relative_path)
                    active_keys.add((str(resolved), f.mtime_ns, f.file_size))
                except ReplayError:
                    pass
            if len(self._metadata_cache) > len(active_keys) + 64:
                self._metadata_cache = {k: v for k, v in self._metadata_cache.items() if k in active_keys}

            targets = {}
            matches = []

            # Group records sharing a matchId (same root, map, and clock schema).
            grouped = {}
            grouped_whole_flags = {}
            standalone_files = []

            for fsum in live_files + battles_files:
                # Check if all records in this file have a shared matchId suitable for grouping.
                if fsum.records and all(rec.match_id for rec in fsum.records):
                    for rec in fsum.records:
                        gkey = (fsum.root_key, rec.match_id.casefold(), rec.map_name, rec.is_native)
                        bucket = grouped.setdefault(gkey, {})
                        if fsum.is_container:
                            grouped_whole_flags[gkey] = True
                        candidate = _SeatSelection(
                            root_key=fsum.root_key,
                            relative_path=fsum.relative_path,
                            filename=fsum.filename,
                            file_size=fsum.file_size,
                            mtime=fsum.mtime,
                            mtime_ns=fsum.mtime_ns,
                            is_container=fsum.is_container,
                            record_index=rec.record_index,
                            summary=rec,
                        )
                        existing = bucket.get(rec.seat)
                        if existing is None:
                            bucket[rec.seat] = candidate
                        else:
                            # Prefer higher tick coverage, then newer mtime, then standalone file over container.
                            cand_rank = (rec.last_tick, fsum.mtime_ns, 0 if fsum.is_container else 1)
                            prev_rank = (existing.summary.last_tick, existing.mtime_ns, 0 if existing.is_container else 1)
                            if cand_rank > prev_rank:
                                bucket[rec.seat] = candidate
                else:
                    standalone_files.append(fsum)

            for gkey, seat_map in grouped.items():
                root_key, match_id_lower, map_name, is_native = gkey
                selections = list(seat_map.values())
                title = map_name
                matches.append(self._build_match_entry(
                    root_key=root_key,
                    group_key_material=f"{match_id_lower}|{map_name}|{int(is_native)}",
                    title=title,
                    seat_selections=selections,
                    has_whole_match_file=bool(grouped_whole_flags.get(gkey)),
                    targets=targets,
                ))

            for fsum in standalone_files:
                # Deduplicate by seat within a multi-recording container without matchId.
                seat_map = {}
                for rec in fsum.records:
                    candidate = _SeatSelection(
                        root_key=fsum.root_key,
                        relative_path=fsum.relative_path,
                        filename=fsum.filename,
                        file_size=fsum.file_size,
                        mtime=fsum.mtime,
                        mtime_ns=fsum.mtime_ns,
                        is_container=fsum.is_container,
                        record_index=rec.record_index,
                        summary=rec,
                    )
                    prev = seat_map.get(rec.seat)
                    if prev is None or rec.last_tick > prev.summary.last_tick:
                        seat_map[rec.seat] = candidate
                selections = list(seat_map.values())
                if not selections:
                    continue
                first_map = selections[0].summary.map_name
                title = fsum.stem if fsum.root_key == "battles" else first_map
                matches.append(self._build_match_entry(
                    root_key=fsum.root_key,
                    group_key_material=fsum.relative_path,
                    title=title,
                    seat_selections=selections,
                    has_whole_match_file=fsum.is_container,
                    targets=targets,
                ))

            # Sort live matches first (newest recorded first), then skirmish battles (newest / alphabetical).
            matches.sort(key=lambda m: (
                0 if m["source"] == "live" else 1,
                -m["timestampEpoch"],
                m["title"].casefold(),
                m["id"],
            ))

            self._targets = targets
            template_ok = self.template_path.is_file() and not is_reparse_point(self.template_path)
            issues = live_issues + battles_issues
            if not template_ok:
                issues.append("Replay Theater template (Mods/PlayerSkirmish/replay.html) is missing.")

            live_count = sum(1 for m in matches if m["source"] == "live")
            battles_count = sum(1 for m in matches if m["source"] == "battles")
            return {
                "replays": matches,
                "counts": {
                    "all": len(matches),
                    "live": live_count,
                    "battles": battles_count,
                },
                "liveFolder": str(self.live_dir),
                "liveFolderExists": self.live_dir.is_dir() and not is_reparse_point(self.live_dir),
                "battlesFolder": str(self.battles_dir),
                "battlesFolderExists": self.battles_dir.is_dir() and not is_reparse_point(self.battles_dir),
                "templateAvailable": template_ok,
                "skippedCount": live_skipped + battles_skipped,
                "issues": issues,
            }

    def _load_template(self):
        if is_reparse_point(self.template_path) or not self.template_path.is_file():
            raise ReplayNotFoundError("Replay Theater template is missing.")
        template = _read_bounded_text(self.template_path, MAX_TEMPLATE_BYTES)
        if template.count("__MATCH_DATA__") != 1:
            raise ReplayFormatError("Replay Theater template has an invalid match data slot.")
        return template

    def render_replay(self, replay_id):
        """Render any discovered single, legacy, or combined replay into the latest replay.html."""
        if not isinstance(replay_id, str) or not REPLAY_ID_RE.fullmatch(replay_id):
            raise ReplayNotFoundError("Unknown replay.")
        with self._lock:
            target = self._targets.get(replay_id)
        if target is None:
            self.scan()
            with self._lock:
                target = self._targets.get(replay_id)
        if target is None:
            raise ReplayNotFoundError("Replay not found.")

        loaded_files = {}
        cumulative_bytes = 0
        selected_records = []

        for root_key, relative_path, record_index in target.selections:
            cache_key = (root_key, relative_path)
            if cache_key not in loaded_files:
                root_dir = self._root_for(root_key)
                max_depth = MAX_SCAN_DEPTH if root_key == "live" else 1
                resolved = resolve_confined_replay_path(root_dir, relative_path, max_depth=max_depth)
                raw_bytes = _read_bounded_bytes(resolved, MAX_REPLAY_FILE_BYTES)
                cumulative_bytes += len(raw_bytes)
                if cumulative_bytes > MAX_COMBINED_RENDER_BYTES:
                    raise ReplayTooLargeError("Combined replay exceeds the maximum allowed size.")
                try:
                    text = raw_bytes.decode("utf-8-sig")
                except UnicodeDecodeError as exc:
                    raise ReplayFormatError("Replay file is not valid UTF-8.") from exc
                payload = extract_replay_payload(text, is_json_file=resolved.suffix.lower() == ".json")
                records, _ = extract_records(payload)
                loaded_files[cache_key] = records
            records = loaded_files[cache_key]
            if not (0 <= record_index < len(records)):
                raise ReplayNotFoundError("Requested seat recording is no longer present.")
            selected_records.append(records[record_index])

        if not selected_records:
            raise ReplayNotFoundError("Replay contains no records.")

        if target.is_combined and len(selected_records) > 1:
            # Verify prepareReplay group invariants before combining.
            first = selected_records[0]
            first_map = first.get("map")
            first_native = _is_finite_number(first.get("schemaVersion")) and first["schemaVersion"] >= 3
            seen_seats = set()
            for rec in selected_records:
                if rec.get("map") != first_map:
                    raise ReplayFormatError("Combined seat recordings reference different maps.")
                rec_native = _is_finite_number(rec.get("schemaVersion")) and rec["schemaVersion"] >= 3
                if rec_native != first_native:
                    raise ReplayFormatError("Combined seat recordings mix legacy and native schemas.")
                if first_native and (not first.get("matchId") or rec.get("matchId") != first.get("matchId")):
                    raise ReplayFormatError("Combined seat recordings have mismatched match IDs.")
                seat = _source_seat(rec)
                if seat in seen_seats:
                    raise ReplayFormatError("Duplicate seat in combined replay.")
                seen_seats.add(seat)
            output_payload = (
                {"schemaVersion": 3, "recordings": selected_records}
                if first_native
                else {"recordings": selected_records}
            )
        else:
            output_payload = selected_records[0]

        serialized = _safe_json_for_script(output_payload)
        if len(serialized.encode("utf-8")) > MAX_COMBINED_RENDER_BYTES:
            raise ReplayTooLargeError("Rendered replay exceeds the maximum allowed size.")
        template = self._load_template()
        head, tail = template.split("__MATCH_DATA__", 1)
        if 'rel="icon"' not in head and "</title>" in head:
            head = head.replace("</title>", '</title><link rel="icon" href="data:,">', 1)
        return (head + serialized + tail).encode("utf-8")
