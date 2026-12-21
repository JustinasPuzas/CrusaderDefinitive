"""Parity, performance/zero-alloc, fitness, Sep-CMA-ES, budget, checkpoint/resume, and C# export tests."""
import json
import math
import os
from pathlib import Path
import random
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from Shared.game import GAME_NAME, MANAGED, NO_WINDOW, api_sources, find_game, framework_dir
from Tools.FrontierSnapshots import snapshot
from Tools.FrontierSnapshots import tune_recruit_policy as tune


def _d_temp_base():
    if os.name == "nt" and Path("D:\\").exists():
        base = Path(r"D:\tmp")
        base.mkdir(parents=True, exist_ok=True)
        return base
    return None


def _run_proc(command, **kwargs):
    res = subprocess.run(
        command,
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        creationflags=NO_WINDOW,
        **kwargs,
    )
    if res.returncode != 0:
        raise AssertionError(
            f"Command failed ({res.returncode}): {command}\nSTDOUT:\n{res.stdout}\nSTDERR:\n{res.stderr}"
        )
    return res


def _compile_policy_checks(work_dir):
    data = find_game() / (GAME_NAME + "_Data")
    if not (data / "Managed/Assembly-CSharp.dll").is_file():
        return None, None
    fw = framework_dir()
    if not (fw / "csc.exe").is_file():
        return None, None
    exe = Path(work_dir) / "FrontierRecruitPolicyChecks.exe"
    refs = [fw / "System.Web.Extensions.dll"]
    refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
    sources = api_sources(offline=True, online=True)
    sources.extend(
        path for path in sorted((ROOT / "Mods/PlayerSkirmish").glob("*.cs"))
        if path.name != "Match.cs"
    )
    sources.append(Path(__file__).with_name("FrontierRecruitPolicyChecks.cs"))
    _run_proc([
        str(fw / "csc.exe"), "/nologo", "/utf8output", "/unsafe", "/platform:x64", "/optimize+",
        "/main:FrontierRecruitPolicyChecksEntry", "/out:" + str(exe),
        *["/r:" + str(ref) for ref in refs],
        *map(str, sources),
    ])
    return exe, data / "Managed"


def _make_saves():
    train = tuple(
        tune.SnapshotSaveSpec(
            save_id=f"train_{i}",
            snapshot_dir=f"D:/tmp/mock_snaps/train_{i}",
            sha256=f"{i:064x}",
            ticks=2000,
        )
        for i in range(1, 7)
    )
    unseen = tuple(
        tune.SnapshotSaveSpec(
            save_id=f"unseen_{i}",
            snapshot_dir=f"D:/tmp/mock_snaps/unseen_{i}",
            sha256=f"{100 + i:064x}",
            ticks=2000,
        )
        for i in range(1, 5)
    )
    return train, unseen


def _make_mock_sweep_runner(target_weights, *, fail_after_calls=None):
    """Deterministic mocked sweep runner whose fitness peaks near target_weights."""
    calls = []

    def runner(sweep_key, save_spec, variant_specs, out_dir):
        if fail_after_calls is not None and len(calls) >= fail_after_calls:
            raise RuntimeError(f"Simulated interruption after {len(calls)} sweeps")
        calls.append((sweep_key, save_spec.save_id, len(variant_specs)))
        save_bias = sum(ord(ch) for ch in save_spec.save_id) % 7
        iterations = []
        for variant in variant_specs:
            w = variant.get("policyWeights")
            if w is None:
                weights_sha = None
                own_troops = 18 + save_bias
                opp_troops = 20 + save_bias
                own_bld_lost = 2
                opp_bld_lost = 1
                gold = 450
                food = 60
                opp_alive = True
            else:
                weights_sha = tune.policy_weights_sha256(w)
                dist_sq = sum((w[j] - target_weights[j]) ** 2 for j in range(tune.WEIGHT_COUNT))
                # Closer to target_weights => strictly more own troops, fewer enemy troops, higher gold/food
                bonus = max(0.0, 28.0 - 1.8 * dist_sq)
                own_troops = int(round(18 + save_bias + bonus))
                opp_troops = max(0, int(round(20 + save_bias - bonus * 0.5)))
                own_bld_lost = 0 if bonus >= 14.0 else 2
                opp_bld_lost = int(round(bonus * 0.25))
                gold = int(round(400 + bonus * 40))
                food = int(round(50 + bonus * 3))
                opp_alive = bonus < 24.0
            iterations.append({
                "strategy": {
                    "name": variant["name"],
                    "posture": variant["posture"],
                    "focus": variant["focus"],
                    "milestone": variant["milestone"],
                },
                "policyWeightsSha256": weights_sha,
                "outcome": "opponents eliminated" if not opp_alive else "unresolved",
                "seats": [
                    {"seat": 1, "alive": True, "troops": own_troops, "buildingsLost": own_bld_lost, "buildings": 18},
                    {"seat": 2, "alive": opp_alive, "troops": opp_troops, "buildingsLost": opp_bld_lost, "buildings": 15},
                ],
                "economy": {"gold": gold, "food": food, "population": 40, "housing": 56, "popularity": 75},
            })
        return {"version": 1, "iterations": iterations}

    return runner, calls


