using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Crusader.Game;
using E=EngineInterface;

namespace MarchMarshal
{
    internal static class MarshalPeer
    {
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        private static extern bool SetDllDirectory(string path);
        public static int Main(string[] args) {
            try {
                AppDomain.CurrentDomain.AssemblyResolve += (s,e)=>{
                    string path=Path.Combine(args[0],"Managed",new AssemblyName(e.Name).Name+".dll");
                    return File.Exists(path)?Assembly.LoadFrom(path):null;
                };
                if(!SetDllDirectory(Path.Combine(args[0],"Plugins","x86_64")))throw new IOException("Cannot locate game engine.");
                if(args.Length==4) {
                    if(args[3]!="steam" && args[3]!="duel")throw new InvalidDataException("Unknown skirmish mode.");
                    return RunPicker(args);
                }
                using(var host=Link.Connect("127.0.0.1",int.Parse(args[1]))) {
                    host.W.Write(Convert.FromBase64String(args[2]));host.W.Flush();
                    Play(args[0],host);
                }
                return 0;
            } catch(EndOfStreamException){return 0;} catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int RunPicker(string[] args) {
            using(var socket=new System.Net.Sockets.TcpClient("127.0.0.1",int.Parse(args[1])))
            using(var wire=new DuelWire(socket)) {
                wire.Output.Write(args[2]); wire.Output.Flush();
                PeerMatch.Run(args[0],wire,args[3]=="steam");
            }
            return 0;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static unsafe void Play(string data,Link host) {
            string work=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"march-peer-"+Guid.NewGuid().ToString("N"))).FullName;
            try {
                int seed=host.R.ReadInt32();
                PrivateRules.Prepare(data,work,2);
                PrivateRules.Check(GameWorld.LoadSkirmishMap(PrivateRules.PathToMap(data)),2);
                E.SetUTF8MapName(PrivateRules.Map);PrivateRules.Start(seed);
                host.W.Write(PrivateRules.Version);host.W.Flush();
                var bot=new Marshal(2);var board=new Battlefield();var timer=new PeaceClock(true);
                var tiles=new short[14700000];var radar=new byte[4*802*802];var raw=new byte[2000000];var orders=new byte[1000000];
                var select=new int[20000];var stocks=new int[25];var teams=new short[9];
                fixed(short* t=tiles) fixed(byte* r=radar,d=raw,c=orders) fixed(int* selected=select)
                for(;;) {
                    byte flags=host.ReadFlags();
                    int x=bot.MouseX,y=bot.MouseY;
                    int n=E.DLL_RunTick(t,r,false,x,y,false,false,false,d,(flags&1)!=0,false,false,false,false,false,false,false,
                        0,0,32,32,128,128,1,1,false,false,400,400,c,selected,(flags&2)!=0,24000,-32767,
                        Math.Max(0,x-10),Math.Max(32,x+10),Math.Max(0,y-10),Math.Max(32,y+10));
                    var h=(E.PlayStateReturnData*)d;
                    host.ClientFrame(2,h->game_time,board,orders,flags);
                    timer.Read(tiles,n);
                    if((flags&1)!=0)continue;
                    for(int i=0;i<25;i++) stocks[i]=h->resources[i];
                    for(int i=1;i<=8;i++) teams[i]=h->teams[i-1];
                    bot.Step(h->game_time,h->gold,h->total_food,h->population,h->housing_cap,h->peasants_available_for_troops,
                        h->popularity,h->tax_rate,stocks,teams,timer.Active,board);
                }
            } finally {Directory.Delete(work,true);}
        }
    }
}
