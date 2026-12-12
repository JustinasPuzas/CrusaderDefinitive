using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx;
using HarmonyLib;
using Steamworks;
using UnityEngine;
using CrusaderDE;

[BepInPlugin("local.crusader.lobbysync", "Crusader Lobby Sync", "1.2.0")]
public sealed class CrusaderLobbySync : BaseUnityPlugin
{
    internal static string Folder;
    internal static string LocalHash, Summary;
    internal static string WideHash;
    internal static readonly HashSet<string> Maps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    static Harmony hooks;

    void Awake()
    {
        Folder = Path.Combine(Paths.GameRootPath, ".crusader-mod-loader", "lobby");
        string[] offer = File.ReadAllLines(Path.Combine(Folder, "offer.txt"));
        LocalHash = offer[0];
        Summary = offer[1];
        string wide = Path.Combine(Folder, "wide-offer.txt");
        WideHash = File.Exists(wide) ? File.ReadAllText(wide).Trim() : "";
        string maps = Path.Combine(Folder, "wide-maps.txt");
        if (File.Exists(maps)) foreach (string name in File.ReadAllLines(maps)) Maps.Add(name);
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
    const string OfferKey = "cml_pack_v1", SummaryKey = "cml_mods_v1";
    static readonly Regex Hash = new Regex("^[0-9a-f]{64}$");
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
    string scenario = "", published = "", wireOffer = "", memberHash = null;
    string Local { get { return scenario.Length == 0 ? CrusaderLobbySync.LocalHash : CrusaderLobbySync.WideHash; } }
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
            scenario = ""; published = ""; wireOffer = ""; memberHash = null;
            host = hosting;
        }
        if (active == null) return;
        if (host) {
            scenario = LobbyMapSelection.Selected(active);
            string offer = scenario.Length == 0 ? Local : "w2:" + Local + ":" + scenario;
            if (offer != published) {
                StopTransfer();
                SteamMatchmaking.SetLobbyData(id, SummaryKey, CrusaderLobbySync.Summary);
                if (SteamMatchmaking.SetLobbyData(id, OfferKey, offer)) published = offer;
            }
        }
        string value = host ? published : SteamMatchmaking.GetLobbyData(id, OfferKey);
        if (!host && value != wireOffer) {
            StopTransfer();
            wireOffer = value;
            string[] fields = value.Split(':');
            scenario = fields.Length == 3 && fields[0] == "w2" ? fields[2] : "";
            string signature = scenario.Length > 0 ? fields[1] : value;
            offered = Hash.IsMatch(signature) ? signature : "";
            description = SteamMatchmaking.GetLobbyData(id, SummaryKey);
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
            if (!cancelled && File.Exists(TrustFile())) Begin();
        }
    }

    bool Mismatch() { return !host && (scenario.Length > 0 && offered.Length == 0 || offered.Length == 64 && offered != Local); }
    string TrustFile()
    {
        return Path.Combine(Folder, "trusted-" + SteamUser.GetSteamID().m_SteamID + "-" + owner.m_SteamID + ".txt");
    }

    bool CurrentOffer()
    {
        var mp = Platform_Multiplayer.Instance;
        var active = ActiveLobby(mp);
        return !restarting && offered.Length == 64 && Mismatch() && FatControler.currentScene == Enums.SceneIDS.FrontEnd
            && active != null && active.id == lobby && SteamMatchmaking.GetLobbyOwner(lobby) == owner
            && SteamMatchmaking.GetLobbyData(lobby, OfferKey) == wireOffer;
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
        string args = "-B \"" + local[1] + "\" --game \"" + Paths.GameRootPath +
            "\" --file " + Path.GetFileName(incoming) + " --hash " + offered +
            " --lobby " + lobby.m_SteamID + " --pid " + Process.GetCurrentProcess().Id;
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
        GUILayout.BeginArea(new Rect(Math.Max(8, (Screen.width - 440) / 2), 35, 440, 235), GUI.skin.box);
        GUILayout.Label((scenario.Length == 0 ? "Lobby mods" : scenario) + " · " + SteamFriends.GetFriendPersonaName(owner));
        GUILayout.Label(description);
        if (scenario.Length > 0 && offered.Length == 0) {
            GUILayout.Label("Waiting for the host to enable the 1600 scenario in their loader.");
        } else if (download == null) {
            GUILayout.Label(note.Length == 0 ? "Syncing runs this host's plugins on your PC. Crusader will restart and rejoin." : note);
            if (GUILayout.Button(scenario.Length == 0 ? "Sync once" : "Install scenario and rejoin")) { try { Begin(); } catch (Exception e) { Fail(e); } }
            if (GUILayout.Button("Always sync with this host")) {
                try {
                    if (CurrentOffer()) { File.WriteAllText(TrustFile(), ""); Begin(); }
                } catch (Exception e) { Fail(e); }
            }
        } else GUILayout.Label("Downloading " + (total == 0 ? "…" : (100L * download.Length / total) + "%"));
        if (GUILayout.Button("Cancel")) { StopTransfer(); cancelled = true; }
        GUILayout.EndArea();
    }
}
