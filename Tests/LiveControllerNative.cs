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
using E = EngineInterface;

// Headless counterpart to the private Steam lobby. The TCP link replaces Steam
// delivery only. The actual packaged helper, roster and frame code are used.
internal static class LiveControllerNative
{
    private const string Profile="The Rush Keeper";
    private const int Seed=1234,Frames=1800;
    private static readonly int[] Seats={1,2,3};

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    private static extern bool SetDllDirectory(string path);

    public static int Main(string[] args)
    {
        try {
            AppDomain.CurrentDomain.AssemblyResolve+=(sender,request)=>{
                var path=Path.Combine(args[0],"Managed",new AssemblyName(request.Name).Name+".dll");
                return File.Exists(path)?Assembly.LoadFrom(path):null;
            };
            if(!SetDllDirectory(Path.Combine(args[0],"Plugins","x86_64"))) throw new IOException("Native library path unavailable.");
            return Run(args);
        }
        catch(Exception error) {Console.Error.WriteLine(error);return 1;}
    }

    private static TcpClient Accept(TcpListener listener)
    {
        var pending=listener.BeginAcceptTcpClient(null,null);
        using(var wait=pending.AsyncWaitHandle)
            if(!wait.WaitOne(12000)) throw new TimeoutException("Native fixture replica did not connect.");
        return listener.EndAcceptTcpClient(pending);
    }

