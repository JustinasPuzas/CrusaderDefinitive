using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Emit;
using System.Security.Cryptography;
using BepInEx;
using CrusaderDE;
using HarmonyLib;
using Noesis;

namespace Crusader.BuildingOwnerPortrait
{
    [BepInPlugin(PluginId, "Building Owner Portrait", "0.1.0")]
    public sealed class Plugin : BaseUnityPlugin
    {
        private const string PluginId = "local.crusader.building-owner-portrait";
        internal const string AssemblySha256 =
            "bc8b6a395f01d48557db413600c8dd8d1fdfd3abdf97bfbbb68a3c56b04fd789";
        private Harmony harmony;

        private void Awake()
        {
            try {
                string path = typeof(OnScreenText).Assembly.Location;
                using (var stream = File.OpenRead(path))
                using (var sha = SHA256.Create()) {
                    string actual = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
                    if (!String.Equals(actual, AssemblySha256, StringComparison.OrdinalIgnoreCase)) {
                        Logger.LogWarning("Building Owner Portrait requires the verified DE 2.8.2 managed assembly.");
                        return;
                    }
                }
                harmony = new Harmony(PluginId);
                harmony.Patch(AccessTools.Method(typeof(OnScreenText), "updateOST"), transpiler:
                    new HarmonyMethod(typeof(OwnerFace), "ReplaceBuildingFace"));
            }
            catch (Exception error) {
                Logger.LogWarning("Building Owner Portrait could not attach to the stock ownership panel: " + error);
            }
        }

        private void OnDestroy()
        {
            if (harmony != null) harmony.UnpatchSelf();
        }
    }

    internal static class OwnerFace
    {
        // Scope the substitution to the ownership event's AI branch. The
        // message/avatar branch uses the same image property and stays native.
        internal static IEnumerable<CodeInstruction> ReplaceBuildingFace(IEnumerable<CodeInstruction> original)
        {
            var code = original.ToList();
            var face = AccessTools.Method(typeof(MainViewModel), "getAIFace", new[] {typeof(int), typeof(bool)});
            var setter = AccessTools.PropertySetter(typeof(MainViewModel), "OST_WhoOwns_Face");
            var ai = AccessTools.Field(typeof(OnScreenText), "WhoOwns_Data2");
            var seat = AccessTools.Field(typeof(OnScreenText), "WhoOwns_Data1");
            var building = AccessTools.Field(typeof(OnScreenText), "WhoOwns_Data5");
            var replace = AccessTools.Method(typeof(OwnerFace), "Resolve");

            var matches = Enumerable.Range(2, code.Count - 3).Where(i =>
                code[i - 2].LoadsField(ai) && code[i - 1].opcode == OpCodes.Ldc_I4_1 &&
                code[i].Calls(face) && code[i + 1].Calls(setter)).ToArray();
            if (matches.Length != 1 || seat == null || building == null)
                throw new InvalidDataException("The expected stock building portrait call site was not unique.");

            int index = matches[0];
            var call = code[index];
            if (call.blocks.Count != 0)
                throw new InvalidDataException("Unexpected exception boundary at the building portrait call.");
            var loadSeat = new CodeInstruction(OpCodes.Ldarg_0);
            loadSeat.labels.AddRange(call.labels);
            call.labels.Clear();
            call.opcode = OpCodes.Call;
            call.operand = replace;
            code.InsertRange(index, new[] {loadSeat, new CodeInstruction(OpCodes.Ldfld, seat),
                new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Ldfld, building)});
            return code;
        }

        private static ImageSource Resolve(MainViewModel model, int ai, bool remap, int seat, int building)
        {
            return TryCustomFace(model, ai, seat, building) ?? model.getAIFace(ai, remap);
        }

        private static TextureSource TryCustomFace(MainViewModel model, int ai, int seat, int building)
        {
            if (seat < 1 || seat > 8 || ai < 30 || ai > 37 || building <= 0 ||
                model.HUDBuildingPanel == null || String.IsNullOrEmpty(model.HUDBuildingPanel.GetBuildingName(building)))
                return null;
            var live = GameData.Instance.lastGameState;
            if (live == null || live.computer_register == null || seat >= live.computer_register.Length ||
                live.computer_register[seat] != ai)
                return null;

            var menu = model.HUDIngameMenu;
            if (menu == null) return null;
            int slot = seat - 1;
            var skirmish = menu.restartSkirmishMapInfo;
            if (skirmish != null) {
                var active = skirmish.aivs != null && slot < skirmish.aivs.Length ? skirmish.aivs[slot] : null;
                if (active == null || active.builtInLord || active.lordConfig == null) return null;
                return FromActiveKey(active.lordName, active.image);
            }
            var multi = menu.restartMPInfo;
            if (multi == null || multi.LordNames == null || slot >= multi.LordNames.Length) return null;
            var image = multi.images != null && slot < multi.images.Length ? multi.images[slot] : null;
            return FromActiveKey(multi.LordNames[slot], image);
        }

        private static TextureSource FromActiveKey(string key, TextureSource activeImage)
        {
            if (String.IsNullOrEmpty(key)) return null;
            return activeImage ?? CustomisationFileManager.Instance.GetCustomLordImage(key);
        }
    }
}
