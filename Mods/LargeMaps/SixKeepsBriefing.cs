using System;
using BepInEx;
using HarmonyLib;

[BepInPlugin("local.crusader.sixkeepsbriefing", "Six Keeps Briefing", "1.0.0")]
public sealed class SixKeepsBriefing : BaseUnityPlugin
{
    void Awake()
    {
        new Harmony("local.crusader.sixkeepsbriefing").PatchAll(typeof(SixKeepsBriefing).Assembly);
    }

    [HarmonyPatch(typeof(GameData), "GetMissionBriefing")]
    static class Crossing
    {
        const string Title = "Six Keeps Crossing 1600";
        const string Text =
            "Hold your keep and defeat the enemy lords to reopen the grain road.\n\n" +
            "The first grain wagon of the season came home with four sacks missing. " +
            "The carter laid four toll receipts on your table, each bearing a different seal. " +
            "“I crossed one ford, my lord. How did I cross four borders?”";

        static void Postfix(GameData __instance, FileHeader header, bool fromBriefing, ref string __result)
        {
            // The Objectives screen requests its body without a file header. Its
            // title comes from the active map, even once the lobby has closed.
            if (fromBriefing && header == null &&
                String.Equals(__instance.cachedMissionName, Title, StringComparison.OrdinalIgnoreCase))
                __result = Text;
        }
    }
}
