using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using E=EngineInterface;
using Crusader.Game;

namespace MarchMarshal
{
    // Exercise the packaged helper and the same frame exchange as the game's two UI clients.
    internal static class PrivateProbe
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
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static unsafe int Run(string[] a) {
            int seat=int.Parse(a[1]), frames=int.Parse(a[3]);bool host=seat==1;
            Link ally=null,bot=null;Process peer=null;TcpListener server=null;
            try {
                if(host) {
                    server=new TcpListener(IPAddress.Loopback,0);server.Start();
                    int port=((IPEndPoint)server.LocalEndpoint).Port;
                    Console.WriteLine("PORT "+port);
                    ally=new Link(server.AcceptTcpClient());
                    byte[] token=Guid.NewGuid().ToByteArray();
                    peer=Process.Start(new ProcessStartInfo{FileName=a[4],Arguments="\""+a[0]+"\" "+port+" "+Convert.ToBase64String(token),
                        UseShellExecute=false,CreateNoWindow=true});
                    var accept=server.BeginAcceptTcpClient(null,null);
                    using(var wait=accept.AsyncWaitHandle)
                        if(!wait.WaitOne(10000))throw new IOException("No packaged Marshal helper.");
                    bot=new Link(server.EndAcceptTcpClient(accept));
                    if(!bot.Bytes(16).SequenceEqual(token))throw new IOException("Unexpected helper.");
                } else ally=Link.Connect("127.0.0.1",int.Parse(a[2]));
                PrivateRules.Prepare(a[0],Environment.CurrentDirectory,seat);
                PrivateRules.Check(GameWorld.LoadSkirmishMap(PrivateRules.PathToMap(a[0])),seat);
                E.SetUTF8MapName(PrivateRules.Map);
                if(host) {
                    int seed=E.StartMultiplayerGame(false);
                    ally.W.Write(seed);ally.W.Flush();bot.W.Write(seed);bot.W.Flush();
                    if(bot.R.ReadInt32()!=PrivateRules.Version)throw new IOException("Helper setup failed.");
                    PrivateRules.Start(seed);
                    if(ally.R.ReadInt32()!=PrivateRules.Version)throw new IOException("Ally setup failed.");
                } else {PrivateRules.Start(ally.R.ReadInt32());ally.W.Write(PrivateRules.Version);ally.W.Flush();}
                var board=new Battlefield();var timer=new PeaceClock(true);
                var tiles=new short[14700000];var radar=new byte[4*802*802];var raw=new byte[2000000];
                var orders=new byte[1000000];var selection=new int[20000];int atPeaceEnd=-1;
                fixed(short* t=tiles) fixed(byte* r=radar,d=raw,c=orders) fixed(int* sel=selection)
                for(int i=1;i<=frames;i++) {
                    byte flags=host ? (byte)((i>=1001 && i<=1020?1:0)|(i==1||i%600==0||i==frames?4:0)) : ally.ReadFlags();
                    int n=E.DLL_RunTick(t,r,false,-1,-1,false,false,false,d,(flags&1)!=0,false,false,false,false,false,false,false,
                        0,0,32,32,128,128,1,1,false,false,400,400,c,sel,false,-1,-1,0,32,0,32);
                    var hud=(E.PlayStateReturnData*)d;int clock=hud->game_time;
                    if(host)Link.HostFrame(bot,ally,clock,board,orders,flags);
                    else ally.ClientFrame(3,clock,board,orders,flags);
                    timer.Read(tiles,n);
                    if(timer.Ended && atPeaceEnd<0)atPeaceEnd=clock;
                    if(i%100==0 && i<=1600) {
                        var bs=board.Buildings();
                        if(!bs.Any(b=>b.Owner==seat && b.Type==19)){
                            var home=bs.First(b=>b.Owner==seat && b.Type>=40&&b.Type<=44);
                            new PlayerOrders(seat).Build(BuildOption.Find("granary"),home.X-12+(i/100)%6,home.Y-10+(i/600)*5);
                        }
                    }
                    if(i==frames) {
                        var bs=board.Buildings();var score=GameWorld.ReadScore();
                        var gs=bs.Where(b=>b.Type==19).Select(b=>b.Owner).Distinct().OrderBy(id=>id).ToArray();
                        int army=board.Army().Count(u=>u.Owner==2 && Marshal.Fighter(u.Type));
                        if(gs.Length!=3 || atPeaceEnd<0 || army==0 || score.troops_produced[2]==0)
                            throw new InvalidDataException("Missing three settlements, peace transition or Marshal recruits.");
                        Console.WriteLine("seat="+seat+" frames="+frames+" clock="+clock+" hash="+Link.Fingerprint(board).ToString("X8")+
                            " granaries="+String.Join(",",gs)+" peaceEnd="+atPeaceEnd+" marshalRecruits="+score.troops_produced[2]+
                            " marshalArmy="+army+" marshalIncome="+score.gold_acquired[2]+" marshalFood="+score.food_produced[2]);
                    }
                }
                return 0;
            } finally {
                if(server!=null)server.Stop();if(bot!=null)bot.Dispose();if(ally!=null)ally.Dispose();
                if(peer!=null){if(!peer.WaitForExit(1500))peer.Kill();peer.Dispose();}
            }
        }
    }
}
