using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using Crusader.Game;
using Crusader.Offline;
using Crusader.Online;
using E=EngineInterface;

internal static class FrontierTowerProjectionProbe
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern bool SetDllDirectory(string path);
    private static int Main(string[] args)
    {
        try {
            AppDomain.CurrentDomain.AssemblyResolve+=(sender,request)=>Assembly.LoadFrom(Path.Combine(args[0],"Managed",new AssemblyName(request.Name).Name+".dll"));
            SetDllDirectory(Path.Combine(args[0],"Plugins","x86_64"));Run(args);return 0;
        } catch(Exception error) {Console.Error.WriteLine(error);return 1;}
    }
    [MethodImpl(MethodImplOptions.NoInlining)] private static void Run(string[] args)
    {
        if(args[2]=="fixture")TowerProjectionFixture.Write(args[0],args[1]);
        else if(args[2]=="peer")ProjectionSimulation.Peer(args[0],args[1],Int32.Parse(args[3]),Int32.Parse(args[4]));
        else Captain.CheckNativeProjection(args[0],args[1],Int32.Parse(args[2]));
    }
}

// Two native seats exchange commands every tick. The attacking soldier remains
// controlled by its real owner; neither replica edits native unit records.
internal sealed unsafe class ProjectionSimulation : IDisposable
{
    private readonly OfflineSimulation simulation;
    private readonly byte[] chores;
    private readonly TcpClient client;
    private readonly BinaryReader input;
    private readonly BinaryWriter output;
    private readonly Process peer;
    internal bool Attack;

