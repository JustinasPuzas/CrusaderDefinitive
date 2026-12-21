"""Exercise the public snapshot workflow with only the native process replaced."""
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import posixpath
import shutil
import socket
import subprocess
from subprocess import run as run_viewer
import sys
import tempfile
import time
import types
import unittest
from unittest.mock import MagicMock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from Tools.FrontierSnapshots import snapshot
from Shared.game import find_game, GAME_NAME, NO_WINDOW


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def write(path, value):
    path.write_text(json.dumps(value), encoding="utf-8")


class RestoreTest(unittest.TestCase):
    @unittest.skipUnless(os.name == "nt", "Windows .NET Framework required")
    def test_first_step_casualty_after_verified_load(self):
        fw = snapshot.framework_dir()
        if not (fw / "csc.exe").is_file():
            self.skipTest("Missing compiler")
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp)
            exe = folder / "Step.exe"
            subprocess.run([str(fw / "csc.exe"), "/nologo", "/unsafe", "/platform:x64",
                            "/out:" + str(exe), "/r:" + str(fw / "System.Web.Extensions.dll"),
                            str(snapshot.HERE / "Snapshot.cs"), str(Path(__file__).with_name("SnapshotStepFixture.cs"))],
                           check=True)
            write(folder / "request.json", dict(mode="resume", frontier="The Copper Rider",
                                                tick=100, rivals=1, ticks=20, peaceMinutes=1))
            tracked = dict(Id=100, Owner=2, Type=55, Serial=43, X=50, Y=50)
            state = dict(tick=100, clock=101, mapSize=400, units=[tracked], peaceEndTick=90, peaceEndClock=91,
                         keeps=[dict(Id=1, Owner=1, Type=40, X=20, Y=20)])
            write(folder / "state.json", state)
            bad = subprocess.run([str(exe), "Data"], cwd=folder, capture_output=True, timeout=10)
            self.assertNotEqual(bad.returncode, 0)
            self.assertIn(b"serial 43", bad.stderr)
            self.assertFalse((folder / "advanced.txt").exists())
            tracked["Serial"] = 42
            write(folder / "state.json", state)
            subprocess.run([str(exe), "Data"], cwd=folder, check=True, timeout=10)
            self.assertEqual(json.loads((folder / "diagnostic.json").read_text()),
                             dict(tick=101, clock=102, survivors=0,
                                  peaceEndTick=90, peaceEndClock=91, peaceActive=False))

            # Diagnostic policyWeights plumbing: valid 56-float array AND legacy 52-float array (padded to 56) pass cleanly; empty / wrong-length rejected.
            weights = [round((i - 28) * 0.05, 4) for i in range(snapshot.POLICY_WEIGHT_COUNT)]
            write(folder / "request.json", dict(mode="resume", frontier="The Copper Rider",
                                                tick=100, rivals=1, ticks=20, peaceMinutes=1,
                                                policyWeights=weights))
            subprocess.run([str(exe), "Data"], cwd=folder, check=True, timeout=10)
            diag = json.loads((folder / "diagnostic.json").read_text())
            self.assertEqual(diag["policyWeightCount"], snapshot.POLICY_WEIGHT_COUNT)
            self.assertAlmostEqual(diag["policyWeight0"], weights[0], places=5)
            self.assertAlmostEqual(diag["policyWeightLast"], weights[-1], places=5)

            legacy_weights = [round((i - 26) * 0.05, 4) for i in range(snapshot.LEGACY_POLICY_WEIGHT_COUNT)]
            write(folder / "request.json", dict(mode="resume", frontier="The Copper Rider",
                                                tick=100, rivals=1, ticks=20, peaceMinutes=1,
                                                policyWeights=legacy_weights))
            subprocess.run([str(exe), "Data"], cwd=folder, check=True, timeout=10)
            diag_legacy = json.loads((folder / "diagnostic.json").read_text())
            self.assertEqual(diag_legacy["policyWeightCount"], snapshot.POLICY_WEIGHT_COUNT)
            self.assertAlmostEqual(diag_legacy["policyWeight0"], legacy_weights[0], places=5)
            self.assertAlmostEqual(diag_legacy["policyWeightLast"], 0.0, places=5)

            for bad_weights in ([], [0.1] * 10, [0.1] * 55, [0.1] * 57):
                write(folder / "request.json", dict(mode="resume", frontier="The Copper Rider",
                                                    tick=100, rivals=1, ticks=20, peaceMinutes=1,
                                                    policyWeights=bad_weights))
                bad_pw = subprocess.run([str(exe), "Data"], cwd=folder, capture_output=True, timeout=10)
                self.assertNotEqual(bad_pw.returncode, 0)

            write(folder / "request.json", dict(mode="capture", frontier="The Copper Rider",
                                                tick=100, rivals=1, peaceMinutes=1,
                                                policyWeights=weights))
            bad_cap = subprocess.run([str(exe), "Data"], cwd=folder, capture_output=True, timeout=10)
            self.assertNotEqual(bad_cap.returncode, 0)
            self.assertIn(b"policyWeights", bad_cap.stderr)

    @unittest.skipUnless(os.name == "nt", "Windows .NET Framework required")
    def test_native_identity_contract_without_loading_engine(self):
        fw = snapshot.framework_dir()
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file() or not (fw / "csc.exe").is_file():
            self.skipTest("Missing game references or compiler")
        refs = [fw / "System.Web.Extensions.dll"] + [data / "Managed" / (n + ".dll") for n in snapshot.MANAGED]
        sources = snapshot.api_sources(offline=True) + sorted(snapshot.PLAYER.glob("*.cs"))
        sources += [snapshot.HERE / "Snapshot.cs", Path(__file__).with_name("SnapshotChecks.cs")]
        with tempfile.TemporaryDirectory() as tmp:
            exe = Path(tmp) / "SnapshotChecks.exe"
            subprocess.run([str(fw / "csc.exe"), "/nologo", "/unsafe", "/platform:x64",
                            "/main:SnapshotChecks", "/out:" + str(exe), *["/r:" + str(p) for p in refs],
                            *map(str, sources)], check=True)
            subprocess.run([str(exe)], cwd=tmp, check=True, timeout=30)


