using System;
using System.Collections.Generic;
using System.IO;
using Crusader.Game;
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
    private bool adviserStarted;
    private string adviceSource;
    private const int FrontierAdviceLifetime=24000;
    private bool FrontierAdviserEnabled {
        get {return frontierLeader && new[]{"luna","terra","both"}.Contains(frontierAdviser);}
    }
    private string AdviceFolder {
        get {
            string folder=Path.Combine(adviserRoot,matchId);
            return frontierName==null ? folder : Path.Combine(folder,"team-"+frontierTeam);
        }
    }

    internal void StartConfiguredAdviser()
    {
        if(adviserStarted || frontierName!=null && !FrontierAdviserEnabled) return;
        string script=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"adviser.py");
        if(!File.Exists(script) || frontierName==null && !File.Exists(Path.Combine(adviserRoot,"terra-thread.txt"))) return;
        try {
            Directory.CreateDirectory(AdviceFolder);
            using (var self=System.Diagnostics.Process.GetCurrentProcess())
            using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo {
                FileName="py.exe", Arguments="-3 -B \""+script+"\" --match "+matchId+" --parent "+self.Id+
                    (frontierName==null ? "" : " --frontier --team "+frontierTeam+" --mode "+frontierAdviser),
                WorkingDirectory=AdviceFolder, UseShellExecute=false, CreateNoWindow=true
            })) {adviserStarted=true;}
        } catch(Exception ex) {
            Console.Error.WriteLine("Adviser auto-start unavailable: "+ex.Message);
        }
    }

    // The team plan transport can replay this same bounded decision on teammates.
    internal bool ApplyFrontierAdvice(string nextPosture,string nextFocus,string milestone)
    {
        if(!new[]{"balanced","fortify","raid","assault"}.Contains(nextPosture) ||
            !new[]{"balanced","mobile","ranged","heavy"}.Contains(nextFocus) ||
            !new[]{"economy","outer_wall","muster","relief","automatic"}.Contains(milestone)) return false;
        posture=nextPosture; focus=nextFocus; frontierMilestone=milestone;
        return true;
    }

    private void ResetAdvice()
    {
        posture="balanced"; focus="balanced";
        if(frontierName!=null) frontierMilestone="automatic";
    }

    private static E.LogicDebugInfo Terrain(int x, int y)
    {
        E.LogicDebugInfo cell;
        GameWorld.TryReadTile(x, y, out cell);
        return cell;
    }

    private void SampleMap(List<Building> buildings)
    {
        var keeps = buildings.Where(b => (b.Owner == seat || Opposes(b.Owner) || alliedLords.Contains(b.Owner)) &&
            IsKeep(b.Type)).ToList();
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
        public string milestone {get;set;}
        public string source {get;set;}
        public int team {get;set;}
        public int seat {get;set;}
    }

    private bool ApplyAdvice(Advice plan,int tick)
    {
        int lifetime=frontierName==null ? 3000 : FrontierAdviceLifetime;
        if(plan==null || plan.match!=matchId || plan.tick<=adviceTick || plan.tick>lastSnapshot ||
            tick-plan.tick>lifetime || tick<plan.tick) return false;
        if(frontierName!=null) {
            if(!FrontierAdviserEnabled || plan.team!=frontierTeam || plan.seat!=seat ||
                !new[]{"luna","terra"}.Contains(plan.source) || frontierAdviser!="both" && plan.source!=frontierAdviser ||
                !ApplyFrontierAdvice(plan.posture,plan.focus,plan.milestone)) return false;
        } else {
            if(!new[]{"balanced","fortify","raid","assault"}.Contains(plan.posture) ||
                !new[]{"balanced","mobile","ranged","heavy"}.Contains(plan.focus)) return false;
            posture=plan.posture; focus=plan.focus;
        }
        adviceTick=plan.tick; adviceSource=plan.source;
        advicePlans.Add(new {tick,plan.posture,plan.focus,plan.milestone,plan.source,plan.reason});
        Log(tick,(plan.source ?? "Terra")+" plan from tick "+adviceTick+": "+posture+", "+focus+
            (frontierName==null ? "" : ", "+frontierMilestone));
        return true;
    }

    private void WarRoom(int tick, E.PlayStateReturnData* hud, List<Building> buildings, List<Soldier> troops)
    {
        if(frontierName!=null && !FrontierAdviserEnabled) return;
        if(checkpoints && !waitingForPlan) return;
        if (!checkpoints && tick-adviceTick > (frontierName==null ? 3000 : FrontierAdviceLifetime)) ResetAdvice();
        try {
            string folder = AdviceFolder;
            string lease = Path.Combine(folder,"listening");
            if(frontierName==null && !File.Exists(lease)) lease=Path.Combine(adviserRoot,"listening");
            if (!File.Exists(lease) || DateTime.UtcNow-File.GetLastWriteTimeUtc(lease)>TimeSpan.FromMinutes(3)) {
                ResetAdvice(); return;
            }
            Directory.CreateDirectory(folder);
            string reply = Path.Combine(folder,"plan.json");
            if (File.Exists(reply)) {
                try {ApplyAdvice(wireJson.Deserialize<Advice>(File.ReadAllText(reply)),tick);}
                catch(ArgumentException) {} // A truncated or malformed reply cannot stop the snapshots.
            }
            if (tick-lastSnapshot < (frontierName==null ? 200 : 400)) return;
            if (terrainRows==null) SampleMap(buildings);
            var combatants = troops.Where(u=>u.Owner==seat || Opposes(u.Owner) || alliedLords.Contains(u.Owner)).ToList();
            var threatenedKeeps=buildings.Where(b=>IsKeep(b.Type) && (b.Owner==seat || alliedLords.Contains(b.Owner)))
                .Where(b=>combatants.Count(u=>Opposes(u.Owner) && u.Distance(b.X,b.Y)<=60)>=4).Select(b=>b.Owner).ToArray();
            var snapshot = new {
                version=1, match=matchId, tick, seat, checkpoint=checkpoints, phase=peaceActive?"peacetime build-up":Phase(tick), posture, focus,
                team=frontierTeam, leader=frontierLeader, adviser=frontierAdviser, frontier=frontierName,
                milestone=frontierMilestone, growthStage, enclosed, alliedSeats=alliedLords.OrderBy(s=>s).ToArray(), threatenedKeeps, adviceSource,
                onlineMatch, peaceMinutes, peaceTicksRemaining=Math.Max(0,peaceEndClock-hud->game_time),
                sincePeaceEnded=peaceEndTick>0 ? tick-peaceEndTick : 0,
                ironMines=Count(counts,IronMine), bakeries=Count(counts,Bakery),
                widenedWallTiles=observedWallCourses.Count,dugMoatTiles=moatWetTiles,
                resourcePerimeterPlanned=resourcePerimeter!=null,resourcePerimeterClosed=resourceClosed,
                quarries=Count(counts,Quarry), oxTethers=Count(counts,OxTether), stoneTarget=frontierStoneTarget, peasantsAvailable=hud->peasants_available_for_troops,
                appliedTick=adviceTick, gold=hud->gold, food=hud->total_food, wood=hud->resources[GoodWood], stone=hud->resources[GoodStone],
                population=hud->population, housing=hud->housing_cap, home=new[]{home.X,home.Y},
                nearKeep=combatants.Count(u=>Opposes(u.Owner) && u.Distance(home.X,home.Y)<=75),
                units=combatants.Select(u=>new[]{u.Owner,u.Type,u.X,u.Y}).ToArray(),
                buildings=buildings.Where(b=>b.Owner==seat || Opposes(b.Owner) || alliedLords.Contains(b.Owner)).Select(b=>new[]{b.Owner,b.Type,b.X,b.Y}).ToArray(),
                walls=curtain==null ? new int[0][] : curtain.Where(s=>s.Mapper==WallMapper && s.Confirmed)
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
        if(frontierName!=null && !FrontierAdviserEnabled) return;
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
