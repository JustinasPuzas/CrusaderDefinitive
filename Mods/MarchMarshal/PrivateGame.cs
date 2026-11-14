using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using CrusaderDE;
using HarmonyLib;
using UnityEngine;
using E=EngineInterface;

namespace MarchMarshal
{
    internal static class PrivateGame
    {
        internal static volatile bool Active;
        internal static int Seat;
        internal static bool Pause, Skip;
        private static byte flags;
        private static Link friend, helper;
        private static Process process;
        private static Battlefield board;
        private static int frames;
        private static string error;

        internal static void Start(bool host,Link remote)
        {
            try {
                friend=remote; Crusader.Game.GameBuild.EnsureSupported(); Seat=host?1:3;
                string data=Application.dataPath;
                var ui=MainViewModel.Instance;
                ui.InitNewScene(Enums.SceneIDS.MainGame);ui.Show_BlackOut=true;
                Director.instance.SetEngineFrameRate(40);
                PrivateRules.Prepare(data,ConfigSettings.GetSavesPath(),Seat);
                var members=new List<Platform_Multiplayer.MPGameMember>();
                for(int s=1;s<=3;s++)members.Add(new Platform_Multiplayer.MPGameMember {playerID=s,colourID=s,
                    playerName=PrivateRules.Names[s],isSelf=s==Seat,isHost=s==1,lordType=-1});
                Platform_Multiplayer.Instance.gameMembers=members;
                var map=E.loadMultiplayerMap(PrivateRules.PathToMap(data));PrivateRules.Check(map,Seat);E.SetUTF8MapName(PrivateRules.Map);
                if(host) {
                    int seed=E.StartMultiplayerGame(false);friend.W.Write(seed);friend.W.Flush();
                    helper=StartHelper(data,seed);PrivateRules.Start(seed);
                    if(friend.R.ReadInt32()!=PrivateRules.Version)throw new IOException("Ally could not load the map.");
                } else {
                    PrivateRules.Start(friend.R.ReadInt32());friend.W.Write(PrivateRules.Version);friend.W.Flush();
                }
                AchievementsCommon.Instance.ResetOnMissionStart();EditorDirector.instance.postLoading(map,false);
                EditorDirector.instance.SetLocalPlayer(Seat);SpriteMapping.BuildMultiPlayerColourMapping();ui.InitObjectiveGoodsPanel();
                board=new Battlefield();flags=0;frames=0;Active=true;
                Director.instance.startSimThread();Director.instance.DelayCentreKeep();ui.Show_BlackOut=false;
                MarshalPlugin.Log.LogInfo("March Marshal private match started on seat "+Seat);
            } catch(Exception e){Fail(e);}
        }

        private static Link StartHelper(string data,int seed)
        {
            string exe=Path.Combine(Path.GetDirectoryName(typeof(PrivateGame).Assembly.Location),"MarchMarshalPeer.exe");
            var listener=new TcpListener(IPAddress.Loopback,0);listener.Start(1);
            byte[] key=Guid.NewGuid().ToByteArray(); Link link=null;
            try {
                int port=((IPEndPoint)listener.LocalEndpoint).Port;
                process=Process.Start(new ProcessStartInfo {FileName=exe,WorkingDirectory=Path.GetDirectoryName(exe),
                    UseShellExecute=false,CreateNoWindow=true,Arguments="\""+data+"\" "+port+" "+Convert.ToBase64String(key)});
                var req=listener.BeginAcceptTcpClient(null,null);
                using(var wait=req.AsyncWaitHandle) if(!wait.WaitOne(10000))throw new IOException("The Marshal helper did not connect.");
                link=new Link(listener.EndAcceptTcpClient(req));
                if(!link.Bytes(16).SequenceEqual(key))throw new IOException("Unexpected helper.");
                link.W.Write(seed);link.W.Flush();
                if(link.R.ReadInt32()!=PrivateRules.Version)throw new IOException("The Marshal helper could not load the map.");
                return link;
            } catch{if(link!=null)link.Dispose();throw;} finally{listener.Stop();}
        }

