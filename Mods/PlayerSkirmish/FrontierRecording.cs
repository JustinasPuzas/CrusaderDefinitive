using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using Crusader.Game;

public sealed unsafe partial class Captain
{
    private const int ReplayWall=-WallMapper,ReplayCrenellatedWall=-(int)Enums.eMappers.MAPPER_CRENAL,ReplayStair=-StairMapper,ReplayLowWall=-28,ReplayMoat=-1;
    private bool recordMatch;
    private HashSet<long> lastPlans=new HashSet<long>(),lastStanding=new HashSet<long>();
    private readonly HashSet<long> surveyedTiles=new HashSet<long>();
    private readonly Dictionary<long,uint> buildingIdentities=new Dictionary<long,uint>();
    private readonly List<object> constructionChanges=new List<object>(),formationOrders=new List<object>();

    private List<Soldier> guardCensus;
    private readonly List<object> guardMusters=new List<object>();
    private void RecordGuardMuster(int tick)
    {
        if(!recordMatch || guardCensus==null || home==null)return;
        guardMusters.Add(new {tick,seat,x=home.X,y=home.Y,
            units=guardCensus.Where(u=>frontierHomeGuard.Contains(u.Serial))
                .Select(u=>new long[]{u.Serial,u.Type,u.X,u.Y}).ToArray()});
    }

    private readonly Dictionary<int,int> recordedGoals=new Dictionary<int,int>();
    private readonly List<object> productionGoals=new List<object>();
    private readonly SortedDictionary<int,string> replayNames=new SortedDictionary<int,string>();

    private readonly Dictionary<string,string> fortificationArt=new Dictionary<string,string>();
    private static readonly string[] HelpImageNames={"ST74_Tower1.png","ST74_Tower2.png","ST74_Tower3.png","ST74_Tower4.png","ST74_Tower5.png",
        "walls_help.png","Crenulated_walls_help.png","stairs_help.png","digging_moats_help.png"};
    private static readonly string[] HelpImageKinds={"74","75","76","77","78","-25","-26","-27","-1"};

    internal void StartRecording(string[] rosterNames=null,string gameData=null)
    {
        recordMatch=true;
        if(String.IsNullOrEmpty(replayMatchId))ConfigureRecording(Environment.GetEnvironmentVariable("FRONTIER_SESSION"),seat,Math.Max(1,mapMax-mapMin));
        if(!String.IsNullOrEmpty(gameData)) {
            string images=Path.Combine(gameData,"StreamingAssets","Help","Images");
            for(int i=0;i<HelpImageNames.Length;i++) {
                var path=new FileInfo(Path.Combine(images,HelpImageNames[i]));
                try {
                    if(path.Exists && path.Length>0 && path.Length<=2*1024*1024)
                        fortificationArt[HelpImageKinds[i]]="data:image/png;base64,"+Convert.ToBase64String(File.ReadAllBytes(path.FullName));
                } catch(IOException) { } catch(UnauthorizedAccessException) { }
            }
        }
        if(rosterNames!=null)for(int i=0;i<rosterNames.Length && i<8;i++)
            if(!String.IsNullOrWhiteSpace(rosterNames[i]))replayNames[i+1]=rosterNames[i];
    }

    private void RecordProductionGoals(int tick,IEnumerable<Plan> buildPlans)
    {
        if(!recordMatch)return;
        foreach(var plan in buildPlans) {
            int goal=FrontierSupplyGoal(plan,plan.Goal+ExtraCapacity(plan));
            int prior;
            if(recordedGoals.TryGetValue(plan.Type,out prior) && prior==goal)continue;
            recordedGoals[plan.Type]=goal;
            productionGoals.Add(new[]{tick,seat,plan.Type,goal});
        }
    }

    // Site coordinates are tile origins. 10 bits cover the native 800-tile world.
    private static long ReplaySite(int owner,int kind,int x,int y)
    {return (((long)owner*512+kind+64)*1024+x)*1024+y;}

    private void RecordSite(int tick,string action,long site)
    {
        int y=(int)(site%1024);site/=1024;
        int x=(int)(site%1024);site/=1024;
        constructionChanges.Add(new object[]{tick,(int)(site/512),action,(int)(site%512)-64,x,y,x,y});
    }

