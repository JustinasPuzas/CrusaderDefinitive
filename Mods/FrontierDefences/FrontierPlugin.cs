using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using CrusaderDE;
using HarmonyLib;
using UnityEngine;
using E=EngineInterface;

[BepInPlugin("local.crusader.frontierdefences","Frontier Lords shared defences","1.0.0")]
[BepInDependency("local.captain.duel",BepInDependency.DependencyFlags.SoftDependency)]
public sealed class FrontierDefences : BaseUnityPlugin
{
    private static readonly HashSet<string> Lords=new HashSet<string>(StringComparer.OrdinalIgnoreCase){
        "The Salt Widow","The Copper Rider","The Bellfounder","The Orchard Keeper"};
    private static readonly FieldInfo Header=AccessTools.Field(typeof(FRONT_Multiplayer),"selectedMPHeader"),
        Settings=AccessTools.Field(typeof(FRONT_Multiplayer),"MPsetupData");
    private static readonly MethodInfo Clone=AccessTools.Method(typeof(object),"MemberwiseClone");
    private static ManualLogSource log;
    private const string NativeHash="fbcb93195fc7efca9bdac5204852efdd76f9818f59a6711750d77c9cef2831e2";
    private static string program,data;

    private static Dictionary<int,short[]> localPlans;
    private void Awake()
    {
        log=Logger;program=Path.Combine(Path.GetDirectoryName(typeof(FrontierDefences).Assembly.Location),"CastleSurvey.exe");
        data=Application.dataPath;
        using(var source=File.OpenRead(Path.Combine(data,"Plugins/x86_64/CrusaderDE.dll")))
        using(var sha=System.Security.Cryptography.SHA256.Create()){
            if(!String.Equals(BitConverter.ToString(sha.ComputeHash(source)).Replace("-",""),NativeHash,StringComparison.OrdinalIgnoreCase)){
                log.LogWarning("Frontier shared defences require the supported Crusader DE 2.8.2 engine.");return;
            }
        }
        var harmony=new Harmony("local.crusader.frontierdefences");
        harmony.PatchAll(typeof(FrontierDefences).Assembly);
        // The optional Captain normally takes over one custom AI. Leave native
        // Frontier pairs to their own economies; F7 manual choices still apply.
        var captain=BepInEx.Bootstrap.Chainloader.PluginInfos;
        if(captain.ContainsKey("local.captain.duel")){
            var picker=captain["local.captain.duel"].Instance.GetType().Assembly.GetType("TeamLeaderPicker");
            var method=picker==null?null:AccessTools.Method(picker,"AutoLeader");
            if(method!=null)harmony.Patch(method,postfix:new HarmonyMethod(typeof(FrontierDefences),"KeepNativePair"));
        }
    }
    private static bool Known(Platform_Multiplayer.MPLobby l,Platform_Multiplayer.MPLobbyMember m,FRONT_Multiplayer p)
    {
        int id=l.getThisPlayerFromSteamID(m.id.m_SteamID);
        if(id<1||id>8||!m.SkirmishMember||m.SkirmishHumanMember)return false;
        if(!ReferenceEquals(p,null) && p.AIVs!=null && p.AIVs.Length>=id && p.AIVs[id-1]!=null)
            return !p.AIVs[id-1].builtInLord && Lords.Contains(p.AIVs[id-1].lordName);
        return Lords.Contains(m.customLordName)||Lords.Contains(Crusader.Online.SteamLobby.Member.EncodedLord(l,m,id));
    }
    private static void KeepNativePair(Platform_Multiplayer.MPLobby lobby,FRONT_Multiplayer panel,
        ref Platform_Multiplayer.MPLobbyMember __result)
    {
        if(__result==null||!Known(lobby,__result,panel))return;
        int team=lobby.getTeam(__result);
        if(team>0 && lobby.members.Count(m=>lobby.getTeam(m)==team && Known(lobby,m,panel))>=2)__result=null;
    }
    private static Dictionary<int,short[]> Plan(FRONT_Multiplayer panel)
    {
        var empty=new Dictionary<int,short[]>();
        if(ReferenceEquals(panel,null)||panel.currentLobby==null||panel.currentLobby.coopTrailGame||panel.trailMakerMode)return empty;
        var map=(FileHeader)Header.GetValue(panel);
        if(map==null||!File.Exists(map.filePath))return empty;
        var settings=(E.MultiplayerSetupData)Settings.GetValue(panel);
        var lobby=panel.currentLobby;var request=new MatchPlan{Map=Path.GetFullPath(map.filePath)};
        var rotations=(int[])settings.preferredAIVs.Clone();
        foreach(var member in lobby.members) {
            int id=lobby.getThisPlayerFromSteamID(member.id.m_SteamID);
            if(id<1||id>8||request.Seats.Any(x=>x.Id==id))return empty;
            bool cpu=member.SkirmishMember&&!member.SkirmishHumanMember;
            var s=new DefenceSeat{Id=id,Team=lobby.getTeam(member),Lord=cpu?member.GetLordType():-1,Subtype=cpu?member.GetLordSubType():0};
            request.Seats.Add(s);
            if(!cpu)continue;
            var info=panel.AIVs[id-1];
            if(info==null)continue;
            rotations[id-1]=-1-info.rotation;
            if(info.lordConfig!=null&&!info.builtInLord)s.Config=E.Serialize(info.lordConfig.lordData);
            if(!info.builtIn && info.aivs!=null && info.aivs.Count>0){
                s.Layout=info.aivs[0].data;
                // Both partners must use the verified wing whichever variant skirmish chooses.
                s.Frontier=s.Config.Length>0 && Lords.Contains(info.lordName);
            }
        }
        if(!request.Seats.Where(s=>s.Frontier&&s.Team>0).GroupBy(s=>s.Team).Any(g=>g.Count()>=2))return empty;
        // Trials and the match must assign each participant the same explicit map start.
        var assigned=request.Seats.Select(s=>settings.start_keep_location_order[s.Id-1]).ToList();
        if(assigned.Any(i=>i<0||i>=8)||assigned.Distinct().Count()!=assigned.Count)return empty;
        var setup=(E.MultiplayerSetupData)Clone.Invoke(settings,null);
        setup.preferredAIVs=rotations;request.Setup=E.Serialize(E.setMPSetup(setup));
        var work=Path.Combine(Path.GetTempPath(),"frontier-castle-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try {
            request.Write(Path.Combine(work,"request"));
            foreach(string phase in new[]{"survey","verify"}){
                using(var proc=Process.Start(new ProcessStartInfo(program,"\""+data+"\" "+phase){
                    WorkingDirectory=work,UseShellExecute=false,CreateNoWindow=true})){
                    if(!proc.WaitForExit(20000)){proc.Kill();proc.WaitForExit();throw new IOException("Castle survey timed out.");}
                    if(proc.ExitCode!=0)throw new IOException("Castle "+phase+" could not validate this setup.");
                }
                if(phase=="survey" && new FileInfo(Path.Combine(work,"wings")).Length==0)return empty;
            }
            var result=MatchPlan.Results(Path.Combine(work,"accepted"));
            if(result.Count>0)log.LogInfo(map.display_filename+" shared defences, seats "+string.Join(", ",result.Keys));
            return result;
        } finally {Directory.Delete(work,true);}
    }
    private static Dictionary<int,short[]> Prepare(FRONT_Multiplayer panel)
    {
        try{return Plan(panel);}
        catch(Exception e){log.LogWarning("Keeping original castle plans. "+e.Message);return new Dictionary<int,short[]>();}
    }
    // Both standard Steam Play and Co-op Start reach this method. Publish
    // before the game computes its GO checksum and transmits the host's seed.
    [HarmonyPatch(typeof(Platform_Multiplayer),"HostStartGame")]
    private static class Publish
    {
        [HarmonyPriority(Priority.Last)]
        static void Prefix(Platform_Multiplayer __instance)
        {
            var lobby=__instance.GetActiveLobby();
            if(lobby==null||!lobby.isHost||lobby.coopTrailGame)return;
            var panel=MainViewModel.Instance.FRONTMultiplayer;
            if(ReferenceEquals(panel,null)||panel.currentLobby!=lobby || panel.AIVs==null)return;
            WriteLobbyPlans(lobby,panel,Prepare(panel));
            __instance.SendCustomInfoToAll(false);
        }
        internal static void WriteLobbyPlans(Platform_Multiplayer.MPLobby lobby,FRONT_Multiplayer panel,Dictionary<int,short[]> plans)
        {
            // Stage both variants before publishing either. The game sends the
            // complete AIV packet and verifies its checksum on the joining PC.
            var updates=new List<KeyValuePair<FieldInfo,string>>();
            foreach(var s in lobby.members.Where(m=>Known(lobby,m,panel))){
                int id=lobby.getThisPlayerFromSteamID(s.id.m_SteamID);
                if(id<2)continue;
                var original=panel.AIVs[id-1];
                var info=original;
                short[] wing;
                if(plans.TryGetValue(id,out wing)){
                    info=(FRONT_Multiplayer.MPAIVInfo)Clone.Invoke(original,null);
                    var aiv=(CustomisationFileManager.CustomAIV)Clone.Invoke(info.aivs[0],null);
                    aiv.data=wing;
                    info.aivs=new List<CustomisationFileManager.CustomAIV>{aiv};
                }
                var field=AccessTools.Field(typeof(Platform_Multiplayer.MPLobby),"AIVDataPlayer"+id);
                updates.Add(new KeyValuePair<FieldInfo,string>(field,info.encode()));
            }
            if(updates.Count==0)return;
            foreach(var u in updates)u.Key.SetValue(lobby,u.Value);
        }
    }
    [HarmonyPatch(typeof(FRONT_Multiplayer),"StartSkirmishGame")]
    private static class Skirmish
    {
        static void Prefix(FRONT_Multiplayer __instance){localPlans=FRONT_Multiplayer.skirmishGame&&!FRONT_Multiplayer.coopGame?Prepare(__instance):null;}
        static Exception Finalizer(Exception __exception){localPlans=null;return __exception;}
    }
    [HarmonyPatch(typeof(E),"ImportAIV")]
    private static class LocalCastle
    {
        [HarmonyPriority(Priority.First)]
        static void Prefix(int AILord,int ID,int custom,ref short[] data)
        {
            short[] wing;
            if(custom==1 && localPlans!=null && localPlans.TryGetValue(AILord+1,out wing))data=wing;
        }
    }
}
