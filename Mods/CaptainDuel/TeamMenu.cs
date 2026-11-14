using HarmonyLib;
using CrusaderDE;
using UnityEngine;

// Attach after the publisher's startup scenes have created the persistent frontend.
[HarmonyPatch(typeof(FatControler),"Start")]
internal static class InstallTeamMenu
{
    private static void Postfix(FatControler __instance)
    {
        if(__instance==FatControler.instance && __instance.GetComponent<TeamMenu>()==null)
            __instance.gameObject.AddComponent<TeamMenu>();
    }
}

public sealed class TeamMenu : MonoBehaviour
{
    private void Update() { SteamCaptain.Update(); }
}