    private readonly Dictionary<string,string> workerTypes=new Dictionary<string,string>();
    private static readonly Dictionary<string,string> workerLabels=new Dictionary<string,string> {
        {"0","Activity unobserved"},{"1","Moved between observations"},{"2","Waiting at campfire"},{"3","Stationary between observations"},
        {"4","Walking to a tree"},{"5","Working Ãƒâ€šÃ‚Â· chopping wood"},{"6","Returning with timber"},{"7","Carrying goods Ãƒâ€šÃ‚Â· moved between observations"},{"8","Carrying goods"},
        {"9","Working at the woodcutterÃƒÂ¢Ã¢â€šÂ¬Ã¢â€žÂ¢s hut"},{"10","Delivering timber to stockpile"},{"11","Returning to hut"}
    };
    private Dictionary<uint,int> workerPositions=new Dictionary<uint,int>();

    private List<long[]> RecordWorkers(Battlefield board,List<Building> sites,Dictionary<uint,int> employers)
    {
        var current=board.WorkerRecords(employers);
        var previous=workerPositions;workerPositions=new Dictionary<uint,int>();
        var fires=sites.Where(b=>b.Type==Campground).ToDictionary(b=>b.Id);
        foreach(var w in current) {
            int owner=(int)w[0],type=(int)w[1],x=(int)w[2],y=(int)w[3];
            uint serial=(uint)w[4];int before;
            int position=x*1024+y;
            if(previous.TryGetValue(serial,out before)) {
                if(before!=position)w[6]=1;
                else {
                    Building fire;
                    bool waiting=type==Peasant && w[5]==0 && fires.TryGetValue((int)w[9],out fire) && fire.Owner==owner &&
                        fire.Serial==(uint)w[10] && Math.Abs(fire.X-x)<=6 && Math.Abs(fire.Y-y)<=6;
                    w[6]=waiting ? 2 : 3;
                }
            }
            if(w[8]>0 && w[5]>0)w[6]=w[6]==1 ? 7 : 8;
            // Woodcutters have a verified role-specific work cycle. The same
            // native action number can have a different meaning for another job.
            if(type==WoodcutterWorker && w[5]>0) {
                if(w[7]==1)w[6]=4;
                if(w[7]==3)w[6]=5;
                if(w[7]==4)w[6]=6;
                if(w[7]==5 || w[7]==6)w[6]=9;
                if(w[7]==8 && w[8]>0)w[6]=10;
                if(w[7]==9 && w[8]==0)w[6]=11;
            }
            workerPositions[serial]=position;
            // A previously unknown assigned role can still be grounded in the native enum.
            string code=type.ToString();
            if(!workerTypes.ContainsKey(code))
                workerTypes[code]=((Enums.eChimps)type).ToString().Replace("CHIMP_TYPE_","").Replace("_"," ").ToLowerInvariant();
        }
        return current;
    }

    private sealed class MasonrySample
    {
        public int Owner,Kind,Height,Direction;
    }

    private readonly Dictionary<int,MasonrySample> masonry=new Dictionary<int,MasonrySample>();
    private readonly List<int[]> masonryChanges=new List<int[]>();
    private int nextMasonryRow;

    private static int MasonryKind(EngineInterface.LogicDebugInfo t)
    {
        if(t.structure_layer!=0 || t.height_layer<=t.default_height_layer || (t.logic_layer&0x100)==0)return 0;
        if((t.logic_layer&0x800)!=0)return ReplayStair;
        if((t.logic_layer&0x200)!=0)return ReplayCrenellatedWall;
        if((t.logic_layer&0x10000)!=0)return ReplayLowWall;
        return ReplayWall;
    }

    private static readonly int[] StepDX={0,1,0,-1},StepDY={-1,0,1,0};

    private static int StairAscent(int x,int y,EngineInterface.LogicDebugInfo t)
    {
        // Each stair face rises sixteen native height units. Only show a direction
        // when one cardinal neighbour in this flight clearly identifies the ascent.
        int up=-1,down=-1,upCount=0,downCount=0;
        for(int i=0;i<4;i++) {
            EngineInterface.LogicDebugInfo n;
            if(!GameWorld.TryReadTile(x+StepDX[i],y+StepDY[i],out n) || n.wall_owner_layer!=t.wall_owner_layer ||
                n.default_height_layer!=t.default_height_layer || MasonryKind(n)==0)continue;
            int delta=n.height_layer-t.height_layer;
            if(delta==16){up=i;upCount++;}
            if(delta==-16){down=(i+2)%4;downCount++;}
        }
        if(upCount==1 && (downCount==0 || downCount==1 && down==up))return up;
        return upCount==0 && downCount==1 ? down : -1;
    }