class SnapshotTest(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.data = self.root / "install" / (GAME_NAME + "_Data")
        for name in ["Plugins/x86_64/CrusaderDE.dll", "StreamingAssets/Maps/Crater Lake.map",
                     *["Managed/" + name + ".dll" for name in snapshot.MANAGED]]:
            path = self.data / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(name.encode())
        self.native = self.data / "Plugins/x86_64/CrusaderDE.dll"
        self.build = self.root / "build"
        self.build.mkdir()
        (self.build / "controller.exe").write_bytes(b"controller")
        write(self.build / "controller.json", {"version": 1, "exe": sha(self.build / "controller.exe"),
                                               "sources": {"Match.cs": "f" * 64}})
        self.frozen = self.root / "frozen"
        self.lease = self.root / "lease.json"
        write(self.lease, {"id": "test", "device": snapshot.DEVICE, "slot": snapshot.SLOT,
                           "host": socket.gethostname(), "expires": time.time() + 600})
        self.run_args = ["--data", self.data, "--reservation", self.lease]
        prefix = self.root / "prefix"
        patches = [
            patch.dict(os.environ, WINEPREFIX=str(prefix)),
            patch.object(snapshot, "NATIVE_SHA256", sha(self.native)),
            patch.object(snapshot, "LOCK", self.root / "native-slot.lock"),
        ]
        if os.name == "nt":
            patches.append(patch.object(snapshot.subprocess, "run", side_effect=self.process))
            for ctx in patches:
                self.addCleanup(ctx.stop)
                self.launch = ctx.start()
        else:
            dosdevices = prefix / "dosdevices"
            dosdevices.mkdir(parents=True)
            (dosdevices / "z:").symlink_to("/")
            self.launch = MagicMock(side_effect=self.process)

            def fake_popen(cmd, *, cwd, **kwargs):
                self.launch(cmd, cwd=cwd, **kwargs)
                proc = MagicMock()
                proc.pid = 12345
                proc.wait.return_value = 0
                proc.poll.return_value = 0
                return proc

            patches.extend([
                patch.object(snapshot, "_stop_wineserver"),
                patch.object(snapshot.subprocess, "Popen", side_effect=fake_popen),
            ])
            for ctx in patches:
                self.addCleanup(ctx.stop)
                ctx.start()

    def process(self, cmd, *, cwd, **kwargs):
        request = json.loads((cwd / "request.json").read_text())
        self.assertNotEqual(cwd, self.frozen)
        self.assertEqual(request["map"], "Crater Lake")
        if request["mode"] == "resume":
            self.assertEqual((cwd / "game.msv").read_bytes(), b"native save")
            self.assertEqual(request["ticks"], 20)
            self.assertEqual(request["tick"], 100)
            self.assertEqual(kwargs["env"]["FRONTIER_TEAM_RULES"], "default=local")
            (cwd / "game.msv").write_bytes(b"private copy only")
            frame = dict(tick=120, nativeTick=121, gold=200, food=40, population=12,
                         troops=[[1, 55], [1, 23], [2, 55]], buildings=[[1], [1], [2]])
            scores = [dict(seat=1, alive=True, winner=1, recruits=4, buildingsLost=0),
                      dict(seat=2, alive=False, winner=0, recruits=1, buildingsLost=1)]
            write(cwd / "diagnostic.json", dict(tick=120, nativeTick=121, outcome="victorious",
                  frames=[dict(frame, tick=101, nativeTick=102), frame], scores=scores,
                  events=[dict(tick=101, message="</script>"),
                          dict(tick=120, message="victorious. Troops recruited 4 vs 1.")]))
            return
        (cwd / "game.msv").write_bytes(b"native save")
        write(cwd / "state.json", {"tick": 100, "clock": 101, "mapSize": 400,
                                   "units": [{"Serial": 7, "Type": 55, "Owner": 1}],
                                   "keeps": [{"Id": 2, "Owner": 1}]})

    def cli(self, *args):
        return snapshot.main([str(arg) for arg in args])

    def capture(self):
        self.cli("capture", *self.run_args, "--out", self.frozen, "--tick", 100,
                 "--map", "Crater Lake", "--build", self.build,
                 "--build-sha256", sha(self.build / "controller.json"))
        self.pin = sha(self.frozen / "manifest.json")
        self.inputs = ["--snapshot", self.frozen, "--sha256", self.pin]

    def test_capture_then_verify_and_reject_changes(self):
        self.capture()
        self.cli("verify", "--data", self.data, *self.inputs)
        for path in [*self.frozen.iterdir(), self.native, self.data / "StreamingAssets/Maps/Crater Lake.map",
                     self.data / "Managed/Assembly-CSharp.dll"]:
            with self.subTest(path=path.name):
                original = path.read_bytes()
                path.write_bytes(original + b" ")
                with self.assertRaisesRegex(ValueError, "hash"):
                    self.cli("verify", "--data", self.data, *self.inputs)
                with self.assertRaisesRegex(ValueError, "hash"):
                    self.resume()
                path.write_bytes(original)
        self.assertEqual(self.launch.call_count, 1)

    def test_sweep_isolates_variants_and_publishes_only_diagnostics(self):
        self.capture()
        variants = self.root / "variants.json"
        write(variants, [dict(name="hold", posture="fortify", focus="heavy", milestone="economy"),
                         dict(name="push", posture="raid", focus="mobile", milestone="muster")])
        out = self.root / "results"
        self.cli("sweep", *self.run_args, *self.inputs, "--out", out,
                 "--ticks", 20, "--variants", variants)
        comparison = json.loads((out / "comparison.json").read_text())
        self.assertEqual(comparison["snapshotSha256"], self.pin)
        self.assertFalse(comparison["progressionEligible"])
        rows = comparison["iterations"]
        self.assertEqual([row["strategy"]["posture"] for row in rows], ["fortify", "raid"])
        self.assertEqual(len({call.kwargs["cwd"] for call in self.launch.call_args_list}), 3)
        self.assertEqual((self.frozen / "game.msv").read_bytes(), b"native save")
        for row in rows:
            self.assertEqual(row["economy"]["gold"], 200)
            self.assertEqual(row["seats"][0]["troops"], 1)
            self.assertEqual(row["seats"][0]["buildings"], 2)
            self.assertFalse(row["seats"][1]["alive"])
            replay = (out / row["replay"]).read_text(encoding="utf-8")
            self.assertNotIn("__MATCH_DATA__", replay)
            self.assertIn(r"\u003c/script>", replay)
            report = json.loads((out / row["report"]).read_text())
            self.assertTrue(report["diagnosticOnly"])
            self.assertFalse(report["progressionEligible"])
            self.assertNotIn("victorious", report["outcome"])
            self.assertEqual(report["events"][-1]["message"], report["outcome"] + ". Troops recruited 4 vs 1.")
            self.assertEqual(report["scores"][0]["winner"], 0)

    def resume(self, *extra, out=None, cap=20):
        self.cli("resume", *self.run_args, *self.inputs, "--out", out or self.root / "results",
                 "--ticks", cap, *extra)

    @unittest.skipUnless(shutil.which("node"), "Node required to execute the replay viewer")
    def test_final_viewer_census_includes_late_casualty(self):
        self.capture()

        def late_casualty(*args, **kwargs):
            self.process(*args, **kwargs)
            path = kwargs["cwd"] / "diagnostic.json"
            report = json.loads(path.read_text())
            troops = [[1, 55, 10, 10, 7], [1, 23, 12, 12, 8], [2, 55, 60, 60, 9]]
            report.update(schemaVersion=3, recordingSeat=1, battlefieldSeat=1, clockMap=[[101, 102]],
                          tactical={"chunks": [dict(tick=102, units=troops, samples=[])]})
            report["frames"][0]["troops"] = troops
            report["frames"][-1]["troops"] = [troops[0]] if lord_survives else []
            report["scores"][0]["alive"] = lord_survives
            write(path, report)

        self.launch.side_effect = late_casualty
        # Run the generated Theater model and map selector with a controllable scrub clock.
        script = r"""
const html = require('fs').readFileSync(process.argv[1], 'utf8');
const source = html.match(/<script>([\s\S]*?)<\/script>/)[1];
const modelCode = source.split('function mountReplay(')[0];
const selector = source.match(/^function displayedFrame\(\)\{[\s\S]*?^\}/m)[0];
const probe = new Function('html', modelCode + `
  const model = prepareReplay(recordsIn(readPayload(html)));
  const frames = model.match.frames, unitsAt = tacticalReader(model);
  let tick;
  const clockTick = () => tick;
  ${selector}
  const scrub = [120, 121, 120].map(t => {
    tick = t;
    const frame = displayedFrame();
    return [frame.unitTick, frame.troops.filter(([seat,type]) => seat === 1 && type !== 55).length,
            frame.troops.length];
  });
  return {scrub, army: armyHistory(model, [1]).get(1).at(-1)};
`);
console.log(JSON.stringify(probe(html)));
"""
        for lord_survives in (True, False):
            with self.subTest(lord_survives=lord_survives):
                out = self.root / ("lord" if lord_survives else "empty")
                self.resume(out=out)
                row = json.loads((out / "comparison.json").read_text())["iterations"][0]
                result = run_viewer(["node", "-e", script, str(out / row["replay"])],
                                    capture_output=True, encoding="utf-8", timeout=10, creationflags=NO_WINDOW)
                self.assertEqual(result.returncode, 0, result.stderr)
                view = json.loads(result.stdout)
                self.assertEqual(row["finalClock"], 121)
                self.assertEqual(row["seats"][0]["troops"], 0)
                self.assertEqual(view["scrub"], [[102, 1, 3], [121, 0, int(lord_survives)], [102, 1, 3]])
                self.assertEqual(view["army"], {"tick": 121, "v": row["seats"][0]["troops"]})

    def test_rejects_bad_caps_busy_or_expired_reservations_and_nested_output(self):
        self.capture()
        for cap in (0, 40001):
            with self.assertRaises(ValueError):
                self.resume(cap=cap)
        with self.assertRaises(ValueError):
            self.resume(out=self.frozen / "nested" / "results")
        self.assertFalse((self.frozen / "nested").exists())
        with snapshot.reserve(self.lease):
            with self.assertRaises(OSError):
                self.resume()
        original = json.loads(self.lease.read_text())
        for change in ({"expires": 0}, {"host": "different-host"}, {"slot": "other"}):
            write(self.lease, dict(original, **change))
            with self.assertRaises(ValueError):
                self.resume()
        self.assertEqual(self.launch.call_count, 1)

    def test_refuses_game_install_and_profile_output(self):
        self.capture()
        targets = [self.data, self.data.parent]
        if os.name == "nt":
            targets.append(self.root / "AppData/LocalLow/Firefly Studios" / GAME_NAME)
        with patch.dict(os.environ, USERPROFILE=str(self.root)):
            for target in targets:
                with self.subTest(target=target), self.assertRaises(ValueError):
                    self.resume(out=target / "results")
        self.assertEqual(self.launch.call_count, 1)

    def test_alternate_build_is_pinned_and_failed_process_cannot_publish(self):
        self.capture()
        exe = self.build / "controller.exe"
        exe.write_bytes(b"second build")
        with self.assertRaisesRegex(ValueError, "hash"):
            self.resume("--build", self.build, "--build-sha256", sha(self.build / "controller.json"))
        self.assertEqual(self.launch.call_count, 1)
        metadata = self.build / "controller.json"
        write(metadata, dict(json.loads(metadata.read_text()), exe=sha(exe)))
        self.launch.side_effect = subprocess.CalledProcessError(1, ["controller.exe"])
        with self.assertRaisesRegex(ValueError, "native"):
            self.resume()
        self.assertFalse((self.root / "results").exists())
        self.launch.side_effect = self.process
        self.resume("--build", self.build, "--build-sha256", sha(metadata))
        result = json.loads((self.root / "results/comparison.json").read_text())
        self.assertEqual(result["iterations"][0]["controllerSha256"], sha(exe))
        self.assertNotEqual(sha(exe), sha(self.frozen / "controller.exe"))

    def test_withdrawn_receipt_stops_next_iteration(self):
        self.capture()
        variants = self.root / "variants.json"
        write(variants, [dict(name=p, posture=p, focus="balanced", milestone="automatic")
                         for p in ("raid", "fortify")])
        def withdraw(*args, **kwargs):
            self.process(*args, **kwargs)
            self.lease.unlink()
        self.launch.side_effect = withdraw
        out = self.root / "results"
        with self.assertRaises((OSError, ValueError)):
            self.cli("sweep", *self.run_args, *self.inputs, "--out", out,
                     "--ticks", 20, "--variants", variants)
        self.assertEqual(self.launch.call_count, 2)
        self.assertFalse(out.exists())

    def test_refuses_untrusted_restored_clock_even_from_an_alternate_controller(self):
        self.capture()
        def incorrect_clock(*args, **kwargs):
            self.process(*args, **kwargs)
            path = kwargs["cwd"] / "diagnostic.json"
            report = json.loads(path.read_text())
            report["frames"][0]["nativeTick"] = 1
            write(path, report)
        self.launch.side_effect = incorrect_clock
        with self.assertRaisesRegex(ValueError, "clock"):
            self.resume()
        self.assertFalse((self.root / "results").exists())

    def test_sweep_policy_weights_plumbing_records_sha256_and_reuses_single_controller(self):
        self.capture()
        w1 = [float(i) * 0.01 for i in range(snapshot.POLICY_WEIGHT_COUNT)]
        w2 = [-float(i) * 0.02 for i in range(snapshot.POLICY_WEIGHT_COUNT)]
        seen_requests = []

        def capture_req(*args, **kwargs):
            seen_requests.append(json.loads((kwargs["cwd"] / "request.json").read_text(encoding="utf-8")))
            return self.process(*args, **kwargs)

        self.launch.side_effect = capture_req
        variants = self.root / "policy-variants.json"
        write(variants, [
            dict(name="baseline", posture="balanced", focus="balanced", milestone="automatic"),
            dict(name="cand1", posture="balanced", focus="balanced", milestone="automatic", policyWeights=w1),
            dict(name="cand2", posture="raid", focus="mobile", milestone="muster", policyWeights=w2),
        ])
        out = self.root / "policy-results"
        self.cli("sweep", *self.run_args, *self.inputs,
                 "--build", self.build, "--build-sha256", sha(self.build / "controller.json"),
                 "--out", out, "--ticks", 20, "--variants", variants)
        comparison = json.loads((out / "comparison.json").read_text(encoding="utf-8"))
        rows = comparison["iterations"]
        self.assertEqual(len(rows), 3)
        self.assertIsNone(rows[0]["policyWeightsSha256"])
        self.assertEqual(rows[1]["policyWeightsSha256"], snapshot.policy_weights_sha256(w1))
        self.assertEqual(rows[2]["policyWeightsSha256"], snapshot.policy_weights_sha256(w2))
        self.assertNotEqual(rows[1]["policyWeightsSha256"], rows[2]["policyWeightsSha256"])
        # Single controller build reused across all three variants
        self.assertEqual({row["controllerSha256"] for row in rows}, {sha(self.build / "controller.exe")})
        self.assertNotIn("policyWeights", seen_requests[0])
        self.assertEqual(seen_requests[1]["policyWeights"], snapshot.canonicalize_policy_weights(w1))
        self.assertEqual(seen_requests[2]["policyWeights"], snapshot.canonicalize_policy_weights(w2))

        # Resume CLI --policy-weights support
        pw_file = self.root / "single-weights.json"
        write(pw_file, {"policyWeights": w1})
        out_single = self.root / "resume-policy"
        self.resume("--policy-weights", pw_file, out=out_single)
        single_cmp = json.loads((out_single / "comparison.json").read_text(encoding="utf-8"))
        self.assertEqual(single_cmp["iterations"][0]["policyWeightsSha256"], snapshot.policy_weights_sha256(w1))

        # Invalid policyWeights rejected before launching native process
        before_calls = self.launch.call_count
        for bad in ([0.0] * 10, [0.0] * 55, [0.0] * 57, [True] + [0.0] * 55, ["bad"] + [0.0] * 55):
            bad_variants = self.root / "bad-variants.json"
            write(bad_variants, [
                dict(name="bad", posture="balanced", focus="balanced", milestone="automatic", policyWeights=bad),
            ])
            with self.assertRaises(ValueError):
                self.cli("sweep", *self.run_args, *self.inputs, "--out", self.root / "bad-out",
                         "--ticks", 20, "--variants", bad_variants)
        self.assertEqual(self.launch.call_count, before_calls)


class LinuxReservationTest(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.lease = self.root / "lease.json"
        self.lock = self.root / "native-slot.lock"
        self.fake_fcntl = types.ModuleType("fcntl")
        self.fake_fcntl.LOCK_EX = 2
        self.fake_fcntl.LOCK_NB = 4
        self.fake_fcntl.flock = MagicMock()

    def write_lease(self, **overrides):
        data = {
            "id": "res-ge72-001",
            "device": "MSI GE72",
            "slot": "simulation",
            "host": socket.gethostname(),
            "expires": time.time() + 600,
        }
        data.update(overrides)
        self.lease.write_text(json.dumps(data, allow_nan=True), encoding="utf-8")
        return data

    def test_linux_reserve_accepts_msi_ge72_and_hps_slots_with_flock(self):
        for device, slot in (("MSI GE72", "simulation"), ("HPS", "verification")):
            with self.subTest(device=device, slot=slot):
                self.fake_fcntl.flock.reset_mock()
                expected = self.write_lease(device=device, slot=slot)
                with patch.object(snapshot.os, "name", "posix"), \
                        patch.object(snapshot, "LOCK", self.lock), \
                        patch.dict(sys.modules, {"fcntl": self.fake_fcntl}):
                    with snapshot.reserve(self.lease) as active:
                        self.assertEqual(active, expected)
                self.fake_fcntl.flock.assert_called_once()
                lock_file, flags = self.fake_fcntl.flock.call_args.args
                self.assertEqual(Path(lock_file.name), self.lock)
                self.assertEqual(flags, self.fake_fcntl.LOCK_EX | self.fake_fcntl.LOCK_NB)

    def test_linux_reserve_rejects_invalid_device_slot_host_id_and_expiry(self):
        cases = [
            ("windows_slot_on_linux", {"device": "MSI PC", "slot": "live-match"}),
            ("cross_paired_ge72", {"device": "MSI GE72", "slot": "verification"}),
            ("cross_paired_hps", {"device": "HPS", "slot": "simulation"}),
            ("unknown_device", {"device": "OtherBox", "slot": "simulation"}),
            ("unknown_slot", {"device": "MSI GE72", "slot": "other"}),
            ("wrong_host", {"host": "wrong-host-name"}),
            ("empty_id", {"id": ""}),
            ("blank_id", {"id": "   "}),
            ("none_id", {"id": None}),
            ("bool_id", {"id": True}),
            ("expired_zero", {"expires": 0}),
            ("expired_past", {"expires": time.time() - 10}),
            ("nan_expiry", {"expires": float("nan")}),
            ("pos_inf_expiry", {"expires": float("inf")}),
            ("neg_inf_expiry", {"expires": float("-inf")}),
            ("str_expiry", {"expires": "9999999999"}),
            ("bool_expiry", {"expires": True}),
        ]
        with patch.object(snapshot.os, "name", "posix"), \
                patch.object(snapshot, "LOCK", self.lock), \
                patch.dict(sys.modules, {"fcntl": self.fake_fcntl}):
            for label, changes in cases:
                with self.subTest(case=label):
                    self.fake_fcntl.flock.reset_mock()
                    self.write_lease(**changes)
                    with self.assertRaises(ValueError):
                        with snapshot.reserve(self.lease):
                            pass
                    self.fake_fcntl.flock.assert_not_called()

            for missing_key in ("id", "host", "device", "slot", "expires"):
                with self.subTest(missing=missing_key):
                    self.fake_fcntl.flock.reset_mock()
                    payload = self.write_lease()
                    del payload[missing_key]
                    write(self.lease, payload)
                    with self.assertRaises(ValueError):
                        with snapshot.reserve(self.lease):
                            pass
                    self.fake_fcntl.flock.assert_not_called()

    @unittest.skipUnless(os.name == "nt", "Windows strict slot check")
    def test_windows_reserve_rejects_linux_slots_and_preserves_msi_pc(self):
        with patch.object(snapshot, "LOCK", self.lock):
            for device, slot in (("MSI GE72", "simulation"), ("HPS", "verification")):
                with self.subTest(device=device, slot=slot):
                    self.write_lease(device=device, slot=slot)
                    with self.assertRaises(ValueError):
                        with snapshot.reserve(self.lease):
                            pass
            expected = self.write_lease(device="MSI PC", slot="live-match")
            with snapshot.reserve(self.lease) as active:
                self.assertEqual(active, expected)


class LinuxWineRunTest(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.work = self.root / "work"
        self.work.mkdir()
        (self.work / "controller.exe").write_bytes(b"controller")
        self.data = self.root / "install" / (GAME_NAME + "_Data")
        self.data.mkdir(parents=True)
        self.prefix = self.root / "prefix"
        self.prefix.mkdir()
        self.lease_path = self.root / "lease.json"
        self.lease = {
            "id": "res-ge72-run",
            "device": "MSI GE72",
            "slot": "simulation",
            "host": socket.gethostname(),
            "expires": time.time() + 600,
        }
        write(self.lease_path, self.lease)
        self.args = types.SimpleNamespace(data=self.data, reservation=self.lease_path)
        self.request = {"mode": "resume", "map": "Crater Lake", "tick": 100, "ticks": 20}

    def _fake_proc(self, *, pid=43210, returncode=0, wait_side_effect=None, log_bytes=b""):
        proc = MagicMock()
        proc.pid = pid
        if wait_side_effect is not None:
            proc.wait.side_effect = wait_side_effect
            proc.poll.return_value = None
        else:
            proc.wait.return_value = returncode
            proc.poll.return_value = returncode

        def factory(cmd, *, cwd, env, stdout, **kwargs):
            if log_bytes:
                stdout.write(log_bytes)
                stdout.flush()
            return proc

        return proc, factory

    def _realpath_for_prefix(self, target="/", prefix=None):
        expected = posixpath.join(str(self.prefix if prefix is None else prefix), "dosdevices", "z:")
        real_realpath = os.path.realpath

        def fake_realpath(path, **kwargs):
            if os.fspath(path) == expected:
                return target
            return real_realpath(path, **kwargs)

        return fake_realpath

    def test_linux_run_hardens_wine_env_temp_paths_and_session(self):
        _, factory = self._fake_proc(returncode=0)
        dirty_env = {
            "WINEPREFIX": str(self.prefix),
            "DISPLAY": ":99",
            "WAYLAND_DISPLAY": "wayland-0",
            "WINEDEBUG": "warn+all",
            "WINEDLLOVERRIDES": "legacy=b",
            "TEMP": "/tmp",
            "TMP": "/var/tmp",
            "FRONTIER_REPLAY_DIR": "shared",
            "CAPTAIN_ADVISER_DIR": "/tmp/adviser",
        }
        with patch.object(snapshot.os, "name", "posix"), \
                patch.dict(os.environ, dirty_env, clear=True), \
                patch.object(snapshot.os.path, "realpath", side_effect=self._realpath_for_prefix("/")) as realpath, \
                patch.object(snapshot.os.path, "isfile", side_effect=lambda p: p == "/usr/lib/wine/wine64"), \
                patch.object(snapshot.os, "access", side_effect=lambda p, mode: p == "/usr/lib/wine/wine64"), \
                patch.object(snapshot.subprocess, "Popen", side_effect=factory) as popen, \
                patch.object(snapshot.subprocess, "run") as ws_run:
            elapsed = snapshot.run(self.work, self.args, self.request, self.lease)

        self.assertGreaterEqual(elapsed, 0.0)
        ws_run.assert_not_called()
        expected_z = posixpath.join(str(self.prefix), "dosdevices", "z:")
        self.assertEqual(realpath.call_args_list[0].args, (expected_z,))
        popen.assert_called_once()
        cmd = popen.call_args.args[0]
        kwargs = popen.call_args.kwargs
        self.assertTrue(kwargs["start_new_session"])
        self.assertEqual(kwargs["cwd"], self.work)
        self.assertEqual(kwargs["stdin"], subprocess.DEVNULL)
        self.assertEqual(kwargs["stderr"], subprocess.STDOUT)
        self.assertEqual(cmd[0], "/usr/lib/wine/wine64")
        self.assertEqual(cmd[1], str(self.work / "controller.exe"))
        self.assertTrue(cmd[2].startswith("Z:\\"))
        self.assertTrue(cmd[2].endswith("\\" + GAME_NAME + "_Data"))
        self.assertNotIn("/", cmd[2])

        env = kwargs["env"]
        self.assertEqual(env["DISPLAY"], "")
        self.assertEqual(env["WAYLAND_DISPLAY"], "")
        self.assertEqual(env["WINEDEBUG"], "-all")
        self.assertEqual(env["WINEDLLOVERRIDES"], "zlib1=n,b;mshtml=;winemenubuilder.exe=d")
        self.assertEqual(env["WINELOADER"], "/usr/lib/wine/wine64")
        self.assertEqual(env["WINEPREFIX"], str(self.prefix))
        self.assertEqual(env["FRONTIER_TEAM_RULES"], "default=local")
        self.assertEqual(env["FRONTIER_REPLAY_DIR"], "off")
        self.assertNotIn("CAPTAIN_ADVISER_DIR", env)
        self.assertTrue((self.work / "tmp").is_dir())
        self.assertEqual(env["TEMP"], env["TMP"])
        self.assertTrue(env["TEMP"].startswith("Z:\\"))
        self.assertNotIn("/", env["TEMP"])
        self.assertTrue(env["TEMP"].endswith(f"\\{self.work.name}\\tmp"))

    def test_linux_run_wineloader_resolution_and_override(self):
        cases = [
            (
                "explicit_override",
                {"WINEPREFIX": str(self.prefix), "WINELOADER": "/opt/custom/wine64"},
                True,
                {"wine64": "/usr/bin/wine64", "wine": "/usr/bin/wine"},
                "/opt/custom/wine64",
                "/opt/custom/wine64",
            ),
            (
                "default_usr_lib_wine64",
                {"WINEPREFIX": str(self.prefix)},
                True,
                {"wine64": "/usr/bin/wine64", "wine": "/usr/bin/wine"},
                "/usr/lib/wine/wine64",
                "/usr/lib/wine/wine64",
            ),
            (
                "fallback_which_wine64",
                {"WINEPREFIX": str(self.prefix)},
                False,
                {"wine64": "/usr/bin/wine64", "wine": "/usr/bin/wine"},
                "/usr/bin/wine64",
                "/usr/bin/wine64",
            ),
            (
                "fallback_which_wine",
                {"WINEPREFIX": str(self.prefix)},
                False,
                {"wine64": None, "wine": "/usr/bin/wine"},
                "/usr/bin/wine",
                "/usr/bin/wine",
            ),
            (
                "fallback_bare_wine",
                {"WINEPREFIX": str(self.prefix), "WINELOADER": "   "},
                False,
                {"wine64": None, "wine": None},
                "wine",
                None,
            ),
        ]
        for label, base_env, has_default, which_map, expected_cmd0, expected_env_loader in cases:
            with self.subTest(case=label):
                _, factory = self._fake_proc(returncode=0)
                with patch.object(snapshot.os, "name", "posix"), \
                        patch.dict(os.environ, base_env, clear=True), \
                        patch.object(snapshot.os.path, "realpath", side_effect=self._realpath_for_prefix("/")), \
                        patch.object(snapshot.os.path, "isfile",
                                     side_effect=lambda p: has_default and p == "/usr/lib/wine/wine64"), \
                        patch.object(snapshot.os, "access",
                                     side_effect=lambda p, mode: has_default and p == "/usr/lib/wine/wine64"), \
                        patch.object(snapshot.shutil, "which", side_effect=lambda name: which_map.get(name)), \
                        patch.object(snapshot.subprocess, "Popen", side_effect=factory) as popen:
                    snapshot.run(self.work, self.args, self.request, self.lease)
                self.assertEqual(popen.call_args.args[0][0], expected_cmd0)
                self.assertEqual(popen.call_args.kwargs["env"].get("WINELOADER"), expected_env_loader)

    def test_linux_run_rejects_missing_wineprefix_or_invalid_z_drive(self):
        with patch.object(snapshot.os, "name", "posix"), \
                patch.object(snapshot.subprocess, "Popen") as popen:
            for label, bad_env in (("unset", {}), ("blank", {"WINEPREFIX": "   "})):
                with self.subTest(wineprefix=label), patch.dict(os.environ, bad_env, clear=True):
                    with self.assertRaisesRegex(ValueError, "WINEPREFIX"):
                        snapshot.run(self.work, self.args, self.request, self.lease)

            for label, realpath_effect in (
                ("missing_z", self._realpath_for_prefix(posixpath.join(str(self.prefix), "dosdevices", "z:"))),
                ("wrong_target", self._realpath_for_prefix("/home/user")),
                ("oserror", OSError("permission denied")),
            ):
                with self.subTest(z_drive=label), \
                        patch.dict(os.environ, {"WINEPREFIX": str(self.prefix)}, clear=True), \
                        patch.object(snapshot.os.path, "realpath", side_effect=realpath_effect):
                    with self.assertRaisesRegex(ValueError, "dosdevices/z:"):
                        snapshot.run(self.work, self.args, self.request, self.lease)
            popen.assert_not_called()

    def test_linux_run_timeout_terminates_process_group_and_stops_wineserver(self):
        sigterm = getattr(snapshot.signal, "SIGTERM", 15)
        sigkill = getattr(snapshot.signal, "SIGKILL", 9)

        def stubborn_wait(timeout=None):
            raise subprocess.TimeoutExpired(["/usr/lib/wine/wine64"], timeout)

        proc, factory = self._fake_proc(pid=43210, wait_side_effect=stubborn_wait, log_bytes=b"hung in wine\n")
        exec_paths = {"/usr/lib/wine/wine64", "/usr/lib/x86_64-linux-gnu/wine/wineserver"}
        with patch.object(snapshot.os, "name", "posix"), \
                patch.dict(os.environ, {"WINEPREFIX": str(self.prefix), "PATH": "/usr/bin"}, clear=True), \
                patch.object(snapshot.os.path, "realpath", side_effect=self._realpath_for_prefix("/")), \
                patch.object(snapshot.os.path, "isfile", side_effect=lambda p: p in exec_paths), \
                patch.object(snapshot.os, "access", side_effect=lambda p, mode: p in exec_paths), \
                patch.object(snapshot.shutil, "which", return_value=None), \
                patch.object(snapshot.os, "killpg", create=True) as killpg, \
                patch.object(snapshot.signal, "SIGKILL", sigkill, create=True), \
                patch.object(snapshot.subprocess, "Popen", side_effect=factory), \
                patch.object(snapshot.subprocess, "run") as ws_run:
            with self.assertRaisesRegex(ValueError, r"Failed native resume[\s\S]*hung in wine"):
                snapshot.run(self.work, self.args, self.request, self.lease)

        signals_sent = [call.args for call in killpg.call_args_list]
        self.assertIn((43210, sigterm), signals_sent)
        self.assertIn((43210, sigkill), signals_sent)
        self.assertLess(signals_sent.index((43210, sigterm)), signals_sent.index((43210, sigkill)))
        proc.kill.assert_called_once()
        ws_run.assert_called_once()
        self.assertEqual(ws_run.call_args.args[0], ["/usr/lib/x86_64-linux-gnu/wine/wineserver", "-k"])
        ws_env = ws_run.call_args.kwargs["env"]
        self.assertEqual(ws_env["WINEPREFIX"], str(self.prefix))
        self.assertEqual(ws_env["DISPLAY"], "")
        self.assertEqual(ws_env["WAYLAND_DISPLAY"], "")
        self.assertEqual(ws_env["WINEDEBUG"], "-all")
        self.assertFalse(ws_run.call_args.kwargs["check"])

    def test_linux_run_nonzero_failure_cleans_up_group_and_honors_wineserver_override(self):
        sigterm = getattr(snapshot.signal, "SIGTERM", 15)
        sigkill = getattr(snapshot.signal, "SIGKILL", 9)
        _, factory = self._fake_proc(pid=54321, returncode=1, log_bytes=b"controller crash\n")

        def group_exits_on_term(pid, sig):
            if sig == 0:
                raise ProcessLookupError

        with patch.object(snapshot.os, "name", "posix"), \
                patch.dict(os.environ, {
                    "WINEPREFIX": str(self.prefix),
                    "WINESERVER": "/opt/wine/bin/wineserver64",
                }, clear=True), \
                patch.object(snapshot.os.path, "realpath", side_effect=self._realpath_for_prefix("/")), \
                patch.object(snapshot.os.path, "isfile", side_effect=lambda p: p == "/usr/lib/wine/wine64"), \
                patch.object(snapshot.os, "access", side_effect=lambda p, mode: p == "/usr/lib/wine/wine64"), \
                patch.object(snapshot.os, "killpg", side_effect=group_exits_on_term, create=True) as killpg, \
                patch.object(snapshot.signal, "SIGKILL", sigkill, create=True), \
                patch.object(snapshot.subprocess, "Popen", side_effect=factory), \
                patch.object(snapshot.subprocess, "run", side_effect=OSError("wineserver gone")) as ws_run:
            with self.assertRaisesRegex(ValueError, r"Failed native resume[\s\S]*controller crash"):
                snapshot.run(self.work, self.args, self.request, self.lease)

        signals_sent = [call.args for call in killpg.call_args_list]
        self.assertIn((54321, sigterm), signals_sent)
        self.assertNotIn((54321, sigkill), signals_sent)
        ws_run.assert_called_once()
        self.assertEqual(ws_run.call_args.args[0], ["/opt/wine/bin/wineserver64", "-k"])
        self.assertEqual(ws_run.call_args.kwargs["env"]["WINEPREFIX"], str(self.prefix))

    def test_linux_run_wineserver_resolution_order_for_ubuntu_2604_and_2404(self):
        cases = [
            (
                "env_override",
                {"WINEPREFIX": str(self.prefix), "WINESERVER": "/custom/wineserver"},
                {"wineserver64": "/usr/bin/wineserver64", "wineserver": "/usr/bin/wineserver"},
                {"/usr/lib/x86_64-linux-gnu/wine/wineserver", "/usr/lib/wine/wineserver64", "/usr/lib/wine/wineserver"},
                "/custom/wineserver",
            ),
            (
                "which_wineserver64",
                {"WINEPREFIX": str(self.prefix)},
                {"wineserver64": "/usr/bin/wineserver64", "wineserver": "/usr/bin/wineserver"},
                {"/usr/lib/x86_64-linux-gnu/wine/wineserver", "/usr/lib/wine/wineserver64", "/usr/lib/wine/wineserver"},
                "/usr/bin/wineserver64",
            ),
            (
                "which_wineserver",
                {"WINEPREFIX": str(self.prefix)},
                {"wineserver64": None, "wineserver": "/usr/bin/wineserver"},
                {"/usr/lib/x86_64-linux-gnu/wine/wineserver", "/usr/lib/wine/wineserver64", "/usr/lib/wine/wineserver"},
                "/usr/bin/wineserver",
            ),
            (
                "ubuntu_2604_ge72_wine10",
                {"WINEPREFIX": str(self.prefix)},
                {"wine64": "/usr/bin/wine64", "wineserver64": None, "wineserver": None},
                {"/usr/lib/x86_64-linux-gnu/wine/wineserver", "/usr/lib/wine/wineserver64", "/usr/lib/wine/wineserver"},
                "/usr/lib/x86_64-linux-gnu/wine/wineserver",
            ),
            (
                "ubuntu_2404_wineserver64",
                {"WINEPREFIX": str(self.prefix)},
                {"wineserver64": None, "wineserver": None},
                {"/usr/lib/wine/wine64", "/usr/lib/wine/wineserver64", "/usr/lib/wine/wineserver"},
                "/usr/lib/wine/wineserver64",
            ),
            (
                "ubuntu_2404_wineserver",
                {"WINEPREFIX": str(self.prefix)},
                {"wineserver64": None, "wineserver": None},
                {"/usr/lib/wine/wine64", "/usr/lib/wine/wineserver"},
                "/usr/lib/wine/wineserver",
            ),
            (
                "none_available",
                {"WINEPREFIX": str(self.prefix)},
                {"wine64": "/usr/bin/wine64", "wineserver64": None, "wineserver": None},
                set(),
                None,
            ),
        ]
        for label, base_env, which_map, exec_paths, expected_ws in cases:
            with self.subTest(case=label):
                _, factory = self._fake_proc(pid=65432, returncode=1, log_bytes=b"fail\n")
                with patch.object(snapshot.os, "name", "posix"), \
                        patch.dict(os.environ, base_env, clear=True), \
                        patch.object(snapshot.os.path, "realpath", side_effect=self._realpath_for_prefix("/")), \
                        patch.object(snapshot.os.path, "isfile", side_effect=lambda p: p in exec_paths), \
                        patch.object(snapshot.os, "access", side_effect=lambda p, mode: p in exec_paths), \
                        patch.object(snapshot.shutil, "which", side_effect=lambda name: which_map.get(name)), \
                        patch.object(snapshot.os, "killpg", side_effect=ProcessLookupError, create=True), \
                        patch.object(snapshot.subprocess, "Popen", side_effect=factory), \
                        patch.object(snapshot.subprocess, "run") as ws_run:
                    with self.assertRaisesRegex(ValueError, "Failed native resume"):
                        snapshot.run(self.work, self.args, self.request, self.lease)
                if expected_ws is None:
                    ws_run.assert_not_called()
                else:
                    ws_run.assert_called_once()
                    self.assertEqual(ws_run.call_args.args[0], [expected_ws, "-k"])
                    self.assertEqual(ws_run.call_args.kwargs["env"]["WINEPREFIX"], str(self.prefix))

    def test_linux_ge72_capture_and_sweep_stamp_device_and_slot_in_outputs(self):
        for name in ["Plugins/x86_64/CrusaderDE.dll", "StreamingAssets/Maps/Crater Lake.map",
                     *["Managed/" + name + ".dll" for name in snapshot.MANAGED]]:
            path = self.data / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(name.encode())
        build = self.root / "build"
        build.mkdir()
        (build / "controller.exe").write_bytes(b"controller")
        write(build / "controller.json", {
            "version": 1,
            "exe": sha(build / "controller.exe"),
            "sources": {"Match.cs": "f" * 64},
        })
        frozen = self.root / "frozen"
        out = self.root / "results"
        fake_fcntl = types.ModuleType("fcntl")
        fake_fcntl.LOCK_EX = 2
        fake_fcntl.LOCK_NB = 4
        fake_fcntl.flock = MagicMock()

        def simulate_wine(cmd, *, cwd, env, stdout, **kwargs):
            request = json.loads((cwd / "request.json").read_text(encoding="utf-8"))
            if request["mode"] == "capture":
                (cwd / "game.msv").write_bytes(b"native save")
                write(cwd / "state.json", {
                    "tick": 100, "clock": 101, "mapSize": 400,
                    "units": [{"Serial": 7, "Type": 55, "Owner": 1}],
                    "keeps": [{"Id": 2, "Owner": 1}],
                })
            else:
                frame = dict(tick=120, nativeTick=121, gold=200, food=40, population=12,
                             troops=[[1, 55], [1, 23], [2, 55]], buildings=[[1], [1], [2]])
                scores = [dict(seat=1, alive=True, winner=1, recruits=4, buildingsLost=0),
                          dict(seat=2, alive=False, winner=0, recruits=1, buildingsLost=1)]
                write(cwd / "diagnostic.json", dict(
                    tick=120, nativeTick=121, outcome="victorious",
                    frames=[dict(frame, tick=101, nativeTick=102), frame],
                    scores=scores, events=[],
                ))
            proc = MagicMock()
            proc.pid = 7777
            proc.wait.return_value = 0
            proc.poll.return_value = 0
            return proc

        with patch.object(snapshot.os, "name", "posix"), \
                patch.object(snapshot, "Path", type(self.root)), \
                patch.object(snapshot, "NATIVE_SHA256", sha(self.data / "Plugins/x86_64/CrusaderDE.dll")), \
                patch.object(snapshot, "LOCK", self.root / "native-slot.lock"), \
                patch.dict(sys.modules, {"fcntl": fake_fcntl}), \
                patch.dict(os.environ, {"WINEPREFIX": str(self.prefix)}, clear=True), \
                patch.object(snapshot.os.path, "realpath", side_effect=self._realpath_for_prefix("/")), \
                patch.object(snapshot.os.path, "isfile", side_effect=lambda p: p == "/usr/lib/wine/wine64"), \
                patch.object(snapshot.os, "access", side_effect=lambda p, mode: p == "/usr/lib/wine/wine64"), \
                patch.object(snapshot.subprocess, "Popen", side_effect=simulate_wine):
            snapshot.main([
                "capture", "--data", str(self.data), "--reservation", str(self.lease_path),
                "--out", str(frozen), "--tick", "100", "--map", "Crater Lake",
                "--build", str(build), "--build-sha256", sha(build / "controller.json"),
            ])
            pin = sha(frozen / "manifest.json")
            snapshot.main([
                "resume", "--data", str(self.data), "--reservation", str(self.lease_path),
                "--snapshot", str(frozen), "--sha256", pin, "--out", str(out), "--ticks", "20",
            ])

        manifest = json.loads((frozen / "manifest.json").read_text(encoding="utf-8"))
        comparison = json.loads((out / "comparison.json").read_text(encoding="utf-8"))
        self.assertEqual(manifest["device"], "MSI GE72")
        self.assertEqual(comparison["device"], "MSI GE72")
        self.assertEqual(comparison["slot"], "simulation")
        self.assertEqual(comparison["host"], socket.gethostname())

    def test_linux_run_maps_posix_prefix_and_data_paths_to_z_drive(self):
        posix_prefix = "/home/ge72/.local/share/crushader-verification/prefix-snapshot"
        posix_data = PurePosixPath("/srv/crusader/" + GAME_NAME + "_Data")
        args = types.SimpleNamespace(data=posix_data, reservation=self.lease_path)
        _, factory = self._fake_proc(returncode=0)
        with patch.object(snapshot.os, "name", "posix"), \
                patch.dict(os.environ, {"WINEPREFIX": posix_prefix}, clear=True), \
                patch.object(snapshot.os.path, "realpath",
                             side_effect=self._realpath_for_prefix("/", prefix=posix_prefix)) as realpath, \
                patch.object(snapshot.os.path, "isfile", side_effect=lambda p: p == "/usr/lib/wine/wine64"), \
                patch.object(snapshot.os, "access", side_effect=lambda p, mode: p == "/usr/lib/wine/wine64"), \
                patch.object(snapshot.subprocess, "Popen", side_effect=factory) as popen:
            snapshot.run(self.work, args, self.request, self.lease)

        self.assertEqual(realpath.call_args_list[0].args, (posix_prefix + "/dosdevices/z:",))
        self.assertEqual(popen.call_args.args[0][2], "Z:\\srv\\crusader\\" + GAME_NAME + "_Data")

    @unittest.skipUnless(os.name == "nt", "Windows byte-for-byte behavior check")
    def test_windows_run_preserves_subprocess_run_and_environment(self):
        win_lease = dict(self.lease, device="MSI PC", slot="live-match")
        write(self.lease_path, win_lease)
        with patch.dict(os.environ, {"TEMP": r"D:\tmp", "TMP": r"D:\tmp", "FRONTIER_EXTRA": "drop"}, clear=True), \
                patch.object(snapshot.subprocess, "run") as run_mock, \
                patch.object(snapshot.subprocess, "Popen") as popen_mock:
            snapshot.run(self.work, self.args, self.request, win_lease)
        popen_mock.assert_not_called()
        run_mock.assert_called_once()
        cmd = run_mock.call_args.args[0]
        kwargs = run_mock.call_args.kwargs
        self.assertEqual(cmd, [str(self.work / "controller.exe"), str(self.data)])
        self.assertNotIn("start_new_session", kwargs)
        self.assertEqual(kwargs["env"]["TEMP"], r"D:\tmp")
        self.assertEqual(kwargs["env"]["TMP"], r"D:\tmp")
        self.assertNotIn("WAYLAND_DISPLAY", kwargs["env"])
        self.assertNotIn("FRONTIER_EXTRA", kwargs["env"])
        self.assertFalse((self.work / "tmp").exists())
