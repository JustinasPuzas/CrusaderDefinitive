"""Exercise the public snapshot workflow with only the native process replaced."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import socket
import subprocess
from subprocess import run as run_viewer
import sys
import tempfile
import time
import unittest
from unittest.mock import patch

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
        for ctx in (patch.dict(os.environ, WINEPREFIX=str(self.root / "prefix")),
                    patch.object(snapshot, "NATIVE_SHA256", sha(self.native)),
                    patch.object(snapshot, "LOCK", self.root / "native-slot.lock"),
                    patch.object(snapshot.subprocess, "run", side_effect=self.process)):
            self.addCleanup(ctx.stop)
            self.launch = ctx.start()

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
