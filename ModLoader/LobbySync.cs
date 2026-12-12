using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx;
using HarmonyLib;
using Steamworks;
using UnityEngine;
using CrusaderDE;

public enum TrustDecision
{
    Untrusted = 0,
    LegacyOrInvalid = 1,
    Changed = 2,
    Approved = 3
}

public static class LobbySyncGuard
{
    public const int TrustVersion = 2;
    const long MaxTrustFileBytes = 1024 * 1024;
    const int MaxWirePluginLength = 4096;
    static readonly Regex HashRegex = new Regex(@"\A[0-9a-f]{64}\z");
    static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

    public static bool IsValidHash(string value)
    {
        return value != null && value.Length == 64 && HashRegex.IsMatch(value);
    }

    static bool IsValidPluginToken(string value)
    {
        if (IsValidHash(value)) return true;
        if (value != null && value.StartsWith("digest:", StringComparison.Ordinal))
            return IsValidHash(value.Substring(7));
        return false;
    }

    static bool IsReparsePoint(string path)
    {
        if (String.IsNullOrEmpty(path)) return false;
        try {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        } catch (IOException) {
            return false;
        } catch (UnauthorizedAccessException) {
            return false;
        }
    }

    public static string TrustFileName(ulong guestId, ulong hostId)
    {
        return "trusted-v2-" + guestId.ToString(CultureInfo.InvariantCulture) + "-" + hostId.ToString(CultureInfo.InvariantCulture) + ".txt";
    }

    public static string LegacyTrustFileName(ulong guestId, ulong hostId)
    {
        return "trusted-" + guestId.ToString(CultureInfo.InvariantCulture) + "-" + hostId.ToString(CultureInfo.InvariantCulture) + ".txt";
    }

    static string Sha256Hex(string text)
    {
        using (var sha = SHA256.Create()) {
            byte[] bytes = sha.ComputeHash(Utf8NoBom.GetBytes(text));
            var sb = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++) sb.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }

    static string[] NormalizePluginTokens(IEnumerable<string> tokens)
    {
        var unique = new HashSet<string>(StringComparer.Ordinal);
        if (tokens != null) {
            foreach (string raw in tokens) {
                if (raw == null) throw new ArgumentException("Null plugin hash.");
                string token = raw.Trim();
                if (!IsValidPluginToken(token)) throw new ArgumentException("Invalid plugin hash: " + raw);
                unique.Add(token);
            }
        }
        var sorted = new string[unique.Count];
        unique.CopyTo(sorted);
        Array.Sort(sorted, StringComparer.Ordinal);
        return sorted;
    }

    public static bool TryReadOffer(string offerPath, out string localHash, out string summary, out string error)
    {
        localHash = "";
        summary = "";
        error = null;
        if (String.IsNullOrEmpty(offerPath) || !File.Exists(offerPath)) {
            error = "Missing lobby offer file: " + (offerPath ?? "<null>");
            return false;
        }
        try {
            if (IsReparsePoint(offerPath)) {
                error = "Lobby offer file cannot be a reparse point: " + offerPath;
                return false;
            }
            if (new FileInfo(offerPath).Length > MaxTrustFileBytes) {
                error = "Lobby offer file exceeds size limit: " + offerPath;
                return false;
            }
            string[] offer = File.ReadAllLines(offerPath, Encoding.UTF8);
            if (offer.Length < 2) {
                error = "Lobby offer file is incomplete (expected at least 2 lines): " + offerPath;
                return false;
            }
            string hash = (offer[0] ?? "").Trim();
            if (!IsValidHash(hash)) {
                error = "Lobby offer file contains an invalid manifest hash: " + offerPath;
                return false;
            }
            localHash = hash;
            summary = offer[1] ?? "";
            return true;
        } catch (Exception e) {
            error = "Could not read lobby offer file: " + e.Message;
            return false;
        }
    }

    public static bool TryReadPluginHashes(string path, out string[] hashes, out string error)
    {
        hashes = new string[0];
        error = null;
        if (String.IsNullOrEmpty(path) || !File.Exists(path)) return true;
        try {
            if (IsReparsePoint(path)) {
                error = "Plugin hash file cannot be a reparse point: " + path;
                return false;
            }
            if (new FileInfo(path).Length > MaxTrustFileBytes) {
                error = "Plugin hash file exceeds size limit: " + path;
                return false;
            }
            var parsed = new List<string>();
            foreach (string raw in File.ReadAllLines(path, Encoding.UTF8)) {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (!IsValidHash(line)) {
                    error = "Invalid plugin hash entry in " + path;
                    return false;
                }
                parsed.Add(line);
            }
            hashes = NormalizePluginTokens(parsed);
            return true;
        } catch (Exception e) {
            error = "Could not read plugin hashes: " + e.Message;
            return false;
        }
    }