    private static OfflineSimulation Start(string data,string work,int geometry,int local)
    {
        OfflineSimulation.BeginSetup(Path.Combine(data,"StreamingAssets"),work);
        var setup=E.initMultiplayerGame(false,new byte[0]);
        setup.starting_gamespeed=40;setup.starting_goods_level=3;setup.advanced_skirmish_options=1;setup.autosave=0;
        for(int i=0;i<8;i++)setup.start_keep_location_order[i]=i<2?i:-10;
        E.setMultiplayerStartingData(setup);E.InitAIVLoading();
        E.RegisterMPPlayer(1,"Paid projecting tower",1,local==1,-1);E.RegisterMPPlayer(2,"Wall hugging attacker",2,local==2,-1);
        OfflineSimulation.LoadMap(Path.Combine(work,"projection"+geometry+".map"),731+geometry);
        var result=OfflineSimulation.Start(731+geometry);E.DLL_StartMultiplayerGameSynced();return result;
    }
    private static byte[] Chores(OfflineSimulation simulation)
    {return (byte[])typeof(OfflineSimulation).GetField("chores",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(simulation);}
    private static byte[] Read(BinaryReader reader)
    {
        int size=reader.ReadInt32();
        if(size<0 || size>OrderBatch.MaxBytes)throw new InvalidDataException("Invalid native staging packet.");
        byte[] data=reader.ReadBytes(size);if(data.Length!=size)throw new EndOfStreamException();return data;
    }
    private static void Write(BinaryWriter writer,byte[] data) {writer.Write(data.Length);writer.Write(data);writer.Flush();}

    internal ProjectionSimulation(string data,string work,int geometry)
    {
        simulation=Start(data,work,geometry,1);chores=Chores(simulation);
        var listener=new TcpListener(IPAddress.Loopback,0);listener.Start(1);
        try {
            peer=Process.Start(new ProcessStartInfo{FileName=Assembly.GetEntryAssembly().Location,
                Arguments="\""+data+"\" \""+work+"\" peer "+geometry+" "+((IPEndPoint)listener.LocalEndpoint).Port,
                WorkingDirectory=work,UseShellExecute=false,CreateNoWindow=true});
            var pending=listener.BeginAcceptTcpClient(null,null);
            if(!pending.AsyncWaitHandle.WaitOne(20000))throw new TimeoutException("Native attacker peer did not connect.");
            client=listener.EndAcceptTcpClient(pending);client.NoDelay=true;client.ReceiveTimeout=20000;
            input=new BinaryReader(client.GetStream());output=new BinaryWriter(client.GetStream());
        } finally {listener.Stop();}
    }
    internal void Step(int mouseX,int mouseY,OfflineSimulation.AfterTick after)
    {
        output.Write((byte)(Attack?2:1));output.Flush();Attack=false;
        simulation.Step(mouseX,mouseY,(hud,selection)=>{
            Write(output,OrderBatch.Pack(chores));
            int clock=input.ReadInt32();
            if(clock!=hud->game_time)throw new InvalidDataException("Native tower/attacker clocks diverged: "+hud->game_time+" / "+clock);
            OrderBatch.Apply(Read(input),2,1);after(hud,selection);
        });
    }
    internal static void Peer(string data,string work,int geometry,int port)
    {
        var simulation=Start(data,work,geometry,2);var chores=Chores(simulation);var board=new Battlefield();TroopOrder order=null;
        using(var client=new TcpClient()) {
            client.Connect(IPAddress.Loopback,port);client.NoDelay=true;client.ReceiveTimeout=20000;
            var input=new BinaryReader(client.GetStream());var output=new BinaryWriter(client.GetStream());
            for(;;) {
                byte command=input.ReadByte();if(command==255)return;
                simulation.Step(order==null?-1:order.MouseX,order==null?-1:order.MouseY,(hud,selection)=>{
                    output.Write(hud->game_time);Write(output,OrderBatch.Pack(chores));OrderBatch.Apply(Read(input),1,2);
                    if(command==2)order=new TroopOrder(2,board.Army().Where(u=>u.Owner==2 && u.Type==27),geometry==0?310:320,geometry==0?400:390);
                    if(order!=null && !order.Complete)order.Advance(true,true,Enums.eMappers.MAPPER_STANCE_STAND);
                });
            }
        }
    }
    public void Dispose()
    {
        try {output.Write((byte)255);output.Flush();}catch(IOException) { }
        client.Close();if(!peer.WaitForExit(5000))peer.Kill();peer.Dispose();
    }
}

internal sealed unsafe class TowerProjectionFixture : NativeMapSession
{
    private void Person(Enums.eMappers mapper,int owner,int x,int y)
    {
        E.DLL_SetEditorPlayer(owner);E.DLL_StartMapAction((int)mapper);
        E.DLL_MapAction((int)mapper,x,y,0,owner,false,false,1);
        E.DLL_MapAction((int)mapper,x,y,0,owner,false,false,3);Tick();
    }
    internal static void Write(string data,string work)
    {
        for(int geometry=0;geometry<2;geometry++) {
        E.sendPath(Path.Combine(data,"StreamingAssets"),Path.Combine(work,"auto.sav"),work);
        var writer=new TowerProjectionFixture();var map=new E.LoadMapReturnData();
        E.DLL_PreInitMap_Editor(400,0,false,true,(byte*)&map);
        byte[] original=Encoding.Unicode.GetBytes(Path.Combine(data,"StreamingAssets","Maps","Border Patrol.map"));
        fixed(byte* p=original)if(E.DLL_LoadSaveGame(p,original.Length,(byte*)&map,true)<=0)throw new IOException("Could not load tower projection fixture.");
        writer.Tick();
        for(int i=0;i<3;i++)writer.Person(Enums.eMappers.MAPPER_PEOPLE_ARCHERS,1,275+i,382);
        writer.Person(Enums.eMappers.MAPPER_PEOPLE_SWORDSMEN,2,365,420);
        byte[] path=Encoding.Unicode.GetBytes(Path.Combine(work,"projection"+geometry+".map"));
        fixed(byte* p=path)if(E.DLL_SaveSaveGame(p,path.Length,400,400,400,400,false,false,true)<=0)throw new IOException("Could not save tower projection fixture.");
        }
    }
}

public sealed unsafe partial class Captain
{
    private static void ProjectionRequire(bool valid,string reason) {if(!valid)throw new InvalidDataException(reason);}

