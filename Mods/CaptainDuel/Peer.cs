using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Crusader.Game;
using E=EngineInterface;

#if !MARSHAL_PICKER
internal static class PeerMain
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    private static extern bool SetDllDirectory(string path);
    public static int Main(string[] args)
    {
        try
        {
            string data = args[0];
            AppDomain.CurrentDomain.AssemblyResolve += (sender,e) => {
                string path = Path.Combine(data,"Managed",new AssemblyName(e.Name).Name+".dll");
                return File.Exists(path) ? Assembly.LoadFrom(path) : null;
            };
            if (!SetDllDirectory(Path.Combine(data,"Plugins","x86_64"))) throw new IOException("Native library path unavailable.");
            return Start(data,int.Parse(args[1]),args[2],args.Length==4 ? args[3] : "");
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Start(string data,int port,string token,string mode)
    {
        using(var socket=new TcpClient())
        {
            socket.Connect(IPAddress.Loopback,port);
            using(var wire=new DuelWire(socket))
            {
                wire.Output.Write(token);
                wire.Output.Flush();
                if(mode=="team") PeerMatch.Team(data,wire);
                else PeerMatch.Run(data,wire,mode=="steam");
            }
        }
        return 0;
    }
}

#endif
internal static unsafe class PeerMatch
{
#if !MARSHAL_PICKER
    internal static void Team(string data,DuelWire wire)
    {
        var dir=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"captain-team-"+Guid.NewGuid().ToString("N")));
        try {
            E.sendPath(Path.Combine(data,"StreamingAssets"),Path.Combine(dir.FullName,"auto.sav"),dir.FullName);
            TeamMatch.Prepare(2);
            TeamMatch.CheckMap(TeamMatch.LoadNative(data),2);
            TeamMatch.Start(wire.Input.ReadInt32());
            wire.Output.Write(TeamMatch.Protocol);
            wire.Output.Flush();
            Play(wire,true);
        } finally {dir.Delete(true);}
    }