class FrontierRecruitPolicyCSharpTests(unittest.TestCase):
    _TEMP = None
    _EXE = None
    _MANAGED = None

    @classmethod
    def setUpClass(cls):
        if os.name != "nt":
            return
        cls._TEMP = tempfile.TemporaryDirectory(prefix="recruit-policy-cs-", dir=_d_temp_base())
        cls._EXE, cls._MANAGED = _compile_policy_checks(cls._TEMP.name)

    @classmethod
    def tearDownClass(cls):
        if cls._TEMP is not None:
            cls._TEMP.cleanup()
            cls._TEMP = None

    @unittest.skipUnless(os.name == "nt", "Windows .NET Framework 4.x x64 required")
    def test_csharp_guardrails_seam_and_zero_alloc_perf_benchmark(self):
        if self._EXE is None:
            self.skipTest("Crusader DE assemblies or csc.exe unavailable")
        res = _run_proc([str(self._EXE), str(self._MANAGED), "--checks"], cwd=self._TEMP.name, timeout=60)
        bench_line = next(
            (line for line in res.stdout.splitlines() if line.startswith("BENCHMARK_JSON:")),
            None,
        )
        self.assertIsNotNone(bench_line, f"Missing BENCHMARK_JSON in stdout:\n{res.stdout}")
        bench = json.loads(bench_line.split("BENCHMARK_JSON:", 1)[1])
        self.assertEqual(bench["alloc_bytes"], 0)
        self.assertEqual(bench["gen0_delta"], 0)
        self.assertLess(bench["avg_us"], 50.0)
        self.assertIn("PASS: FrontierRecruitPolicyChecks", res.stdout)

    @unittest.skipUnless(os.name == "nt", "Windows .NET Framework 4.x x64 required")
    def test_python_vs_csharp_exact_scoring_and_tiebreak_parity(self):
        if self._EXE is None:
            self.skipTest("Crusader DE assemblies or csc.exe unavailable")
        rng = random.Random(20261219)
        cases = []

        # 1. Default weights across all 5 specialties x 8 focuses (40 cases)
        def_w = tune.default_weights()
        def_sha_res = _run_proc([str(self._EXE), str(self._MANAGED), "--default-sha"], cwd=self._TEMP.name, timeout=30)
        def_sha_line = next(
            (line for line in def_sha_res.stdout.splitlines() if line.startswith("DEFAULT_SHA:")),
            None,
        )
        self.assertIsNotNone(def_sha_line)
        self.assertEqual(def_sha_line.split("DEFAULT_SHA:", 1)[1].strip(), tune.policy_weights_sha256(def_w))

        for s_idx, spec in enumerate(tune.SPECIALTIES):
            for f_idx, focus in enumerate(tune.FOCUSES):
                cases.append({
                    "funds": 80 + s_idx * 70 + f_idx * 15,
                    "totalGold": 350 + s_idx * 80,
                    "food": 15 + f_idx * 12,
                    "stockedCrossbowPairs": (s_idx + f_idx) % 6,
                    "stockedBows": (s_idx * 2 + f_idx) % 5,
                    "fighters": 10 + s_idx * 12 + f_idx * 3,
                    "guard": 14,
                    "shooters": 12 + (f_idx % 8),
                    "melee": 4 + (s_idx % 6),
                    "horses": 2 + (s_idx % 5),
                    "camelLancers": f_idx % 5,
                    "activeHomeThreat": (s_idx + f_idx) % 10,
                    "enemyCount": 25 + f_idx * 4,
                    "heavyEnemies": 5 + s_idx * 3,
                    "rangedEnemies": 8 + f_idx * 2,
                    "enemySiegeEngines": f_idx % 4,
                    "enemyForts": s_idx % 5,
                    "postureAggression": [0.0, 0.25, 0.5, 0.75, 1.0][(s_idx + f_idx) % 5],
                    "focus": focus,
                    "specialty": spec,
                    "paidSupplyReserve": 0 if f_idx % 2 == 0 else 200,
                    "hasCrossbows": (f_idx % 2) == 0,
                    "hasBows": (s_idx % 2) == 0,
                    "hasMercenaryPost": True,
                    "hasBedouinStockade": (f_idx % 3) != 0,
                    "allowFieldSiegePrep": focus not in ("fortify", "economy"),
                    "assassinOpening": (s_idx + f_idx) % 4 == 0,
                    "peaceActive": f_idx == 1,
                    "tick": 5000 + f_idx * 7500,
                    "sapperCount": f_idx * 3,
                    "demolisherCount": f_idx % 4,
                    "assassinCount": s_idx % 4,
                    "towerGarrisonSlots": (s_idx + f_idx) % 5 * 6,
                    "baseReserve": 160 + (f_idx % 3) * 60,
                    "needSiegeReserve": (s_idx + f_idx) % 2 == 0,
                    "weights": def_w,
                })

        # 2. All-zero weights, legacy 52-float padded vectors, and crafted exact-tie cases (35 cases)
        zeros = [0.0] * tune.WEIGHT_COUNT
        for idx in range(35):
            if idx >= 25:
                # Legacy 52-float weights (verify bit-identical padding across C# and Python)
                w = [round(math.sin((idx + 1) * (j + 1) * 0.23) * 1.5, 4) for j in range(tune.LEGACY_WEIGHT_COUNT)]
            else:
                w = list(zeros)
                if idx % 3 == 1:
                    # Craft exact tie between Horse (5), Sword (6), and CamelLancer (7) with zero curve/global scales
                    w[5] = 1.25
                    w[6] = 1.25
                    w[7] = 1.25
                elif idx % 3 == 2:
                    # Craft exact tie between BedouinSkirmisher (8), Sapper (9), Assassin (11)
                    w[8] = -0.5
                    w[9] = -0.5
                    w[11] = -0.5
                w = tune.canonicalize_weights(w)
            cases.append({
                "funds": 150 if idx % 4 != 0 else 0,
                "totalGold": 300 if idx % 4 != 0 else 0,
                "food": 15 if idx % 5 == 0 else 50,
                "stockedCrossbowPairs": 3,
                "stockedBows": 2,
                "fighters": 30 if idx % 5 != 0 else 0,
                "guard": 14 if idx % 6 != 0 else 0,
                "shooters": 16 if idx % 2 == 0 else 8,
                "melee": 8 if idx % 3 == 0 else 3,
                "horses": 4,
                "camelLancers": 2,
                "activeHomeThreat": 0 if idx % 3 == 0 else 7,
                "enemyCount": 20 if idx % 7 != 0 else 0,
                "heavyEnemies": 8 if idx % 2 == 0 else 5,
                "rangedEnemies": 8,
                "enemySiegeEngines": 1,
                "enemyForts": 3,
                "postureAggression": 0.5,
                "focus": "balanced",
                "specialty": "General",
                "paidSupplyReserve": 0,
                "hasCrossbows": idx % 2 == 0,
                "hasBows": idx % 3 == 0,
                "hasMercenaryPost": idx % 5 != 0,
                "hasBedouinStockade": idx % 4 != 1,
                "allowFieldSiegePrep": idx % 2 == 0,
                "assassinOpening": idx % 2 == 0,
                "peaceActive": idx % 6 == 0,
                "tick": idx * 2500,
                "sapperCount": 42 if idx == 10 else 2,
                "demolisherCount": 12 if idx == 11 else 1,
                "assassinCount": 12 if idx == 12 else 0,
                "towerGarrisonSlots": [0, 3, 6, 12, 18, 30][idx % 6],
                "baseReserve": [35, 160, 225, 300, 320][idx % 5],
                "needSiegeReserve": idx % 2 == 1,
                "weights": w,
            })

        # 3. 210 randomized stress cases (including w[52..55] extremes, tiny values, negatives, boundary masks)
        for idx in range(210):
            raw_w = [
                0.0 if rng.random() < 0.08
                else (rng.choice([-1e-5, 1e-5, -5.0, 5.0]) if rng.random() < 0.08 else rng.uniform(-3.5, 3.5))
                for _ in range(tune.WEIGHT_COUNT)
            ]
            if idx < 10:
                # Sweep boundary values specifically across w[52..55]
                sweep_vals = [-5.0, -2.0, -0.5, 0.0, 0.5, 2.0, 5.0, -1.25, 1.25, 3.5]
                raw_w[52] = sweep_vals[idx]
                raw_w[53] = sweep_vals[9 - idx]
                raw_w[54] = sweep_vals[(idx * 3) % 10]
                raw_w[55] = sweep_vals[(idx * 7) % 10]
            w = tune.canonicalize_weights(raw_w)
            funds = rng.choice([0, 10, 12, 20, 25, 40, 50, 60, 75, 80, 120, 250, 600])
            fighters = rng.choice([0, 1, 12, 35, 80, 140])
            enemy_count = rng.choice([0, 5, 25, 90])
            cases.append({
                "funds": funds,
                "totalGold": funds + rng.choice([0, 35, 200]),
                "food": rng.choice([0, 10, 19, 20, 40, 80, 160]),
                "stockedCrossbowPairs": rng.randint(0, 12),
                "stockedBows": rng.randint(0, 12),
                "fighters": fighters,
                "guard": rng.choice([0, 12, 20, 36]),
                "shooters": rng.randint(0, max(1, fighters)),
                "melee": rng.randint(0, max(1, fighters)),
                "horses": rng.choice([0, 4, 17, 18, 39, 40]),
                "camelLancers": rng.randint(0, 20),
                "activeHomeThreat": rng.choice([0, 4, 5, 12, 25]),
                "enemyCount": enemy_count,
                "heavyEnemies": rng.choice([0, 5, 6, 8, 12, rng.randint(0, max(1, enemy_count))]),
                "rangedEnemies": rng.randint(0, max(1, enemy_count)),
                "enemySiegeEngines": rng.randint(0, 6),
                "enemyForts": rng.randint(0, 10),
                "postureAggression": rng.choice([0.0, 0.25, 0.5, 0.75, 1.0]),
                "focus": rng.choice(tune.FOCUSES),
                "specialty": rng.choice(tune.SPECIALTIES),
                "paidSupplyReserve": rng.choice([0, 200]),
                "hasCrossbows": rng.choice([True, False]),
                "hasBows": rng.choice([True, False]),
                "hasMercenaryPost": rng.choice([True, False]),
                "hasBedouinStockade": rng.choice([True, False]),
                "allowFieldSiegePrep": rng.choice([True, False]),
                "assassinOpening": rng.choice([True, False]),
                "peaceActive": rng.choice([True, False]),
                "tick": rng.choice([0, 1200, 15000, 60000, 120000]),
                "sapperCount": rng.choice([0, 10, 41, 42]),
                "demolisherCount": rng.choice([0, 5, 11, 12]),
                "assassinCount": rng.choice([0, 4, 11, 12]),
                "towerGarrisonSlots": rng.choice([0, 3, 6, 12, 18, 30]),
                "baseReserve": rng.choice([35, 75, 120, 160, 225, 300, 320]),
                "needSiegeReserve": rng.choice([True, False]),
                "weights": w,
            })

        self.assertGreaterEqual(len(cases), 265)
        in_path = Path(self._TEMP.name) / "parity_cases.json"
        in_path.write_text(json.dumps(cases), encoding="utf-8")
        res = _run_proc(
            [str(self._EXE), str(self._MANAGED), "--parity", str(in_path)],
            cwd=self._TEMP.name,
            timeout=60,
        )
        parity_line = next(
            (line for line in res.stdout.splitlines() if line.startswith("PARITY_JSON:")),
            None,
        )
        self.assertIsNotNone(parity_line)
        cs_results = json.loads(parity_line.split("PARITY_JSON:", 1)[1])
        self.assertEqual(len(cs_results), len(cases))

        max_score_diff = 0.0
        for idx, (case, cs_row) in enumerate(zip(cases, cs_results)):
            py_feat = tune.extract_features(
                funds=case["funds"],
                food=case["food"],
                stocked_crossbow_pairs=case["stockedCrossbowPairs"],
                stocked_bows=case["stockedBows"],
                fighters=case["fighters"],
                guard=case["guard"],
                shooters=case["shooters"],
                melee=case["melee"],
                horses=case["horses"],
                camel_lancers=case["camelLancers"],
                active_home_threat=case["activeHomeThreat"],
                enemy_count=case["enemyCount"],
                heavy_enemies=case["heavyEnemies"],
                ranged_enemies=case["rangedEnemies"],
                enemy_siege_engines=case["enemySiegeEngines"],
                enemy_forts=case["enemyForts"],
                posture_aggression=case["postureAggression"],
                focus=case["focus"],
                assassin_opening=case["assassinOpening"],
                peace_active=case["peaceActive"],
                tick=case["tick"],
                tower_garrison_slots=case["towerGarrisonSlots"],
            )
            py_mask = tune.build_legal_mask(
                funds=case["funds"],
                total_gold=case["totalGold"],
                paid_supply_reserve=case["paidSupplyReserve"],
                shooters=case["shooters"],
                guard=case["guard"],
                active_home_threat=case["activeHomeThreat"],
                has_crossbows=case["hasCrossbows"],
                has_bows=case["hasBows"],
                has_mercenary_post=case["hasMercenaryPost"],
                has_bedouin_stockade=case["hasBedouinStockade"],
                allow_field_siege_prep=case["allowFieldSiegePrep"],
                assassin_opening=case["assassinOpening"],
                specialty=case["specialty"],
                horses=case["horses"],
                sapper_count=case["sapperCount"],
                demolisher_count=case["demolisherCount"],
                assassin_count=case["assassinCount"],
            )
            py_scores = tune.score_all(py_feat, case["specialty"], case["focus"], py_mask, case["weights"])
            py_selected = tune.select_action(py_feat, case["specialty"], case["focus"], py_mask, case["weights"])
            py_sha = tune.policy_weights_sha256(case["weights"])
            py_res_scale = tune.compute_reserve_scale(case["weights"])
            py_siege_bias = tune.compute_siege_reserve_bias(case["weights"])
            py_mod_reserve = tune.modulate_reserve(
                case["baseReserve"], case["needSiegeReserve"], case["food"], case["weights"]
            )

            self.assertEqual(cs_row["weightsSha256"], py_sha, f"case {idx}: SHA-256 mismatch")
            self.assertEqual(cs_row["legalMask"], py_mask, f"case {idx}: legalMask mismatch")
            self.assertEqual(cs_row["selected"], py_selected, f"case {idx}: selected action mismatch")
            self.assertLess(abs(float(cs_row["reserveScale"]) - py_res_scale), 1e-12, f"case {idx}: reserveScale mismatch")
            self.assertLess(abs(float(cs_row["siegeReserveBias"]) - py_siege_bias), 1e-12, f"case {idx}: siegeReserveBias mismatch")
            self.assertEqual(cs_row["modulatedReserve"], py_mod_reserve, f"case {idx}: modulatedReserve mismatch")
            self.assertEqual(len(cs_row["features"]), tune.FEATURE_COUNT)
            py_feat_vec = [
                py_feat.funds_level, py_feat.food_security, py_feat.stocked_ranged, py_feat.treasury_tight,
                py_feat.guard_deficit, py_feat.army_size, py_feat.ranged_share, py_feat.melee_share, py_feat.mobile_share,
                py_feat.home_threat, py_feat.enemy_heavy_share, py_feat.enemy_ranged_share, py_feat.enemy_fort_pressure,
                py_feat.posture_aggression, py_feat.siege_opportunity, py_feat.match_tempo,
                py_feat.tower_garrison_deficit, py_feat.heavy_screen_deficit,
            ]
            for fk in range(tune.FEATURE_COUNT):
                self.assertLess(abs(float(cs_row["features"][fk]) - py_feat_vec[fk]), 1e-12, f"case {idx} feat {fk}")

            for a in range(tune.ACTION_COUNT):
                cs_s = cs_row["scores"][a]
                py_s = py_scores[a]
                if math.isinf(py_s) and py_s < 0:
                    self.assertIsNone(cs_s, f"case {idx} action {a}: expected illegal (-inf)")
                else:
                    self.assertIsNotNone(cs_s, f"case {idx} action {a}: expected finite score")
                    diff = abs(float(py_s) - float(cs_s))
                    if diff > max_score_diff:
                        max_score_diff = diff
                    self.assertLess(diff, 1e-5, f"case {idx} action {a}: |py-cs|={diff}")

        self.assertLess(max_score_diff, 1e-5)

    @unittest.skipUnless(os.name == "nt", "Windows .NET Framework 4.x x64 required")
    def test_csharp_weight_table_export_compile_and_roundtrip(self):
        if self._EXE is None:
            self.skipTest("Crusader DE assemblies or csc.exe unavailable")
        rng = random.Random(7777)
        weights = tune.canonicalize_weights([
            0.0 if i == 0 else (-1e-5 if i == 1 else (5.0 if i == 55 else (-2.5 if i == 52 else rng.uniform(-4.0, 4.0))))
            for i in range(tune.WEIGHT_COUNT)
        ])
        expected_sha = tune.policy_weights_sha256(weights)
        exported_cs = tune.export_csharp_weight_table(
            weights,
            field_name="ExportedCandidate",
            metadata={"run": "roundtrip-test", "seed": 7777},
        )
        with tempfile.TemporaryDirectory(prefix="recruit-export-rt-", dir=_d_temp_base()) as tmp:
            folder = Path(tmp)
            table_cs = folder / "ExportedWeights.cs"
            table_cs.write_text(exported_cs, encoding="utf-8")
            driver_cs = folder / "RoundTripDriver.cs"
            driver_cs.write_text(
                "using System;\n"
                "using System.IO;\n"
                "using System.Reflection;\n"
                "using System.Runtime.CompilerServices;\n"
                "using Crusader.Game;\n"
                "public static class RoundTripDriver {\n"
                "    public static int Main(string[] args) {\n"
                "        string managedDir = args[0];\n"
                "        AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {\n"
                "            string p = Path.Combine(managedDir, new AssemblyName(e.Name).Name + \".dll\");\n"
                "            return File.Exists(p) ? Assembly.LoadFrom(p) : null;\n"
                "        };\n"
                "        return Run();\n"
                "    }\n"
                "    [MethodImpl(MethodImplOptions.NoInlining)]\n"
                "    private static int Run() {\n"
                "        string sha = FrontierRecruitPolicy.ComputeWeightsSha256(FrontierRecruitPolicy.ExportedCandidate);\n"
                "        if (sha != FrontierRecruitPolicy.ExportedCandidateSha256)\n"
                "            throw new Exception(\"Embedded SHA mismatch: \" + sha + \" vs \" + FrontierRecruitPolicy.ExportedCandidateSha256);\n"
                "        FrontierRecruitFeatures f;\n"
                "        FrontierRecruitPolicy.ExtractFeatures(\n"
                "            240, 65, 3, 2, 32, 14, 10, 6, 4, 2, 2, 24, 9, 8, 1, 3,\n"
                "            0.75, FrontierRecruitFocus.Mobile, false, false, 24000, 18, out f);\n"
                "        uint mask = (1u << FrontierRecruitPolicy.ActionCount) - 1u;\n"
                "        FrontierRecruitAction act = FrontierRecruitPolicy.SelectAction(\n"
                "            ref f, FrontierLords.Specialty.Cavalry, FrontierRecruitFocus.Mobile, mask,\n"
                "            FrontierRecruitPolicy.ExportedCandidate);\n"
                "        double score = FrontierRecruitPolicy.ScoreAction(\n"
                "            (int)act, ref f, FrontierLords.Specialty.Cavalry, FrontierRecruitFocus.Mobile,\n"
                "            FrontierRecruitPolicy.ExportedCandidate);\n"
                "        double rScale = FrontierRecruitPolicy.ComputeReserveScale(FrontierRecruitPolicy.ExportedCandidate);\n"
                "        double sBias = FrontierRecruitPolicy.ComputeSiegeReserveBias(FrontierRecruitPolicy.ExportedCandidate);\n"
                "        Console.WriteLine(sha + \"|\" + ((int)act) + \"|\" + score.ToString(\"R\", System.Globalization.CultureInfo.InvariantCulture) + \"|\" + rScale.ToString(\"R\", System.Globalization.CultureInfo.InvariantCulture) + \"|\" + sBias.ToString(\"R\", System.Globalization.CultureInfo.InvariantCulture));\n"
                "        return 0;\n"
                "    }\n"
                "}\n",
                encoding="utf-8",
            )
            fw = framework_dir()
            data = find_game() / (GAME_NAME + "_Data")
            exe = folder / "RoundTripDriver.exe"
            refs = [data / "Managed" / (name + ".dll") for name in MANAGED]
            _run_proc([
                str(fw / "csc.exe"), "/nologo", "/utf8output", "/platform:x64", "/optimize+",
                "/main:RoundTripDriver", "/out:" + str(exe),
                *["/r:" + str(ref) for ref in refs],
                str(ROOT / "Shared/Game/FrontierLords.cs"),
                str(ROOT / "Mods/PlayerSkirmish/FrontierRecruitPolicy.cs"),
                str(table_cs),
                str(driver_cs),
            ])
            out = _run_proc([str(exe), str(data / "Managed")], cwd=folder, timeout=20).stdout.strip()
            cs_sha, cs_act_s, cs_score_s, cs_rscale_s, cs_sbias_s = out.split("|")
            self.assertEqual(cs_sha, expected_sha)

            py_f = tune.extract_features(
                funds=240, food=65, stocked_crossbow_pairs=3, stocked_bows=2,
                fighters=32, guard=14, shooters=10, melee=6, horses=4, camel_lancers=2,
                active_home_threat=2, enemy_count=24, heavy_enemies=9, ranged_enemies=8,
                enemy_siege_engines=1, enemy_forts=3, posture_aggression=0.75,
                focus="mobile", assassin_opening=False, peace_active=False, tick=24000,
                tower_garrison_slots=18,
            )
            mask = (1 << tune.ACTION_COUNT) - 1
            py_act = tune.select_action(py_f, "Cavalry", "mobile", mask, weights)
            py_score = tune.score_action(py_act, py_f, "Cavalry", "mobile", weights)
            self.assertEqual(int(cs_act_s), py_act)
            self.assertLess(abs(float(cs_score_s) - py_score), 1e-12)
            self.assertLess(abs(float(cs_rscale_s) - tune.compute_reserve_scale(weights)), 1e-12)
            self.assertLess(abs(float(cs_sbias_s) - tune.compute_siege_reserve_bias(weights)), 1e-12)


