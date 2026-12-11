using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Crusader.Game;
using Crusader.Offline;
using E=EngineInterface;

internal static unsafe class FrontierGateTrafficProbe
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern bool SetDllDirectory(string path);
    private static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve+=(sender,request)=>Assembly.LoadFrom(Path.Combine(args[0],"Managed",new AssemblyName(request.Name).Name+".dll"));
        if(!SetDllDirectory(Path.Combine(args[0],"Plugins","x86_64")))throw new IOException("Missing native engine.");
        if(args.Length>2 && args[2]=="fixture") {GateTrafficFixture.Write(args[0],args[1]);return;}
        Check(args[0],args[1],args.Length>2 && args[2]=="large");
    }

    private static void Require(bool valid,string reason) {if(!valid)throw new Exception(reason);}
    private static E.LogicDebugInfo Ground(int x,int y) {E.LogicDebugInfo tile;GameWorld.TryReadTile(x,y,out tile);return tile;}

    private sealed class Worker
    {
        internal uint Serial;
        internal int Type,X,Y;
    }

    // Battlefield.Army deliberately excludes civilians. Read the same supported
    // build's unit records to retain a worker's identity across the reroute.
    private static List<Worker> Workers()
    {
        byte* image=(byte*)GameBuild.RequireSupportedModule().ToPointer();
        byte* units=image+0x67e8400+0x65c;
        var result=new List<Worker>();
        for(int id=1;id<10000;id++) {
            byte* unit=units+id*0x490;
            int type=*(ushort*)(unit+0x8a);
            if(*(short*)(unit+0x88)!=2 || unit[0x92]!=1 || type<3 || type>21)continue;
            result.Add(new Worker{Serial=*(uint*)(unit+0x94),Type=type,X=*(ushort*)(unit+0xc0),Y=*(ushort*)(unit+0xc2)});
        }
        return result;
    }

    private static int OpenGateTiles(Building gate)
    {
        int count=0;
        for(int x=gate.X-3;x<=gate.X+9;x++)for(int y=gate.Y-3;y<=gate.Y+9;y++) {
            var tile=Ground(x,y);
            if(tile.structure_layer==gate.Id && tile.path_connection_layer>0)count++;
        }
        return count;
    }

    private static Dictionary<int,E.LogicDebugInfo> GateTiles(Building gate)
    {
        var result=new Dictionary<int,E.LogicDebugInfo>();
        for(int dx=-3;dx<=12;dx++)for(int dy=-3;dy<=12;dy++)result[(gate.X+dx)*800+gate.Y+dy]=Ground(gate.X+dx,gate.Y+dy);
        return result;
    }

    private static void GateChanges(Building gate,Dictionary<int,E.LogicDebugInfo> open)
    {
        foreach(var pair in open) {
            var closed=Ground(pair.Key/800,pair.Key%800);
            if(pair.Value.path_linkage_layer==closed.path_linkage_layer)continue;
            Console.WriteLine("Type"+gate.Type+" linkage offset"+(pair.Key/800-gate.X)+","+(pair.Key%800-gate.Y)+": "+pair.Value.path_linkage_layer+" -> "+closed.path_linkage_layer);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)] private static void Check(string data,string work,bool large)
    {
        var setup=OfflineSimulation.BeginSetup(Path.Combine(data,"StreamingAssets"),work);
        setup.advanced_skirmish_options=1;setup.starting_goods_level=3;setup.starting_gamespeed=40;setup.autosave=0;
        setup.peacetime=30;
        for(int i=0;i<8;i++)setup.start_keep_location_order[i]=i<2?i:-10;
        E.setMultiplayerStartingData(setup);E.InitAIVLoading();
        E.RegisterMPPlayer(1,"Traffic probe",1,true,-1);E.RegisterMPPlayer(2,"Static enemy",2,false,-1);
        OfflineSimulation.LoadMap(Path.Combine(work,"gate-traffic.map"),615);
        var simulation=OfflineSimulation.Start(615);var board=new Battlefield();
        Action<int> wait=count=>{for(int i=0;i<count;i++)simulation.Step(-1,-1,(hud,selection)=>{});};
        wait(120);
        var keep=board.Buildings().First(b=>b.Owner==1 && b.Type>=40 && b.Type<=44);
        Console.WriteLine("Traffic keep="+keep.X+","+keep.Y);
        var player=new PlayerOrders(1);
        Action<string,int,int> place=(name,x,y)=>{player.Build(BuildOption.Find(name),x,y);wait(5);};
        place("market",keep.X+12,keep.Y+12);
        if(!board.Buildings().Any(b=>b.Owner==1 && b.Type==26))place("market",keep.X-12,keep.Y+12);
        Require(board.Buildings().Any(b=>b.Owner==1 && b.Type==26),"No paid market in traffic fixture.");
        for(int i=0;i<60;i++){player.Buy(Enums.Goods.STORED_STONE_BLOCKS);wait(3);}
        for(int i=0;i<30;i++){player.Buy(Enums.Goods.STORED_WOOD_PLANKS);wait(3);}
        foreach(var point in new[]{new[]{-10,-10},new[]{10,-10},new[]{-10,3},new[]{3,-12}}) {
            if(board.Buildings().Any(b=>b.Owner==1 && b.Type==19))break;
            place("granary",keep.X+point[0],keep.Y+point[1]);
        }
        Require(board.Buildings().Any(b=>b.Owner==1 && b.Type==19),"No paid granary in traffic fixture.");
        place("hovel",keep.X-10,keep.Y+12);
        place("orchard",keep.X+43,keep.Y+3);
        Console.WriteLine("Traffic buildings="+String.Join(";",board.Buildings().Where(b=>b.Owner==1).Select(b=>b.Type+"@"+b.X+","+b.Y)));
        Require(board.Buildings().Any(b=>b.Owner==1 && b.Type==32),"No paid orchard in traffic fixture.");
        int right=keep.X+25,top=keep.Y-25,left=keep.X-25,bottom=keep.Y+25;
        foreach(var point in new[]{new[]{right,keep.Y+2,large?147:145},new[]{keep.X+2,top,large?146:144}}) {
            E.DLL_StartMapAction(point[2]);E.DLL_MapAction(point[2],point[0],point[1],0,1,true,false,1);wait(5);
        }
        var gates=board.Buildings().Where(b=>b.Owner==1 && TeamEnclosure.Gate(b.Type)).ToList();
        Console.WriteLine("Traffic gates="+String.Join(";",gates.Select(b=>b.Id+" type"+b.Type+"@"+b.X+","+b.Y)));
        Require(gates.Count==2,"Two paid native gatehouses were not placed.");
        var primary=gates.OrderByDescending(b=>b.X).First();var alternate=gates.First(b=>b.Id!=primary.Id);
        var outline=new HashSet<int>();
        for(int x=left;x<=right;x++){outline.Add(x*800+top);outline.Add(x*800+bottom);}
        for(int y=top;y<=bottom;y++){outline.Add(left*800+y);outline.Add(right*800+y);}
        foreach(int key in outline) {
            int x=key/800,y=key%800;
            if(Ground(x,y).structure_layer!=0)continue;
            E.DLL_StartMapAction(25);
            for(int phase=0;phase<4;phase++) {
                E.DLL_MapAction(25,x,y,0,1,true,true,phase);
                simulation.Step(x,y,(hud,selection)=>{});
            }
        }
        int gaps=outline.Count(key=>{var t=Ground(key/800,key%800);return !TeamEnclosure.Wall(t) && !gates.Any(g=>g.Id==t.structure_layer);});
        Console.WriteLine("Native gate passage tiles="+OpenGateTiles(primary)+"/"+OpenGateTiles(alternate)+", wall gaps="+gaps);
        Require(gaps==0,"Paid traffic fixture has a wall gap.");
        var controller=Captain.TrafficGateController(keep);
        var planned=new List<TeamEnclosure.Site>{
            new TeamEnclosure.Site{X=right,Y=keep.Y+2,Mapper=145},
            new TeamEnclosure.Site{X=keep.X+2,Y=top,Mapper=144}};
        var attackers=new List<Soldier>{
            new Soldier{Id=8000,Serial=8000,Owner=2,Type=27,X=primary.X+15,Y=primary.Y+2,Health=1000,MaxHealth=1000},
            new Soldier{Id=8001,Serial=8001,Owner=2,Type=27,X=primary.X+16,Y=primary.Y+2,Health=1000,MaxHealth=1000}};
        if(!large) {
            player.SetGateOpen(alternate,false);wait(80);
            Require(!controller.TrafficGatePolicy(1000,planned,board.Buildings(),attackers,board,primary),"The controller closed the front while the alternate was locked.");
            player.SetGateOpen(alternate,true);wait(80);
            var both=new List<Soldier>(attackers){
                new Soldier{Id=8002,Serial=8002,Owner=2,Type=27,X=alternate.X-15,Y=alternate.Y-2},
                new Soldier{Id=8003,Serial=8003,Owner=2,Type=27,X=alternate.X-16,Y=alternate.Y-2}};
            Require(!controller.TrafficGatePolicy(2000,planned,board.Buildings(),both,board,primary),"The controller closed the last usable gate while both approaches were threatened.");
        }
        var before=new HashSet<uint>();
        bool checkedOccupied=false;
        for(int tick=0;tick<8000;tick++) {
            simulation.Step(-1,-1,(hud,selection)=>{});
            if(tick%20!=0)continue;
            foreach(var worker in Workers().Where(w=>w.Type==13)) {
                if(Ground(worker.X,worker.Y).structure_layer==primary.Id) {
                    before.Add(worker.Serial);
                    if(!large && !checkedOccupied) {
                        Require(board.GateOccupied(primary),"Civilian occupancy missed the farmer in the doorway.");
                        Require(!controller.TrafficGatePolicy(10000,planned,board.Buildings(),attackers,board,primary),"The controller closed a gate on a farmer.");
                        checkedOccupied=true;
                    }
                }
            }
        }
        Console.WriteLine("Workers used primary="+String.Join(",",before));
        Require(large || checkedOccupied,"The production occupancy guard was never exercised.");
        for(int tick=0;tick<1200 && board.GateOccupied(primary);tick++)wait(1);
        Require(!board.GateOccupied(primary),"The farmer never cleared the primary doorway.");
        var openTiles=GateTiles(primary);
        if(large)player.SetGateOpen(primary,false);
        else Require(controller.TrafficGatePolicy(20000,planned,board.Buildings(),attackers,board,primary),"The controller did not close the threatened front when the alternate was clear.");
        wait(80);
        GateChanges(primary,openTiles);
        foreach(var field in typeof(E.LogicDebugInfo).GetFields()) {
            var changes=openTiles.Where(pair=>(int)field.GetValue(pair.Value)!=(int)field.GetValue(Ground(pair.Key/800,pair.Key%800))).ToList();
            if(changes.Count>0)Console.WriteLine("Gate close layer "+field.Name+": "+changes.Count+" changed; "+field.GetValue(changes[0].Value)+" -> "+field.GetValue(Ground(changes[0].Key/800,changes[0].Key%800)));
        }
        Console.WriteLine("Closed primary passage tiles="+OpenGateTiles(primary)+" alternate="+OpenGateTiles(alternate));
        var rerouted=new HashSet<uint>();var reusedPrimary=new HashSet<uint>();
        var farmReturns=new HashSet<uint>();var granaryReturns=new HashSet<uint>();
        var granary=board.Buildings().First(b=>b.Owner==1 && b.Type==19);
        var orchard=board.Buildings().First(b=>b.Owner==1 && b.Type==32);
        for(int tick=0;tick<8000;tick++) {
            simulation.Step(-1,-1,(hud,selection)=>{});
            if(tick%20!=0)continue;
            foreach(var worker in Workers().Where(w=>w.Type==13)) {
                int structure=Ground(worker.X,worker.Y).structure_layer;
                if(structure==alternate.Id)rerouted.Add(worker.Serial);
                if(structure==primary.Id)reusedPrimary.Add(worker.Serial);
                if(rerouted.Contains(worker.Serial) && Math.Max(Math.Abs(worker.X-orchard.X),Math.Abs(worker.Y-orchard.Y))<=5)farmReturns.Add(worker.Serial);
                if(rerouted.Contains(worker.Serial) && Math.Max(Math.Abs(worker.X-granary.X),Math.Abs(worker.Y-granary.Y))<=5)granaryReturns.Add(worker.Serial);
            }
        }
        Console.WriteLine("Workers used alternate="+String.Join(",",rerouted));
        Require(before.Overlaps(rerouted),"No individually identified orchard worker rerouted through the second gate.");
        Require(before.Overlaps(farmReturns) && before.Overlaps(granaryReturns),"The rerouted farmer failed to resume both farm and granary trips.");
        Require(reusedPrimary.Count==0,"A farmer continued to pass through the locked primary gate.");
        Console.WriteLine("Same native farmer crossed alternate gate and resumed farm/granary trips after primary closure.");
        if(large)player.SetGateOpen(primary,true);
        else {
            Require(controller.TrafficGatePolicy(20599,planned,board.Buildings(),new List<Soldier>(),board,primary),"The gate reopened before its clear interval elapsed.");
            Require(!controller.TrafficGatePolicy(20600,planned,board.Buildings(),new List<Soldier>(),board,primary),"The gate stayed locked after its clear interval.");
        }
        wait(80);
        var reopened=new HashSet<uint>();
        for(int tick=0;tick<4000;tick++) {
            simulation.Step(-1,-1,(hud,selection)=>{});
            if(tick%20==0)foreach(var worker in Workers().Where(w=>w.Type==13))
                if(Ground(worker.X,worker.Y).structure_layer==primary.Id)reopened.Add(worker.Serial);
        }
        Require(before.Overlaps(reopened),"Reopening the primary gate did not restore the worker route.");
        Console.WriteLine("Same native farmer resumed primary gate after reopening.");
        var alternateOpen=GateTiles(alternate);
        player.SetGateOpen(alternate,false);wait(80);
        GateChanges(alternate,alternateOpen);
    }
}