#endif
    internal static void Run(string data,DuelWire wire,bool steam)
    {
        string map = wire.Input.ReadString();
        int seed = wire.Input.ReadInt32();
        string humanName=wire.Input.ReadString(), mapTitle=wire.Input.ReadString();
        int speed=wire.Input.ReadInt32();
        byte[] setup = wire.ReadBlock(), restart = wire.ReadBlock();
        if (setup.Length != Marshal.SizeOf(typeof(E.MultiplayerSetupTransferData)))
            throw new InvalidDataException("Different match settings layout.");
        string work = Path.Combine(Path.GetTempPath(),"captain-duel-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try {
            E.sendPath(Path.Combine(data,"StreamingAssets"),Path.Combine(work,"auto.sav"),work);
            E.initMultiplayerGame(false,restart);
            fixed(byte* ptr=setup) E.DLL_ApplyMultiplayerSetupData(ptr);
            E.DLL_GameAction((int)Enums.GameActionCommand.MPConfig,speed,0,0);
            E.InitAIVLoading();
            var roster=SkirmishRoster.ReadAndApply(wire,humanName);
            E.DLL_SetMPRandSeed(1234);
            var loaded=GameWorld.LoadSkirmishMap(map);
            if(loaded.mapSize<=0 || loaded.playerID!=roster.Captain)
                throw new InvalidDataException("Map did not assign the selected Captain seat.");
            E.SetUTF8MapName(mapTitle);
            E.DLL_SetMPRandSeed(seed);
            E.DLL_StartMultiplayerGameSynced();
            wire.Output.Write(loaded.mapSize);
            wire.Output.Flush();
            int peaceMinutes;
            bool prebuilt;
            fixed(byte* ptr=setup) {
                var options=(E.MultiplayerSetupTransferData*)ptr;
                peaceMinutes=options->peacetime;
                prebuilt=options->advanced_skirmish_options!=0 && options->advopt_pre_build!=0;
            }
            Play(wire,false,roster,steam,peaceMinutes,mapTitle,prebuilt);
        }
        finally {
            if (Directory.Exists(work)) Directory.Delete(work,true);
        }
    }
    private static void Play(DuelWire wire,bool team=false,SkirmishRoster roster=null,bool steam=false,int peaceMinutes=0,string mapTitle="Border Patrol",bool prebuilt=true)
    {
        bool marshal=!team && roster.AdaptiveMarshal;
        var adaptive=marshal ? new MarchMarshal.Marshal(roster.Captain,roster.AlliedCpuSeats()) : null;
        var timer=new MarchMarshal.PeaceClock(peaceMinutes>0);
        var stocks=new int[25];
        var teams=new short[9];
#if !MARSHAL_PICKER
        var bot=marshal ? null : team ? new Captain(2,"player",true) :
            new Captain(roster.Captain,"opponent",false,roster.Opponents(),roster.AlliedCpuSeats());
        if(bot!=null) {
            if(!team && FrontierLords.Names.Contains(roster.LeaderName))
                bot.SetFrontier(roster.LeaderName,roster.FrontierParty(),roster.TeamOf(roster.Captain));
            bot.SetPeaceMinutes(peaceMinutes);
            bot.ConfigureArena(mapTitle,prebuilt);
            bot.StartConfiguredAdviser();
        }
#else
        if(!marshal) throw new InvalidDataException("Expected a March Marshal AI seat.");
#endif
        var seats=steam ? roster.PlayerSeats() : null;
        var board=new Battlefield();
        var tiles=new short[14700000];
        var radar=new byte[4*802*802];
        var state=new byte[Math.Max(2000000,Marshal.SizeOf(typeof(E.PlayStateReturnData)))];
        var orders=new byte[1000000];
        var selection=new int[20000];
        int lastClock=-1;
#if !MARSHAL_PICKER
        int steps=0;
#endif
        fixed(short* t=tiles) fixed(byte* r=radar,d=state,c=orders) fixed(int* selected=selection)
        {
            for(;;)
            {
                byte flags;
                try { flags=wire.Input.ReadByte(); } catch(EndOfStreamException){ return; }
                if(flags==255) return;
                int mx=-1,my=-1;
                if(marshal) {mx=adaptive.MouseX;my=adaptive.MouseY;}
#if !MARSHAL_PICKER
                else {mx=bot.MouseX;my=bot.MouseY;}
#endif
                int renderCount=E.DLL_RunTick(t,r,false,mx,my,false,false,false,d,(flags&1)!=0,false,false,false,false,false,false,false,
                    0,0,32,32,128,128,1,1,false,false,400,400,c,selected,(flags&2)!=0,prebuilt?24000:-32767,prebuilt?-32767:32000,
                    Math.Max(0,mx-10),Math.Max(32,mx+10),Math.Max(0,my-10),Math.Max(32,my+10));
                var hud=(E.PlayStateReturnData*)d;
                if(marshal) timer.Read(tiles,renderCount);
#if !MARSHAL_PICKER
                int remaining;
                if (bot!=null && peaceMinutes > 0 && !bot.SawPeaceTimer && steps <= 100 &&
                    GameWorld.TryReadPeaceTimer(tiles, renderCount, out remaining))
                    bot.ObservePeaceTimer(hud->game_time, remaining);
#endif
                if(steam) {
                    LobbyFrames.Helper(wire,roster.Captain,seats,TeamFrames.Make(hud->game_time,flags,orders,board));
                } else if(team) {
                    TeamFrames.Client(2,wire,TeamFrames.Make(hud->game_time,flags,orders,board),flags);
                } else {
                    wire.ReceiveOrders(roster.Human);
                    wire.Output.Write(hud->game_time);
                    if((flags&4)!=0) wire.Output.Write(DuelState.Fingerprint(board));
                    wire.SendOrders(orders,roster.Human);
                    wire.Output.Flush();
                }
                if(hud->game_time!=lastClock && (flags&1)==0)
                {
                    lastClock=hud->game_time;
                    if(marshal) {
                        for(int i=0;i<stocks.Length;i++) stocks[i]=hud->resources[i];
                        for(int i=1;i<teams.Length;i++) teams[i]=hud->teams[i-1];
                        adaptive.Step(lastClock,hud->gold,hud->total_food,hud->population,hud->housing_cap,
                            hud->peasants_available_for_troops,hud->popularity,hud->tax_rate,stocks,teams,timer.Active,board);
                    }
#if !MARSHAL_PICKER
                    else bot.Step(++steps,hud,board,selected);
#endif
                }
            }
        }
    }
}