    private void ObserveMasonry(int tick,int x,int y)
    {
        EngineInterface.LogicDebugInfo tile;
        if(!GameWorld.TryReadTile(x,y,out tile))return;
        ObserveMasonryTile(tick,x,y,tile);
    }

    private void ObserveMasonryTile(int tick,int x,int y,EngineInterface.LogicDebugInfo tile)
    {
        int key=x*GameWorld.NativeWidth+y,kind=MasonryKind(tile);
        int owner=tile.wall_owner_layer+1;
        if(owner<1 || owner>8)kind=0;
        MasonrySample prev;
        if(!masonry.TryGetValue(key,out prev) && kind==0)return;
        if(kind==0 || prev!=null && prev.Owner!=owner) {
            masonryChanges.Add(new[]{tick,prev.Owner,0,x,y,0,-1});
            masonry.Remove(key);
            if(kind==0)return;
            prev=null;
        }
        int height=tile.height_layer-tile.default_height_layer;
        int direction=kind==ReplayStair ? StairAscent(x,y,tile) : -1;
        if(prev!=null && prev.Kind==kind && prev.Height==height && prev.Direction==direction)return;
        masonry[key]=new MasonrySample{Owner=owner,Kind=kind,Height=height,Direction=direction};
        masonryChanges.Add(new[]{tick,owner,kind,x,y,height,direction});
    }

    private void RecordMasonry(int tick)
    {
        if(!replayWorldPublisher)return;
        // Known fortifications get a fresh observation at construction cadence.
        // New ground is surveyed incrementally, including observed empty cells.
        foreach(int key in masonry.Keys.ToArray())ObserveMasonry(tick,key/GameWorld.NativeWidth,key%GameWorld.NativeWidth);
        foreach(long key in surveyedTiles)ObserveMasonry(tick,(int)((key>>10)%1024),(int)(key%1024));
        int row=nextMasonryRow==0 ? Math.Max(0,mapMin) : nextMasonryRow-1;
        int end=Math.Min(row+16,Math.Min(mapMax,GameWorld.NativeWidth));
        for(int y=row;y<end;y++) {
            int wing=Math.Min(y+1,GameWorld.NativeWidth-y);
            int left=Math.Max(mapMin,GameWorld.NativeWidth/2-wing),right=Math.Min(mapMax,GameWorld.NativeWidth/2+wing);
            RecordTerrainRow(replayNativeTick,y,left,right);
        }
        nextMasonryRow=1+(end>=Math.Min(mapMax,GameWorld.NativeWidth)?Math.Max(0,mapMin):end);
    }

    private void PlotPlan(HashSet<long> plans,Site site)
    {
        int mapper=site.Mapper,x=site.X,y=site.Y;
        if(mapper==StairMapper) {
            int dx=Math.Sign(site.EndX-x),dy=Math.Sign(site.EndY-y);
            int length=Math.Max(Math.Abs(site.EndX-x),Math.Abs(site.EndY-y));
            for(int i=0;i<=length;i++)plans.Add(ReplaySite(seat,ReplayStair,x+i*dx,y+i*dy));
        } else if(mapper==WallMapper)plans.Add(ReplaySite(seat,ReplayWall,x,y));
        else if(IsStoneGateMapper(mapper)) {
            int gh=GateFootprintHalf(mapper);
            plans.Add(ReplaySite(seat,IsLargeStoneGateMapper(mapper) ? MainGate : InnerGate,x-gh,y-gh));
        }
        else if(CastleTowerMapper(mapper)) {
            // The tower tool's cursor is inside the footprint. Map to the
            // native building origin used in the observed building census.
            int offset=mapper==LookoutTowerMapper ? 1 : mapper==SquareTowerMapper || mapper==RoundTowerMapper ? 3 : 2;
            plans.Add(ReplaySite(seat,TowerStructureForMapper(mapper),x-offset,y-offset));
        }
    }