class TuneRecruitPolicyDriverTests(unittest.TestCase):
    def test_fitness_function_0ad1d913_exact_formula(self):
        # Healthy victory with gold/food caps above 2000 / 200
        row_win = {
            "seats": [
                {"seat": 1, "alive": True, "troops": 45, "buildingsLost": 2},
                {"seat": 2, "alive": False, "troops": 5, "buildingsLost": 11},
            ],
            "economy": {"gold": 3500, "food": 420, "population": 48, "popularity": 80},
        }
        # Hand-calculated:
        # 1000*(1-0) + 12*(45-5) - 8*2 + 6*11 + 0.05*2000 + 0.5*200 - 500*0
        # = 1000 + 480 - 16 + 66 + 100 + 100 - 0 = 1730.0
        self.assertAlmostEqual(tune.compute_fitness(row_win), 1730.0, places=9)

        # Defeat + eco collapse (starving & broke: food=0, gold=15 < 40)
        row_loss = {
            "seats": [
                {"seat": 1, "alive": False, "troops": 2, "buildingsLost": 9},
                {"seat": 2, "alive": True, "troops": 30, "buildingsLost": 1},
            ],
            "economy": {"gold": 15, "food": 0, "population": 10, "popularity": 45},
        }
        # 1000*(0-1) + 12*(2-30) - 8*9 + 6*1 + 0.05*15 + 0.5*0 - 500*1
        # = -1000 - 336 - 72 + 6 + 0.75 + 0 - 500 = -1901.25
        self.assertEqual(tune.detect_eco_collapse(row_loss), 1)
        self.assertAlmostEqual(tune.compute_fitness(row_loss), -1901.25, places=9)

        # Explicit ecoCollapse flag overrides heuristic
        row_flag = {
            "ecoCollapse": True,
            "seats": [
                {"seat": 1, "alive": True, "troops": 10, "buildingsLost": 0},
                {"seat": 2, "alive": True, "troops": 10, "buildingsLost": 0},
            ],
            "economy": {"gold": 1000, "food": 100, "population": 30},
        }
        # 0 + 0 - 0 + 0 + 50 + 50 - 500 = -400.0
        self.assertAlmostEqual(tune.compute_fitness(row_flag), -400.0, places=9)

        # Multi-opponent partial elimination: oppElim=0 when at least one opponent survives
        row_multi = {
            "seats": [
                {"seat": 1, "alive": True, "troops": 40, "buildingsLost": 1},
                {"seat": 2, "alive": False, "troops": 0, "buildingsLost": 8},
                {"seat": 3, "alive": True, "troops": 15, "buildingsLost": 3},
            ],
            "economy": {"gold": 500, "food": 80, "population": 35},
        }
        # 1000*(0-0) + 12*(40-15) - 8*1 + 6*(8+3) + 0.05*500 + 0.5*80 - 0
        # = 0 + 300 - 8 + 66 + 25 + 40 = 423.0
        self.assertAlmostEqual(tune.compute_fitness(row_multi), 423.0, places=9)

    def test_sep_cma_es_optimizes_52d_ellipsoid_and_checkpoints_deterministically(self):
        dim = tune.WEIGHT_COUNT
        target = [0.5 * math.sin(i * 0.37) for i in range(dim)]
        scales = [1.0 + 0.1 * i for i in range(dim)]

        def obj(vec):
            return -sum(scales[j] * (vec[j] - target[j]) ** 2 for j in range(dim))

        init = [0.0] * dim
        cma_full = tune.SepCmaEs(mean=init, sigma=0.4, popsize=12, seed=42)
        cma_split = tune.SepCmaEs(mean=init, sigma=0.4, popsize=12, seed=42)

        initial_fit = obj(init)
        best_fit = initial_fit
        for gen in range(20):
            cand_a = cma_full.ask()
            fit_a = [obj(c) for c in cand_a]
            best_fit = max(best_fit, max(fit_a))
            cma_full.tell(cand_a, fit_a)

            if gen == 7:
                # Round-trip through JSON mid-run
                saved = json.loads(json.dumps(cma_split.to_dict()))
                cma_split = tune.SepCmaEs.from_dict(saved)
            cand_b = cma_split.ask()
            self.assertEqual(cand_a, cand_b, f"Gen {gen}: checkpoint/resume diverged")
            fit_b = [obj(c) for c in cand_b]
            cma_split.tell(cand_b, fit_b)

        self.assertGreater(best_fit, initial_fit + 2.0)
        self.assertEqual(cma_full.mean, cma_split.mean)
        self.assertEqual(cma_full.sigma, cma_split.sigma)

    def test_staged_f0942a88_driver_full_schedule_with_mocked_sweeps(self):
        train, unseen = _make_saves()
        config = tune.TuningConfig(
            train_saves=train,
            unseen_saves=unseen,
            popsize=12,
            screen_gens=8,
            confirm_top_k=20,
            max_launches=550,
            seed=2026,
            sigma=0.30,
        )
        plan = tune.estimate_launch_plan(config)
        # 4 probe + 192 screen + 120 confirm + 20 heldout = 336 <= 550
        self.assertEqual(plan["probe"], 4)
        self.assertEqual(plan["screen"], 192)
        self.assertEqual(plan["confirm"], 120)
        self.assertEqual(plan["heldout"], 20)
        self.assertEqual(plan["total"], 336)
        self.assertTrue(plan["within_budget"])

        base = tune.default_weights()
        target = tune.canonicalize_weights([
            base[i] + (0.25 if i % 4 == 0 else -0.15 if i % 4 == 1 else 0.0)
            for i in range(tune.WEIGHT_COUNT)
        ])
        runner, calls = _make_mock_sweep_runner(target)

        with tempfile.TemporaryDirectory(prefix="tune-full-", dir=_d_temp_base()) as tmp:
            work = Path(tmp) / "run"
            tuner = tune.RecruitPolicyTuner(config, work, runner)
            summary = tuner.run(resume=False)

            self.assertEqual(summary["stage"], "done")
            self.assertEqual(summary["launches_used"], 336)
            self.assertLessEqual(summary["launches_used"], 550)
            self.assertEqual(sum(n for _, _, n in calls), 336)
            self.assertEqual(summary["heldout"]["train"]["summary"]["count"], 6)
            self.assertEqual(summary["heldout"]["unseen"]["summary"]["count"], 4)
            self.assertGreater(summary["heldout"]["train"]["summary"]["delta_mean"], 0.0)
            self.assertGreater(summary["heldout"]["unseen"]["summary"]["delta_mean"], 0.0)
            self.assertTrue((work / "checkpoint.json").is_file())
            self.assertTrue((work / "summary.json").is_file())
            cs_path = work / "FrontierRecruitPolicyWeights.cs"
            self.assertTrue(cs_path.is_file())
            cs_text = cs_path.read_text(encoding="utf-8")
            self.assertIn(summary["best_candidate"]["weights_sha256"], cs_text)
            self.assertIn("public static readonly float[] CandidateWeights = new float[56]", cs_text)

    def test_driver_checkpoint_resume_matches_uninterrupted_run_exactly(self):
        train, unseen = _make_saves()
        config = tune.TuningConfig(
            train_saves=train,
            unseen_saves=unseen,
            popsize=12,
            screen_gens=7,
            confirm_top_k=16,
            max_launches=550,
            seed=99,
            sigma=0.35,
        )
        target = tune.canonicalize_weights([
            tune.default_weights()[i] + (0.2 if i % 3 == 0 else -0.1)
            for i in range(tune.WEIGHT_COUNT)
        ])

        with tempfile.TemporaryDirectory(prefix="tune-resume-", dir=_d_temp_base()) as tmp:
            root = Path(tmp)
            # 1. Uninterrupted baseline run
            runner_a, calls_a = _make_mock_sweep_runner(target)
            summary_a = tune.RecruitPolicyTuner(config, root / "uninterrupted", runner_a).run(resume=False)

            # 2. Interrupted mid-Screen (after 5 sweeps), then mid-Confirm (after 15 more sweeps), then completed
            resumed_work = root / "resumed"
            r1, c1 = _make_mock_sweep_runner(target, fail_after_calls=5)
            with self.assertRaisesRegex(RuntimeError, "Simulated interruption"):
                tune.RecruitPolicyTuner(config, resumed_work, r1).run(resume=False)

            # Without resume=True, refuses to clobber existing checkpoint
            with self.assertRaisesRegex(ValueError, "Checkpoint already exists"):
                tune.RecruitPolicyTuner(config, resumed_work, r1).run(resume=False)

            r2, c2 = _make_mock_sweep_runner(target, fail_after_calls=15)
            with self.assertRaisesRegex(RuntimeError, "Simulated interruption"):
                tune.RecruitPolicyTuner(config, resumed_work, r2).run(resume=True)

            r3, c3 = _make_mock_sweep_runner(target)
            summary_b = tune.RecruitPolicyTuner(config, resumed_work, r3).run(resume=True)

            # Total sweep calls across the 3 segments must equal uninterrupted call count (no duplicate sweeps!)
            total_resumed_calls = c1 + c2 + c3
            self.assertEqual(total_resumed_calls, calls_a)
            self.assertEqual(summary_b["launches_used"], summary_a["launches_used"])
            self.assertEqual(summary_b["best_candidate"], summary_a["best_candidate"])
            self.assertEqual(summary_b["heldout"], summary_a["heldout"])

    def test_driver_budget_cap_enforcement(self):
        train, unseen = _make_saves()
        # Reject max_launches > 550 immediately
        bad_cfg = tune.TuningConfig(
            train_saves=train,
            unseen_saves=unseen,
            max_launches=551,
        )
        with self.assertRaises(tune.BudgetExceededError):
            bad_cfg.validate()

        # Tight cap = 50: Probe (4) + Gen 1 (24) = 28 -> Gen 2 save 1 (+12 = 40) -> Gen 2 save 2 (+12 = 52 > 50 -> STOP!)
        tight_cfg = tune.TuningConfig(
            train_saves=train,
            unseen_saves=unseen,
            popsize=12,
            screen_gens=7,
            confirm_top_k=16,
            max_launches=50,
            seed=123,
        )
        runner, calls = _make_mock_sweep_runner(tune.default_weights())
        with tempfile.TemporaryDirectory(prefix="tune-budget-", dir=_d_temp_base()) as tmp:
            work = Path(tmp) / "budget"
            tuner = tune.RecruitPolicyTuner(tight_cfg, work, runner)
            with self.assertRaises(tune.BudgetExceededError):
                tuner.run(resume=False)
            ckpt = json.loads((work / "checkpoint.json").read_text(encoding="utf-8"))
            self.assertEqual(ckpt["launches_used"], 40)
            self.assertLessEqual(ckpt["launches_used"], 50)
            self.assertEqual(sum(n for _, _, n in calls), 40)

    def test_snapshot_sweep_runner_compiles_once_and_enforces_d_drive_on_windows(self):
        with tempfile.TemporaryDirectory(prefix="tune-runner-", dir=_d_temp_base()) as tmp:
            root = Path(tmp)
            work = root / "work"
            work.mkdir()
            data = root / "data"
            data.mkdir()
            lease = root / "lease.json"
            lease.write_text("{}", encoding="utf-8")

            if os.name == "nt":
                with self.assertRaisesRegex(ValueError, "D:"):
                    tune.SnapshotSweepRunner(
                        data_dir=data,
                        reservation_path=lease,
                        work_dir=Path(r"C:\tmp\forbidden-tune-work"),
                    )

            runner = tune.SnapshotSweepRunner(data_dir=data, reservation_path=lease, work_dir=work)
            save = tune.SnapshotSaveSpec("s1", str(root / "snap1"), "a" * 64, 500)
            variants = [{"name": "base", "posture": "balanced", "focus": "balanced", "milestone": "automatic"}]

            def fake_build(d, out):
                out.mkdir(parents=True, exist_ok=True)
                (out / "controller.exe").write_bytes(b"exe")
                (out / "controller.json").write_text(
                    json.dumps({"version": 1, "exe": snapshot.digest(out / "controller.exe"), "sources": {"A.cs": "b" * 64}}),
                    encoding="utf-8",
                )

            def fake_main(argv):
                out_idx = argv.index("--out") + 1
                out_dir = Path(argv[out_idx])
                out_dir.mkdir(parents=True, exist_ok=True)
                (out_dir / "comparison.json").write_text(json.dumps({"version": 1, "iterations": []}), encoding="utf-8")

            with patch.object(snapshot, "build", side_effect=fake_build) as mock_build, \
                    patch.object(snapshot, "main", side_effect=fake_main) as mock_main:
                runner("sweep1", save, variants, work / "sweeps/s1")
                runner("sweep2", save, variants, work / "sweeps/s2")
                self.assertEqual(mock_build.call_count, 1)
                self.assertEqual(mock_main.call_count, 2)
                # Both sweeps reused the single compiled --build directory!
                for call in mock_main.call_args_list:
                    argv = call.args[0]
                    self.assertIn("--build", argv)
                    self.assertIn("--build-sha256", argv)

    def test_cli_plan_and_export_subcommands(self):
        train, unseen = _make_saves()
        with tempfile.TemporaryDirectory(prefix="tune-cli-", dir=_d_temp_base()) as tmp:
            root = Path(tmp)
            cfg_path = root / "config.json"
            cfg_path.write_text(
                json.dumps({
                    "train_saves": [s.to_dict() for s in train],
                    "unseen_saves": [s.to_dict() for s in unseen],
                    "popsize": 12,
                    "screen_gens": 9,
                    "confirm_top_k": 24,
                    "max_launches": 550,
                    "seed": 314,
                }),
                encoding="utf-8",
            )
            plan_res = _run_proc([
                sys.executable, "-B",
                str(ROOT / "Tools/FrontierSnapshots/tune_recruit_policy.py"),
                "plan", "--config", str(cfg_path),
            ])
            plan = json.loads(plan_res.stdout)
            # 4 probe + 12*9*2=216 screen + 24*6=144 confirm + 20 heldout = 384 <= 550
            self.assertEqual(plan["total"], 384)
            self.assertTrue(plan["within_budget"])

            weights = tune.default_weights()
            weights_path = root / "weights.json"
            weights_path.write_text(json.dumps({"policyWeights": weights}), encoding="utf-8")
            out_cs = root / "Exported.cs"
            exp_res = _run_proc([
                sys.executable, "-B",
                str(ROOT / "Tools/FrontierSnapshots/tune_recruit_policy.py"),
                "export", "--input", str(weights_path), "--out", str(out_cs),
                "--field-name", "PilotWeights",
            ])
            self.assertIn(tune.policy_weights_sha256(weights), exp_res.stdout)
            cs_text = out_cs.read_text(encoding="utf-8")
            self.assertIn("public static readonly float[] PilotWeights = new float[56]", cs_text)
            self.assertIn(tune.policy_weights_sha256(weights), cs_text)

            # Warm-start from legacy 52-float summary.json pads w[52..55] to 0.0f and seeds CMA-ES mean cleanly
            legacy52 = [round(math.cos(i * 0.19) * 0.8, 4) for i in range(tune.LEGACY_WEIGHT_COUNT)]
            warm_summary = root / "legacy_d7361db0e8_summary.json"
            warm_summary.write_text(
                json.dumps({"best_candidate": {"weights": legacy52}}),
                encoding="utf-8",
            )
            expected_padded = tune.canonicalize_weights(legacy52)
            self.assertEqual(len(expected_padded), tune.WEIGHT_COUNT)
            self.assertEqual(expected_padded[52:], [0.0, 0.0, 0.0, 0.0])

            plan_ws = _run_proc([
                sys.executable, "-B",
                str(ROOT / "Tools/FrontierSnapshots/tune_recruit_policy.py"),
                "plan", "--config", str(cfg_path), "--warm-start", str(warm_summary),
            ])
            ws_plan = json.loads(plan_ws.stdout)
            self.assertEqual(ws_plan["weight_count"], 56)
            self.assertEqual(ws_plan["initial_weights_sha256"], tune.policy_weights_sha256(expected_padded))

            loaded_cfg = tune.load_config(cfg_path, warm_start=warm_summary)
            self.assertEqual(list(loaded_cfg.initial_weights), expected_padded)

            # Warm-start from 56-float raw JSON list also works
            warm56_path = root / "warm56.json"
            warm56 = tune.canonicalize_weights([0.1 * ((i % 7) - 3) for i in range(tune.WEIGHT_COUNT)])
            warm56_path.write_text(json.dumps(warm56), encoding="utf-8")
            loaded_cfg56 = tune.load_config(cfg_path, warm_start=warm56_path)
            self.assertEqual(list(loaded_cfg56.initial_weights), warm56)

            # Export also accepts legacy 52-float summary.json and emits 56-float table
            out_legacy_cs = root / "ExportedLegacy.cs"
            _run_proc([
                sys.executable, "-B",
                str(ROOT / "Tools/FrontierSnapshots/tune_recruit_policy.py"),
                "export", "--input", str(warm_summary), "--out", str(out_legacy_cs),
                "--field-name", "LegacyWarmWeights",
            ])
            legacy_cs_text = out_legacy_cs.read_text(encoding="utf-8")
            self.assertIn("public static readonly float[] LegacyWarmWeights = new float[56]", legacy_cs_text)
            self.assertIn(tune.policy_weights_sha256(expected_padded), legacy_cs_text)


if __name__ == "__main__":
    unittest.main()
