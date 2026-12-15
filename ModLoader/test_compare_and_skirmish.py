"""Unit tests for A/B Replay Comparison and 1-Click Local Skirmish Launcher."""
from contextlib import ExitStack, contextmanager
import http.client
import io
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import threading
import time
import unittest
from unittest.mock import patch

from app import LibraryWindow, LocalServer
from manager import DATA, GAME_EXE, Installation
import replays
from replays import MAX_COMPARE_POINTS, ReplayLibrary, ReplayPathError, publish_replay_html
from Shared import headless
import skirmish
from skirmish import SkirmishManager, validate_skirmish_config


def _wrap_replay_html(payload):
    raw = json.dumps(payload).replace("<", "\\u003c")
    return (
        "<!doctype html><html><head><title>Replay Theater</title></head><body>"
        '<script id="data" type="application/json">'
        + raw
        + "</script><script>/* viewer */</script></body></html>"
    )


def _v3_replay(
    *,
    match_id,
    seat=1,
    lord="The Copper Rider",
    opponent="The Iron Warden",
    map_name="Crater Lake",
    seed=1234,
    commit=None,
    outcome="The Copper Rider defeated",
    survival_tick=10000,
    recruits=25,
    buildings_lost=8,
    stone_produced=400,
    iron_produced=120,
    gold_series=((0, 2000), (5000, 1200), (10000, 350)),
    food_series=((0, 50), (5000, 90), (10000, 15)),
    pop_series=((0, 8), (5000, 42), (10000, 20)),
    army_peak=30,
    masonry_tiles=12,
):
    samples = []
    for idx, (tick, gold) in enumerate(gold_series):
        food = food_series[min(idx, len(food_series) - 1)][1]
        pop = pop_series[min(idx, len(pop_series) - 1)][1]
        frac = (idx + 1) / float(len(gold_series))
        samples.append({
            "seat": seat,
            "tick": tick,
            "gold": gold,
            "food": food,
            "population": pop,
            "housing": pop + 10,
            "counters": {
                "stoneProduced": int(round(stone_produced * frac)),
                "ironProduced": int(round(iron_produced * frac)),
                "foodProduced": 200,
                "woodProduced": 300,
            },
        })

    # Build tactical chunk with initial units and mid-match peak + late casualties.
    init_units = [[seat, 55, 100, 100, 1]]  # Lord (excluded from army count)
    for i in range(1, 6):
        init_units.append([seat, 22, 100 + i, 100, 100 + i])
    mid_upserts = [[seat, 23, 110 + i, 110, 200 + i] for i in range(1, army_peak - 4)]
    late_removed = [200 + i for i in range(1, max(2, (army_peak - 5) // 2))]

    masonry_changes = []
    for i in range(masonry_tiles):
        masonry_changes.append([2000 + i * 50, seat, -25, 300 + i, 300, 40, -1])
    # Destroy 2 tiles near the end to verify standing count drops.
    if masonry_tiles >= 2:
        masonry_changes.append([survival_tick - 500, seat, 0, 300, 300, 0, -1])
        masonry_changes.append([survival_tick - 500, seat, 0, 301, 300, 0, -1])

    rec = {
        "schemaVersion": 3,
        "matchId": match_id,
        "recordingSeat": seat,
        "battlefieldSeat": seat,
        "map": map_name,
        "seed": seed,
        "tick": survival_tick,
        "nativeTick": survival_tick,
        "clockMap": [[1, 1]],
        "peaceMinutes": 10,
        "goldPerSeat": 2000,
        "outcome": outcome,
        "peakArmy": army_peak,
        "scores": [
            {
                "seat": seat,
                "name": lord,
                "winner": 1 if "victorious" in outcome.lower() else 0,
                "eliminationTick": survival_tick if "defeated" in outcome.lower() or "eliminated" in outcome.lower() else 0,
                "recruits": recruits,
                "buildingsLost": buildings_lost,
            },
            {
                "seat": 2 if seat == 1 else 1,
                "name": opponent,
                "winner": 0 if "victorious" in outcome.lower() else 1,
                "eliminationTick": survival_tick if "victorious" in outcome.lower() else 0,
                "recruits": 40,
                "buildingsLost": 5,
            },
        ],
        "tactical": {
            "chunks": [
                {
                    "tick": 100,
                    "units": init_units,
                    "samples": [
                        {"tick": survival_tick // 2, "upsert": mid_upserts, "removed": []},
                        {"tick": survival_tick, "upsert": [], "removed": late_removed},
                    ],
                }
            ]
        },
        "masonryChanges": masonry_changes,
        "frames": [
            {"tick": 1, "nativeTick": 1, "troops": init_units, "buildings": [[seat, 41, 100, 100]]},
            {"tick": 600, "nativeTick": 600, "troops": init_units, "buildings": [[seat, 41, 100, 100]]},
            {"tick": 1200, "nativeTick": 1200, "troops": init_units, "buildings": [[seat, 41, 100, 100]]},
        ],
        "economy": {"samples": samples},
    }
    if commit is not None:
        rec["commit"] = commit
    return rec


class FakeProcess:
    """Deterministic fake subprocess for testing SkirmishManager lifecycle & cancel."""

    def __init__(self, *, lines=(), returncode=0, gate=None, on_start=None, on_kill=None):
        self._lines = list(lines)
        self._returncode = returncode
        self._gate = gate
        self._on_start = on_start
        self._on_kill = on_kill
        self._killed = threading.Event()
        self._done = threading.Event()
        self.returncode = None
        self.stdout = self._iter_lines()

    def _iter_lines(self):
        if self._on_start is not None:
            self._on_start()
        for line in self._lines:
            if self._killed.is_set():
                return
            yield line + "\n"
        if self._gate is not None:
            deadline = time.monotonic() + 10.0
            while not self._gate.is_set() and not self._killed.is_set():
                if time.monotonic() >= deadline:
                    break
                time.sleep(0.01)

    def poll(self):
        return self.returncode

    def kill(self):
        self._killed.set()
        if self._on_kill is not None:
            self._on_kill()

    def wait(self, timeout=10.0):
        if self._gate is not None and not self._killed.is_set():
            self._gate.wait(timeout=10.0 if timeout is None else timeout)
        self.returncode = -9 if self._killed.is_set() else self._returncode
        self._done.set()
        return self.returncode


class ReplayCompareAndSkirmishTests(unittest.TestCase):
    def setUp(self):
        stack = ExitStack()
        self.addCleanup(stack.close)
        # Keep test temp strictly on D: on Windows (matching project storage layout rule).
        base_tmp = Path("D:\\tmp") if os.name == "nt" and Path("D:\\").exists() else None
        if base_tmp is not None:
            base_tmp.mkdir(parents=True, exist_ok=True)
        self.root = Path(stack.enter_context(tempfile.TemporaryDirectory(prefix="cml-cmp-skirmish-", dir=base_tmp))).resolve()
        game = self.root / "game"
        managed = game / DATA / "Managed"
        plugins = game / DATA / "Plugins" / "x86_64"
        managed.mkdir(parents=True)
        plugins.mkdir(parents=True)
        (game / GAME_EXE).touch()
        (managed / "Assembly-CSharp.dll").touch()
        (plugins / "CrusaderDE.dll").write_bytes(b"fake-native")
        self.install = Installation(game, self.root / "profile")
        self.live_replays_dir = self.root / "replays"
        self.battles_dir = self.root / "battles"
        self.scratch_dir = self.root / "scratch"
        self.replay_library = ReplayLibrary(live_dir=self.live_replays_dir, battles_dir=self.battles_dir)
        self.skirmish_manager = SkirmishManager(
            self.replay_library,
            scratch_root=self.scratch_dir,
            ram_checker=lambda: 8 * 1024**3,
        )
        self.server = stack.enter_context(
            LocalServer(
                LibraryWindow(
                    self.install,
                    replay_library=self.replay_library,
                    skirmish_manager=self.skirmish_manager,
                )
            )
        )
        thread = threading.Thread(target=self.server.serve_forever, daemon=True)
        thread.start()
        stack.callback(thread.join, 5.0)
        stack.callback(self.server.shutdown)

    def request_full(self, method, route, body=None, headers=None):
        connection = http.client.HTTPConnection(self.server.host_port, timeout=5)
        try:
            headers = headers or {}
            payload = json.dumps(body) if body is not None else None
            connection.request(method, route, body=payload, headers=headers)
            resp = connection.getresponse()
            data = resp.read()
            resp_headers = {k.lower(): v for k, v in resp.getheaders()}
            if "application/json" in resp.getheader("Content-Type", ""):
                data = json.loads(data)
            return resp.status, data, resp_headers
        finally:
            connection.close()

    def request(self, method, route, body=None, headers=None):
        status, data, _ = self.request_full(method, route, body=body, headers=headers)
        return status, data

    def action(self, name, **kwargs):
        return self.request(
            "POST",
            self.server.prefix + "api/action",
            dict(action=name, **kwargs),
            {"Origin": self.server.origin, "Content-Type": "application/json"},
        )

    def _wait_skirmish_done(self, timeout=5.0):
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            status, payload = self.request("GET", self.server.prefix + "api/skirmish")
            self.assertEqual(status, 200)
            if not payload["active"]:
                return payload
            time.sleep(0.02)
        self.fail("Timed out waiting for skirmish to reach a terminal state.")

    # ---------- A/B Replay Compare Tests ----------

    def test_compare_v3_replays_extracts_all_curves_summaries_and_deltas(self):
        self.live_replays_dir.mkdir(parents=True)
        rec_a = _v3_replay(
            match_id="aaaa" * 8,
            seat=1,
            lord="The Copper Rider",
            map_name="Crater Lake",
            seed=1234,
            outcome="The Copper Rider defeated",
            survival_tick=10000,
            recruits=20,
            buildings_lost=12,
            stone_produced=400,
            iron_produced=100,
            gold_series=((0, 2000), (5000, 1400), (10000, 200)),
            food_series=((0, 40), (5000, 80), (10000, 10)),
            pop_series=((0, 10), (5000, 35), (10000, 18)),
            army_peak=25,
            masonry_tiles=10,
        )
        rec_b = _v3_replay(
            match_id="bbbb" * 8,
            seat=1,
            lord="The Copper Rider",
            map_name="Crater Lake",
            seed=1234,
            commit="7c8d9e18",
            outcome="The Copper Rider victorious",
            survival_tick=14000,
            recruits=36,
            buildings_lost=4,
            stone_produced=650,
            iron_produced=220,
            gold_series=((0, 2000), (7000, 2600), (14000, 1900)),
            food_series=((0, 40), (7000, 120), (14000, 95)),
            pop_series=((0, 10), (7000, 58), (14000, 52)),
            army_peak=42,
            masonry_tiles=24,
        )
        file_a = self.live_replays_dir / "2026-12-13_Crater Lake_Copper_1963ba26.html"
        file_b = self.live_replays_dir / "2026-12-13_Crater Lake_Copper_post.html"
        file_a.write_text(_wrap_replay_html(rec_a), encoding="utf-8")
        file_b.write_text(_wrap_replay_html(rec_b), encoding="utf-8")
        before_a = file_a.read_bytes()
        before_b = file_b.read_bytes()

        status, listing = self.request("GET", self.server.prefix + "api/replays")
        self.assertEqual(status, 200)
        by_file = {m["filename"]: m for m in listing["replays"]}
        id_a = by_file[file_a.name]["id"]
        id_b = by_file[file_b.name]["id"]

        cmp_status, cmp_data, headers = self.request_full(
            "GET", f"{self.server.prefix}api/replays/compare?a={id_a}&b={id_b}"
        )
        self.assertEqual(cmp_status, 200)
        self.assertEqual(headers["cache-control"], "no-store")
        self.assertEqual(headers["x-content-type-options"], "nosniff")

        # Verify metadata (filename short-hex commit fallback for A, explicit commit for B).
        self.assertEqual(cmp_data["a"]["commit"], "1963ba26")
        self.assertEqual(cmp_data["b"]["commit"], "7c8d9e18")
        self.assertEqual(cmp_data["a"]["seed"], 1234)
        self.assertEqual(cmp_data["b"]["seed"], 1234)
        self.assertEqual(cmp_data["a"]["map"], "Crater Lake")
        self.assertEqual(cmp_data["maxTick"], 14000)

        # Verify all 6 normalized time-series curves exist and have valid shapes.
        self.assertEqual(cmp_data["metrics"], ["gold", "food", "population", "army", "recruits", "masonry"])
        for side_key in ("a", "b"):
            for metric in ("gold", "food", "population", "army", "recruits", "masonry"):
                pts = cmp_data[side_key]["series"][metric]
                self.assertTrue(pts, f"Expected non-empty {metric} series on {side_key}")
                self.assertTrue(cmp_data[side_key]["seriesMeta"][metric]["available"])
                ticks = [p[0] for p in pts]
                self.assertEqual(ticks, sorted(ticks))
            rec_pts = cmp_data[side_key]["series"]["recruits"]
            rec_vals = [p[1] for p in rec_pts]
            self.assertEqual(rec_vals, sorted(rec_vals), f"Cumulative recruits curve must be monotonic on {side_key}: {rec_pts}")

        # Verify headline summaries & B-minus-A deltas.
        self.assertEqual(cmp_data["a"]["summary"]["survivalTick"], 10000)
        self.assertEqual(cmp_data["b"]["summary"]["survivalTick"], 14000)
        self.assertEqual(cmp_data["deltas"]["survivalTick"], {"a": 10000, "b": 14000, "delta": 4000, "pct": 40.0})
        self.assertEqual(cmp_data["deltas"]["recruits"], {"a": 20, "b": 36, "delta": 16, "pct": 80.0})
        self.assertEqual(cmp_data["deltas"]["buildingsLost"], {"a": 12, "b": 4, "delta": -8, "pct": -66.7})
        self.assertEqual(cmp_data["deltas"]["stoneProduced"], {"a": 400, "b": 650, "delta": 250, "pct": 62.5})
        self.assertEqual(cmp_data["deltas"]["ironProduced"], {"a": 100, "b": 220, "delta": 120, "pct": 120.0})
        self.assertEqual(cmp_data["deltas"]["peakArmy"], {"a": 25, "b": 42, "delta": 17, "pct": 68.0})
        self.assertEqual(cmp_data["deltas"]["peakMasonry"], {"a": 10, "b": 24, "delta": 14, "pct": 140.0})
        self.assertEqual(cmp_data["a"]["summary"]["finalMasonry"], 8)
        self.assertEqual(cmp_data["b"]["summary"]["finalMasonry"], 22)

        # 1-click watchUrl opens both replays directly in Replay Theater.
        self.assertEqual(self.request("GET", self.server.prefix + cmp_data["a"]["watchUrl"])[0], 200)
        self.assertEqual(self.request("GET", self.server.prefix + cmp_data["b"]["watchUrl"])[0], 200)

        # Strictly read-only: files untouched.
        self.assertEqual(file_a.read_bytes(), before_a)
        self.assertEqual(file_b.read_bytes(), before_b)

    def test_compare_legacy_replays_and_peak_preserving_downsampling(self):
        self.battles_dir.mkdir(parents=True)
        # 600 frames with a sharp mid-match spike (gold=9999 at tick 3000) and trough (gold=5 at tick 4000).
        frames_a = []
        for i in range(600):
            tick = i * 10
            gold = 9999 if tick == 3000 else (5 if tick == 4000 else 500 + (i % 50))
            troops = [[1, 22, 10, 10]] * (35 if tick == 3000 else 6)
            frames_a.append({"tick": tick, "gold": gold, "food": 40 + (i % 20), "population": 24, "troops": troops, "buildings": []})
        legacy_a = {
            "map": "Border Patrol",
            "seed": 42,
            "tick": 5990,
            "outcome": "Captain victorious",
            "captainRecruited": 48,
            "captainBuildingsLost": 3,
            "ironProduced": 75,
            "peakArmy": 35,
            "scores": [{"seat": 1, "name": "The Captain", "winner": 1, "recruits": 48, "buildingsLost": 3}],
            "frames": frames_a,
        }
        legacy_b = {
            "map": "Border Patrol",
            "seed": 42,
            "tick": 3000,
            "outcome": "Captain defeated",
            "captainRecruited": 18,
            "captainBuildingsLost": 15,
            "ironProduced": 20,
            "peakArmy": 14,
            "scores": [{"seat": 1, "name": "The Captain", "eliminationTick": 3000, "recruits": 18, "buildingsLost": 15}],
            "frames": [
                {"tick": 0, "gold": 2000, "food": 40, "population": 10, "troops": [[1, 22, 10, 10]] * 4},
                {"tick": 1500, "gold": 900, "food": 20, "population": 20, "troops": [[1, 22, 10, 10]] * 14},
                {"tick": 3000, "gold": 10, "food": 0, "population": 8, "troops": []},
            ],
            "reviews": [
                {"tick": 1500, "widenedWallTiles": 6, "dugMoatTiles": 4},
            ],
        }
        (self.battles_dir / "Dense legacy.html").write_text(_wrap_replay_html(legacy_a), encoding="utf-8")
        (self.battles_dir / "Short legacy.html").write_text(_wrap_replay_html(legacy_b), encoding="utf-8")

        _, listing = self.request("GET", self.server.prefix + "api/replays")
        by_title = {m["title"]: m["id"] for m in listing["replays"]}
        status, data = self.request(
            "GET", f"{self.server.prefix}api/replays/compare?a={by_title['Dense legacy']}&b={by_title['Short legacy']}"
        )
        self.assertEqual(status, 200)

        # Downsampling caps length at MAX_COMPARE_POINTS while preserving exact endpoints, peak, and trough!
        gold_a = data["a"]["series"]["gold"]
        self.assertLessEqual(len(gold_a), MAX_COMPARE_POINTS)
        self.assertEqual(gold_a[0][0], 0)
        self.assertEqual(gold_a[-1][0], 5990)
        self.assertEqual(max(pt[1] for pt in gold_a), 9999)
        self.assertEqual(min(pt[1] for pt in gold_a), 5)

        # Masonry unavailable on A (empty), falls back to reviews on B (6+4=10).
        self.assertFalse(data["a"]["seriesMeta"]["masonry"]["available"])
        self.assertTrue(data["b"]["seriesMeta"]["masonry"]["available"])
        self.assertEqual(data["b"]["summary"]["peakMasonry"], 10)
        self.assertIsNone(data["deltas"]["peakMasonry"]["delta"])

        # Recruits curve estimated on legacy without serials, headline uses exact score.
        self.assertEqual(data["a"]["seriesMeta"]["recruits"]["source"], "army_increases")
        self.assertEqual(data["a"]["summary"]["recruits"], 48)
        self.assertEqual(data["b"]["summary"]["recruits"], 18)
        self.assertEqual(data["deltas"]["recruits"]["delta"], -30)

    def test_compare_combined_multiseat_seat_selection(self):
        self.live_replays_dir.mkdir(parents=True)
        match_id = "12345678" * 4
        s2 = _v3_replay(match_id=match_id, seat=2, lord="The Copper Rider", survival_tick=8000, recruits=30, stone_produced=500)
        s3 = _v3_replay(match_id=match_id, seat=3, lord="The Bellfounder", survival_tick=8200, recruits=45, stone_produced=900)
        s3["scores"] = [
            {"seat": 2, "name": "The Copper Rider", "recruits": 30, "buildingsLost": 2},
            {"seat": 3, "name": "The Bellfounder", "winner": 1, "recruits": 45, "buildingsLost": 1},
        ]
        s2["scores"] = s3["scores"]
        (self.live_replays_dir / f"Crater Lake_seat-2_{match_id}.json").write_text(json.dumps(s2), encoding="utf-8")
        (self.live_replays_dir / f"Crater Lake_seat-3_{match_id}.json").write_text(json.dumps(s3), encoding="utf-8")

        solo = _v3_replay(match_id="99999999" * 4, seat=1, lord="The Salt Widow", survival_tick=7000, recruits=22)
        (self.live_replays_dir / "solo.json").write_text(json.dumps(solo), encoding="utf-8")

        _, listing = self.request("GET", self.server.prefix + "api/replays")
        combined = next(m for m in listing["replays"] if m["isCombined"])
        single = next(m for m in listing["replays"] if not m["isCombined"])

        status, data = self.request(
            "GET", f"{self.server.prefix}api/replays/compare?a={combined['id']}&b={single['id']}&seatA=3"
        )
        self.assertEqual(status, 200)
        self.assertEqual(data["a"]["seat"], 3)
        self.assertEqual(data["a"]["lord"], "The Bellfounder")
        self.assertEqual(data["a"]["summary"]["recruits"], 45)
        self.assertEqual(data["a"]["summary"]["stoneProduced"], 900)

        # Invalid seat rejected cleanly with 400.
        self.assertEqual(
            self.request("GET", f"{self.server.prefix}api/replays/compare?a={combined['id']}&b={single['id']}&seatA=99")[0],
            400,
        )
        self.assertEqual(
            self.request("GET", f"{self.server.prefix}api/replays/compare?a={combined['id']}&b={single['id']}&seatA=abc")[0],
            400,
        )

    def test_compare_security_guards_bad_ids_malformed_json_and_oversized(self):
        self.live_replays_dir.mkdir(parents=True)
        path_a = self.live_replays_dir / "good_a.json"
        path_b = self.live_replays_dir / "good_b.json"
        path_a.write_text(json.dumps(_v3_replay(match_id="1111" * 8)), encoding="utf-8")
        path_b.write_text(json.dumps(_v3_replay(match_id="2222" * 8)), encoding="utf-8")

        _, listing = self.request("GET", self.server.prefix + "api/replays")
        id_a, id_b = listing["replays"][0]["id"], listing["replays"][1]["id"]

        # Host & prefix guards.
        self.assertEqual(self.request("GET", f"/api/replays/compare?a={id_a}&b={id_b}")[0], 404)
        self.assertEqual(
            self.request("GET", f"{self.server.prefix}api/replays/compare?a={id_a}&b={id_b}", headers={"Host": "evil.local"})[0],
            404,
        )

        # Query validation guards.
        self.assertEqual(self.request("GET", f"{self.server.prefix}api/replays/compare")[0], 400)
        self.assertEqual(self.request("GET", f"{self.server.prefix}api/replays/compare?a={id_a}")[0], 400)
        self.assertEqual(self.request("GET", f"{self.server.prefix}api/replays/compare?a={id_a}&b={id_a}")[0], 400)
        self.assertEqual(self.request("GET", f"{self.server.prefix}api/replays/compare?a={id_a}&a={id_b}&b={id_b}")[0], 400)

        # Traversal & unknown replay IDs -> 404.
        for bad in ("../app.py", "rec-live-0000000000000000", "not-valid"):
            self.assertEqual(self.request("GET", f"{self.server.prefix}api/replays/compare?a={bad}&b={id_b}")[0], 404)

        # Mutate B into malformed JSON / unpaired surrogate / NaN / deep nesting -> HTTP 422 (never 500).
        for bad_body in (
            '{"frames":[],"tick":Infinity}',
            '{"frames":[],"tick":1e400}',
            '{"map":"Bad \\ud800 Map","frames":[]}',
            '{"frames":' + "[" * 10000 + "]" * 10000 + "}",
        ):
            with self.subTest(bad_prefix=bad_body[:32]):
                path_b.write_text(bad_body, encoding="utf-8")
                status, err = self.request("GET", f"{self.server.prefix}api/replays/compare?a={id_a}&b={id_b}")
                self.assertEqual(status, 422)
                self.assertIn("error", err)

        # Truthy non-dict tactical field must never raise AttributeError / HTTP 500.
        non_dict_tactical = _v3_replay(match_id="2222" * 8)
        non_dict_tactical["tactical"] = "bad"
        path_b.write_text(json.dumps(non_dict_tactical), encoding="utf-8")
        status_tact, data_tact = self.request("GET", f"{self.server.prefix}api/replays/compare?a={id_a}&b={id_b}")
        self.assertEqual(status_tact, 200)
        self.assertIn("series", data_tact["b"])

        # Oversized compare total -> HTTP 413.
        path_b.write_text(json.dumps(_v3_replay(match_id="2222" * 8)), encoding="utf-8")
        with patch.object(replays, "MAX_COMPARE_TOTAL_BYTES", 512):
            status, err = self.request("GET", f"{self.server.prefix}api/replays/compare?a={id_a}&b={id_b}")
            self.assertEqual(status, 413)
            self.assertIn("size", err["error"].lower())

        # Post-discovery reparse swap TOCTOU -> HTTP 404.
        real_is_reparse = replays.is_reparse_point
        with patch.object(replays, "is_reparse_point", side_effect=lambda p: Path(p).name == "good_b.json" or real_is_reparse(p)):
            self.assertEqual(self.request("GET", f"{self.server.prefix}api/replays/compare?a={id_a}&b={id_b}")[0], 404)

    # ---------- 1-Click Local Skirmish Launcher Tests ----------

    def test_skirmish_input_validation_enforces_strict_allowlists_and_security(self):
        # Unauthorized GET/POST rejected.
        self.assertEqual(self.request("GET", "/api/skirmish")[0], 404)
        self.assertEqual(self.request("GET", self.server.prefix + "api/skirmish", headers={"Host": "evil.local"})[0], 404)
        self.assertEqual(
            self.request(
                "POST",
                self.server.prefix + "api/action",
                {"action": "skirmish-start"},
                {"Origin": "https://evil.local", "Content-Type": "application/json"},
            )[0],
            403,
        )

        # Allowlist rejections.
        bad_payloads = [
            {"map": "../Evil"},
            {"map": "Border Patrol; calc.exe"},
            {"frontierLord": "The Wolf"},
            {"frontierLord": "--interactive"},
            {"opponents": 0},
            {"opponents": 4},
            {"opponents": True},
            {"opponents": "1; whoami"},
            {"startingGold": 5000},
            {"startingGold": True},
            {"peaceMinutes": -1},
            {"peaceMinutes": 61},
            {"peaceMinutes": True},
            {"seed": "abc"},
            {"seed": True},
            {"seed": 2147483648},
            {"seed": -2147483649},
            {"seed": "1234; echo hi"},
            {"ticks": 100},
            {"ticks": 9999999},
            {"prebuilt": "yes"},
        ]
        for bad in bad_payloads:
            with self.subTest(bad=bad):
                status, data = self.action("skirmish-start", **bad)
                self.assertEqual(status, 400)
                self.assertIn("error", data)

        # Valid config with blank seed generates a valid 32-bit seed; negative seed also accepted.
        cfg_rand = validate_skirmish_config({"map": "Crater Lake", "frontierLord": "The Salt Widow", "opponents": 2, "startingGold": 10000, "peaceMinutes": 15, "seed": ""})
        self.assertEqual(cfg_rand.map_name, "Crater Lake")
        self.assertEqual(cfg_rand.frontier_lord, "The Salt Widow")
        self.assertEqual(cfg_rand.opponents, 2)
        self.assertEqual(cfg_rand.starting_gold, 10000)
        self.assertEqual(cfg_rand.peace_minutes, 15)
        self.assertTrue(1 <= cfg_rand.seed <= 2147483647)

        cfg_neg = validate_skirmish_config({"seed": "-42"})
        self.assertEqual(cfg_neg.seed, -42)

        # RAM floor check rejects cleanly before spawning.
        self.skirmish_manager._ram_checker = lambda: 1024**3  # 1 GiB < 2.5 GiB floor
        status, err = self.action("skirmish-start", map="Border Patrol", frontierLord="The Copper Rider")
        self.assertEqual(status, 400)
        self.assertIn("ram", err["error"].lower())

        # Missing CrusaderDE.dll rejected cleanly.
        self.skirmish_manager._ram_checker = lambda: 8 * 1024**3
        (self.install.game / DATA / "Plugins" / "x86_64" / "CrusaderDE.dll").unlink()
        status, err = self.action("skirmish-start", map="Border Patrol", frontierLord="The Copper Rider")
        self.assertEqual(status, 400)
        self.assertIn("crusaderde.dll", err["error"].lower())

    def test_skirmish_lifecycle_d_scratch_and_atomic_publish(self):
        captured = {}
        generated_payload = _v3_replay(
            match_id="abcdef01" * 4,
            seat=1,
            lord="The Bellfounder",
            map_name="Crater Lake",
            seed=777,
            outcome="The Bellfounder victorious",
            survival_tick=9200,
        )

        @contextmanager
        def fake_runner(command, *, cwd, env, stdout=None, stderr=None):
            captured["command"] = list(command)
            captured["cwd"] = Path(cwd)
            captured["env"] = dict(env)
            replay_idx = command.index("--replay") + 1
            replay_out = Path(command[replay_idx])
            report_idx = command.index("--report") + 1
            report_out = Path(command[report_idx])

            def produce():
                replay_out.write_text(_wrap_replay_html(generated_payload), encoding="utf-8")
                report_out.write_text(json.dumps(generated_payload), encoding="utf-8")

            proc = FakeProcess(
                lines=[
                    "Frontier authority: offline simulation seat 1, mode autonomous benchmark.",
                    "Crater Lake | The Bellfounder vs The Iron Warden, The Kestrel | seed 777",
                    f"Replay saved to {replay_out}",
                ],
                returncode=0,
                on_start=produce,
            )
            yield proc

        self.skirmish_manager._process_runner = fake_runner

        status, start_resp = self.action(
            "skirmish-start",
            map="Crater Lake",
            frontierLord="The Bellfounder",
            opponents=2,
            startingGold=10000,
            peaceMinutes=5,
            seed="777",
        )
        self.assertEqual(status, 200)
        self.assertIn(start_resp["skirmish"]["status"], ("running", "completed"))

        final = self._wait_skirmish_done()
        self.assertEqual(final["status"], "completed")
        self.assertIsNone(final["error"])
        self.assertIsNotNone(final["publishedReplay"])
        pub = final["publishedReplay"]
        self.assertTrue(pub["watchUrl"].startswith("replays/"))
        self.assertEqual(pub["map"], "Crater Lake")

        # Verify command flags and D: scratch confinement.
        cmd = captured["command"]
        self.assertEqual(Path(cmd[2]).name, "play.py")
        self.assertIn("--headless", cmd)
        self.assertIn("--lockstep", cmd)
        self.assertIn("--war-chest", cmd)
        self.assertEqual(cmd[cmd.index("--map") + 1], "Crater Lake")
        self.assertEqual(cmd[cmd.index("--frontier") + 1], "The Bellfounder")
        self.assertEqual(cmd[cmd.index("--opponents") + 1], "2")
        self.assertEqual(cmd[cmd.index("--peace-minutes") + 1], "5")
        self.assertEqual(cmd[cmd.index("--seed") + 1], "777")
        if os.name == "nt":
            self.assertEqual(Path(cmd[cmd.index("--replay") + 1]).drive.upper(), "D:")
            self.assertEqual(Path(captured["env"]["TEMP"]).drive.upper(), "D:")
        self.assertEqual(captured["env"]["FRONTIER_REPLAY_DIR"], "off")
        self.assertNotIn("FRONTIER_ONLINE_MATCH", captured["env"])

        # Scratch run directory cleaned up after completion!
        self.assertFalse(captured["cwd"].exists())

        # Published replay exists cleanly in live_replays_dir with zero leftover .pending files,
        # and the launcher run-ID suffix (_r<hex8>) is not misread as a git commit hash.
        live_files = list(self.live_replays_dir.iterdir())
        self.assertEqual(len(live_files), 1)
        self.assertEqual(live_files[0].name, pub["filename"])
        self.assertRegex(pub["filename"], r"_r[0-9a-f]{8}\.html$")
        self.assertFalse(any(p.name.endswith(".pending") for p in live_files))
        self.assertIsNone(replays._extract_commit_metadata([generated_payload], pub["filename"])[0])

        # Replays tab API lists the newly published replay and serves Replay Theater HTML (200).
        list_status, listing = self.request("GET", self.server.prefix + "api/replays")
        self.assertEqual(list_status, 200)
        self.assertEqual(len(listing["replays"]), 1)
        self.assertEqual(listing["replays"][0]["id"], pub["id"])
        watch_status, html_bytes = self.request("GET", self.server.prefix + pub["watchUrl"])
        self.assertEqual(watch_status, 200)
        self.assertIn(b"<title>Replay Theater</title>", html_bytes)

    def test_skirmish_single_active_launch_guard_and_safe_cancel(self):
        started = threading.Event()
        gate = threading.Event()
        killed = threading.Event()
        spawn_count = 0
        run_dirs = []

        @contextmanager
        def blocking_runner(command, *, cwd, env, stdout=None, stderr=None):
            nonlocal spawn_count
            spawn_count += 1
            run_dirs.append(Path(cwd))
            # Even if a partial replay appeared in scratch, cancel MUST NOT publish it.
            replay_out = Path(command[command.index("--replay") + 1])
            replay_out.write_text(_wrap_replay_html(_v3_replay(match_id="eeee" * 8)), encoding="utf-8")
            proc = FakeProcess(
                lines=["Simulating match"],
                returncode=0,
                gate=gate,
                on_start=started.set,
                on_kill=killed.set,
            )
            yield proc

        self.skirmish_manager._process_runner = blocking_runner

        status1, _ = self.action("skirmish-start", map="Border Patrol", frontierLord="The Copper Rider", seed="1234")
        self.assertEqual(status1, 200)
        self.assertTrue(started.wait(timeout=3.0))

        # Duplicate launch MUST fail with HTTP 409 Conflict and never spawn a second process.
        status2, err2 = self.action("skirmish-start", map="Crater Lake", frontierLord="The Salt Widow", seed="9999")
        self.assertEqual(status2, 409)
        self.assertIn("already running", err2["error"].lower())
        self.assertEqual(spawn_count, 1)

        # Cancel terminates the active process, cleans scratch, and publishes nothing.
        cancel_status, cancel_resp = self.action("skirmish-cancel")
        self.assertEqual(cancel_status, 200)
        self.assertTrue(killed.wait(timeout=3.0))
        final = self._wait_skirmish_done()
        self.assertEqual(final["status"], "cancelled")
        self.assertIsNone(final["publishedReplay"])
        self.assertFalse(run_dirs[0].exists())
        self.assertFalse(self.live_replays_dir.exists() and any(self.live_replays_dir.iterdir()))

        # After cancellation, a new launch is allowed again.
        gate.set()
        status3, _ = self.action("skirmish-start", map="Border Patrol", frontierLord="The Captain", seed="555")
        self.assertEqual(status3, 200)
        final3 = self._wait_skirmish_done()
        self.assertEqual(final3["status"], "completed")
        self.assertEqual(spawn_count, 2)

    def test_skirmish_failed_exit_and_corrupt_replay_do_not_publish(self):
        # 1. Non-zero exit code.
        @contextmanager
        def failing_runner(command, *, cwd, env, stdout=None, stderr=None):
            yield FakeProcess(lines=["Fatal simulation mismatch"], returncode=2)

        self.skirmish_manager._process_runner = failing_runner
        self.assertEqual(self.action("skirmish-start", map="Border Patrol", frontierLord="The Copper Rider")[0], 200)
        final = self._wait_skirmish_done()
        self.assertEqual(final["status"], "failed")
        self.assertIn("Fatal simulation mismatch", final["error"])
        self.assertIsNone(final["publishedReplay"])
        self.assertFalse(self.live_replays_dir.exists() and any(self.live_replays_dir.iterdir()))

        # 2. Exit 0 but corrupt replay with unpaired surrogate -> fails validation, publishes nothing.
        @contextmanager
        def corrupt_runner(command, *, cwd, env, stdout=None, stderr=None):
            replay_out = Path(command[command.index("--replay") + 1])
            def write_corrupt():
                replay_out.write_text(
                    '<html><script id="data" type="application/json">{"map":"Bad \\ud800","frames":[]}</script></html>',
                    encoding="utf-8",
                )
            yield FakeProcess(lines=["Done"], returncode=0, on_start=write_corrupt)

        self.skirmish_manager._process_runner = corrupt_runner
        self.assertEqual(self.action("skirmish-start", map="Border Patrol", frontierLord="The Copper Rider")[0], 200)
        final2 = self._wait_skirmish_done()
        self.assertEqual(final2["status"], "failed")
        self.assertIn("surrogate", final2["error"].lower())
        self.assertIsNone(final2["publishedReplay"])
        self.assertFalse(self.live_replays_dir.exists() and any(self.live_replays_dir.iterdir()))

    @unittest.skipUnless(os.name == "nt", "Windows NTFS junction & D: drive checks require Windows")
    def test_skirmish_publish_rejects_linked_dir_and_c_drive_scratch(self):
        # 1. C: scratch root must be rejected by headless.on_d.
        c_mgr = SkirmishManager(
            self.replay_library,
            scratch_root=Path(r"C:\tmp\should-never-be-created"),
            ram_checker=lambda: 8 * 1024**3,
        )
        with self.assertRaisesRegex(ValueError, "must be on D:"):
            c_mgr.start(self.install.game, {"map": "Border Patrol", "frontierLord": "The Copper Rider"})

        # 2. NTFS junction live_dir must be rejected by publish_replay_html without writing outside.
        outside = self.root / "outside-replays"
        outside.mkdir()
        linked = self.root / "linked-live-replays"
        subprocess.run(["cmd", "/c", "mklink", "/J", str(linked), str(outside)], check=True, capture_output=True)
        self.addCleanup(lambda: subprocess.run(["cmd", "/c", "rmdir", str(linked)], capture_output=True))

        staged = self.root / "staged.html"
        staged.write_text(_wrap_replay_html(_v3_replay(match_id="3333" * 8)), encoding="utf-8")
        with self.assertRaises(ReplayPathError):
            publish_replay_html(staged, linked, filename="published.html")
        self.assertEqual(list(outside.iterdir()), [])

        # 3. Path traversal filename rejected.
        self.live_replays_dir.mkdir(parents=True, exist_ok=True)
        for bad_name in ("../escape.html", "sub/nested.html", "CON.html", "replay.txt"):
            with self.subTest(bad_name=bad_name):
                with self.assertRaises(ReplayPathError):
                    publish_replay_html(staged, self.live_replays_dir, filename=bad_name)

    def test_server_shutdown_cancels_active_skirmish(self):
        started = threading.Event()
        killed = threading.Event()
        gate = threading.Event()

        @contextmanager
        def blocking_runner(command, *, cwd, env, stdout=None, stderr=None):
            yield FakeProcess(lines=["Running"], returncode=0, gate=gate, on_start=started.set, on_kill=killed.set)

        mgr = SkirmishManager(
            self.replay_library,
            scratch_root=self.scratch_dir,
            process_runner=blocking_runner,
            ram_checker=lambda: 8 * 1024**3,
        )
        srv = LocalServer(LibraryWindow(self.install, replay_library=self.replay_library, skirmish_manager=mgr))
        try:
            mgr.start(self.install.game, {"map": "Border Patrol", "frontierLord": "The Copper Rider", "seed": "101"})
            self.assertTrue(started.wait(timeout=3.0))
        finally:
            srv.server_close()
        self.assertTrue(killed.wait(timeout=3.0))
        self.assertEqual(mgr.status()["status"], "cancelled")

    def test_compare_chart_svg_enables_pointer_events_in_stylesheet(self):
        css = (Path(__file__).resolve().parent / "web" / "style.css").read_text(encoding="utf-8")
        match = re.search(r"\.compare-chart-svg\{([^}]*)\}", css)
        self.assertIsNotNone(match, ".compare-chart-svg rule missing from style.css")
        self.assertIn("pointer-events:auto", match.group(1).replace(" ", ""))

    def test_idle_cancel_and_shutdown_do_not_deadlock(self):
        status, payload = self.action("skirmish-cancel")
        self.assertEqual(status, 200)
        self.assertEqual(payload["skirmish"]["status"], "idle")
        self.assertIn("no local skirmish", payload["message"].lower())
        self.skirmish_manager.shutdown(timeout=1.0)
        self.assertEqual(self.skirmish_manager.status()["status"], "idle")

    @unittest.skipUnless(os.name == "nt", "Windows Job Object process-tree cleanup test requires Windows")
    def test_real_hidden_process_job_cancel_kills_grandchild_and_cleans_scratch(self):
        # Harmless dummy play script that spawns a sleeping grandchild process and prints its PID.
        dummy_play = self.root / "dummy_play.py"
        pid_file = self.root / "grandchild.pid"
        dummy_play.write_text(
            "import pathlib, subprocess, sys, time\n"
            f"pid_file = pathlib.Path({str(pid_file)!r})\n"
            "grand = subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(60)'], "
            "creationflags=subprocess.CREATE_NO_WINDOW)\n"
            "pid_file.write_text(str(grand.pid), encoding='utf-8')\n"
            "print('GRANDCHILD_READY', grand.pid, flush=True)\n"
            "time.sleep(60)\n",
            encoding="utf-8",
        )
        mgr = SkirmishManager(
            self.replay_library,
            scratch_root=self.scratch_dir,
            process_runner=headless.hidden_process,
            ram_checker=lambda: 8 * 1024**3,
            play_script=dummy_play,
        )
        self.addCleanup(mgr.shutdown)
        mgr.start(self.install.game, {"map": "Border Patrol", "frontierLord": "The Copper Rider", "seed": "1234"})

        # Wait until grandchild PID is written.
        deadline = time.monotonic() + 10.0
        while not pid_file.is_file() and time.monotonic() < deadline:
            time.sleep(0.05)
        self.assertTrue(pid_file.is_file(), "Dummy runner did not spawn grandchild in time")
        grand_pid = int(pid_file.read_text(encoding="utf-8").strip())

        # Cancel MUST terminate the entire Job Object tree (child + grandchild).
        mgr.cancel()
        mgr.shutdown(timeout=10.0)
        self.assertEqual(mgr.status()["status"], "cancelled")

        # Verify grandchild PID is gone (WaitForSingleObject / OpenProcess returns dead).
        import ctypes
        kernel = ctypes.WinDLL("kernel32", use_last_error=True)
        handle = kernel.OpenProcess(0x100000, False, grand_pid)  # SYNCHRONIZE
        if handle:
            try:
                wait_rc = kernel.WaitForSingleObject(handle, 2000)
                self.assertEqual(wait_rc, 0, "Grandchild process survived Job Object cancellation!")
            finally:
                kernel.CloseHandle(handle)
        # Scratch directory has no lingering run-* folders.
        self.assertEqual(list(self.scratch_dir.glob("run-*")), [])


if __name__ == "__main__":
    unittest.main()