    public static string FormatWirePluginHashes(IEnumerable<string> pluginHashes)
    {
        string[] normalized = NormalizePluginTokens(pluginHashes);
        if (normalized.Length == 0) return "";
        string joined = String.Join(",", normalized);
        if (joined.Length <= MaxWirePluginLength) return joined;
        return "digest:" + Sha256Hex(joined);
    }

    public static bool TryParseWirePluginHashes(string wire, out string[] normalized)
    {
        normalized = new string[0];
        if (String.IsNullOrEmpty(wire)) return true;
        if (wire.StartsWith("digest:", StringComparison.Ordinal)) {
            if (!IsValidPluginToken(wire)) return false;
            normalized = new[] { wire };
            return true;
        }
        string[] parts = wire.Split(',');
        var unique = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < parts.Length; i++) {
            if (!IsValidHash(parts[i])) return false;
            unique.Add(parts[i]);
        }
        normalized = new string[unique.Count];
        unique.CopyTo(normalized);
        Array.Sort(normalized, StringComparer.Ordinal);
        return true;
    }

    public static string FormatTrustRecord(ulong guestId, ulong hostId, string manifestHash, IEnumerable<string> pluginHashes)
    {
        if (guestId == 0) throw new ArgumentException("Invalid guest SteamID.", "guestId");
        if (hostId == 0) throw new ArgumentException("Invalid host SteamID.", "hostId");
        if (!IsValidHash(manifestHash)) throw new ArgumentException("Invalid manifest hash.", "manifestHash");
        string[] normalizedPlugins = NormalizePluginTokens(pluginHashes);
        var sb = new StringBuilder();
        sb.Append("version=").Append(TrustVersion.ToString(CultureInfo.InvariantCulture)).Append('\n');
        sb.Append("guest=").Append(guestId.ToString(CultureInfo.InvariantCulture)).Append('\n');
        sb.Append("host=").Append(hostId.ToString(CultureInfo.InvariantCulture)).Append('\n');
        sb.Append("manifest=").Append(manifestHash).Append('\n');
        for (int i = 0; i < normalizedPlugins.Length; i++)
            sb.Append("plugin=").Append(normalizedPlugins[i]).Append('\n');
        return sb.ToString();
    }

    public static TrustDecision EvaluateTrustContent(
        string content,
        ulong expectedGuestId,
        ulong expectedHostId,
        string offeredManifestHash,
        IEnumerable<string> offeredPluginHashes,
        bool offeredPluginsValid)
    {
        if (String.IsNullOrEmpty(content) || content.Trim().Length == 0)
            return TrustDecision.LegacyOrInvalid;

        ulong guestId = 0, hostId = 0;
        string pinnedManifest = null;
        bool hasVersion = false, hasGuest = false, hasHost = false, hasManifest = false;
        var pinnedPlugins = new HashSet<string>(StringComparer.Ordinal);

        string[] lines = content.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++) {
            string line = lines[i];
            if (line.Length == 0) {
                if (i == lines.Length - 1) continue;
                return TrustDecision.LegacyOrInvalid;
            }
            int eq = line.IndexOf('=');
            if (eq <= 0) return TrustDecision.LegacyOrInvalid;
            string key = line.Substring(0, eq);
            string value = line.Substring(eq + 1);
            if (key == "version") {
                if (hasVersion || !String.Equals(value, TrustVersion.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
                    return TrustDecision.LegacyOrInvalid;
                hasVersion = true;
            } else if (key == "guest") {
                if (hasGuest || value.Length == 0 || value[0] == '0'
                    || !UInt64.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out guestId) || guestId == 0)
                    return TrustDecision.LegacyOrInvalid;
                hasGuest = true;
            } else if (key == "host") {
                if (hasHost || value.Length == 0 || value[0] == '0'
                    || !UInt64.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out hostId) || hostId == 0)
                    return TrustDecision.LegacyOrInvalid;
                hasHost = true;
            } else if (key == "manifest") {
                if (hasManifest || !IsValidHash(value))
                    return TrustDecision.LegacyOrInvalid;
                pinnedManifest = value;
                hasManifest = true;
            } else if (key == "plugin") {
                if (!IsValidPluginToken(value))
                    return TrustDecision.LegacyOrInvalid;
                pinnedPlugins.Add(value);
            } else {
                return TrustDecision.LegacyOrInvalid;
            }
        }

        if (!hasVersion || !hasGuest || !hasHost || !hasManifest)
            return TrustDecision.LegacyOrInvalid;
        if (guestId != expectedGuestId || hostId != expectedHostId)
            return TrustDecision.LegacyOrInvalid;

        if (!IsValidHash(offeredManifestHash) || !offeredPluginsValid)
            return TrustDecision.Changed;
        if (!String.Equals(pinnedManifest, offeredManifestHash, StringComparison.Ordinal))
            return TrustDecision.Changed;

        string[] normalizedOffered;
        try {
            normalizedOffered = NormalizePluginTokens(offeredPluginHashes);
        } catch (ArgumentException) {
            return TrustDecision.Changed;
        }
        var offeredSet = new HashSet<string>(normalizedOffered, StringComparer.Ordinal);
        if (offeredSet.Count != pinnedPlugins.Count || !pinnedPlugins.SetEquals(offeredSet))
            return TrustDecision.Changed;

        return TrustDecision.Approved;
    }

    public static TrustDecision EvaluateTrustFile(
        string path,
        ulong expectedGuestId,
        ulong expectedHostId,
        string offeredManifestHash,
        IEnumerable<string> offeredPluginHashes,
        bool offeredPluginsValid)
    {
        if (String.IsNullOrEmpty(path))
            return TrustDecision.Untrusted;
        if (IsReparsePoint(path))
            return TrustDecision.LegacyOrInvalid;
        if (!File.Exists(path))
            return TrustDecision.Untrusted;
        try {
            var info = new FileInfo(path);
            if (info.Length == 0 || info.Length > MaxTrustFileBytes)
                return TrustDecision.LegacyOrInvalid;
            string content = File.ReadAllText(path, Encoding.UTF8);
            return EvaluateTrustContent(content, expectedGuestId, expectedHostId, offeredManifestHash, offeredPluginHashes, offeredPluginsValid);
        } catch (Exception) {
            return TrustDecision.LegacyOrInvalid;
        }
    }

    public static TrustDecision EvaluateTrustFiles(
        string v2Path,
        string legacyPath,
        ulong expectedGuestId,
        ulong expectedHostId,
        string offeredManifestHash,
        IEnumerable<string> offeredPluginHashes,
        bool offeredPluginsValid)
    {
        if (!String.IsNullOrEmpty(v2Path) && (File.Exists(v2Path) || IsReparsePoint(v2Path)))
            return EvaluateTrustFile(v2Path, expectedGuestId, expectedHostId, offeredManifestHash, offeredPluginHashes, offeredPluginsValid);
        if (!String.IsNullOrEmpty(legacyPath) && (File.Exists(legacyPath) || IsReparsePoint(legacyPath)))
            return TrustDecision.LegacyOrInvalid;
        return TrustDecision.Untrusted;
    }

    public static void WriteTrustFile(string path, ulong guestId, ulong hostId, string manifestHash, IEnumerable<string> pluginHashes)
    {
        if (String.IsNullOrEmpty(path)) throw new ArgumentException("Invalid trust path.", "path");
        if (IsReparsePoint(path)) throw new IOException("Refusing to write trust record through a reparse point.");
        string content = FormatTrustRecord(guestId, hostId, manifestHash, pluginHashes);
        string dir = Path.GetDirectoryName(path);
        if (!String.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            File.WriteAllText(tmp, content, Utf8NoBom);
            if (File.Exists(path)) {
                try {
                    File.Replace(tmp, path, null);
                } catch (IOException) {
                    File.Delete(path);
                    File.Move(tmp, path);
                }
            } else {
                File.Move(tmp, path);
            }
        } finally {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { }
        }
    }

    public static void SaveTrustApproval(
        string v2Path,
        string legacyPath,
        ulong guestId,
        ulong hostId,
        string manifestHash,
        IEnumerable<string> pluginHashes)
    {
        WriteTrustFile(v2Path, guestId, hostId, manifestHash, pluginHashes);
        if (!String.IsNullOrEmpty(legacyPath)
            && !String.Equals(legacyPath, v2Path, StringComparison.OrdinalIgnoreCase)
            && File.Exists(legacyPath)
            && !IsReparsePoint(legacyPath)) {
            try { File.Delete(legacyPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    public static string PromptMessageForTrust(TrustDecision decision)
    {
        if (decision == TrustDecision.Changed)
            return "This host's mod pack or plugins changed since you last approved them. Auto-sync was halted. Confirm only if you trust the updated files.";
        if (decision == TrustDecision.LegacyOrInvalid)
            return "Saved approval for this host uses an older unpinned format. Auto-sync was halted. Confirm to approve this exact mod pack.";
        return "";
    }

    public static string QuoteProcessArgument(string arg)
    {
        if (arg == null) throw new ArgumentNullException("arg");
        if (arg.IndexOf('\0') >= 0) throw new ArgumentException("Process argument cannot contain NUL.", "arg");

        bool needsQuotes = arg.Length == 0 || arg[arg.Length - 1] == '\\';
        if (!needsQuotes) {
            for (int i = 0; i < arg.Length; i++) {
                char c = arg[i];
                if (c == ' ' || c == '\t' || c == '\n' || c == '\r' || c == '\v' || c == '"') {
                    needsQuotes = true;
                    break;
                }
            }
        }
        if (!needsQuotes) return arg;

        var sb = new StringBuilder(arg.Length + 4);
        sb.Append('"');
        int idx = 0;
        while (idx < arg.Length) {
            int backslashes = 0;
            while (idx < arg.Length && arg[idx] == '\\') {
                backslashes++;
                idx++;
            }
            if (idx == arg.Length) {
                sb.Append('\\', backslashes * 2);
                break;
            }
            if (arg[idx] == '"') {
                sb.Append('\\', backslashes * 2 + 1);
                sb.Append('"');
            } else {
                sb.Append('\\', backslashes);
                sb.Append(arg[idx]);
            }
            idx++;
        }
        sb.Append('"');
        return sb.ToString();
    }

    public static string JoinProcessArguments(params string[] args)
    {
        if (args == null || args.Length == 0) return "";
        var sb = new StringBuilder();
        for (int i = 0; i < args.Length; i++) {
            if (i > 0) sb.Append(' ');
            sb.Append(QuoteProcessArgument(args[i]));
        }
        return sb.ToString();
    }

    public static string BuildHelperArguments(string helperScript, string gameRootPath,
        string archiveFileName, string offerHash, ulong lobbyId, int pid)
    {
        return JoinProcessArguments(
            "-B", helperScript,
            "--game", gameRootPath,
            "--file", archiveFileName,
            "--hash", offerHash,
            "--lobby", lobbyId.ToString(CultureInfo.InvariantCulture),
            "--pid", pid.ToString(CultureInfo.InvariantCulture));
    }
}

[BepInPlugin("local.crusader.lobbysync", "Crusader Lobby Sync", "1.2.0")]
public sealed class CrusaderLobbySync : BaseUnityPlugin
{
    internal static string Folder;
    internal static string LocalHash = "", Summary = "";
    internal static string WideHash = "";
    internal static string[] LocalPlugins = new string[0];
    internal static string[] WidePlugins = new string[0];
    internal static readonly HashSet<string> Maps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    static Harmony hooks;

    void Awake()
    {
        Folder = Path.Combine(Paths.GameRootPath, ".crusader-mod-loader", "lobby");
        LocalHash = "";
        Summary = "";
        WideHash = "";
        LocalPlugins = new string[0];
        WidePlugins = new string[0];

        string error;
        if (!LobbySyncGuard.TryReadOffer(Path.Combine(Folder, "offer.txt"), out LocalHash, out Summary, out error)) {
            Logger.LogError("Lobby sync disabled: " + error);
            return;
        }
        if (!LobbySyncGuard.TryReadPluginHashes(Path.Combine(Folder, "offer-plugins.txt"), out LocalPlugins, out error)) {
            LocalHash = "";
            Summary = "";
            Logger.LogError("Lobby sync disabled: " + error);
            return;
        }

        string wide = Path.Combine(Folder, "wide-offer.txt");
        if (File.Exists(wide)) {
            try {
                string candidate = File.ReadAllText(wide, Encoding.UTF8).Trim();
                if (LobbySyncGuard.IsValidHash(candidate)) {
                    string wideErr;
                    if (LobbySyncGuard.TryReadPluginHashes(Path.Combine(Folder, "wide-plugins.txt"), out WidePlugins, out wideErr)) {
                        WideHash = candidate;
                    } else {
                        WidePlugins = new string[0];
                        Logger.LogWarning("Wide scenario offer ignored: " + wideErr);
                    }
                } else if (candidate.Length > 0) {
                    Logger.LogWarning("Wide scenario offer ignored: invalid hash in wide-offer.txt.");
                }
            } catch (Exception e) {
                Logger.LogWarning("Wide scenario offer ignored: " + e.Message);
            }
        }

        string maps = Path.Combine(Folder, "wide-maps.txt");
        if (File.Exists(maps)) {
            try {
                foreach (string name in File.ReadAllLines(maps, Encoding.UTF8)) Maps.Add(name);
            } catch (Exception e) {
                Logger.LogWarning("Could not read wide-maps.txt: " + e.Message);
            }
        }

        hooks = new Harmony("local.crusader.lobbysync");
        hooks.PatchAll(typeof(CrusaderLobbySync).Assembly);
        Logger.LogInfo("Lobby sync ready for " + Summary);
    }
}

[HarmonyPatch(typeof(FRONT_Multiplayer), "Update")]
internal static class LobbyMapSelection
{
    internal static Platform_Multiplayer.MPLobby Front;
    static FileHeader header;

    static void Postfix(FRONT_Multiplayer __instance, FileHeader ___selectedMPHeader)
    {
        Front = __instance.currentLobby;
        header = ___selectedMPHeader;
    }

    internal static string Selected(Platform_Multiplayer.MPLobby lobby)
    {
        foreach (string file in new[] { lobby.mapFileName, lobby.mapName,
                Front != null && Front.id == lobby.id && header != null ? header.fileName : null }) {
            if (String.IsNullOrEmpty(file)) continue;
            string name = Path.GetFileNameWithoutExtension(file);
            if (CrusaderLobbySync.Maps.Contains(name)) return name;
        }
        return "";
    }
}

[HarmonyPatch(typeof(FatControler), "Start")]
internal static class InstallLobbySync
{
    static void Postfix(FatControler __instance)
    {
        if (__instance == FatControler.instance && __instance.GetComponent<LobbyTransfer>() == null)
            __instance.gameObject.AddComponent<LobbyTransfer>();
    }
}

[HarmonyPatch(typeof(Platform_Multiplayer), "HandleCommandline")]
internal static class ResumeLobbyInvite
{
    static readonly Regex TokenPattern = new Regex("^[0-9a-f]{32}$");
    static readonly Regex SessionTokenPattern = new Regex("\"token\"\\s*:\\s*\"([0-9a-f]{32})\"");

    static void WriteAckAtomic(string folder, string content)
    {
        string ack = Path.Combine(folder, "rejoin-process.txt");
        string temp = Path.Combine(folder, "rejoin-process." + Guid.NewGuid().ToString("N") + ".tmp");
        try {
            File.WriteAllText(temp, content, new UTF8Encoding(false));
            if (File.Exists(ack)) File.Delete(ack);
            File.Move(temp, ack);
        } finally {
            if (File.Exists(temp)) {
                try { File.Delete(temp); } catch { }
            }
        }
    }

    internal static bool TryConsumeRejoin(string folder, out ulong id)
    {
        id = 0;
        if (String.IsNullOrEmpty(folder)) return false;
        string request = Path.Combine(folder, "rejoin.txt");
        string sessionMarker = Path.Combine(folder, "rejoin-session.txt");
        if (!File.Exists(request) || !UInt64.TryParse(File.ReadAllText(request).Trim(), out id) || id == 0)
            return false;
        if (!File.Exists(sessionMarker))
            return false;
        string token = File.ReadAllText(sessionMarker).Trim();
        if (!TokenPattern.IsMatch(token))
            return false;
        string sessionPath = Path.Combine(folder, "session.json");
        if (!File.Exists(sessionPath))
            return false;
        Match match = SessionTokenPattern.Match(File.ReadAllText(sessionPath, Encoding.UTF8));
        if (!match.Success || !String.Equals(match.Groups[1].Value, token, StringComparison.Ordinal))
            return false;
        File.Delete(request);
        File.Delete(sessionMarker);
        WriteAckAtomic(folder, id.ToString() + " " + Process.GetCurrentProcess().Id + " " + token);
        return true;
    }

    static void Postfix(Platform_Multiplayer __instance)
    {
        ulong id;
        if (TryConsumeRejoin(CrusaderLobbySync.Folder, out id)) {
            __instance.SetInviteLobbyID(id);
            __instance.PendingMPLobby = true;
        }
    }
}

[HarmonyPatch(typeof(Platform_Multiplayer), "SetMemberReadyState")]
internal static class SyncBeforeReady
{
    static bool Prefix(bool state)
    {
        return !state || LobbyTransfer.Instance == null || LobbyTransfer.Instance.CanReady();
    }
}

[HarmonyPatch(typeof(FRONT_Multiplayer), "ButtonClicked")]
internal static class SyncLobbyButtons
{
    static bool Prefix(string param)
    {
        var sync = LobbyTransfer.Instance;
        if (sync == null || FRONT_Multiplayer.skirmishGame) return true;
        if (param == "Ready" || param == "ReadyLock") return sync.CanReady();
        if (param == "Play" || param == "COOP_START" || param == "Load") return sync.CanStart();
        return true;
    }
}

// Use a reliable Steam messages channel separate from the game's lobby and simulation packets.
// The guest requests one offset at a time. The owner sends data only to current lobby members.
public sealed class LobbyTransfer : MonoBehaviour
{
    const int Channel = 13827, Block = 64 * 1024, Limit = 256 * 1024 * 1024;
    const string OfferKey = "cml_pack_v1", SummaryKey = "cml_mods_v1", PluginsKey = "cml_plugins_v1";
    internal static LobbyTransfer Instance;
    readonly IntPtr[] messages = new IntPtr[12];
    Callback<SteamNetworkingMessagesSessionRequest_t> sessions;
    CSteamID lobby, owner;
    string offered = "", description = "", note = "", incoming;
    FileStream download, sending;
    bool host, cancelled, restarting, autoPending;
    float nextPoll, requested;
    int total;
    float warningUntil;
    const string MemberKey = "cml_loaded_v1";
    string scenario = "", published = "", publishedPlugins = "", wireOffer = "", offeredPluginsWire = "", memberHash = null;
    string[] offeredPlugins = new string[0];
    bool offeredPluginsValid = true;
    string Local { get { return scenario.Length == 0 ? CrusaderLobbySync.LocalHash : CrusaderLobbySync.WideHash; } }
    string[] LocalPlugins { get { return scenario.Length == 0 ? CrusaderLobbySync.LocalPlugins : CrusaderLobbySync.WidePlugins; } }
    static string Folder { get { return CrusaderLobbySync.Folder; } }

    void Awake() { Instance = this; }
    void OnDestroy()
    {
        StopTransfer();
        if (sessions != null) sessions.Dispose();
        if (Instance == this) Instance = null;
    }

    void StopTransfer()
    {
        if (download != null) { download.Dispose(); download = null; }
        if (sending != null) { sending.Dispose(); sending = null; }
        if (incoming != null && !restarting) { File.Delete(incoming); incoming = null; }
        total = 0;
    }

    void Update()
    {
        if (restarting || !SteamManager.Initialized) return;
        try {
            if (sessions == null) sessions = Callback<SteamNetworkingMessagesSessionRequest_t>.Create(OnSession);
            if (Time.realtimeSinceStartup >= nextPoll) {
                nextPoll = Time.realtimeSinceStartup + 0.4f;
                PollLobby();
            }
            if (lobby.m_SteamID == 0) return;
            Drain();
            if (download != null && Time.realtimeSinceStartup - requested > 12f)
                throw new IOException("The host stopped responding. Retry while the host is in the lobby.");
        } catch (Exception e) { Fail(e); }
    }

    static Platform_Multiplayer.MPLobby ActiveLobby(Platform_Multiplayer mp)
    {
        if (mp == null || FatControler.currentScene != Enums.SceneIDS.FrontEnd) return null;
        var active = mp.GetActiveLobby();
        if (active != null && active.id.IsValid()) return active;
        var front = LobbyMapSelection.Front;
        if (front == null || !front.id.IsValid()) return null;
        for (int i = 0; i < SteamMatchmaking.GetNumLobbyMembers(front.id); ++i)
            if (SteamMatchmaking.GetLobbyMemberByIndex(front.id, i) == SteamUser.GetSteamID()) return front;
        return null;
    }

    void PollLobby()
    {
        var mp = Platform_Multiplayer.Instance;
        var active = ActiveLobby(mp);
        var id = active == null ? new CSteamID(0) : active.id;
        var leader = active == null ? new CSteamID(0) : SteamMatchmaking.GetLobbyOwner(id);
        bool hosting = active != null && active.isHost && leader == SteamUser.GetSteamID();
        if (id != lobby || leader != owner || hosting != host) {
            StopTransfer();
            lobby = id; owner = leader; offered = ""; note = ""; cancelled = false; autoPending = false;
            scenario = ""; published = ""; publishedPlugins = ""; wireOffer = ""; offeredPluginsWire = ""; memberHash = null;
            offeredPlugins = new string[0]; offeredPluginsValid = true;
            host = hosting;
        }
        if (active == null) return;
        if (host) {
            scenario = LobbyMapSelection.Selected(active);
            string offer = scenario.Length == 0 ? Local : "w2:" + Local + ":" + scenario;
            string plugins = LobbySyncGuard.FormatWirePluginHashes(LocalPlugins);
            if (offer != published || plugins != publishedPlugins) {
                StopTransfer();
                SteamMatchmaking.SetLobbyData(id, SummaryKey, CrusaderLobbySync.Summary);
                bool okPlugins = SteamMatchmaking.SetLobbyData(id, PluginsKey, plugins);
                bool okOffer = SteamMatchmaking.SetLobbyData(id, OfferKey, offer);
                if (okPlugins && okOffer) {
                    published = offer;
                    publishedPlugins = plugins;
                }
            }
        }
        string value = host ? published : (SteamMatchmaking.GetLobbyData(id, OfferKey) ?? "");
        string wirePlugins = host ? publishedPlugins : (SteamMatchmaking.GetLobbyData(id, PluginsKey) ?? "");
        if (!host && (value != wireOffer || wirePlugins != offeredPluginsWire)) {
            StopTransfer();
            wireOffer = value;
            offeredPluginsWire = wirePlugins;
            string[] fields = value.Split(':');
            scenario = fields.Length == 3 && fields[0] == "w2" ? fields[2] : "";
            string signature = scenario.Length > 0 ? fields[1] : value;
            offered = LobbySyncGuard.IsValidHash(signature) ? signature : "";
            offeredPluginsValid = LobbySyncGuard.TryParseWirePluginHashes(wirePlugins, out offeredPlugins);
            description = SteamMatchmaking.GetLobbyData(id, SummaryKey) ?? "";
            cancelled = false;
            note = "";
            autoPending = Mismatch();
            if (autoPending) mp.SetMemberReadyState(false);
        }
        if (memberHash != Local) {
            SteamMatchmaking.SetLobbyMemberData(id, MemberKey, Local);
            memberHash = Local;
        }
        if (autoPending && CurrentOffer()) {
            autoPending = false;
            if (!cancelled) {
                TrustDecision decision = LobbySyncGuard.EvaluateTrustFiles(
                    TrustFile(), LegacyTrustFile(), SteamUser.GetSteamID().m_SteamID, owner.m_SteamID,
                    offered, offeredPlugins, offeredPluginsValid);
                if (decision == TrustDecision.Approved) {
                    Begin();
                } else {
                    note = LobbySyncGuard.PromptMessageForTrust(decision);
                }
            }
        }
    }

    bool Mismatch() { return !host && (scenario.Length > 0 && offered.Length == 0 || offered.Length == 64 && offered != Local); }
    string TrustFile()
    {
        return Path.Combine(Folder, LobbySyncGuard.TrustFileName(SteamUser.GetSteamID().m_SteamID, owner.m_SteamID));
    }

    string LegacyTrustFile()
    {
        return Path.Combine(Folder, LobbySyncGuard.LegacyTrustFileName(SteamUser.GetSteamID().m_SteamID, owner.m_SteamID));
    }

    bool CurrentOffer()
    {
        var mp = Platform_Multiplayer.Instance;
        var active = ActiveLobby(mp);
        return !restarting && offered.Length == 64 && Mismatch() && FatControler.currentScene == Enums.SceneIDS.FrontEnd
            && active != null && active.id == lobby && SteamMatchmaking.GetLobbyOwner(lobby) == owner
            && (SteamMatchmaking.GetLobbyData(lobby, OfferKey) ?? "") == wireOffer
            && (SteamMatchmaking.GetLobbyData(lobby, PluginsKey) ?? "") == offeredPluginsWire;
    }
    internal bool CanReady()
    {
        PollLobby();
        if (!Mismatch()) return true;
        cancelled = false;
        return false;
    }

    internal bool CanStart()
    {
        PollLobby();
        if (!host || lobby.m_SteamID == 0) return true;
        if (scenario.Length != 0 && Local.Length == 0) return false;
        int members = SteamMatchmaking.GetNumLobbyMembers(lobby);
        for (int i = 0; i < members; ++i) {
            var peer = SteamMatchmaking.GetLobbyMemberByIndex(lobby, i);
            if (peer == SteamUser.GetSteamID()) continue;
            string loaded = SteamMatchmaking.GetLobbyMemberData(lobby, peer, MemberKey);
            // Preserve ordinary play with friends who haven't installed the loader.
            if ((scenario.Length != 0 || loaded.Length != 0) && loaded != Local) {
                warningUntil = Time.realtimeSinceStartup + 6;
                return false;
            }
        }
        return true;
    }

    bool Member(CSteamID peer)
    {
        int n = SteamMatchmaking.GetNumLobbyMembers(lobby);
        for (int i = 0; i < n; i++)
            if (SteamMatchmaking.GetLobbyMemberByIndex(lobby, i) == peer) return true;
        return false;
    }

    void OnSession(SteamNetworkingMessagesSessionRequest_t request)
    {
        var peer = request.m_identityRemote;
        if (lobby.m_SteamID != 0 && Member(peer.GetSteamID()))
            SteamNetworkingMessages.AcceptSessionWithUser(ref peer);
    }

    void Drain()
    {
        int n = SteamNetworkingMessages.ReceiveMessagesOnChannel(Channel, messages, messages.Length);
        for (int i = 0; i < n; i++) {
            try {
                var m = (SteamNetworkingMessage_t)Marshal.PtrToStructure(messages[i], typeof(SteamNetworkingMessage_t));
                if (m.m_cbSize < 81 || m.m_cbSize > Block + 81) continue;
                CSteamID peer = m.m_identityPeer.GetSteamID();
                if (host ? !Member(peer) : peer != owner) continue;
                byte[] p = new byte[m.m_cbSize];
                Marshal.Copy(m.m_pData, p, 0, p.Length);
                if (BitConverter.ToUInt64(p, 1) != lobby.m_SteamID) continue;
                string sig = Encoding.ASCII.GetString(p, 9, 64);
                int offset = BitConverter.ToInt32(p, 73), size = BitConverter.ToInt32(p, 77);
                if (host && p[0] == 1 && p.Length == 81 && sig == Local) Serve(peer, offset);
                if (!host && p[0] == 2 && sig == offered && download != null) Receive(p, offset, size);
            } catch (Exception e) { Fail(e); }
            finally { SteamNetworkingMessage_t.Release(messages[i]); }
        }
    }

    byte[] Packet(byte kind, string sig, int offset, int size, int length)
    {
        byte[] p = new byte[81 + length];
        p[0] = kind;
        BitConverter.GetBytes(lobby.m_SteamID).CopyTo(p, 1);
        Encoding.ASCII.GetBytes(sig).CopyTo(p, 9);
        BitConverter.GetBytes(offset).CopyTo(p, 73);
        BitConverter.GetBytes(size).CopyTo(p, 77);
        return p;
    }

    static void Send(CSteamID peer, byte[] p)
    {
        var id = new SteamNetworkingIdentity();
        id.SetSteamID(peer);
        var pinned = GCHandle.Alloc(p, GCHandleType.Pinned);
        try {
            var result = SteamNetworkingMessages.SendMessageToUser(ref id, pinned.AddrOfPinnedObject(), (uint)p.Length, 8, Channel);
            if (result != EResult.k_EResultOK) throw new IOException("Steam transfer failed (" + result + ").");
        } finally { pinned.Free(); }
    }

    void Serve(CSteamID peer, int offset)
    {
        if (sending == null) sending = File.OpenRead(Path.Combine(Folder, scenario.Length == 0 ? "out.zip" : "wide.zip"));
        int size = checked((int)sending.Length);
        if (size > Limit || offset < 0 || offset >= size || offset % Block != 0) return;
        int length = Math.Min(Block, size - offset);
        byte[] p = Packet(2, Local, offset, size, length);
        sending.Position = offset;
        using (var reader = new BinaryReader(sending, Encoding.UTF8, true)) {
            byte[] data = reader.ReadBytes(length);
            if (data.Length != length) throw new EndOfStreamException();
            data.CopyTo(p, 81);
        }
        Send(peer, p);
    }

    void Ask()
    {
        requested = Time.realtimeSinceStartup;
        Send(owner, Packet(1, offered, checked((int)download.Length), 0, 0));
    }

    void Begin()
    {
        if (!CurrentOffer()) return;
        StopTransfer();
        incoming = Path.Combine(Folder, Guid.NewGuid().ToString("N") + ".zip");
        download = new FileStream(incoming, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        note = "";
        Ask();
    }

    void Receive(byte[] p, int offset, int size)
    {
        if (!CurrentOffer()) { StopTransfer(); return; }
        if (offset != download.Length) return;
        if (size <= 0 || size > Limit || (total != 0 && total != size) ||
            p.Length - 81 != Math.Min(Block, size - offset)) throw new IOException("Invalid lobby download.");
        total = size;
        download.Write(p, 81, p.Length - 81);
        if (download.Length < total) { Ask(); return; }
        download.Dispose(); download = null;
        string[] local = File.ReadAllLines(Path.Combine(Folder, "helper.txt"));
        if (local.Length < 2 || String.IsNullOrEmpty(local[0]) || String.IsNullOrEmpty(local[1]))
            throw new IOException("Invalid lobby helper configuration.");
        string args = LobbySyncGuard.BuildHelperArguments(
            local[1], Paths.GameRootPath, Path.GetFileName(incoming), offered,
            lobby.m_SteamID, Process.GetCurrentProcess().Id);
        Process.Start(new ProcessStartInfo(local[0], args) { UseShellExecute = false, CreateNoWindow = true });
        restarting = true;
        Application.Quit();
    }

    void Fail(Exception e) { StopTransfer(); note = e.Message; }

    void OnGUI()
    {
        if (host && scenario.Length != 0 && Local.Length == 0)
            GUI.Box(new Rect(12, 45, 530, 52), "Close Crusader, then choose Host 1600 through Steam in the loader.");
        if (host && Time.realtimeSinceStartup < warningUntil)
            GUI.Box(new Rect(12, 45, 395, 40), "Waiting for your friend to sync mods and rejoin.");
        if (!Mismatch() || cancelled || restarting || FatControler.currentScene != Enums.SceneIDS.FrontEnd) return;
        GUILayout.BeginArea(new Rect(Math.Max(8, (Screen.width - 440) / 2), 35, 440, 265), GUI.skin.box);
        GUILayout.Label((scenario.Length == 0 ? "Lobby mods" : scenario) + " · " + SteamFriends.GetFriendPersonaName(owner));
        GUILayout.Label(description);
        if (scenario.Length > 0 && offered.Length == 0) {
            GUILayout.Label("Waiting for the host to enable the 1600 scenario in their loader.");
        } else if (download == null) {
            GUILayout.Label(note.Length == 0 ? "Syncing runs this host's plugins on your PC. Crusader will restart and rejoin." : note);
            if (GUILayout.Button(scenario.Length == 0 ? "Sync once" : "Install scenario and rejoin")) { try { Begin(); } catch (Exception e) { Fail(e); } }
            if (GUILayout.Button("Always sync with this host (this pack)")) {
                try {
                    if (CurrentOffer()) {
                        if (!offeredPluginsValid) throw new IOException("Host advertised invalid plugin hashes.");
                        LobbySyncGuard.SaveTrustApproval(
                            TrustFile(), LegacyTrustFile(),
                            SteamUser.GetSteamID().m_SteamID, owner.m_SteamID, offered, offeredPlugins);
                        Begin();
                    }
                } catch (Exception e) { Fail(e); }
            }
        } else GUILayout.Label("Downloading " + (total == 0 ? "…" : (100L * download.Length / total) + "%"));
        if (GUILayout.Button("Cancel")) { StopTransfer(); cancelled = true; }
        GUILayout.EndArea();
    }
}
