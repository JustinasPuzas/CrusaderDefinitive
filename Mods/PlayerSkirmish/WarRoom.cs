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
    private const int LocalWarRoomCadenceTicks=600;
    private const int LocalPostureMinDwellTicks=1200;
    private const int LocalRecentThreatWindowTicks=4000;
    private static readonly string[] RemoteAdviserPostures={"balanced","fortify","raid","assault"};
    private static readonly string[] RemoteAdviserFocuses={"balanced","mobile","ranged","heavy"};
    private static readonly string[] ValidFrontierPostures={"balanced","fortify","raid","assault","boom","defend","counterpush"};
    private static readonly string[] ValidFrontierFocuses={"balanced","mobile","ranged","heavy","economy","fortify","army","siege"};
    private static readonly string[] ValidFrontierMilestones={"economy","outer_wall","muster","relief","automatic"};
    private bool localStrategyInitialized;
    private int localStrategyEvaluatedTick, localPostureChangedTick, localFocusChangedTick;
    private bool localLastPeaceActive, localSawSignificantThreat;
    private int localLastSignificantThreatTick;
    private bool FrontierAdviserEnabled {
        get {return frontierLeader && new[]{"luna","terra","both"}.Contains(frontierAdviser);}
    }
    private bool LocalDirectorEnabled {
        get {return frontierName!=null && !FrontierAdviserEnabled && (String.IsNullOrEmpty(frontierAdviser) || frontierAdviser=="local");}
    }
    private string AdviceFolder {
        get {
            string folder=Path.Combine(adviserRoot,matchId);
            return frontierName==null ? folder : Path.Combine(folder,"team-"+frontierTeam);
        }
    }

    internal static string NormalizePosture(string value)
    {
        return String.IsNullOrEmpty(value) ? "balanced" : value;
    }

    internal static string NormalizeFocus(string value)
    {
        return String.IsNullOrEmpty(value) ? "balanced" : value;
    }

    internal static bool IsDefensivePosture(string value)
    {
        return value=="defend" || value=="fortify";
    }

    internal static bool IsBoomPosture(string value)
    {
        return value=="boom";
    }

    internal static bool IsRaidPosture(string value)
    {
        return value=="raid";
    }

    internal static bool IsAggressivePosture(string value)
    {
        return value=="counterpush" || value=="assault";
    }

    internal static bool IsEconomyFocus(string value)
    {
        return value=="economy";
    }

    internal static bool IsFortifyFocus(string value)
    {
        return value=="fortify";
    }

    internal static bool IsArmyFocus(string value)
    {
        return value=="army";
    }

    internal static bool IsSiegeFocus(string value)
    {
        return value=="siege";
    }

    // Normalized strategic aggression feature in [0.0, 1.0] for recruitment policy integration (e.g. FrontierRecruitPolicy).
    internal static double PostureAggressionFor(string postureValue)
    {
        switch(NormalizePosture(postureValue)) {
            case "defend":
            case "fortify":
                return 0.0;
            case "boom":
                return 0.25;
            case "balanced":
                return 0.5;
            case "raid":
                return 0.75;
            case "counterpush":
            case "assault":
                return 1.0;
            default:
                return 0.5;
        }
    }

    internal double PostureAggression()
    {
        return PostureAggressionFor(posture);
    }

    internal struct LocalStrategyTelemetry
    {
        public int Tick;
        public bool PeaceActive;
        public int PeaceTicksRemaining;
        public int OwnArmyCount;
        public double OwnArmyPower;
        public int AlliedArmyCount;
        public double AlliedArmyPower;
        public int EnemyArmyCount;
        public double EnemyArmyPower;
        public int HomeThreatCount;
        public double HomeThreatPower;
        public int HomeGuardCount;
        public double HomeGuardPower;
        public int EnemySiegeThreatCount;
        public bool HasHomeBreach;
        public bool CastleDefenseActive;
        public bool OwnKeepSealed;
        public bool AllyUnderSiege;
        public bool LordEndangered;
        public bool HasEconomy;
        public int Gold;
        public int Food;
        public bool HasRaidOpportunity;
        public bool RaidActive;
        public bool EnemyFortified;
        public bool EnemyBreachOpen;
        public int OwnSiegeEngines;
        public bool FrontierMarching;
        public bool RecentDefenseCleared;
        public FrontierLords.Specialty Specialty;
    }

    internal struct LocalStrategyDecision
    {
        public string Posture;
        public string Focus;
        public string Milestone;
        public string Reason;
        public bool Emergency;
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
        if(!ValidFrontierPostures.Contains(nextPosture) ||
            !ValidFrontierFocuses.Contains(nextFocus) ||
            !ValidFrontierMilestones.Contains(milestone)) return false;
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
                !RemoteAdviserPostures.Contains(plan.posture) || !RemoteAdviserFocuses.Contains(plan.focus) ||
                !ApplyFrontierAdvice(plan.posture,plan.focus,plan.milestone)) return false;
        } else {
            if(!RemoteAdviserPostures.Contains(plan.posture) ||
                !RemoteAdviserFocuses.Contains(plan.focus)) return false;
            posture=plan.posture; focus=plan.focus;
        }
        adviceTick=plan.tick; adviceSource=plan.source;
        if(advicePlans!=null) advicePlans.Add(new {tick,plan.posture,plan.focus,plan.milestone,plan.source,plan.reason});
        Log(tick,(plan.source ?? "Terra")+" plan from tick "+adviceTick+": "+posture+", "+focus+
            (frontierName==null ? "" : ", "+frontierMilestone));
        return true;
    }

    private LocalStrategyTelemetry CollectLocalStrategyTelemetry(int tick, E.PlayStateReturnData* hud,
        List<Building> buildings, List<Soldier> troops)
    {
        var t=default(LocalStrategyTelemetry);
        t.Tick=tick;
        t.PeaceActive=peaceActive;
        t.PeaceTicksRemaining=peaceActive && hud!=null && peaceEndClock>0 ? Math.Max(0,peaceEndClock-hud->game_time) : 0;
        t.Specialty=specialty;
        t.Gold=hud!=null ? hud->gold : 0;
        t.Food=hud!=null ? hud->total_food : 0;
        t.FrontierMarching=frontierMarching;
        t.RaidActive=raidTargetId>0;
        t.CastleDefenseActive=castleDefenseStarted>0;

        var ownBuildings=buildings==null ? new List<Building>() : buildings.Where(b=>b.Owner==seat).ToList();
        t.HasEconomy=hasEconomy ||
            (ownBuildings.Any(b=>b.Type==Granary) && ownBuildings.Any(b=>b.Type==Market)) ||
            (counts!=null && Count(counts,Granary)>0 && Count(counts,Market)>0);

        var ours=troops==null ? new List<Soldier>() : troops.Where(u=>u.Owner==seat).ToList();
        var foes=troops==null ? new List<Soldier>() : troops.Where(u=>Opposes(u.Owner)).ToList();
        var ownField=ours.Where(FieldSoldier).ToList();
        t.OwnArmyCount=ownField.Count;
        t.OwnArmyPower=CastleStrength(ownField);
        t.OwnSiegeEngines=ours.Count(OffensiveSiegeEngine);

        int friendlySeats=1;
        if(alliedLords!=null && alliedLords.Count>0) {
            if(troops!=null) {
                var alliedField=troops.Where(u=>alliedLords.Contains(u.Owner) && FieldSoldier(u)).ToList();
                t.AlliedArmyCount=alliedField.Count;
                t.AlliedArmyPower=CastleStrength(alliedField);
            }
            if(buildings!=null) {
                int liveAlliedKeeps=buildings.Count(b=>alliedLords.Contains(b.Owner) && IsKeep(b.Type));
                if(liveAlliedKeeps>0) friendlySeats+=liveAlliedKeeps;
            }
        }

        var allOpposingField=foes.Where(FieldSoldier).ToList();
        var targetEnemyField=enemy!=null ? allOpposingField.Where(u=>u.Owner==enemy.Owner).ToList() : allOpposingField;
        double targetEnemyPower=CastleStrength(targetEnemyField);
        double scaledOpposingPower=CastleStrength(allOpposingField)/Math.Max(1,friendlySeats);
        int scaledOpposingCount=(allOpposingField.Count+Math.Max(1,friendlySeats)-1)/Math.Max(1,friendlySeats);
        t.EnemyArmyCount=Math.Max(targetEnemyField.Count,scaledOpposingCount);
        t.EnemyArmyPower=Math.Max(targetEnemyPower,scaledOpposingPower);

        if(home!=null) {
            var nearHomeFoes=foes.Where(u=>(FieldSoldier(u) || Siege(u.Type)) && u.Distance(home.X,home.Y)<=55).ToList();
            t.HomeThreatCount=Math.Max(ActiveHomeThreat(),nearHomeFoes.Count);
            t.HomeThreatPower=CastleStrength(nearHomeFoes);
            t.EnemySiegeThreatCount=DetectThreateningSiegeEngines(foes,buildings,false).Count;
            var nearHomeOurs=ours.Where(u=>(FieldSoldier(u) || (IsDefensiveTowerMount(u.Type) && mannedMounts!=null && mannedMounts.Contains(u.Serial))) &&
                (frontierHomeGuard.Contains(u.Serial) || u.Distance(home.X,home.Y)<=55)).ToList();
            t.HomeGuardCount=nearHomeOurs.Count;
            t.HomeGuardPower=CastleStrength(nearHomeOurs)+nearHomeOurs.Count(u=>u.Type==Mangonel)*4.0;
        }
        bool homeBreach=layerBreachObserved;
        if(!homeBreach && buildings!=null && previousPerimeters!=null && layerObservedSites!=null)
            homeBreach=HasObservedLayerBreach(buildings);
        t.HasHomeBreach=homeBreach;
        t.OwnKeepSealed=home!=null && OwnKeepSealed(buildings);
        t.LordEndangered=FrontierLordEndangered(foes);

        bool allySieged=AllyActivelyUnderSiege();
        if(!allySieged && buildings!=null && alliedLords!=null && alliedLords.Count>0) {
            allySieged=buildings.Any(b=>IsKeep(b.Type) && alliedLords.Contains(b.Owner) &&
                foes.Count(u=>(FieldSoldier(u) || Siege(u.Type)) && u.Distance(b.X,b.Y)<=55)>=6);
        }
        t.AllyUnderSiege=allySieged;

        if(!peaceActive && home!=null && buildings!=null) {
            t.HasRaidOpportunity=RaidOpportunity(buildings,foes)!=null;
        }
        if(enemy!=null && buildings!=null) {
            t.EnemyFortified=buildings.Any(b=>b.Owner==enemy.Owner && (TeamEnclosure.Tower(b.Type) || TeamEnclosure.Gate(b.Type)));
        }
        t.EnemyBreachOpen=enemyFortDestroyed || breachPassable;
        t.RecentDefenseCleared=!t.PeaceActive && localSawSignificantThreat && t.HomeThreatCount<2 &&
            tick>=localLastSignificantThreatTick && tick-localLastSignificantThreatTick<=LocalRecentThreatWindowTicks;
        return t;
    }

    private static double EffectiveHomeGuardPower(LocalStrategyTelemetry t)
    {
        if(t.HomeGuardPower>0) return t.HomeGuardPower;
        if(t.OwnArmyCount<=0 || t.OwnArmyPower<=0) return 0;
        if(!t.FrontierMarching) return t.OwnArmyPower;
        int estGuard=Math.Min(t.OwnArmyCount,18);
        return t.OwnArmyPower*estGuard/Math.Max(1,t.OwnArmyCount);
    }

    private static double EffectiveHomeThreatPower(LocalStrategyTelemetry t)
    {
        if(t.HomeThreatPower>0) return t.HomeThreatPower;
        if(t.HomeThreatCount<=0 && t.EnemySiegeThreatCount<=0) return 0;
        return t.HomeThreatCount*2.5+t.EnemySiegeThreatCount*4.0;
    }

    internal static bool HasArmyAdvantage(LocalStrategyTelemetry t)
    {
        return t.OwnArmyCount>=28 &&
            (t.EnemyArmyCount<=10 || t.OwnArmyPower>=Math.Max(1.0,t.EnemyArmyPower)*1.25);
    }

    internal static bool IsAcuteDefenseCondition(LocalStrategyTelemetry t)
    {
        if(t.LordEndangered) return true;
        double guardPower=EffectiveHomeGuardPower(t);
        double threatPower=EffectiveHomeThreatPower(t);
        if(t.HasHomeBreach && t.HomeThreatCount>=3) return true;
        if(t.HomeThreatCount>=10) return true;
        if(t.HomeThreatCount>=3 && (guardPower<=0 || threatPower>=guardPower*0.75)) return true;
        if(t.EnemySiegeThreatCount>=2 && (t.HomeThreatCount>=4 || guardPower<=0 || threatPower>=guardPower*0.50)) return true;
        if(HasArmyAdvantage(t)) {
            // Superior army (>= 1.25x): home garrison, tower mounts, and counter-snipe sorties
            // handle minor harassment (2-5 stray raiders or 1 single catapult) without turtling.
            return false;
        }
        return t.EnemySiegeThreatCount>0 ||
            t.HomeThreatCount>=6 ||
            (t.HasHomeBreach && t.HomeThreatCount>=2) ||
            t.CastleDefenseActive;
    }

    private static string SelectLocalFocus(LocalStrategyTelemetry t, string targetPosture, string currentFocus, bool postureChanged)
    {
        string cur=NormalizeFocus(currentFocus);
        if(targetPosture=="defend") {
            if(!t.OwnKeepSealed || (t.HasHomeBreach && t.HomeThreatCount>0) || t.EnemySiegeThreatCount>0 || t.HomeThreatCount>=6)
                return "fortify";
            return "army";
        }
        if(targetPosture=="boom") {
            bool economyNeed=!t.HasEconomy || t.Food<35 || t.Gold<300 ||
                (t.PeaceActive && t.PeaceTicksRemaining>8000 && (t.Food<60 || t.Gold<600));
            if(economyNeed) return "economy";
            if(!t.OwnKeepSealed) return "fortify";
            if(t.PeaceActive && t.PeaceTicksRemaining<=3600) return "army";
            if(!postureChanged && cur=="fortify" && !t.OwnKeepSealed) return "fortify";
            return "economy";
        }
        if(targetPosture=="counterpush") {
            if(t.EnemyFortified && !t.EnemyBreachOpen) {
                if(t.OwnSiegeEngines==0) return "siege";
                if(!postureChanged && cur=="siege" && t.OwnSiegeEngines<2) return "siege";
                if(postureChanged && t.OwnSiegeEngines<2) return "siege";
            }
            return "army";
        }
        if(targetPosture=="raid") {
            if(!t.OwnKeepSealed && t.Gold>=300) return "fortify";
            if(t.EnemyFortified && !t.EnemyBreachOpen && t.OwnArmyCount>=34 && t.OwnSiegeEngines==0 && t.Gold>=260)
                return "siege";
            return "army";
        }
        // balanced
        bool econEnter=!t.HasEconomy || t.Food<24 || t.Gold<200;
        bool econStay=!postureChanged && cur=="economy" && (!t.HasEconomy || t.Food<36 || t.Gold<320);
        if(econEnter || econStay) return "economy";
        if(!t.OwnKeepSealed) return "fortify";
        bool siegeEnter=t.EnemyFortified && !t.EnemyBreachOpen && t.OwnArmyCount>=30 && t.OwnSiegeEngines==0 && t.Food>=25 && t.Gold>=260;
        bool siegeStay=!postureChanged && cur=="siege" && t.EnemyFortified && !t.EnemyBreachOpen && t.OwnSiegeEngines<2 && t.OwnArmyCount>=22;
        if(siegeEnter || siegeStay) return "siege";
        return "army";
    }

    private static string SelectLocalMilestone(LocalStrategyTelemetry t, string targetPosture, string targetFocus)
    {
        if(t.AllyUnderSiege && t.HomeThreatCount<4 && !t.LordEndangered) return "relief";
        if(targetFocus=="fortify" && (!t.OwnKeepSealed || t.HasHomeBreach)) return "outer_wall";
        if(targetPosture=="boom" && targetFocus=="economy") return "economy";
        return "automatic";
    }

    private static string FormatLocalStrategyReason(LocalStrategyTelemetry t, string chosenPosture, string chosenFocus)
    {
        var inv=System.Globalization.CultureInfo.InvariantCulture;
        double ratio=t.OwnArmyPower/Math.Max(1.0,t.EnemyArmyPower);
        switch(chosenPosture) {
            case "defend":
                if(t.LordEndangered) return "Lord endangered; prioritizing close defense";
                if(t.HasHomeBreach && t.HomeThreatCount>0) return String.Format(inv,"Castle breach detected (threat {0}); fortifying and repairing",t.HomeThreatCount);
                if(t.EnemySiegeThreatCount>0) return String.Format(inv,"Hostile siege engines near keep ({0}); defending",t.EnemySiegeThreatCount);
                if(t.HomeThreatCount>=3) return String.Format(inv,"Home keep threatened ({0} hostiles); holding defense",t.HomeThreatCount);
                if(ratio<0.995) return String.Format(inv,"Outnumbered ({0} vs {1}, {2:0.00}x); consolidating defense",t.OwnArmyCount,t.EnemyArmyCount,ratio);
                if(t.HomeThreatCount>0) return String.Format(inv,"Holding keep defense against {0} hostiles ({1} vs {2}, {3:0.00}x)",t.HomeThreatCount,t.OwnArmyCount,t.EnemyArmyCount,ratio);
                if(t.HasHomeBreach) return "Repairing castle breach; holding defensive posture";
                return String.Format(inv,"Holding defensive dwell ({0} vs {1}, {2:0.00}x); consolidating keep",t.OwnArmyCount,t.EnemyArmyCount,ratio);
            case "boom":
                if(t.PeaceActive) return String.Format(inv,"Peacetime {0} build-up (food {1}, gold {2})",chosenFocus,t.Food,t.Gold);
                return String.Format(inv,"Quiet wartime recovery (food {0}, gold {1}, army {2})",t.Food,t.Gold,t.OwnArmyCount);
            case "counterpush":
                if(t.EnemyBreachOpen) return String.Format(inv,"Enemy breach open ({0} vs {1}); pressing {2} counterpush",t.OwnArmyCount,t.EnemyArmyCount,chosenFocus);
                if(t.RecentDefenseCleared) return String.Format(inv,"Siege repelled with advantage ({0} vs {1}, {2:0.00}x); counterpushing",t.OwnArmyCount,t.EnemyArmyCount,ratio);
                return String.Format(inv,"Army superiority ({0} vs {1}, {2:0.00}x); launching {3} push",t.OwnArmyCount,t.EnemyArmyCount,ratio,chosenFocus);
            case "raid":
                return String.Format(inv,"Exposed enemy industry with {0} vs {1} parity; raiding ({2})",t.OwnArmyCount,t.EnemyArmyCount,chosenFocus);
            default:
                return String.Format(inv,"Balanced wartime stance ({0} vs {1}, food {2}, gold {3}, {4})",t.OwnArmyCount,t.EnemyArmyCount,t.Food,t.Gold,chosenFocus);
        }
    }

    internal static LocalStrategyDecision EvaluateLocalStrategy(
        LocalStrategyTelemetry t,
        string currentPosture,
        string currentFocus,
        bool initialized,
        int lastPostureTick,
        int lastFocusTick,
        bool peaceChanged)
    {
        string curPosture=NormalizePosture(currentPosture);
        string curFocus=NormalizeFocus(currentFocus);
        bool advantage=HasArmyAdvantage(t);
        double guardPower=EffectiveHomeGuardPower(t);
        double threatPower=EffectiveHomeThreatPower(t);
        bool activeBreachInvasion=t.HasHomeBreach && t.HomeThreatCount>=3;
        bool activeBreachThreat=activeBreachInvasion || (t.HasHomeBreach && !advantage && t.HomeThreatCount>=1);
        bool acuteDefense=IsAcuteDefenseCondition(t);

        bool enterDefend=acuteDefense ||
            activeBreachThreat ||
            (t.HomeThreatCount>=3 && (guardPower<=0 || threatPower>=guardPower*0.75)) ||
            (!advantage && t.HomeThreatCount>=3 && t.OwnArmyPower<threatPower*1.40) ||
            (!t.PeaceActive && t.EnemyArmyCount>=12 && t.OwnArmyCount<40 && t.EnemyArmyPower>=Math.Max(1.0,t.OwnArmyPower)*1.50);
        bool stayDefend=acuteDefense ||
            activeBreachThreat ||
            (advantage
                ? (t.HomeThreatCount>=7 || (t.HomeThreatCount>=2 && (guardPower<=0 || threatPower>=guardPower*0.60)))
                : (t.HomeThreatCount>=3 || (t.HomeThreatCount>=1 && t.OwnArmyPower<threatPower*1.75))) ||
            (!t.PeaceActive && t.EnemyArmyCount>=10 && t.OwnArmyCount<44 && t.EnemyArmyPower>=Math.Max(1.0,t.OwnArmyPower)*1.25);
        bool wantDefend=curPosture=="defend" ? stayDefend : enterDefend;

        bool peaceBoom=t.PeaceActive && t.PeaceTicksRemaining>(curPosture=="boom" ? 2400 : 3600);

        bool counterpushSafe=!t.PeaceActive && !acuteDefense && !activeBreachThreat;
        int counterpushThreatEnter=advantage ? 6 : 4;
        int counterpushThreatStay=advantage ? 8 : 6;
        bool enterCounterpush=counterpushSafe && t.HomeThreatCount<counterpushThreatEnter && t.Food>=18 && (
            (t.OwnArmyCount>=32 && (t.OwnArmyPower>=t.EnemyArmyPower*1.35 || t.EnemyArmyCount<=10) && (t.OwnKeepSealed || t.OwnArmyCount>=56 || t.EnemyArmyCount<=6)) ||
            (t.EnemyBreachOpen && t.OwnArmyCount>=28 && t.OwnArmyPower>=t.EnemyArmyPower*1.15) ||
            (t.RecentDefenseCleared && t.OwnArmyCount>=24 && t.OwnArmyPower>=t.EnemyArmyPower*1.20));
        bool stayCounterpush=counterpushSafe && t.HomeThreatCount<counterpushThreatStay && t.Food>=12 && (
            (t.OwnArmyCount>=24 && (t.OwnArmyPower>=t.EnemyArmyPower*1.12 || t.EnemyArmyCount<=12)) ||
            (t.EnemyBreachOpen && t.OwnArmyCount>=20 && t.OwnArmyPower>=t.EnemyArmyPower*1.00) ||
            (t.FrontierMarching && t.OwnArmyCount>=24 && t.OwnArmyPower>=t.EnemyArmyPower*1.05));
        bool wantCounterpush=curPosture=="counterpush" ? stayCounterpush : enterCounterpush;

        int raidMinEnter=t.Specialty==FrontierLords.Specialty.Cavalry ? 14 : 18;
        int raidMinStay=t.Specialty==FrontierLords.Specialty.Cavalry ? 10 : 14;
        double raidRatioEnter=t.Specialty==FrontierLords.Specialty.Cavalry ? 0.72 : 0.80;
        int raidThreatEnter=advantage ? 5 : 3;
        int raidThreatStay=advantage ? 7 : 5;
        bool enterRaid=!t.PeaceActive && !acuteDefense && !activeBreachThreat && t.HomeThreatCount<raidThreatEnter &&
            t.Food>=22 && t.HasRaidOpportunity && t.OwnArmyCount>=raidMinEnter &&
            t.OwnArmyPower>=t.EnemyArmyPower*raidRatioEnter;
        bool stayRaid=!t.PeaceActive && !acuteDefense && !activeBreachThreat && t.HomeThreatCount<raidThreatStay &&
            t.Food>=15 && (t.HasRaidOpportunity || t.RaidActive) && t.OwnArmyCount>=raidMinStay &&
            t.OwnArmyPower>=t.EnemyArmyPower*0.65;
        bool wantRaid=curPosture=="raid" ? stayRaid : enterRaid;

        bool quietWartime=!t.PeaceActive && t.HomeThreatCount==0 && !activeBreachThreat && !t.LordEndangered &&
            t.EnemySiegeThreatCount==0 && !t.FrontierMarching;
        bool safeDefensiveSurplus=t.HasEconomy && t.Food>=22 && t.OwnArmyCount>=20;
        bool enterWartimeBoom=quietWartime && (
            !t.HasEconomy ||
            t.Food<22 ||
            (t.Gold<180 && !safeDefensiveSurplus) ||
            (t.OwnArmyCount<20 && t.EnemyArmyCount<16));
        bool stayWartimeBoom=quietWartime && (
            !t.HasEconomy ||
            t.Food<35 ||
            (t.Gold<280 && !safeDefensiveSurplus) ||
            (t.OwnArmyCount<28 && t.EnemyArmyCount<20));
        bool wantWartimeBoom=curPosture=="boom" ? stayWartimeBoom : enterWartimeBoom;

        string candidatePosture;
        if(wantDefend) candidatePosture="defend";
        else if(peaceBoom) candidatePosture="boom";
        else if(wantCounterpush) candidatePosture="counterpush";
        else if(wantRaid) candidatePosture="raid";
        else if(wantWartimeBoom) candidatePosture="boom";
        else candidatePosture="balanced";

        bool postureDwellPassed=!initialized || t.Tick<lastPostureTick || t.Tick-lastPostureTick>=LocalPostureMinDwellTicks;
        bool emergencyDefenseSwitch=candidatePosture=="defend" && acuteDefense && curPosture!="defend";
        string chosenPosture=curPosture;
        if(!initialized || candidatePosture==curPosture || emergencyDefenseSwitch || peaceChanged || postureDwellPassed) {
            chosenPosture=candidatePosture;
        }
        bool postureChanged=!initialized || chosenPosture!=curPosture;

        string candidateFocus=SelectLocalFocus(t,chosenPosture,curFocus,postureChanged);
        bool focusDwellPassed=!initialized || t.Tick<lastFocusTick || t.Tick-lastFocusTick>=LocalPostureMinDwellTicks;
        bool acuteFortifySwitch=acuteDefense && candidateFocus=="fortify" && curFocus!="fortify";
        string chosenFocus=curFocus;
        if(postureChanged || candidateFocus==curFocus || acuteFortifySwitch || peaceChanged || focusDwellPassed) {
            chosenFocus=candidateFocus;
        }
        if(chosenFocus=="balanced") chosenFocus=candidateFocus;

        string chosenMilestone=SelectLocalMilestone(t,chosenPosture,chosenFocus);
        return new LocalStrategyDecision {
            Posture=chosenPosture,
            Focus=chosenFocus,
            Milestone=chosenMilestone,
            Reason=FormatLocalStrategyReason(t,chosenPosture,chosenFocus),
            Emergency=emergencyDefenseSwitch || acuteFortifySwitch
        };
    }

    private void UpdateLocalStrategicDirector(int tick, E.PlayStateReturnData* hud, List<Building> buildings, List<Soldier> troops)
    {
        if(home==null || hud==null) return;
        bool peaceChanged=localStrategyInitialized && peaceActive!=localLastPeaceActive;
        bool cadenceDue=!localStrategyInitialized || tick<localStrategyEvaluatedTick ||
            tick-localStrategyEvaluatedTick>=LocalWarRoomCadenceTicks;

        // Track serious threats on every WarRoom census so post-defense counterpush windows
        // and acute defense preemptions never miss a sudden siege wave between cadences,
        // while ignoring trivial 1-catapult or minor raider harassment when holding army advantage.
        bool checkAcute=cadenceDue || peaceChanged;
        if(!checkAcute) {
            int quickThreat=ActiveHomeThreat();
            int liveNearHome=0;
            bool lordDanger=false;
            bool siegeThreat=false;
            if(troops!=null) {
                var foes=troops.Where(u=>Opposes(u.Owner)).ToList();
                lordDanger=FrontierLordEndangered(foes);
                if(home!=null) liveNearHome=foes.Count(u=>(FieldSoldier(u) || Siege(u.Type)) && u.Distance(home.X,home.Y)<=55);
                if(!peaceActive) siegeThreat=DetectThreateningSiegeEngines(foes,buildings,false).Count>0;
            }
            int effectiveThreat=Math.Max(quickThreat,liveNearHome);
            checkAcute=lordDanger || (!peaceActive && (effectiveThreat>=3 || castleDefenseStarted>0 || siegeThreat || (layerBreachObserved && effectiveThreat>=2)));
        }
        if(!checkAcute) return;

        var telemetry=CollectLocalStrategyTelemetry(tick,hud,buildings,troops);
        bool acuteNow=IsAcuteDefenseCondition(telemetry);
        if(acuteNow) {
            localSawSignificantThreat=true;
            localLastSignificantThreatTick=tick;
            telemetry.RecentDefenseCleared=false;
        }
        bool preemptForDefense=acuteNow && NormalizePosture(posture)!="defend";
        if(!cadenceDue && !peaceChanged && !preemptForDefense) return;
        var decision=EvaluateLocalStrategy(telemetry,posture,focus,localStrategyInitialized,
            localPostureChangedTick,localFocusChangedTick,peaceChanged);

        localStrategyEvaluatedTick=tick;
        localLastPeaceActive=peaceActive;
        string prevPosture=NormalizePosture(posture);
        string prevFocus=NormalizeFocus(focus);
        string prevMilestone=String.IsNullOrEmpty(frontierMilestone) ? "automatic" : frontierMilestone;
        bool postureChanged=!localStrategyInitialized || decision.Posture!=prevPosture;
        bool focusChanged=!localStrategyInitialized || decision.Focus!=prevFocus;
        bool milestoneChanged=!localStrategyInitialized || decision.Milestone!=prevMilestone;
        localStrategyInitialized=true;

        if(!postureChanged && !focusChanged && !milestoneChanged) return;

        if(postureChanged) localPostureChangedTick=tick;
        if(focusChanged) localFocusChangedTick=tick;
        ApplyFrontierAdvice(decision.Posture,decision.Focus,decision.Milestone);
        adviceTick=tick;
        adviceSource="local";
        if(advicePlans!=null) {
            advicePlans.Add(new {
                tick,
                posture=decision.Posture,
                focus=decision.Focus,
                milestone=decision.Milestone,
                source="local",
                reason=decision.Reason
            });
        }
        Log(tick,"Local strategy: "+posture+", "+focus+", "+frontierMilestone+" ("+decision.Reason+")");
    }

    private void WarRoom(int tick, E.PlayStateReturnData* hud, List<Building> buildings, List<Soldier> troops)
    {
        if(frontierName!=null && !FrontierAdviserEnabled) {
            if(LocalDirectorEnabled) UpdateLocalStrategicDirector(tick,hud,buildings,troops);
            return;
        }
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