    internal static void CheckNativeProjection(string data,string work,int geometry)
    {
        using(var simulation=new ProjectionSimulation(data,work,geometry)) {
        var board=new Battlefield();
        Action<int> wait=count=>{for(int i=0;i<count;i++)simulation.Step(-1,-1,(hud,selection)=>{});};wait(100);
        var stagedArchers=new HashSet<uint>(board.Army().Where(u=>u.Owner==1 && u.Type==22)
            .OrderBy(u=>u.Distance(276,382)).Take(3).Select(u=>u.Serial));
        var bot=new Captain(1,"projection",false,new[]{2});bot.frontierName="The Copper Rider";bot.frontierBuilders=new[]{1};
        bot.home=board.Buildings().First(b=>b.Owner==1 && b.Type>=40 && b.Type<=44);
        bot.enemy=board.Buildings().First(b=>b.Owner==2 && b.Type>=40 && b.Type<=44);
        bot.curtain=new List<Site>();
        var player=new PlayerOrders(1);
        foreach(string key in new[]{"market","granary"})for(int radius=10;radius<=38;radius+=7)
            foreach(int dx in new[]{-radius,0,radius})foreach(int dy in new[]{-radius,0,radius}) {
                var option=BuildOption.Find(key);
                if(board.Buildings().Any(b=>b.Owner==1 && b.Type==(int)option.Structure))continue;
                player.Build(option,bot.home.X+dx,bot.home.Y+dy);wait(4);
            }
        for(int i=0;i<20;i++){player.Sell(Enums.Goods.STORED_WOOD_PLANKS);wait(3);}
        for(int i=0;i<45;i++){player.Buy(Enums.Goods.STORED_STONE_BLOCKS);if(i<20)player.Buy(Enums.Goods.STORED_FOOD_BREAD);wait(3);}
        wait(120);
        int mapper=geometry==0?110:113,tx=310,ty=390,outX=geometry==0?1:0,outY=geometry==0?0:-1;
        int beforeTower=0,afterTower=0;
        simulation.Step(-1,-1,(hud,selection)=>beforeTower=hud->resources[4]);
        E.DLL_StartMapAction(mapper);E.DLL_MapAction(mapper,tx,ty,0,1,true,false,1);
        afterTower=beforeTower;
        for(int tick=0;tick<120;tick++)simulation.Step(-1,-1,(hud,selection)=>afterTower=Math.Min(afterTower,hud->resources[4]));
        var tower=board.Buildings().FirstOrDefault(b=>b.Owner==1 && b.Type==74+mapper-110);
        Console.WriteLine("Tower purchase attempt: stone "+beforeTower+" -> "+afterTower+", exists "+(tower!=null)+", keep "+bot.home.X+","+bot.home.Y);
        ProjectionRequire(tower!=null && beforeTower>afterTower,"The projecting tower was not actually purchased.");
        int[] bounds=bot.TowerFootprint(tower);
        Console.WriteLine("Geometry "+geometry+" paid tower "+tower.Type+" footprint "+String.Join(",",bounds)+" stone "+beforeTower+" -> "+afterTower+" keep "+bot.home.X+","+bot.home.Y);
        Action<Site> draw=site=>{
            E.DLL_StartMapAction(site.Mapper);bot.drawing=site;bot.drawPhase=0;bot.MouseX=site.X;bot.MouseY=site.Y;
            while(bot.drawing!=null)simulation.Step(bot.MouseX,bot.MouseY,(hud,selection)=>bot.DrawWall());wait(5);
        };
        // Same one-tile outward cursor offset as the Frontier candidate. The
        // curtain crosses the tower's rear portion rather than floating behind it.
        int wallX=tx-outX,wallY=ty-outY;
        for(int along=-18;along<=18;along++) {
            int x=outX!=0?wallX:tx+along,y=outX!=0?ty+along:wallY;
            if(Terrain(x,y).structure_layer==tower.Id)continue;
            var site=new Site{Mapper=25,X=x,Y=y};draw(site);bot.curtain.Add(site);
        }
        int min=outX!=0?bounds[0]:bounds[1],max=outX!=0?bounds[2]:bounds[3];
        int inwardEdge=outX+outY>0?min-1:max+1;
        // Even-sized square towers use the placement cursor for their door's
        // centerline, one tile beyond the integer midpoint of the footprint.
        int cx=tx,cy=ty;
        var landing=new Site{Mapper=25,TowerAccess=true,X=outX!=0?inwardEdge:cx,Y=outX!=0?cy:inwardEdge};
        var stairs=new Site{Mapper=27,X=landing.X-outX,Y=landing.Y-outY,EndX=landing.X-6*outX,EndY=landing.Y-6*outY};
        draw(landing);draw(stairs);bot.curtain.Add(landing);bot.curtain.Add(stairs);
        wait(120);
        Console.WriteLine("Tower stair "+stairs.X+","+stairs.Y+" -> "+stairs.EndX+","+stairs.EndY+" height "+Terrain(stairs.X,stairs.Y).height_layer+" wall "+Terrain(stairs.X,stairs.Y).wall_gfx_layer);
        ProjectionRequire(bot.CastleHasStairs(tower),"Paid tower has no physical stairs.");
        ProjectionRequire(bot.TowerCurtains(bounds).Any(p=>p[0]==(outX!=0?0:1) && p[1]==(outX!=0?wallX:wallY)),"Tower did not physically adjoin the paid curtain.");
        int beforeCourses=0,afterCourses=0,lastStone=0,paidDebits=0,window=0;
        int[] interrupted=null;int interruptedAttempts=0;
        simulation.Step(-1,-1,(hud,selection)=>beforeCourses=hud->resources[4]);lastStone=beforeCourses;
        for(int tick=1000;tick<=6000;tick++)simulation.Step(bot.MouseX,bot.MouseY,(hud,selection)=>{
            if(tick<window && hud->resources[4]<lastStone)paidDebits+=lastStone-hud->resources[4];
            if(bot.drawing!=null)bot.DrawWall();
            else if(tick%60==0 && bot.WidenFrontierWall(tick,hud,board.Buildings())) {
                window=tick+12;
                if(interrupted==null) {
                    interrupted=new[]{bot.drawing.X,bot.drawing.Y};interruptedAttempts++;
                    // Simulate a player cancelling the first uncommitted drag.
                    // The production cooldown must retry that missing tile.
                    E.DLL_StartMapAction(0);bot.drawing=null;bot.MouseX=bot.MouseY=-1;
                } else if(bot.drawing.X==interrupted[0] && bot.drawing.Y==interrupted[1])interruptedAttempts++;
            }
            afterCourses=hud->resources[4];lastStone=afterCourses;
        });
        var courses=Enumerable.Range(1,2).SelectMany(d=>bot.TowerScreenCells(tower,d).Select(p=>new{Depth=d,X=p[0],Y=p[1]})).ToList();
        var eligible=courses.Where(p=>OwnWall(Terrain(p.X,p.Y),1) || bot.TowerScreenClear(p.X,p.Y,tower,board.Buildings())).ToList();
        int built=courses.Count(p=>OwnWall(Terrain(p.X,p.Y),1));
        var missing=eligible.Where(p=>!OwnWall(Terrain(p.X,p.Y),1)).ToList();
        Console.WriteLine("Geometry "+geometry+" protective cells "+built+"/"+courses.Count+", eligible missing "+missing.Count+", paid stone "+paidDebits+" stock "+beforeCourses+" -> "+afterCourses);
        foreach(var p in missing)Console.WriteLine("Missing depth "+p.Depth+" cell "+p.X+","+p.Y);
        ProjectionRequire(built>0 && paidDebits>0 && missing.Count==0,"Production did not finish its eligible paid protective courses.");
        ProjectionRequire(interruptedAttempts>=2 && OwnWall(Terrain(interrupted[0],interrupted[1]),1),"An interrupted protective course was never retried and paid for.");
        foreach(int depth in new[]{1,2})foreach(int flank in new[]{-1,1})
            ProjectionRequire(courses.Any(p=>p.Depth==depth && (outX!=0?p.Y==bounds[flank<0?1:3]+flank*depth:p.X==bounds[flank<0?0:2]+flank*depth) && OwnWall(Terrain(p.X,p.Y),1)),"An exposed flank lacks a paid protective course.");
        var archers=board.Army().Where(u=>stagedArchers.Contains(u.Serial)).ToList();
        ProjectionRequire(archers.Count>=3,"Native archer fixture is missing.");
        Action<TroopOrder,int> issue=(order,ticks)=>{for(int tick=0;tick<ticks;tick++)simulation.Step(order.MouseX,order.MouseY,(hud,selection)=>{if(!order.Complete)order.Advance(true,true,Enums.eMappers.MAPPER_STANCE_STAND);});};
        issue(new TroopOrder(1,archers,cx,cy),3000);
        var onTower=board.Army().Where(u=>archers.Any(a=>a.Serial==u.Serial) && Terrain(u.X,u.Y).structure_layer==tower.Id).ToList();
        Console.WriteLine("Geometry "+geometry+" real archers on tower "+onTower.Count+"/"+archers.Count);
        ProjectionRequire(onTower.Count==archers.Count,"Real archers could not climb the paid projecting tower.");
        // Traverse from the tower onto the curtain and back: occupancy proves
        // native elevated connectivity, independently of the blueprint.
        int wallTargetX=outX!=0?wallX:tx+10,wallTargetY=outX!=0?ty+10:wallY;
        issue(new TroopOrder(1,onTower,wallTargetX,wallTargetY),2400);
        int onCurtain=board.Army().Count(u=>onTower.Any(a=>a.Serial==u.Serial) &&
            (outX!=0?u.X==wallX:u.Y==wallY) && u.Distance(wallTargetX,wallTargetY)<=3 &&
            Terrain(u.X,u.Y).structure_layer==0 && OwnWall(Terrain(u.X,u.Y),1));
        ProjectionRequire(onCurtain>=1,"Tower top is not natively connected to the adjoining curtain.");
        issue(new TroopOrder(1,archers,cx,cy),2400);
        ProjectionRequire(board.Army().Count(u=>archers.Any(a=>a.Serial==u.Serial) && Terrain(u.X,u.Y).structure_layer==tower.Id)==archers.Count,
            "The firing trial did not return every archer to the tower top.");
        var attacker=board.Army().Single(u=>u.Owner==2 && u.Type==27);
        simulation.Attack=true;
        int minHealth=(int)attacker.Health,hugFrames=0,damageAtWall=0;bool lastHugging=false;
        for(int tick=0;tick<8500;tick++)simulation.Step(-1,-1,(hud,selection)=>{
            var current=board.Army().FirstOrDefault(u=>u.Serial==attacker.Serial);
            if(current==null) {if(lastHugging)damageAtWall+=minHealth;minHealth=0;lastHugging=false;return;}
            bool hugging=outX!=0?Math.Abs(current.X-wallX)==1 && Math.Abs(current.Y-ty)>=5:Math.Abs(current.Y-wallY)==1 && Math.Abs(current.X-tx)>=5;
            if(hugging) {hugFrames++;if(current.Health<minHealth)damageAtWall+=minHealth-(int)current.Health;}
            minHealth=Math.Min(minHealth,(int)current.Health);lastHugging=hugging;
        });
        Console.WriteLine("Geometry "+geometry+" native curtain traversal "+onCurtain+", attacker health "+attacker.Health+" -> "+minHealth+", wall hugging frames "+hugFrames+", damage beside curtain "+damageAtWall);
        var evidence=new{geometry,mapper,bounds,built,paidDebits,beforeTower,afterTower,beforeCourses,afterCourses,interruptedAttempts,onTower=onTower.Count,onCurtain,hugFrames,damageAtWall,startHealth=attacker.Health,minHealth};
        File.WriteAllText(Path.Combine(work,"projection"+geometry+".json"),new JavaScriptSerializer().Serialize(evidence));
        ProjectionRequire(hugFrames>0 && damageAtWall>0,"Tower archers did not damage the native attacker while it hugged the curtain.");
        }
    }
}
