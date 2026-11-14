using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using E = EngineInterface;

public sealed unsafe partial class Captain
{
    private readonly string matchId = Guid.NewGuid().ToString("N");
    private static readonly string adviserRoot = Environment.GetEnvironmentVariable("CAPTAIN_ADVISER_DIR") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CrusaderCaptain", "adviser");
    private readonly JavaScriptSerializer wireJson = new JavaScriptSerializer();
    private string posture = "balanced", focus = "balanced";
    private int adviceTick = -1, lastSnapshot = -1000;
    private string[] terrainRows;
    private int mapLeft, mapTop, tileStep;
    private bool ioFailed;
    private bool checkpoints, waitingForPlan;
    private readonly List<object> advicePlans=new List<object>();

    internal void StartConfiguredAdviser()
    {
        string script=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"adviser.py");
        if(!File.Exists(Path.Combine(adviserRoot,"terra-thread.txt")) || !File.Exists(script)) return;
        try {
            using (var self=System.Diagnostics.Process.GetCurrentProcess())
            using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo {
                FileName="py.exe", Arguments="-3 -B \""+script+"\" --match "+matchId+" --parent "+self.Id,
                WorkingDirectory=adviserRoot, UseShellExecute=false, CreateNoWindow=true
            })) {}
        } catch(System.ComponentModel.Win32Exception ex) {
            Console.Error.WriteLine("Terra auto-start unavailable: "+ex.Message);
        }
    }

    private static E.LogicDebugInfo Terrain(int x, int y)
    {
        E.LogicDebugInfo cell = new E.LogicDebugInfo();
        if (x >= 0 && x < 800 && y >= 0 && y < 800)
            E.DLL_GetLayerDebug(x, y, (byte*)&cell);
        return cell;
    }

    private void SampleMap(List<Building> buildings)
    {
        var keeps = buildings.Where(b => (b.Owner == seat || Opposes(b.Owner)) && b.Type >= 40 && b.Type <= 44).ToList();
        mapLeft = Math.Max(0, keeps.Min(b => b.X) - 65);
        mapTop = Math.Max(0, keeps.Min(b => b.Y) - 65);
        tileStep = Math.Max(2, (Math.Max(keeps.Max(b=>b.X)+65-mapLeft,keeps.Max(b=>b.Y)+65-mapTop)+63)/64);
        terrainRows = new string[64];
        for (int row=0; row<64; row++) {
            var cells = new char[64];
            for (int col=0; col<64; col++) {
                var tile = Terrain(mapLeft+col*tileStep,mapTop+row*tileStep);
                cells[col] = tile.path_connection_layer <= 0 ? '#' : tile.town_oasis>0 ? 'o' :
                    tile.height_layer > 8 ? '^' : '.';
            }
            terrainRows[row] = new string(cells);
        }
    }

    private static void Publish(string path, string json)
    {
        string pending = path + ".pending";
        File.WriteAllText(pending, json);
        if (File.Exists(path)) File.Replace(pending,path,null);
        else File.Move(pending,path);
    }

    private sealed class Advice
    {
        public string match {get;set;}
        public int tick {get;set;}
        public string posture {get;set;}
        public string focus {get;set;}
        public string reason {get;set;}
    }

    private void WarRoom(int tick, E.PlayStateReturnData* hud, List<Building> buildings, List<Soldier> troops)
    {
        if(checkpoints && !waitingForPlan) return;
        if (!checkpoints && tick-adviceTick > 3000) { posture="balanced"; focus="balanced"; }
        try {
            string folder = Path.Combine(adviserRoot,matchId);
            string lease = Path.Combine(folder,"listening");
            if(!File.Exists(lease)) lease=Path.Combine(adviserRoot,"listening");
            if (!File.Exists(lease) || DateTime.UtcNow-File.GetLastWriteTimeUtc(lease)>TimeSpan.FromMinutes(3)) {
                posture="balanced"; focus="balanced"; return;
            }
            Directory.CreateDirectory(folder);
            string reply = Path.Combine(folder,"plan.json");
            if (File.Exists(reply)) {
                var plan = wireJson.Deserialize<Advice>(File.ReadAllText(reply));
                if (plan != null && plan.match==matchId && plan.tick>adviceTick && plan.tick<=lastSnapshot &&
                    tick-plan.tick<=3000 && new[]{"balanced","fortify","raid","assault"}.Contains(plan.posture) &&
                    new[]{"balanced","mobile","ranged","heavy"}.Contains(plan.focus)) {
                    adviceTick=plan.tick; posture=plan.posture; focus=plan.focus;
                    advicePlans.Add(new {tick,plan.posture,plan.focus,plan.reason});
                    Log(tick,"Terra plan from tick " + adviceTick + ": " + posture + ", " + focus);
                }
            }
            if (tick-lastSnapshot < 200) return;
            if (terrainRows==null) SampleMap(buildings);
            var combatants = troops.Where(u=>u.Owner==seat || Opposes(u.Owner)).ToList();
            var snapshot = new {
                version=1, match=matchId, tick, seat, checkpoint=checkpoints, phase=peaceActive?"peacetime build-up":Phase(tick), posture, focus,
                peaceMinutes, peaceTicksRemaining=Math.Max(0,peaceEndClock-hud->game_time),
                sincePeaceEnded=peaceEndTick>0 ? tick-peaceEndTick : 0,
                ironMines=Count(counts,5), bakeries=Count(counts,17), peasantsAvailable=hud->peasants_available_for_troops,
                appliedTick=adviceTick, gold=hud->gold, food=hud->total_food, wood=hud->resources[2], stone=hud->resources[4],
                population=hud->population, housing=hud->housing_cap, home=new[]{home.X,home.Y},
                nearKeep=combatants.Count(u=>Opposes(u.Owner) && u.Distance(home.X,home.Y)<=75),
                units=combatants.Select(u=>new[]{u.Owner,u.Type,u.X,u.Y}).ToArray(),
                buildings=buildings.Where(b=>b.Owner==seat || Opposes(b.Owner)).Select(b=>new[]{b.Owner,b.Type,b.X,b.Y}).ToArray(),
                walls=curtain==null ? new int[0][] : curtain.Where(s=>s.Mapper==25 && s.Confirmed)
                    .Select(s=>new[]{s.X,s.Y}).ToArray(), mapLeft, mapTop, tileStep, terrain=terrainRows
            };
            Publish(Path.Combine(folder,"state.json"), wireJson.Serialize(snapshot));
            lastSnapshot=tick;
            ioFailed=false;
        } catch (Exception e) {
            if (!ioFailed) Console.Error.WriteLine("Captain adviser unavailable: "+e.Message);
            ioFailed=true;
        }
    }
    internal void EnableCheckpoints() {checkpoints=true;StartConfiguredAdviser();}
    internal void WaitForAdvice(int tick,E.PlayStateReturnData* hud,Battlefield board)
    {
        if(home==null || enemy==null) return;
        waitingForPlan=true;
        var timer=System.Diagnostics.Stopwatch.StartNew();
        var buildings=board.Buildings();var troops=board.Army();
        while(adviceTick!=tick) {
            WarRoom(tick,hud,buildings,troops);
            if(timer.Elapsed.TotalSeconds>145) throw new IOException("No fresh Terra reply for checkpoint "+tick+". Check the adviser and Codex sign-in.");
            if(adviceTick!=tick) System.Threading.Thread.Sleep(200);
        }
        waitingForPlan=false;
    }
}
