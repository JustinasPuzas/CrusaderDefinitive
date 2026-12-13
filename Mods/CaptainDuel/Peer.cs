using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Crusader.Game;
using E=EngineInterface;

[assembly: AssemblyFileVersion(CaptainRelease.FileVersion)]
#if LIVE_CONTROLLERS
[assembly: AssemblyInformationalVersion(CaptainRelease.FileVersion+"+live-LAI1")]
#endif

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
#if LIVE_CONTROLLERS
                else if(mode=="live-batch") {
                    wire.Output.Write(ControllerRegistry.Protocol);
                    wire.Output.Flush();
                    PeerMatch.Run(data,wire,true,true);
                }
#endif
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
    internal static void Run(string data,DuelWire wire,bool steam,bool live=false)
    {
        string work = Path.Combine(Path.GetTempPath(),"captain-duel-"+Guid.NewGuid().ToString("N"));
        bool started=false;
        try {
#if LIVE_CONTROLLERS
            var liveSeats=new Dictionary<int,ControllerRegistry.Entry>();
            if(live) {
                var registry=ControllerRegistry.Read(typeof(PeerMatch).Assembly.Location,
                    FrontierLords.Names.Concat(new[]{"The March Marshal","The Captain - Local Duel","The Captain"}));
                liveSeats=ControllerSelection.Read(wire.Input,registry);
            }
#endif
            string map = wire.Input.ReadString();
            int seed = wire.Input.ReadInt32();
            string humanName=wire.Input.ReadString(), mapTitle=wire.Input.ReadString();
            int speed=wire.Input.ReadInt32();
            byte[] setup = wire.ReadBlock(), restart = wire.ReadBlock();
            if (setup.Length != Marshal.SizeOf(typeof(E.MultiplayerSetupTransferData)))
                throw new InvalidDataException("Different match settings layout.");
            Directory.CreateDirectory(work);
            E.sendPath(Path.Combine(data,"StreamingAssets"),Path.Combine(work,"auto.sav"),work);
            E.initMultiplayerGame(false,restart);
            fixed(byte* ptr=setup) E.DLL_ApplyMultiplayerSetupData(ptr);
            E.DLL_GameAction((int)Enums.GameActionCommand.MPConfig,speed,0,0);
            E.InitAIVLoading();
            var roster=SkirmishRoster.ReadAndApply(wire,humanName);
#if LIVE_CONTROLLERS
            foreach(int seat in roster.Controllers) {
                ControllerRegistry.Entry entry;
                if(liveSeats.TryGetValue(seat,out entry)) {
                    if(entry.Name!=roster.NameOf(seat) || seat==roster.Captain && roster.AdaptiveMarshal)
                        throw ControllerRegistry.Incompatible(entry.Id,"picker profile does not match the registered seat");
                    roster.Live.Add(seat,entry);
                } else if(live && !FrontierLords.Names.Contains(roster.NameOf(seat))) {
                    throw ControllerRegistry.Incompatible("roster","missing live binding for seat "+seat);
                }
            }
            if(roster.Live.Count!=liveSeats.Count)
                throw ControllerRegistry.Incompatible("roster","live binding does not identify a controller seat");
            ControllerRegistry.Entry owner=null;
            bool hasLiveOwner=roster.Live.TryGetValue(roster.Captain,out owner);
#endif
            if(FrontierLords.Names.Contains(roster.LeaderName)
#if LIVE_CONTROLLERS
                || hasLiveOwner
#endif
            ) roster.CheckControllerAuthority();
#if LIVE_CONTROLLERS
            var strategy=hasLiveOwner ? LiveController.Load(owner) : null;
#endif
            E.DLL_SetMPRandSeed(1234);
            var loaded=GameWorld.LoadSkirmishMap(map);
            if(loaded.mapSize<=0 || loaded.playerID!=roster.Captain)
                throw new InvalidDataException("Map did not assign the selected Captain seat.");
            if(FrontierLords.Names.Contains(roster.LeaderName))
                Console.WriteLine("Native local player ID {0}; Frontier roster requests seat {1}.",loaded.playerID,roster.Captain);
            E.SetUTF8MapName(mapTitle);
            E.DLL_SetMPRandSeed(seed);
            E.DLL_StartMultiplayerGameSynced();
#if LIVE_CONTROLLERS
            var extension=strategy==null ? null : new LiveController(strategy,roster.Captain,loaded.mapSize);
#endif
            wire.Output.Write(loaded.mapSize);
            wire.Output.Flush();
            started=true;
            int peaceMinutes;
            bool prebuilt;
            fixed(byte* ptr=setup) {
                var options=(E.MultiplayerSetupTransferData*)ptr;
                peaceMinutes=options->peacetime;
                prebuilt=options->advanced_skirmish_options!=0 && options->advopt_pre_build!=0;
            }
            Play(wire,false,roster,steam,peaceMinutes,mapTitle,prebuilt,data,loaded.mapSize
#if LIVE_CONTROLLERS
                ,extension
#endif
            );
        }
        catch(Exception error) {
            if(live && !started) {
                wire.Output.Write(0);
                wire.Output.Write(error.Message);
                wire.Output.Flush();
            }
            throw;
        }
        finally {
            if (Directory.Exists(work)) Directory.Delete(work,true);
        }
    }
    private static int RunTick(short* tiles,byte* radar,byte* state,byte* orders,int* selection,
                               int mx,int my,bool paused,bool skip,bool prebuilt)
    {
        return E.DLL_RunTick(tiles,radar,false,mx,my,false,false,false,state,paused,false,false,false,false,false,false,false,
            0,0,32,32,128,128,1,1,false,false,400,400,orders,selection,skip,prebuilt?24000:-32767,prebuilt?-32767:32000,
            Math.Max(0,mx-10),Math.Max(32,mx+10),Math.Max(0,my-10),Math.Max(32,my+10));
    }
    private static void Play(DuelWire wire,bool team=false,SkirmishRoster roster=null,bool steam=false,int peaceMinutes=0,string mapTitle="Border Patrol",bool prebuilt=true,string gameData=null,int mapSize=800
#if LIVE_CONTROLLERS
        ,LiveController extension=null
#endif
    )
    {
        if(!team && (FrontierLords.Names.Contains(roster.LeaderName)
#if LIVE_CONTROLLERS
            || extension!=null
#endif
        )) roster.CheckControllerAuthority();
        bool marshal=!team && roster.AdaptiveMarshal;
        var adaptive=marshal ? new MarchMarshal.Marshal(roster.Captain,roster.AlliedCpuSeats()) : null;
        var timer=new MarchMarshal.PeaceClock(peaceMinutes>0);
        var stocks=new int[25];
        var teams=new short[9];
#if !MARSHAL_PICKER
        int steps=0;
        string replayOutcome="Recording";
        SteamReplay replay=null;
        int[] replayOpponents=team || marshal ? new int[0] : roster.Opponents();
        bool nativeController=marshal;
#if LIVE_CONTROLLERS
        nativeController|=extension!=null;
#endif
        var bot=nativeController ? null : team ? new Captain(2,"player",true) :
            new Captain(roster.Captain,"opponent",false,roster.Opponents(),roster.AlliedCpuSeats());
        if(bot!=null) {
            if(!team && FrontierLords.Names.Contains(roster.LeaderName))
                bot.SetFrontier(roster.LeaderName,roster.FrontierParty()
#if LIVE_CONTROLLERS
                    .Where(seat=>!roster.Live.ContainsKey(seat)).ToArray()
#endif
                    ,roster.TeamOf(roster.Captain));
            if(!team && FrontierLords.Names.Contains(roster.LeaderName))
                Console.WriteLine("Frontier authority: autonomous AI seat {0}, native local registration {0}, human seats {1}, build {2}.",
                    roster.Captain, roster.HumanSeats(), typeof(DuelWire).Assembly.GetName().Version);
            bot.SetPeaceMinutes(peaceMinutes,Environment.GetEnvironmentVariable("FRONTIER_ONLINE_MATCH")=="1");
            bot.ConfigureArena(mapTitle,prebuilt);
            bot.StartConfiguredAdviser();
            if(!team && FrontierLords.Names.Contains(roster.LeaderName)) {
                bot.SetMapBounds(mapSize);
                int master;
                if(!Int32.TryParse(Environment.GetEnvironmentVariable("FRONTIER_REPLAY_MASTER"),out master))
                    master=roster.Controllers.Where(s=>FrontierLords.Names.Contains(roster.NameOf(s))).DefaultIfEmpty(roster.Captain).Min();
                bot.ConfigureRecording(Environment.GetEnvironmentVariable("FRONTIER_SESSION"),master,mapSize);
                replay=SteamReplay.TryStart(roster.Captain,roster.LeaderName,mapTitle,
                    ()=>bot.ReplayPayload(mapTitle,steps,replayOutcome),bot.RecordingMatchId);
                if(replay!=null)bot.StartRecording(Enumerable.Range(1,8).Select(i=>roster.Controls(i)?roster.NameOf(i):null).ToArray(),gameData);
            }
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
        int lastClock=-1, engineClock=-1;
        fixed(short* t=tiles) fixed(byte* r=radar,d=state,c=orders) fixed(int* selected=selection)
        {
#if !MARSHAL_PICKER
            E.PlayStateReturnData* lastHud=null;
#endif
            try {
                for(;;)
                {
                    byte flags;
                    try { flags=wire.Input.ReadByte(); } catch(EndOfStreamException){ return; }
                    if(flags==255) return;
                    int targetClock=(flags&LobbyFrames.HostClock)!=0 ? wire.Input.ReadInt32() : -1;
                    if((flags&~15)!=0 || targetClock>=0 && !steam)
                        throw new InvalidDataException("Invalid local frame controls.");
                    int mx=-1,my=-1;
                    if(marshal) {mx=adaptive.MouseX;my=adaptive.MouseY;}
#if !MARSHAL_PICKER
                    else if(bot!=null) {mx=bot.MouseX;my=bot.MouseY;}
#endif
                    int renderCount=0;
                    bool nativeAdvanced=true;
                    TeamFrames.Report frameReport=null;
                    if((flags&LobbyFrames.HostClock)!=0) {
                        if(engineClock<0) {
                            engineClock=checked((int)GameWorld.ReadScore().game_time);
                            Console.WriteLine("Initial native score clock "+engineClock);
                        }
                        int beforeClock=engineClock;
                        IntPtr tp=(IntPtr)t,rp=(IntPtr)r,dp=(IntPtr)d,cp=(IntPtr)c,sp=(IntPtr)selected;
                        frameReport=HostClockFrame.Collect(targetClock,engineClock,flags,delegate(bool paused,bool skip) {
                            renderCount=RunTick((short*)tp,(byte*)rp,(byte*)dp,(byte*)cp,(int*)sp,mx,my,paused,skip,prebuilt);
                            var current=(E.PlayStateReturnData*)dp;
                            int scoreClock=checked((int)GameWorld.ReadScore().game_time);
                            if(lastClock<20 || current->game_time!=scoreClock)
                                Console.WriteLine("Native clock readback hud="+current->game_time+", score="+scoreClock+", target="+targetClock+", paused="+paused+", skip="+skip);
                            if(current->game_time!=scoreClock)
                                throw new InvalidDataException("Native score/HUD clocks differ: "+scoreClock+"/"+current->game_time+".");
                            return TeamFrames.Make(current->game_time,flags,orders,board);
                        });
                        engineClock=frameReport.Clock;
                        nativeAdvanced=engineClock>beforeClock;
                    } else renderCount=RunTick(t,r,d,c,selected,mx,my,(flags&1)!=0,(flags&2)!=0,prebuilt);
                    var hud=(E.PlayStateReturnData*)d;
#if !MARSHAL_PICKER
                    lastHud=hud;
#endif
                    if(marshal) timer.Read(tiles,renderCount);
#if !MARSHAL_PICKER
                    int remaining;
                    // Anchor once to the native game clock, which also stops during a pause.
                    if (bot!=null && peaceMinutes>0 && !bot.SawPeaceTimer &&
                        (steps<=100 || (bot.OnlineBuildUp && steps%50==0)) &&
                        GameWorld.TryReadPeaceTimer(tiles, renderCount, out remaining))
                        bot.ObservePeaceTimer(hud->game_time, remaining);
#endif
                    if(steam) {
                        LobbyFrames.Helper(wire,roster.Captain,seats,frameReport ?? TeamFrames.Make(hud->game_time,flags,orders,board));
                    } else if(team) {
                        TeamFrames.Client(2,wire,TeamFrames.Make(hud->game_time,flags,orders,board),flags);
                    } else {
                        wire.ReceiveOrders(roster.Human);
                        wire.Output.Write(hud->game_time);
                        if((flags&4)!=0) wire.Output.Write(DuelState.Fingerprint(board));
                        wire.SendOrders(orders,roster.Human);
                        wire.Output.Flush();
                    }
                    if(HostClockFrame.ShouldStep(nativeAdvanced,hud->game_time,lastClock,flags))
                    {
                        lastClock=hud->game_time;
                        if(marshal) {
                            for(int i=0;i<stocks.Length;i++) stocks[i]=hud->resources[i];
                            for(int i=1;i<teams.Length;i++) teams[i]=hud->teams[i-1];
                            adaptive.Step(lastClock,hud->gold,hud->total_food,hud->population,hud->housing_cap,
                                hud->peasants_available_for_troops,hud->popularity,hud->tax_rate,stocks,teams,timer.Active,board);
                        }
#if !MARSHAL_PICKER
#if LIVE_CONTROLLERS
                        else if(extension!=null) extension.Step(hud,board);
#endif
                        else {
                            ++steps;
                            if(replay!=null)bot.ObserveRecordingStep(steps,hud,board);
                            bot.Step(steps,hud,board,selected);
                            if(replay!=null) {
                                bool eliminated=steps>100 && hud->lord_alive[roster.Captain-1]==0;
                                bool victorious=steps>100 && replayOpponents.Length>0;
                                foreach(int opponent in replayOpponents)if(hud->lord_alive[opponent-1]!=0)victorious=false;
                                bool ended=(eliminated || victorious) && replayOutcome=="Recording";
                                if(ended)replayOutcome=eliminated ? "Frontier lord eliminated" : "Frontier lord victorious";
                                bot.RecordReplayCheckpoint(steps,hud,board,ended);
                                if(steps==1 || steps%1200==0 || ended)replay.Save();
                            }
                        }
#endif
                    }
                }
            } finally {
#if !MARSHAL_PICKER
                if(replay!=null && steps>0 && lastHud!=null) {
                    bot.RecordReplayCheckpoint(steps,lastHud,board,true);
                    if(replayOutcome=="Recording")replayOutcome="Recording stopped";
                    replay.Save(true);
                }
#endif
            }
        }
    }
}
