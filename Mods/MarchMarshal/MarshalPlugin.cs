using System;
using System.Linq;
using BepInEx;
using HarmonyLib;
using Crusader.Game;
using UnityEngine;
using E = EngineInterface;

[assembly: System.Reflection.AssemblyFileVersion("1.2.0.0")]

namespace MarchMarshal
{
    // A volunteer's ordinary player seat runs the controller. This gives it a
    // native sender identity in Steam, in Captain Duel and in private LAN games.
    [BepInPlugin("local.crusader.marchmarshal","March Marshal","1.2.0")]
    [BepInDependency("local.captain.duel", BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class MarshalPlugin : BaseUnityPlugin
    {
        private static volatile bool enabledForSeat;
        private static volatile int localSeat;
        private static volatile bool configuredPeace;
        private static Marshal bot;
        private static int[] cpuSeats=new int[0];
        private static PeaceClock timer;
        private static Battlefield board;
        private static bool eligible;
        private static volatile string status="";
        internal static BepInEx.Logging.ManualLogSource Log;

        private void Awake()
        {
            Log=Logger;
            var patches=new Harmony("local.crusader.marchmarshal");
            foreach(var type in typeof(MarshalPlugin).Assembly.GetTypes())
                if(type.Namespace=="MarchMarshal" && Attribute.IsDefined(type,typeof(HarmonyPatch)))
                    patches.CreateClassProcessor(type).Patch();
            if(!CaptainDuelPlugin.CaptainInstalled)
                CaptainDuelPlugin.Initialize(Logger,System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(MarshalPlugin).Assembly.Location),"MarchMarshalPeer.exe"));
        }

        [HarmonyPatch(typeof(E),"initMultiplayerGame")]
        private static class Setup
        {
            private static void Prefix() {enabledForSeat=false; eligible=false; prepared=false; localSeat=0; configuredPeace=false; bot=null;timer=null;board=null;status="";}
        }

        [HarmonyPatch(typeof(E),"setMultiplayerStartingData")]
        private static class Settings
        {
            private static void Prefix(E.MultiplayerSetupData setupData){configuredPeace=setupData.peacetime>0;}
        }

        [HarmonyPatch(typeof(EditorDirector),"postLoading")]
        private static class Start
        {
            private static void Postfix(E.LoadMapReturnData retData,bool fromSaveGame)
            {
                int seat=retData.playerID;
                // The player registration is zero for humans and positive for a native lord.
                int[] roster={retData.computer_register0,retData.computer_register1,retData.computer_register2,retData.computer_register3,
                    retData.computer_register4,retData.computer_register5,retData.computer_register6,retData.computer_register7};
                if(fromSaveGame || seat<1 || seat>8 || roster[seat-1]!=0 || retData.mapSize<=0 || !prepared) {eligible=false;return;}
                localSeat=seat;
                cpuSeats=Enumerable.Range(1,8).Where(id=>roster[id-1]>0).ToArray();
                timer=new PeaceClock(configuredPeace);
                eligible=true;
            }
        }

        private static bool prepared;
        [HarmonyPatch(typeof(E),"RegisterMPPlayer")]
        private static class Roster
        {
            private static void Prefix(bool localPlayer){if(localPlayer) prepared=true;}
        }

        [HarmonyPatch(typeof(FatControler),"Update")]
        private static class Toggle
        {
            private static void Postfix()
            {
                if(PrivateGame.Active || !eligible || !Input.GetKeyDown(KeyCode.F6)) return;
                enabledForSeat=!enabledForSeat;
                status=enabledForSeat ? "March Marshal controls seat "+localSeat : "";
                Log.LogInfo(enabledForSeat?status:"March Marshal released the seat.");
            }
        }

        [HarmonyPatch(typeof(EditorDirector),"preDLLCallActions")]
        private static class Cursor
        {
            private static bool Prefix(ref int mouseOverX,ref int mouseOverY)
            {
                if(!enabledForSeat || bot==null) return true;
                mouseOverX=bot.MouseX;mouseOverY=bot.MouseY;
                return false;
            }
        }

        [HarmonyPatch(typeof(MemoryBuffers),"returnBuffer")]
        private static class Frame
        {
            private static void Prefix(MemoryBuffers.MemBuffer buf)
            {
                PrivateGame.Finish(buf);
                if(PrivateGame.Active || !eligible || !buf.beingFilled || buf.gameState==null || timer==null) return;
                try {
                    timer.Read(buf.memory,buf.numTiles);
                    if(!enabledForSeat){bot=null;return;}
                    if(board==null) board=new Battlefield();
                    if(bot==null) bot=new Marshal(localSeat,cpuSeats);
                    E.PlayState h=buf.gameState;
                    bot.Step(h.game_time,h.gold,h.total_food,h.population,h.housing_cap,h.peasants_available_for_troops,
                        h.popularity,h.tax_rate,h.resources,h.teams,timer.Active,board);
                    status="March Marshal · seat "+localSeat+" · "+(timer.Active?"peacetime":bot.Doctrine)+" · F6 to release";
                } catch(Exception e){enabledForSeat=false;eligible=false;status="";Log.LogError(e);}
            }
        }

        [HarmonyPatch(typeof(CrusaderDE.MainViewModel),"InitNewScene")]
        private static class Scene
        {
            private static void Prefix(Enums.SceneIDS __0) {
                if(__0==Enums.SceneIDS.FrontEnd) {PrivateGame.Stop();enabledForSeat=false;eligible=false;prepared=false;status="";}
            }
        }

        [HarmonyPatch(typeof(FatControler),"Start")]
        private static class Attach
        {
            private static void Postfix(FatControler __instance){if(__instance!=FatControler.instance || __instance.GetComponent<Indicator>()!=null)return; __instance.gameObject.AddComponent<Indicator>(); __instance.gameObject.AddComponent<PrivateMenu>();}
        }
        public sealed class Indicator : MonoBehaviour
        {
            private void OnGUI(){if(eligible && !String.IsNullOrEmpty(status)) GUI.Box(new Rect(12,46,365,26),status);}
        }
    }
}
