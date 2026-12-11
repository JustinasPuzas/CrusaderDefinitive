"""Check atomic automatic replay export without invoking the game engine."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from Shared.game import framework_dir


PROBE = r'''
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Diagnostics;
internal static class ReplayProbe
{
    private sealed class SlowPayload
    {
        internal readonly ManualResetEvent Ready=new ManualResetEvent(false),Release=new ManualResetEvent(false);
        public int tick {get {Ready.Set();if(!Release.WaitOne(5000))throw new Exception("Writer did not run in background.");return 1;}}
    }
    private static void Main(string[] args)
    {
        string output=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"recordings");
        Environment.SetEnvironmentVariable("FRONTIER_REPLAY_DIR",args[0]=="off" ? "off" : output);
        int tick=1;
        if(args[0]=="writers") {
            int seat=Int32.Parse(args[1]);
            string content=new string('x',512*1024);
            var recorder=SteamReplay.TryStart(seat,"Lord "+seat,"Lake",
                ()=>new {recordingSeat=seat,tick,content},"cc35bb6497344277b5db56b0cb09496b");
            for(tick=1;tick<=6;tick++)recorder.Save(true);
            return;
        }
        if(args[0]=="group") {
            string session=Guid.NewGuid().ToString("N");
            var seats=Enumerable.Range(2,4).Select(seat=>SteamReplay.TryStart(seat,"Lord "+seat,"Lake",
                ()=>new {recordingSeat=seat,tick=seat==3?600:tick,label="</script> ☀"},session)).ToArray();
            foreach(var recorder in seats)recorder.Save();
            tick=24000;
            var jobs=seats.Select(r=>new Thread(()=>r.Save(true))).ToArray();
            foreach(var job in jobs)job.Start();
            foreach(var job in jobs)job.Join();
            SteamReplay.TryStart(2,"Lord 2","Lake",()=>new {recordingSeat=2,tick=1},
                Guid.NewGuid().ToString("N")).Save(true);
            return;
        }
        var slow=new SlowPayload();
        bool slowFirst=args[0]=="background";
        var replay=SteamReplay.TryStart(3,"Copper:/ Rider","Lake <script>",()=>slowFirst ? (object)slow : new {
            map="Lake </script><script>bad()</script>",tick=tick,outcome="Recording",frames=new[]{new {tick=tick}}
        });
        if(args[0]=="off" || args[0]=="missing") {
            if(replay!=null || Directory.Exists(output))throw new Exception("Disabled recording created a file.");
            return;
        }
        if(replay==null)throw new Exception("The recorder did not start.");
        if(args[0]=="background") {
            var clock=Stopwatch.StartNew();
            replay.Save();
            if(clock.ElapsedMilliseconds>500 || !slow.Ready.WaitOne(3000))throw new Exception("Checkpoint blocked the command thread.");
            slowFirst=false;tick=12000;replay.Save();
            slow.Release.Set();replay.Save(true);
            Console.WriteLine(Directory.GetFiles(output,"*.html").Single());
            return;
        }
        replay.Save(true);
        string path=Directory.GetFiles(output,"*.html").Single();
        if(args[0]=="locked") {
            string original=File.ReadAllText(path);
            using(var locked=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None)) {
                tick=12000;replay.Save(true);
            }
            if(File.ReadAllText(path)!=original)throw new Exception("Failed checkpoint altered the valid replay.");
            tick=24000;replay.Save(true);
        } else {
            for(int i=2;i<80;i++) {tick=i;replay.Save();}
            tick=12000;replay.Save(true);
        }
        if(Directory.GetFiles(output,"*.html").Length!=1 || Directory.GetFiles(output,"*.pending").Length!=0)
            throw new Exception("Replay export left extra files.");
        Console.WriteLine(path);
    }
}
'''


class SteamReplayTest(unittest.TestCase):
    def run_probe(self, mode):
        with tempfile.TemporaryDirectory(prefix="frontier-replay-export-") as temp:
            work = Path(temp)
            source = work / "ReplayProbe.cs"
            source.write_text(PROBE, encoding="utf-8")
            exe = work / "ReplayProbe.exe"
            framework = framework_dir()
            subprocess.run([str(framework / "csc.exe"), "/nologo", "/out:" + str(exe),
                            "/r:" + str(framework / "System.Web.Extensions.dll"), str(source),
                            str(ROOT / "Mods/PlayerSkirmish/SteamReplay.cs")], check=True)
            if mode != "missing":
                (work / "replay.html").write_text("<script>const DATA=__MATCH_DATA__;</script>", encoding="utf-8")
            if mode == "writers":
                writers = [subprocess.Popen([str(exe), mode, str(seat)],
                           stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True) for seat in range(2, 6)]
                for writer in writers:
                    _, errors = writer.communicate(timeout=30)
                    self.assertEqual(writer.returncode, 0, errors)
                    self.assertEqual(errors.strip(), "")
                group, = (work / "recordings/Whole matches").glob("*.html")
                content = group.read_text(encoding="utf-8")
                states = json.loads(content.removeprefix("<script>const DATA=")
                                    .removesuffix(";</script>"))["recordings"]
                self.assertEqual([(s["recordingSeat"], s["tick"]) for s in states],
                                 [(2, 6), (3, 6), (4, 6), (5, 6)])
                return
            result = subprocess.run([str(exe), mode], capture_output=True, text=True, timeout=15)
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
            files = list((work / "recordings").glob("*.html"))
            if mode == "group":
                self.assertEqual(len(files), 5)
                groups = []
                for group in (work / "recordings/Whole matches").glob("*.html"):
                    content = group.read_text(encoding="utf-8")
                    groups.append(json.loads(content.removeprefix("<script>const DATA=")
                                             .removesuffix(";</script>"))["recordings"])
                groups.sort(key=len)
                self.assertEqual([len(g) for g in groups], [1, 4])
                self.assertEqual([(s["recordingSeat"], s["tick"]) for s in groups[-1]],
                                 [(2, 24000), (3, 600), (4, 24000), (5, 24000)])
                self.assertEqual(groups[-1][0]["label"], "</script> ☀")
                self.assertFalse(list((work / "recordings").rglob("*.pending")))
                return
            if mode in ("off", "missing"):
                self.assertFalse(files)
                return
            self.assertEqual(len(files), 1)
            content = files[0].read_text(encoding="utf-8")
            self.assertNotIn("</script><script>bad", content)
            payload = content.removeprefix("<script>const DATA=").removesuffix(";</script>")
            state = json.loads(payload)
            self.assertEqual(state["tick"], 24000 if mode == "locked" else 12000)
            self.assertEqual(state["map"], "Lake </script><script>bad()</script>")

    def test_checkpoint_replaces_same_replay(self):
        self.run_probe("success")

    def test_partial_and_concurrent_whole_match_checkpoints(self):
        self.run_probe("group")

    def test_four_processes_publish_without_read_replace_races(self):
        self.run_probe("writers")

    def test_serialization_keeps_command_thread_available(self):
        self.run_probe("background")

    def test_failed_checkpoint_preserves_last_replay(self):
        self.run_probe("locked")

    def test_disabled_and_unavailable_recording(self):
        self.run_probe("off")
        self.run_probe("missing")


if __name__ == "__main__":
    unittest.main()