    internal void RecordConstruction(int tick,Battlefield board)
    {
        if(!recordMatch)return;
        var plans=new HashSet<long>();
        if(curtain!=null)foreach(var s in curtain)PlotPlan(plans,s);
        if(frontierEarlyPost!=null)foreach(var s in frontierEarlyPost)PlotPlan(plans,s);
        if(resourceCurtain!=null)foreach(var s in resourceCurtain)PlotPlan(plans,s);
        if(firstCurtain!=null)foreach(var s in firstCurtain)PlotPlan(plans,s);
        foreach(var ring in previousPerimeters)
            foreach(var s in ring.WorkFor(seat,frontierBuilders ?? new[]{seat}))PlotPlan(plans,LocalSite(s));
        if(pendingWallCourse!=null)PlotPlan(plans,pendingWallCourse);
        foreach(int cell in observedWallCourses)plans.Add(ReplaySite(seat,ReplayWall,cell/800,cell%800));
        foreach(var patch in frontierMoat)for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++)
            plans.Add(ReplaySite(seat,ReplayMoat,patch.X+dx,patch.Y+dy));
        foreach(long planned in plans) {
            if(!lastPlans.Contains(planned))RecordSite(tick,"plan",planned);
            if((planned>>20)%512<64)surveyedTiles.Add(planned);
        }
        foreach(long old in lastPlans)if(!plans.Contains(old))RecordSite(tick,"cancel",old);
        lastPlans=plans;

        RecordMasonry(tick);
        var standing=new HashSet<long>();
        foreach(var b in board.Buildings().Where(b=>b.Owner>=1 && b.Owner<=8 && (replayWorldPublisher || b.Owner==seat))) {
            if(!replayNames.ContainsKey(b.Owner) && IsKeep(b.Type))
                replayNames[b.Owner]=b.Owner==seat && frontierName!=null ? frontierName : "Seat "+b.Owner;
            long key=ReplaySite(b.Owner,b.Type,b.X,b.Y);
            uint previous;
            if(lastStanding.Contains(key) && buildingIdentities.TryGetValue(key,out previous) && previous!=b.Serial) {
                RecordSite(tick,"lost",key);RecordSite(tick,"built",key);
            }
            buildingIdentities[key]=b.Serial;
            standing.Add(key);
        }
        foreach(long key in surveyedTiles) {
            int x=(int)((key>>10)%1024),y=(int)(key%1024);
            int kind=(int)((key>>20)%512)-64;
            if(!GameWorld.ContainsCoordinate(x,y))continue;
            var t=Terrain(x,y);
            bool exists=kind==ReplayWall ? MasonryKind(t)!=0 && MasonryKind(t)!=ReplayStair && t.wall_owner_layer+1==seat : kind==ReplayStair ?
                MasonryKind(t)==ReplayStair && t.wall_owner_layer+1==seat : (t.logic_layer&MoatFlag)!=0;
            if(exists)standing.Add(key);
        }
        foreach(long found in standing)if(!lastStanding.Contains(found))RecordSite(tick,"built",found);
        foreach(long lost in lastStanding)if(!standing.Contains(lost))RecordSite(tick,"lost",lost);
        lastStanding=standing;
    }

    // The start positions identify the troops receiving an order; arrivals
    // and casualties are observed separately in the sampled native frames.
    private void RecordFormationOrder(int tick,string name,List<Soldier> force,int x,int y)
    {
        if(!recordMatch || force.Count==0)return;
        formationOrders.Add(new {tick,seat,name,x,y,posture,focus,milestone=frontierMilestone,
            adviceTick,adviceSource,
            units=force.Select(u=>new long[]{u.Serial,u.Type,u.X,u.Y}).ToArray()});
    }

    internal object ReplayPayload(string mapTitle,int tick,string outcome)
    {
        return new {schemaVersion=3,matchId=replayMatchId,clock="steps",nativeTick=replayNativeTick,
            clockMap=replayClockMap.ToArray(),build=replayBuild,
            battlefieldSeat=replayBattlefieldSeat,mapInfo=RecordingMapInfo(),terrain=ReplayTerrainPayload(),tactical=ReplayTacticalPayload(),
            economy=ReplayEconomyPayload(),map=mapTitle,tick,outcome,recordingSeat=seat,peakArmy=highestArmy,fortificationArt,workerLabels,workerTypes=new Dictionary<string,string>(workerTypes),masonryChanges=masonryChanges.ToArray(),
            scores=replayNames.Select(p=>new {seat=p.Key,name=p.Value}).ToArray(),
            events=events.ToArray(),frames=frames.ToArray(),constructionChanges=constructionChanges.ToArray(),
            castleLayerChanges=castleLayerChanges.ToArray(),castleServiceChanges=castleServiceChanges.ToArray(),formationOrders=formationOrders.ToArray(),guardMusters=guardMusters.ToArray(),productionGoals=productionGoals.ToArray(),peaceMinutes,peaceEndTick,
            reviews=reviews.ToArray(),advicePlans=advicePlans.ToArray()};
    }
}
