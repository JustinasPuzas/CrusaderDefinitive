using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Crusader.Game;
using E=EngineInterface;

internal static class PickerProbe
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern bool SetDllDirectory(string path);
    public static int Main(string[] args) {
        try {
            AppDomain.CurrentDomain.AssemblyResolve+=(s,e)=>{
                string path=Path.Combine(args[0],"Managed",new AssemblyName(e.Name).Name+".dll");
                return File.Exists(path)?Assembly.LoadFrom(path):null;
            };
            if(!SetDllDirectory(Path.Combine(args[0],"Plugins","x86_64")))throw new IOException("Native engine missing.");
            return Run(args);
        } catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static unsafe int Run(string[] args) {
        string data=args[0], map=Path.Combine(data,"StreamingAssets","Maps","Border Patrol.map");
        int count=args.Length-1;
        var roster=new SkirmishRoster(1,2,"The March Marshal");
        if(count==2) roster.AddController(3,"The Captain");
        var peers=new List<Process>();
        var wires=new Dictionary<int,DuelWire>();
        try {
            E.sendPath(Path.Combine(data,"StreamingAssets"),Path.Combine(Environment.CurrentDirectory,"auto.sav"),Environment.CurrentDirectory);
            var setup=E.initMultiplayerGame(false,new byte[0]);
            setup.starting_gamespeed=40;setup.peacetime=1;setup.starting_goods_level=1;setup.fairness=3;setup.autosave=0;
            setup.advanced_skirmish_options=1;setup.advopt_pre_build=0;setup.advopt_enemy_hps=1;
            for(int i=0;i<8;i++) setup.start_keep_location_order[i]=i<=count?i:-10;
            E.setMultiplayerStartingData(setup);E.GameAction(Enums.GameActionCommand.MPConfig,40,0);
            byte[] options=E.Serialize(E.setMPSetup(setup));
            E.InitAIVLoading(); roster.HumanPlayer(1,"Human",1,-1); E.RegisterMPPlayer(1,"Human",1,true,-1);
            foreach(int seat in roster.Controllers) {
                roster.Player(seat,seat,30,0);
                E.RegisterMPPlayer(seat,roster.NameOf(seat),seat,false,-1);
            }
            E.DLL_SetMPRandSeed(1234);
            var loaded=GameWorld.LoadSkirmishMap(map);
            if(loaded.playerID!=1 || loaded.computer_register1!=0)throw new InvalidDataException("Human/Marshal seat mismatch.");
            E.SetUTF8MapName("Border Patrol"); int seed=E.StartMultiplayerGame(false);
            foreach(int seat in roster.Controllers) {
                var server=new TcpListener(IPAddress.Loopback,0); server.Start(1);
                try {
                    string token=Guid.NewGuid().ToString("N"), exe=args[seat-1];
                    peers.Add(Process.Start(new ProcessStartInfo {FileName=exe,UseShellExecute=false,CreateNoWindow=true,
                        WorkingDirectory=Path.GetDirectoryName(exe),
                        Arguments="\""+data+"\" "+((IPEndPoint)server.LocalEndpoint).Port+" "+token+(count>1?" steam":" duel")}));
                    var accept=server.BeginAcceptTcpClient(null,null);
                    using(var wait=accept.AsyncWaitHandle) if(!wait.WaitOne(9000))throw new IOException("Helper did not connect.");
                    var wire=new DuelWire(server.EndAcceptTcpClient(accept));wire.Timeout(12000);wires.Add(seat,wire);
                    if(wire.Input.ReadString()!=token)throw new IOException("Wrong helper token.");
                    wire.Output.Write(map);wire.Output.Write(seed);wire.Output.Write("Human");wire.Output.Write("Border Patrol");
                    wire.Output.Write(40);wire.WriteBlock(options);wire.WriteBlock(new byte[0]);roster.Write(wire,seat,seat==2);
                    wire.Output.Flush();if(wire.Input.ReadInt32()!=400)throw new IOException("Helper could not load the map.");
                } finally {server.Stop();}
            }
            E.DLL_SetMPRandSeed(seed);E.DLL_StartMultiplayerGameSynced();
            var tiles=new short[14700000];var radar=new byte[4*802*802];var state=new byte[2000000];
            var orders=new byte[1000000];var selection=new int[20000];var board=new Battlefield();
            var human=new PlayerOrders(1);int audits=0;var seats=roster.PlayerSeats();
            fixed(short* t=tiles) fixed(byte* r=radar,d=state,c=orders) fixed(int* sel=selection)
            for(int i=1;i<=8500;i++) {
                byte flags=(byte)((i==1 || i%500==0)?4:0);
                E.DLL_RunTick(t,r,false,-1,-1,false,false,false,d,false,false,false,false,false,false,false,false,
                    0,0,32,32,128,128,1,1,false,false,400,400,c,sel,false,-32767,32000,0,32,0,32);
                var h=(E.PlayStateReturnData*)d;
                if(count>1) LobbyFrames.Host(1,seats,wires,TeamFrames.Make(h->game_time,flags,orders,board),flags,null,null);
                else {
                    var w=wires[2];w.Output.Write(flags);w.SendOrders(orders,2);w.Output.Flush();
                    if(w.Input.ReadInt32()!=h->game_time)throw new IOException("Clock mismatch.");
                    if(flags==4 && w.Input.ReadUInt32()!=DuelState.Fingerprint(board))throw new IOException("Battlefield mismatch.");
                    w.ReceiveOrders(2);
                }
                if(flags==4) audits++;
                if(i%100==0 && i<=1600) {
                    var bs=board.Buildings();
                    if(!bs.Any(b=>b.Owner==1 && b.Type==19)) {
                        var home=bs.First(b=>b.Owner==1 && b.Type>=40 && b.Type<=44);
                        human.Build(BuildOption.Find("granary"),home.X-12+(i/100)%6,home.Y-10+(i/600)*5);
                    }
                }
                if(i==2400) {
                    var atPeace=GameWorld.ReadScore();
                    if(atPeace.troops_produced[2]!=0)throw new IOException("Marshal recruited during peace.");
                }
            }
            var buildings=board.Buildings();var score=GameWorld.ReadScore();
            if(!buildings.Any(b=>b.Owner==1 && b.Type==19) || score.troops_produced[1]!=0 ||
                !buildings.Any(b=>b.Owner==2 && b.Type==19) || score.troops_produced[2]<=0 ||
                (count==2 && !buildings.Any(b=>b.Owner==3 && b.Type==19)))throw new IOException("Missing independent settlement actions.");
            Console.WriteLine("Human seat 1: granary built, recruits {0}. Marshal seat 2: {1} buildings, {2} recruits. Audits {3}.",
                score.troops_produced[1],buildings.Count(b=>b.Owner==2),score.troops_produced[2],audits);
            if(count==2)Console.WriteLine("Captain seat 3: {0} buildings and {1} recruits.",buildings.Count(b=>b.Owner==3),score.troops_produced[3]);
            return 0;
        } finally {
            foreach(var w in wires.Values)w.Dispose();
            foreach(var peer in peers){if(!peer.WaitForExit(1500))peer.Kill();peer.Dispose();}
        }
    }
}
