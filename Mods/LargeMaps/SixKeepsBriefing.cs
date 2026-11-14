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
            if (!fromBriefing || header != null) return;
            string title = __instance.cachedMissionName;
            if (String.Equals(title, Title, StringComparison.OrdinalIgnoreCase)) __result = Text;
            if (String.Equals(title, "Reedwater Fords 1600", StringComparison.OrdinalIgnoreCase))
                __result = "Defeat the four enemy lords. Use the shallows to bring both armies across the river.\n\n" +
                    "At dawn the ferryman left his pole on your doorstep. Four banners fly over his landing, " +
                    "and each lord wants the whole toll. His daughter has marked the old cattle fords for you.";
            if (String.Equals(title, "Caravan Wells 1600", StringComparison.OrdinalIgnoreCase))
                __result = "Defeat the four enemy lords. The northern well has iron, and the southern well has quarry stone.\n\n" +
                    "The last caravan came in after dark. The camels carried empty water jars and enough iron to shoe " +
                    "every horse in your keep. Their driver will show you the well if you can keep the road open.";
            if (String.Equals(title, "Thornwatch Marches 1600", StringComparison.OrdinalIgnoreCase))
                __result = "Hold the marsh crossings and bring your ally down from the hill. Defeat the four enemy lords.\n\n" +
                    "The hill watch used to light one fire for a traveller and two for a caravan. " +
                    "Last night it burned four. At first light your ferryman came up from the reeds carrying four broken arrows.";
            if (String.Equals(title, "Twinwall March 1600", StringComparison.OrdinalIgnoreCase))
                __result = "Defeat all four enemy lords. The Sapper and the March Marshal share the eastern castle.\n\n" +
                    "The Sapper dug the foundations and the Marshal brought the stone. Each kept a gate key. " +
                    "The Iron Warden and the Kestrel heard the terms and went home to bar their own gates.";
        }
    }
}
