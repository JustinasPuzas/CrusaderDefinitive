using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using CrusaderDE;
using E=EngineInterface;

internal static class TeamGame
{
    internal static volatile int Seat;
    internal static volatile bool Active;
    internal static volatile string Error="";
    internal static DuelWire Remote;
    private static DuelWire captain;
    private static Process worker;
    private static Battlefield board;
    private static byte flags;
    private static int ticks;
    private static bool loaded;

    internal static void Start(bool host,DuelWire friend)
    {
        Remote=friend;
        Seat=host?1:3;
        Error="";
        try {
            var ui=MainViewModel.Instance;
            ui.InitNewScene(Enums.SceneIDS.MainGame);
            ui.Show_BlackOut=true;
            loaded=true;
            var data=CaptainDuelPlugin.Data;
            var map=TeamMatch.MapPath(data);
            Director.instance.SetEngineFrameRate(TeamMatch.Speed);
            E.sendPath(Application.streamingAssetsPath,ConfigSettings.GetMpAutoSavePath(),ConfigSettings.GetSavesPath());
            TeamMatch.Prepare(Seat);
            var roster=new List<Platform_Multiplayer.MPGameMember>();
            for(int i=1;i<=3;i++) roster.Add(new Platform_Multiplayer.MPGameMember {
                playerID=i,colourID=i,playerName=TeamMatch.Names[i],isSelf=i==Seat,isHost=i==1,lordType=-1
            });
            Platform_Multiplayer.Instance.gameMembers=roster;
            var result=E.loadMultiplayerMap(map);
            TeamMatch.CheckMap(result,Seat);
            E.SetUTF8MapName(TeamMatch.MapTitle);
            if(host) {
                int seed=E.StartMultiplayerGame(false);
                friend.Output.Write(seed); friend.Output.Flush();
                captain=StartCaptain(data,seed);
                TeamMatch.Start(seed);
                if(friend.Input.ReadInt32()!=TeamMatch.Protocol) throw new IOException("Ally failed to load Border Patrol.");
            } else {
                TeamMatch.Start(friend.Input.ReadInt32());
                friend.Output.Write(TeamMatch.Protocol); friend.Output.Flush();
            }
            AchievementsCommon.Instance.ResetOnMissionStart();
            EditorDirector.instance.postLoading(result,false);
            EditorDirector.instance.SetLocalPlayer(Seat);
            SpriteMapping.BuildMultiPlayerColourMapping();
            ui.InitObjectiveGoodsPanel();
            board=new Battlefield();
            ticks=0;
            Active=true;
            Director.instance.startSimThread();
            Director.instance.DelayCentreKeep();
            ui.Show_BlackOut=false;
            CaptainDuelPlugin.DuelLog.LogInfo("Private team match started on human seat "+Seat+".");
        } catch(Exception ex){Fail(ex);}
    }

    private static DuelWire StartCaptain(string data,int seed)
    {
        var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start(1);
        DuelWire wire=null;
        try {
            var key=Guid.NewGuid().ToString("N");
            int port=((IPEndPoint)listener.LocalEndpoint).Port;
            worker=Process.Start(new ProcessStartInfo {
                FileName=CaptainDuelPlugin.PeerPath,Arguments="\""+data+"\" "+port+" "+key+" team",
                WorkingDirectory=Path.GetDirectoryName(CaptainDuelPlugin.PeerPath),UseShellExecute=false,CreateNoWindow=true
            });
            var pending=listener.BeginAcceptTcpClient(null,null);
            using(var wait=pending.AsyncWaitHandle) {
                if(!wait.WaitOne(8000))throw new IOException("Captain did not connect.");
            }
            wire=new DuelWire(listener.EndAcceptTcpClient(pending));
            wire.Timeout(15000);
            if(wire.Input.ReadString()!=key)throw new IOException("Unexpected local helper.");
            wire.Output.Write(seed); wire.Output.Flush();
            if(wire.Input.ReadInt32()!=TeamMatch.Protocol) throw new IOException("Captain failed to load.");
            return wire;
        } catch {if(wire!=null)wire.Dispose(); throw;}
        finally {listener.Stop();}
    }
    internal static bool Pause(bool original)
    {
        if(Active && Seat==3)return (flags&1)!=0;
        return original;
    }
    internal static bool FrameSkip(bool original)
    {
        return SteamCaptain.FrameSkip(Active && Seat==3 ? (flags&2)!=0 : original);
    }
    internal static void ReceiveFrame()
    {
        if(!Active || Seat!=3)return;
        flags=Remote.Input.ReadByte();
        if(flags>7)throw new IOException("The host ended the private match.");
    }
    internal static void FinishFrame(MemoryBuffers.MemBuffer buf)
    {
        ticks++;
        if(Seat==1) {
            flags=(byte)((DuelTick.NativePause?1:0)|(CaptainDuelPlugin.Skip?2:0)|
                         (ticks==200 || ticks%600==0 ? TeamFrames.Audit : 0));
        }
        var report=TeamFrames.Make(buf.gameState.game_time,flags,buf.MPChores,board);
        if(Seat==1) TeamFrames.Host(captain,Remote,report,flags);
        else TeamFrames.Client(3,Remote,report,flags);
        if((flags&TeamFrames.Audit)!=0 && (ticks<=1200 || ticks%6000==0))
            CaptainDuelPlugin.DuelLog.LogInfo("Private match verified frame "+ticks+", seat "+Seat+", clock "+report.Clock+
                ", battlefield "+report.Hash.ToString("X8")+".");
    }
    internal static void Fail(Exception ex)
    {
        if(Seat==0)return;
        string reason=ex is IOException && !(ex is InvalidDataException)
            ? "The private connection closed. Host a new match to play again." : ex.Message;
        CaptainDuelPlugin.DuelLog.LogError(ex);
        // Publish the error after the simulation thread has released the sockets.
        Stop();
        loaded=true;
        Error=reason;
    }
    internal static void ReturnAfterFailure()
    {
        if(!loaded || Error.Length==0)return;
        loaded=false;
        MainViewModel.Instance.Show_BlackOut=false;
        MainViewModel.Instance.InitNewScene(Enums.SceneIDS.FrontEnd);
    }
    internal static void Stop()
    {
        Active=false;
        Seat=0;
        var friend=Remote; Remote=null;
        var bot=captain; captain=null;
        if(friend!=null)friend.Dispose();
        if(bot!=null)bot.Dispose();
        var process=worker; worker=null;
        if(process!=null) {
            try{if(!process.HasExited && !process.WaitForExit(300))process.Kill();}
            catch(InvalidOperationException){}
            finally{process.Dispose();}
        }
        if(Error.Length==0)loaded=false;
    }
}

[HarmonyPatch(typeof(MemoryBuffers),"getFreeBuffer")]
internal static class TeamBeginFrame
{
    private static void Postfix(bool writing,MemoryBuffers.MemBuffer __result)
    {
        if(writing && __result!=null && SteamCaptain.Configured) SteamCaptain.BeginFrame();
        if(!writing || __result==null || !TeamGame.Active || TeamGame.Seat!=3)return;
        try { TeamGame.ReceiveFrame(); } catch(Exception ex) {TeamGame.Fail(ex);}
    }
}