    private static Process Launch(string exe,string data,int port,string argument,string work,string role,string logRoot)
    {
        var process=new Process {
            StartInfo=new ProcessStartInfo {
                FileName=exe,Arguments="\""+data+"\" "+port+" "+argument,
                UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=work,
                RedirectStandardOutput=true,RedirectStandardError=true
            }
        };
        string stdout=Path.Combine(logRoot,role+".out.log"),stderr=Path.Combine(logRoot,role+".err.log");
        File.WriteAllText(stdout,"");
        File.WriteAllText(stderr,"");
        process.OutputDataReceived+=(sender,e)=>{if(e.Data!=null) File.AppendAllText(stdout,e.Data+Environment.NewLine);};
        process.ErrorDataReceived+=(sender,e)=>{if(e.Data!=null) File.AppendAllText(stderr,e.Data+Environment.NewLine);};
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    private static bool Stop(Process replica,string role)
    {
        if(replica==null) return true;
        try {
            if(!replica.WaitForExit(5000)) {
                replica.Kill();
                Console.Error.WriteLine(role+" did not stop within five seconds.");
                return false;
            }
            replica.WaitForExit(); // Drain redirected output before returning.
            if(replica.ExitCode==0) return true;
            Console.Error.WriteLine(role+" exited "+replica.ExitCode+". See "+role+".err.log.");
            return false;
        }
        catch(Exception error) {Console.Error.WriteLine(role+" cleanup failed: "+error.Message);return false;}
        finally {replica.Dispose();}
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static unsafe int Run(string[] args)
    {
        string data=args[0],helper=Path.GetFullPath(args[2]);
        bool host=args[1]=="host";
        int local=host?1:3;
        string work=Environment.CurrentDirectory;
        string map=TeamMatch.MapPath(data);
        var registry=ControllerRegistry.Read(helper,FrontierLords.Names);
        var entry=registry.ForProfile(Profile);
        if(entry==null) throw new InvalidDataException("Fixture controller is unavailable.");
        var roster=new SkirmishRoster(1,2,Profile);
        roster.Live.Add(2,entry);
        Process peer=null,guest=null;
        DuelWire peerWire=null,guestWire=null;
        TcpListener listener=null;
        bool finished=false;
        try {
            E.sendPath(Path.Combine(data,"StreamingAssets"),Path.Combine(work,"auto.sav"),work);
            GameBuild.RequireSupportedModule();
            var setup=E.initMultiplayerGame(false,new byte[0]);
            setup.starting_gamespeed=40;
            setup.peacetime=5;
            setup.starting_goods_level=1;
            setup.fairness=3;
            setup.autosave=0;
            setup.advanced_skirmish_options=1;
            setup.advopt_pre_build=0;
            for(int i=0;i<8;++i) setup.start_keep_location_order[i]=i<3?i:-10;
            E.setMultiplayerStartingData(setup);
            E.DLL_GameAction((int)Enums.GameActionCommand.MPConfig,40,0,0);
            E.InitAIVLoading();
            roster.HumanPlayer(1,"Host",1,-1); E.RegisterMPPlayer(1,"Host",1,host,-1);
            roster.Player(2,2,30,0); E.RegisterMPPlayer(2,Profile,2,false,-1);
            roster.HumanPlayer(3,"Guest",1,-1); E.RegisterMPPlayer(3,"Guest",1,!host,-1);
            E.DLL_SetMPRandSeed(Seed);
            var loaded=GameWorld.LoadSkirmishMap(map);
            TeamMatch.CheckMap(loaded,local);
            E.SetUTF8MapName(TeamMatch.MapTitle);
            if(host) {
                var guestWork=Directory.CreateDirectory(Path.Combine(work,"guest"));
                listener=new TcpListener(IPAddress.Loopback,0);
                listener.Start(2);
                int port=((IPEndPoint)listener.LocalEndpoint).Port;
                guest=Launch(typeof(LiveControllerNative).Assembly.Location,data,port,"\""+args[3]+"\"",guestWork.FullName,"guest",work);
                guestWire=new DuelWire(Accept(listener));
                guestWire.Timeout(12000);
                registry.RequireManifest(guestWire.Input.ReadString());
                ControllerSelection.Write(guestWire.Output,registry.Manifest,roster.Live);
                guestWire.Output.Flush();
                if(!guestWire.Input.ReadBoolean()) throw new InvalidDataException("Guest rejected live controller bindings.");

                string token=Guid.NewGuid().ToString("N");
                peer=Launch(helper,data,port,token+" live-batch",Path.GetDirectoryName(helper),"controller",work);
                peerWire=new DuelWire(Accept(listener));
                peerWire.Timeout(12000);
                if(peerWire.Input.ReadString()!=token || peerWire.Input.ReadInt32()!=ControllerRegistry.Protocol)
                    throw new InvalidDataException("Wrong local helper or live controller protocol.");
                ControllerSelection.Write(peerWire.Output,registry.Manifest,roster.Live);
                peerWire.Output.Write(map);
                peerWire.Output.Write(Seed);
                peerWire.Output.Write("Host");
                peerWire.Output.Write(TeamMatch.MapTitle);
                peerWire.Output.Write(40);
                peerWire.WriteBlock(E.Serialize(E.setMPSetup(setup)));
                peerWire.WriteBlock(new byte[0]);
                roster.Write(peerWire,2,false);
                peerWire.Output.Flush();
                int result=peerWire.Input.ReadInt32();
                if(result==0) throw new InvalidDataException(peerWire.Input.ReadString());
                if(result!=loaded.mapSize) throw new InvalidDataException("Helper loaded an unexpected map.");
                guestWire.Output.Write(Seed);
                guestWire.Output.Flush();
            } else {
                guestWire=new DuelWire(new TcpClient("127.0.0.1",Int32.Parse(args[1])));
                guestWire.Timeout(12000);
                guestWire.Output.Write(registry.Manifest);
                guestWire.Output.Flush();
                var selected=ControllerSelection.Read(guestWire.Input,registry);
                if(selected.Count!=1 || !selected.ContainsKey(2) || selected[2].Id!=entry.Id)
                    throw new InvalidDataException("Guest received a different controller assignment.");
                guestWire.Output.Write(true);
                guestWire.Output.Flush();
                if(guestWire.Input.ReadInt32()!=Seed) throw new InvalidDataException("Guest seed differs.");
            }
            E.DLL_SetMPRandSeed(Seed);
            E.DLL_StartMultiplayerGameSynced();
            Play(local,host,peerWire,guestWire);
            if(peerWire!=null) {
                peerWire.Output.Write((byte)255);
                peerWire.Output.Flush();
            }
            finished=true;
        }
        finally {
            if(listener!=null) listener.Stop();
            if(peerWire!=null) peerWire.Dispose();
            if(guestWire!=null) guestWire.Dispose();
            bool replicasClean=Stop(peer,"controller") & Stop(guest,"guest");
            if(finished && !replicasClean) throw new InvalidDataException("A native fixture replica ended with an error.");
        }
        return 0;
    }

    private static unsafe void Play(int local,bool host,DuelWire peer,DuelWire guest)
    {
        var controllers=new Dictionary<int,DuelWire>();
        if(host) controllers.Add(2,peer);
        LobbyFrames.Send send=(seat,type,bytes)=>{
            guest.Output.Write(type);
            guest.WriteBlock(bytes);
            guest.Output.Flush();
        };
        LobbyFrames.Receive receive=(seat,type)=>{
            if(guest.Input.ReadByte()!=type) throw new InvalidDataException("Unexpected guest frame.");
            return guest.ReadBlock(LobbyFrames.MaxMessage);
        };
        var board=new Battlefield();
        var granary=BuildOption.Find("granary");
        var tiles=new short[14700000];
        var radar=new byte[4*802*802];
        var state=new byte[Math.Max(2000000,Marshal.SizeOf(typeof(E.PlayStateReturnData)))];
        var orders=new byte[1000000];
        var selection=new int[20000];
        int firstGranary=-1,audits=0;
        fixed(short* t=tiles) fixed(byte* r=radar,d=state,c=orders) fixed(int* s=selection)
        for(int frame=1;frame<=Frames;++frame) {
            byte flags=host ? (byte)(frame==1 || frame%60==0 ? TeamFrames.Audit : 0) :
                receive(1,LobbyFrames.Begin).Single();
            E.DLL_RunTick(t,r,false,-1,-1,false,false,false,d,false,false,false,false,false,false,false,false,
                0,0,32,32,128,128,1,1,false,false,400,400,c,s,false,-32767,32000,0,32,0,32);
            int clock=((E.PlayStateReturnData*)d)->game_time;
            var report=TeamFrames.Make(clock,flags,orders,board);
            if(host) LobbyFrames.Host(1,Seats,controllers,report,flags,send,receive);
            else LobbyFrames.Guest(3,Seats,report,1,send,receive);
            if((flags&TeamFrames.Audit)!=0) audits++;
            var granaries=board.Buildings().Where(b=>b.Type==(int)granary.Structure).ToArray();
            if(granaries.Any(b=>b.Owner!=2)) throw new InvalidDataException("Unexpected granary on a human seat.");
            if(granaries.Length!=0 && firstGranary<0) firstGranary=clock;
            if(frame==Frames) {
                if(granaries.Length!=1) throw new InvalidDataException("Expected one live seat 2 granary.");
                var building=granaries[0];
                Console.WriteLine("PASS seat={0} frame={1} clock={2} audits={3} hash={4:X8} granaryOwner={5} firstClock={6} x={7} y={8}",
                    local,frame,clock,audits,report.Hash,building.Owner,firstGranary,building.X,building.Y);
            }
        }
    }
}