public sealed unsafe partial class Captain
{
    internal static Captain TrafficGateController(Building keep)
    {
        var result=new Captain(1,"Traffic fixture",false,new[]{2});
        result.frontierName="The Copper Rider";result.home=keep;
        return result;
    }

    internal bool TrafficGatePolicy(int tick,IEnumerable<TeamEnclosure.Site> planned,List<Building> buildings,
        List<Soldier> attackers,Battlefield board,Building gate)
    {
        ManageFrontierGateRing(tick,planned,buildings,attackers,board);
        return closedWorkerGates.ContainsKey(gate.Id);
    }
}

internal sealed unsafe class GateTrafficFixture : NativeMapSession
{
    internal static void Write(string data,string work)
    {
        E.sendPath(Path.Combine(data,"StreamingAssets"),Path.Combine(work,"auto.sav"),work);
        var editor=new GateTrafficFixture();E.LoadMapReturnData map=new E.LoadMapReturnData();
        E.DLL_PreInitMap_Editor(400,0,false,true,(byte*)&map);
        byte[] original=Encoding.Unicode.GetBytes(Path.Combine(data,"StreamingAssets","Maps","Border Patrol.map"));
        fixed(byte* p=original)if(E.DLL_LoadSaveGame(p,original.Length,(byte*)&map,true)<=0)throw new IOException("Could not open traffic editor.");
        editor.Tick();E.DLL_SetEditorPlayer(1);
        foreach(int mapper in new[]{(int)Enums.eMappers.MAPPER_DELETE_EDITOR,(int)Enums.eMappers.MAPPER_LAND,(int)Enums.eMappers.MAPPER_GRASS}) {
            E.DLL_StartMapAction(mapper);
            for(int x=230;x<=340;x+=4)for(int y=365;y<=450;y+=4) {
                if(Math.Max(Math.Abs(x-267),Math.Abs(y-406))<32)continue;
                E.DLL_MapAction(mapper,x,y,5,1,false,false,1);editor.TickAt(x,y);
                E.DLL_MapAction(mapper,x,y,5,1,false,false,3);editor.TickAt(x,y);
            }
        }
        byte[] path=Encoding.Unicode.GetBytes(Path.Combine(work,"gate-traffic.map"));
        fixed(byte* p=path)if(E.DLL_SaveSaveGame(p,path.Length,400,400,400,400,false,false,true)<=0)throw new IOException("Could not save gate traffic fixture.");
    }
}