        internal static bool SyncPause(bool local){Pause=Active && Seat==3?(flags&1)!=0:local;return Pause;}
        internal static bool SyncSkip(bool local){Skip=Active && Seat==3?(flags&2)!=0:local;return Skip;}
        internal static void Begin(){if(Active && Seat==3)try{flags=friend.ReadFlags();}catch(Exception e){Fail(e);}}
        internal static void Finish(MemoryBuffers.MemBuffer buf)
        {
            if(!Active || !buf.beingFilled || buf.gameState==null)return;
            try {
                frames++;
                if(Seat==1) {
                    flags=(byte)((Pause?1:0)|(Skip?2:0)|(frames==1 || frames%600==0?4:0));
                    Link.HostFrame(helper,friend,buf.gameState.game_time,board,buf.MPChores,flags);
                } else friend.ClientFrame(3,buf.gameState.game_time,board,buf.MPChores,flags);
                if((flags&4)!=0 && (frames<1500 || frames%6000==0))
                    MarshalPlugin.Log.LogInfo("Marshal verified frame "+frames+" seat "+Seat+" clock "+buf.gameState.game_time+" hash "+Link.Fingerprint(board).ToString("X8"));
            } catch(Exception e){if(Active)Fail(e);}
        }
        private static void Fail(Exception e){MarshalPlugin.Log.LogError(e);Stop();Interlocked.Exchange(ref error,e.Message);}
        internal static string TakeError(){
            var e=Interlocked.Exchange(ref error,null);
            if(e!=null){MainViewModel.Instance.Show_BlackOut=false;MainViewModel.Instance.InitNewScene(Enums.SceneIDS.FrontEnd);}
            return e;
        }
        internal static void Stop() {
            Active=false;Seat=0;
            var guest=Interlocked.Exchange(ref friend,null);if(guest!=null)guest.Dispose();
            var bot=Interlocked.Exchange(ref helper,null);if(bot!=null)bot.Dispose();
            var worker=Interlocked.Exchange(ref process,null);
            if(worker!=null){try{if(!worker.HasExited && !worker.WaitForExit(500))worker.Kill();}catch(InvalidOperationException){}finally{worker.Dispose();}}
        }
    }

    [HarmonyPatch(typeof(MemoryBuffers),"getFreeBuffer")]
    internal static class PrivateBegin
    {
        private static void Postfix(bool writing,MemoryBuffers.MemBuffer __result){
            if(!writing || __result==null) return;
            if(!CaptainDuelPlugin.CaptainInstalled && SteamCaptain.Configured) SteamCaptain.BeginFrame();
            PrivateGame.Begin();
        }
    }
    [HarmonyPatch(typeof(E),"run")]
    internal static class PrivateTick
    {
        // Capture the actual pause/skip operands at the native call. UI state can
        // change between this call and the subsequent buffer publication.
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
            var ops=instructions.ToList();var paused=AccessTools.PropertyGetter(typeof(Director),"Paused");
            int call=ops.FindIndex(op=>op.Calls(AccessTools.Method(typeof(E),"DLL_RunTick")));
            int skip=call<0?-1:ops.FindLastIndex(call,op=>op.opcode==OpCodes.Ldarg_0);
            if(skip<0 || ops.Count(op=>op.Calls(paused))!=1)throw new InvalidDataException("Unsupported engine tick layout.");
            for(int i=0;i<ops.Count;i++) {
                yield return ops[i];
                if(i==skip)yield return new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(PrivateGame),"SyncSkip"));
                if(ops[i].Calls(paused))yield return new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(PrivateGame),"SyncPause"));
            }
        }
    }
    [HarmonyPatch(typeof(FatControler),"OnApplicationQuit")]
    internal static class PrivateExit{private static void Prefix(){PrivateGame.Stop();}}
}
