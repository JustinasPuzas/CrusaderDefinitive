using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using BepInEx;
using Crusader.Online;
using CrusaderDE;
using HarmonyLib;
using Steamworks;
using UnityEngine;

[BepInPlugin("local.crusader.sixkeepssteam", "Six Keeps Steam Co-op", "1.2.0")]
public sealed class SteamWideLobby : BaseUnityPlugin
{
    void Awake()
    {
        new Harmony("local.crusader.sixkeepssteam").PatchAll(typeof(SteamWideLobby).Assembly);
        Logger.LogInfo("Six Keeps Steam lobby hooks installed.");
    }
}

[HarmonyPatch(typeof(FatControler), "Start")]
static class AttachSixKeeps
{
    static void Postfix(FatControler __instance)
    {
        if (__instance == FatControler.instance && __instance.GetComponent<SixKeepsLobbyUI>() == null)
            __instance.gameObject.AddComponent<SixKeepsLobbyUI>();
    }
}

public sealed class SixKeepsLobbyUI : MonoBehaviour
{
    const string Map = "Six Keeps Crossing 1600", Capability = "sixkeeps_build1", StartKey = "sixkeeps_match1";
    static readonly Dictionary<string,string> scenarios = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    string scenario;
    static readonly string[] Frontier={"The Salt Widow","The Copper Rider","The Bellfounder","The Orchard Keeper"};
    string[] frontierTeam;
    string[] SelectedFrontier(IList<SteamLobby.Member> roster)
    {
        var cpu=roster.Where(m=>m.IsComputer).OrderBy(m=>m.Seat).ToArray();
        if(cpu.Length!=4)return null;
        var names=cpu.Select(m=>Frontier.FirstOrDefault(n=>String.Equals(n,m.CustomLord,StringComparison.OrdinalIgnoreCase) ||
            String.Equals(n,m.EncodedCustomLord,StringComparison.OrdinalIgnoreCase))).ToArray();
        if(names.Any(n=>n==null))return null;
        // The wide helper has its own fixed seat order. Preserve the validated
        // two-human opening regardless of the order the host added these lords.
        return Frontier.All(n=>names.Contains(n))?Frontier:null;
    }
    const int VirtualPort = 26816;
    static readonly string[] Lords = { "The Iron Warden", "The Kestrel", "The Sapper", "The March Marshal" };
    internal static SixKeepsLobbyUI Instance;
    static readonly BepInEx.Logging.ManualLogSource Log = BepInEx.Logging.Logger.CreateLogSource("Six Keeps Lobby");
    static FileHeader selected;
    static Platform_Multiplayer.MPLobby frontLobby;
    string observed = "";
    string assets, version, lastStart = "", notice = "", token = "", saveRoot;
    CSteamID lobbyId, peer;
    HSteamListenSocket listener;
    HSteamNetConnection connection;
    HSteamNetConnection localDial;
    bool dialReady, acceptedReady;
    Callback<SteamNetConnectionStatusChangedCallback_t> statusCallback;
    readonly List<Child> children = new List<Child>();
    readonly List<HSteamNetConnection> checkSockets = new List<HSteamNetConnection>();
    bool host, resume, checking, solo, soloAvailable, previousBackground, backgroundChanged;
    bool marked;
    float nextPoll, deadline;
    Platform_Multiplayer.MPLobby lobby;

    void Awake()
    {
        Instance = this;
        assets = Path.GetDirectoryName(typeof(SteamWideLobby).Assembly.Location);
        version = File.ReadAllText(Path.Combine(assets, "release.txt")).Trim();
        scenarios.Clear();
        scenarios.Add(Map, "classic");
        foreach(string row in File.ReadAllLines(Path.Combine(assets,"scenarios.txt"))) {
            string[] fields = row.Split('\t');
            scenarios.Add(fields[0],fields[1]);
        }
        saveRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                "Crusader Mod Loader", "Six Keeps Steam");
        Say("Six Keeps Steam is ready.");
    }

    void Say(string message) { notice = message; Log.LogInfo(message); }
    static string SelectedScenario(Platform_Multiplayer.MPLobby l)
    {
        if (l == null || !l.id.IsValid()) return null;
        string key;
        foreach (var name in new[] { l.mapFileName, l.mapName,
            frontLobby != null && frontLobby.id == l.id && selected != null ? selected.fileName : null })
            if (!String.IsNullOrEmpty(name) && scenarios.TryGetValue(Path.GetFileNameWithoutExtension(name),out key))
                return key;
        return null;
    }
    static bool IsMap(Platform_Multiplayer.MPLobby l) { return SelectedScenario(l)!=null; }

    void Update()
    {
        if (!SteamManager.Initialized) return;
        try {
            if (statusCallback == null) statusCallback = Callback<SteamNetConnectionStatusChangedCallback_t>.Create(ConnectionChanged);
            if (Time.realtimeSinceStartup >= nextPoll) {
                nextPoll = Time.realtimeSinceStartup + .25f;
                Poll();
            }
            if (token.Length != 0 && children.Count == 0 && Time.realtimeSinceStartup > deadline)
                throw new IOException("Your friend did not connect to the Steam match in time.");
            if (marked && host && token.Length == 0) {
                if (Input.GetKeyDown(KeyCode.F9)) HostStart(false);
                if (Input.GetKeyDown(KeyCode.F10)) HostStart(true);
                if (Environment.GetCommandLineArgs().Contains("-sixKeepsTest")) {
                    if (Input.GetKeyDown(KeyCode.F11)) LocalCheck(false);
                    if (Input.GetKeyDown(KeyCode.F12)) LocalCheck(true);
                }
            }
            foreach (var child in children) {
                if (child.Bridge != null && child.Bridge.Failure != null) throw new IOException(child.Bridge.Failure);
                if (child.Process.HasExited) {
                    if (checking && child.Process.ExitCode == 0 && children.Any(c => !c.Process.HasExited)) break;
                    bool ok = children.All(c => c.Process.HasExited && c.Process.ExitCode == 0);
                    Finish(ok ? (checking ? "Both local Steam test seats passed." : "Match closed.") :
                        "Match ended. Peer logs are in " + saveRoot);
                    break;
                }
            }
        } catch (Exception error) { Finish(error.Message); }
    }

    void Poll()
    {
        var mp = Platform_Multiplayer.Instance;
        var current = mp == null ? null : mp.GetActiveLobby();
        if (current == null && frontLobby != null && frontLobby.id.IsValid()) current = frontLobby;
        CSteamID id = current == null ? new CSteamID(0) : current.id;
        string observation = id.m_SteamID + "/" + (current == null ? "" : current.mapFileName) + "/" +
            (frontLobby == null || selected == null ? "" : selected.fileName);
        if (observed != observation) { observed = observation; Log.LogDebug("Map selection " + observed); }
        string chosen = SelectedScenario(current);
        soloAvailable = false;
        if (id != lobbyId || scenario != chosen) {
            Finish(null);
            lobby = current; lobbyId = id; scenario = chosen; marked = chosen != null; notice = "";
            if (marked) {
                host = current.isHost && SteamMatchmaking.GetLobbyOwner(id) == SteamUser.GetSteamID();
                lastStart = SteamMatchmaking.GetLobbyData(id, StartKey);
                SteamMatchmaking.SetLobbyMemberData(id, Capability, version);
                Say(scenarios.First(s => s.Value == scenario).Key+" selected in Steam lobby.");
            }
        }
        lobby = current;
        if (!marked) return;
        bool ownerNow = SteamMatchmaking.GetLobbyOwner(id) == SteamUser.GetSteamID();
        if (ownerNow != host) { Finish("The lobby owner changed."); host = ownerNow; }
        if (host) {
            if (token.Length == 0 && SteamMatchmaking.GetNumLobbyMembers(id) == 1) {
                var rows = Members();
                soloAvailable = rows.Count(m => m.IsSteamPeer) == 1 && rows.Any(m => m.IsSteamPeer && m.Id == SteamUser.GetSteamID()) &&
                    RosterIssue(rows) == null;
            }
            if (token.Length != 0 && !checking && !solo && !Members().Any(m => m.Id == peer))
                Finish("Your friend left the lobby.");
            return;
        }
        string start = SteamMatchmaking.GetLobbyData(id, StartKey);
        if (token.Length != 0 && (start != lastStart || !Members().Any(m => m.Id == peer))) {
            Finish("The host closed the match."); return;
        }
        if (start == lastStart) return;
        lastStart = start;
        string[] parts = start.Split('/');
        Guid key;
        if (parts.Length != 4 || parts[3] != scenario || !Guid.TryParseExact(parts[0], "N", out key) ||
            parts[1] != SteamUser.GetSteamID().m_SteamID.ToString() || (parts[2] != "new" && parts[2] != "resume")) return;
        var me = Members().FirstOrDefault(m => m.Id == SteamUser.GetSteamID());
        if (me == null || !me.Ready) { Say("Ready up before the host starts Six Keeps."); return; }
        Begin(parts[0], SteamMatchmaking.GetLobbyOwner(id), parts[2] == "resume");
        SteamNetworkingIdentity identity = new SteamNetworkingIdentity();
        identity.SetSteamID(peer);
        connection = SteamNetworkingSockets.ConnectP2P(ref identity, VirtualPort, 0, null);
        if (connection == HSteamNetConnection.Invalid) throw new IOException("Steam could not connect to the host.");
    }

    IList<SteamLobby.Member> Members() { return SteamLobby.Capture(lobby).Members; }

    void Begin(string key, CSteamID other, bool load)
    {
        frontierTeam=SelectedFrontier(Members());
        token = key; peer = other; resume = load;
        deadline = Time.realtimeSinceStartup + 90;
        previousBackground = Application.runInBackground;
        backgroundChanged = true; Application.runInBackground = true;
    }

    string RosterIssue(IList<SteamLobby.Member> roster)
    {
        var ai = roster.Where(m => m.IsComputer).ToArray();
        if (SelectedFrontier(roster)==null && (ai.Length != 4 || Lords.Any(name => !ai.Any(m =>
             String.Equals(m.CustomLord,name,StringComparison.OrdinalIgnoreCase) ||
             String.Equals(m.EncodedCustomLord,name,StringComparison.OrdinalIgnoreCase)))))
            return "Choose Salt Widow, Copper Rider, Bellfounder and Orchard Keeper, or the original four enemy lords.";
        if (lobby.gameTypeCoop != "1") {
            var humans = roster.Where(m => m.IsSteamPeer).ToArray();
            if (humans.Length == 0 || ai[0].Team <= 0 || humans[0].Team <= 0 || ai[0].Team == humans[0].Team ||
                ai.Any(m => m.Team != ai[0].Team) || humans.Any(m => m.Team != humans[0].Team))
                return "Put both humans on one team and all four lords on another.";
        }
        return null;
    }

    void HostStart(bool load)
    {
        if (!marked || !host || token.Length != 0) return;
        try {
            var roster = Members();
            var humans = roster.Where(m => m.IsSteamPeer).ToArray();
            int steamPlayers = SteamMatchmaking.GetNumLobbyMembers(lobbyId);
            if (humans.Length != steamPlayers || !humans.Any(m => m.Id == SteamUser.GetSteamID()))
                throw new IOException("Waiting for Steam to finish updating the player list.");
            string issue = RosterIssue(roster); if (issue != null) throw new IOException(issue);
            if (steamPlayers == 1) {
                if (load && !HasSave(SoloFolder(),"six-keeps.sav"))
                    throw new IOException("Start a solo match and save it before choosing Resume.");
                solo = true;
                Begin(Guid.NewGuid().ToString("N"),SteamUser.GetSteamID(),load);
                Launch(HSteamNetConnection.Invalid,1);
                return;
            }
            if (steamPlayers != 2) throw new IOException("Six Keeps supports one or two human players.");
            var guest = humans.Single(m => m.Id != SteamUser.GetSteamID());
            if (SteamMatchmaking.GetLobbyMemberData(lobbyId, guest.Id, Capability) != version)
                throw new IOException("Your friend needs the same Six Keeps Steam package.");
            if (!guest.Ready) throw new IOException("Waiting for your friend to ready up.");
            if (load && !CheckpointExists(guest.Id, 1)) throw new IOException("No paired checkpoint for these two players.");
            Begin(Guid.NewGuid().ToString("N"), guest.Id, load);
            listener = SteamNetworkingSockets.CreateListenSocketP2P(VirtualPort, 0, null);
            if (listener == HSteamListenSocket.Invalid) throw new IOException("Steam could not open the match.");
            lastStart = token + "/" + peer.m_SteamID + "/" + (load ? "resume" : "new") + "/" + scenario;
            if (!SteamMatchmaking.SetLobbyData(lobbyId, StartKey, lastStart))
                throw new IOException("Steam could not publish the start.");
            Say("Connecting your two keeps through Steam…");
        } catch (Exception ex) { Finish(ex.Message); }
    }

    void ConnectionChanged(SteamNetConnectionStatusChangedCallback_t change)
    {
        try {
            if (token.Length == 0 || solo || (checking && localDial == HSteamNetConnection.Invalid)) return;
            if (checking && change.m_hConn == localDial) {
                if (change.m_info.m_eState == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected) {
                    dialReady = true; LaunchLocalPair();
                } else if (change.m_info.m_eState == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer ||
                           change.m_info.m_eState == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ProblemDetectedLocally)
                    Finish("Steam's test dial ended (" + change.m_info.m_eEndReason + ").");
                return;
            }
            if (host && listener != HSteamListenSocket.Invalid && change.m_info.m_hListenSocket == listener &&
                    change.m_info.m_eState == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connecting) {
                if (change.m_info.m_identityRemote.GetSteamID() != peer || connection != HSteamNetConnection.Invalid) {
                    SteamNetworkingSockets.CloseConnection(change.m_hConn, 0, "Outside this match", false); return;
                }
                connection = change.m_hConn;
                if (SteamNetworkingSockets.AcceptConnection(connection) != EResult.k_EResultOK)
                    throw new IOException("Steam did not accept the ally connection.");
            }
            if (connection == HSteamNetConnection.Invalid || change.m_hConn != connection) return;
            switch (change.m_info.m_eState) {
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected:
                    acceptedReady = true;
                    if (checking) LaunchLocalPair();
                    else if (children.Count == 0) Launch(connection, host ? 1 : 2);
                    break;
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer:
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ProblemDetectedLocally:
                    Finish("The Steam connection ended."); break;
            }
        } catch (Exception e) { Finish(e.Message); }
    }

    string PlayerFolder(CSteamID other, int seat)
    {
        string owner = (seat == 1 ? SteamUser.GetSteamID() : other).m_SteamID.ToString();
        string ally = (seat == 1 ? other : SteamUser.GetSteamID()).m_SteamID.ToString();
        return Path.Combine(ScenarioSaves(), checking ? "local-test" : owner + "-" + ally, "player-" + seat);
    }
    string ScenarioSaves() {
        string root=scenario=="classic" ? saveRoot : Path.Combine(saveRoot,scenario);
        var team=frontierTeam ?? (lobby==null?null:SelectedFrontier(Members()));
        return team==null ? root : Path.Combine(root,"frontier-"+String.Join("-",team.Select(n=>Array.IndexOf(Frontier,n).ToString()).ToArray()));
    }
    string SoloFolder() { return Path.Combine(ScenarioSaves(), "solo-" + SteamUser.GetSteamID().m_SteamID); }
    bool CheckpointExists(CSteamID other, int seat)
    { return HasSave(PlayerFolder(other,seat),"six-keeps.sav.checkpoint"); }
    bool HasSave(string parent,string name){
        if(File.Exists(Path.Combine(parent,name)))return true;
        return (frontierTeam!=null || SelectedFrontier(Members())!=null) && Directory.Exists(parent) &&
            Directory.GetDirectories(parent).Any(d=>Path.GetFileName(d).Length==64 && File.Exists(Path.Combine(d,name)));
    }

    sealed class Child
    {
        public SteamWideBridge Bridge;
        public Process Process;
        public string Work;
    }
    static string Q(string s) { return "\"" + s + "\""; }

    void Launch(HSteamNetConnection socket, int seat)
    {
        string parent = solo ? SoloFolder() : PlayerFolder(peer, seat), work = Path.Combine(parent, token);
        Directory.CreateDirectory(work);
        string maps = scenario=="classic" ? assets : Path.Combine(assets,"maps",scenario);
        foreach (string file in new[]{"coop.map","keeps.txt","seed.txt"})
            File.Copy(Path.Combine(maps,file),Path.Combine(work,file),true);
        string runtime = Path.Combine(maps,"wide-runtime.bin");
        if (!File.Exists(runtime)) runtime = Path.Combine(assets,"wide-runtime.bin");
        File.Copy(runtime,Path.Combine(work,"wide-runtime.bin"),true);
        string alternate=Path.Combine(Path.GetDirectoryName(runtime),"wide-runtime-alt.bin");
        File.Copy(alternate,Path.Combine(work,"wide-runtime-alt.bin"),true);
        if (scenario!="classic") File.Copy(Path.Combine(maps,"landscape.txt"),Path.Combine(work,"landscape.txt"),true);
        string[] roster = File.ReadAllLines(Path.Combine(assets,"roster.txt"));
        if(scenario=="twinwall") {
            try { SteamWallArt.Prepare(work); }
            catch(Exception e) { Log.LogWarning("Could not read the installed wall art: "+e.Message); }
            string[] castles=frontierTeam!=null?new string[0]:new[]{"Warden Keep.aivjson","Kestrel Keep.aivjson","North Wing.aivjson","South Wing.aivjson"};
            for(int index=0;index<castles.Length;index++) {
                int line=1+index;
                roster[line]=roster[line].Split('\t')[0]+"\t"+Path.Combine(maps,castles[index]);
            }
        }
        if(frontierTeam!=null){
            var library=File.ReadAllLines(Path.Combine(assets,"frontier.txt")).ToDictionary(row=>
                Path.GetFileNameWithoutExtension(row.Split('\t')[0]),StringComparer.OrdinalIgnoreCase);
            for(int i=0;i<4;i++)roster[i+1]=library[frontierTeam[i]];
            File.WriteAllText(Path.Combine(work,"frontier-roster"),String.Join("\n",frontierTeam));
        }
        File.WriteAllLines(Path.Combine(work,"lords.txt"), roster.Select(row =>
            String.Join("\t",row.Split('\t').Select(p => Path.Combine(assets,p)).ToArray())).ToArray());
        string planId=WideDefences.Prepare(work,assets,solo);
        string saveDirectory=planId.Length==0?parent:Path.Combine(parent,planId);
        Directory.CreateDirectory(saveDirectory);
        File.WriteAllText(Path.Combine(work,"save-path.txt"), Path.Combine(saveDirectory,"six-keeps.sav"));
        SteamWideBridge bridge = null;
        try {
            string mode;
            if (solo) {
                File.Move(Path.Combine(work,"coop.map"),Path.Combine(work,"six-keeps.map"));
                mode = resume ? "continue" : "play";
            } else {
                bridge = new SteamWideBridge(socket);
                File.WriteAllLines(Path.Combine(work,"coop.txt"),new[]{seat.ToString(),"127.0.0.1",bridge.Port.ToString(),
                    token,resume?"resume":"new",bridge.Ticket,"steam"});
                mode = checking ? "coop-check" : "coop";
            }
            string log = Path.Combine(parent,"last-match.log");
            var launch = new ProcessStartInfo(Path.Combine(assets,"SixKeeps.exe"),
                    Q(Application.dataPath) + " " + Q(work) + " " + mode);
            launch.WorkingDirectory = work; launch.UseShellExecute = false; launch.CreateNoWindow = true;
            launch.EnvironmentVariables["COMPLUS_ZapDisable"] = "1";
            launch.RedirectStandardOutput = true; launch.RedirectStandardError = true;
            var process = new Process { StartInfo = launch };
            object gate = new object();
            File.WriteAllText(log,"");
            DataReceivedEventHandler line = delegate(object s, DataReceivedEventArgs e) {
                if (e.Data != null) lock (gate) { try { File.AppendAllText(log,e.Data + Environment.NewLine); } catch (IOException) {} }
            };
            process.OutputDataReceived += line; process.ErrorDataReceived += line;
            process.Start();
            children.Add(new Child { Bridge = bridge, Process = process, Work = work });
            process.BeginOutputReadLine(); process.BeginErrorReadLine();
            Say(solo ? "Solo 2v4 opened. The Captain commands your allied keep." :
                checking ? "Checking the two local Steam sockets…" : "Turn to the Six Keeps tactical window to play.");
        } catch { if (bridge != null) bridge.Dispose(); throw; }
    }

    // Exercise the actual Steam reliable transport with two independent native seats on one PC.
    void LocalCheck(bool load)
    {
        if (token.Length != 0) return;
        try {
            checking = true;
            Begin(Guid.NewGuid().ToString("N"),SteamUser.GetSteamID(),load);
            var a = new SteamNetworkingIdentity(); a.SetSteamID(SteamUser.GetSteamID());
            if (load) {
                listener = SteamNetworkingSockets.CreateListenSocketP2P(VirtualPort,0,null);
                if (listener == HSteamListenSocket.Invalid) throw new IOException("Could not open the Steam test listener.");
                localDial = SteamNetworkingSockets.ConnectP2P(ref a,VirtualPort,0,null);
                if (localDial == HSteamNetConnection.Invalid) throw new IOException("Could not dial the local Steam listener.");
                Say("Testing Steam listener and checkpoint…");
                return;
            }
            var b = a;
            HSteamNetConnection first, second;
            if (!SteamNetworkingSockets.CreateSocketPair(out first,out second,false,ref a,ref b))
                throw new IOException("Steam could not create the local test connections.");
            checkSockets.Add(first); checkSockets.Add(second);
            Launch(first,1); Launch(second,2);
        } catch (Exception e) { Finish(e.Message); }
    }

    void LaunchLocalPair()
    {
        if (!dialReady || !acceptedReady || children.Count != 0) return;
        Log.LogInfo("Steam ConnectP2P reached the lobby owner's listener and both connections are authenticated.");
        Launch(connection,1);
        Launch(localDial,2);
    }

    void Finish(string message)
    {
        bool clear = host && !checking && !solo && token.Length != 0 && lobbyId.m_SteamID != 0;
        foreach (var c in children) {
            if (c.Bridge != null) c.Bridge.Dispose();
            try {
                if (!c.Process.HasExited && !c.Process.WaitForExit(200)) c.Process.Kill();
                c.Process.WaitForExit(); c.Process.Dispose();
                Directory.Delete(c.Work,true);
            } catch (Exception e) { Log.LogWarning(e.Message); }
        }
        children.Clear();
        foreach (var socket in checkSockets) SteamNetworkingSockets.CloseConnection(socket,0,"Local check closed",false);
        checkSockets.Clear();
        if (localDial != HSteamNetConnection.Invalid) SteamNetworkingSockets.CloseConnection(localDial,0,"Test complete",false);
        localDial = HSteamNetConnection.Invalid; dialReady = acceptedReady = false;
        if (connection != HSteamNetConnection.Invalid) SteamNetworkingSockets.CloseConnection(connection,0,"Match closed",false);
        if (listener != HSteamListenSocket.Invalid) SteamNetworkingSockets.CloseListenSocket(listener);
        listener = HSteamListenSocket.Invalid; connection = HSteamNetConnection.Invalid;
        if (clear) SteamMatchmaking.SetLobbyData(lobbyId,StartKey,"");
        if (backgroundChanged) { Application.runInBackground = previousBackground; backgroundChanged = false; }
        token = ""; checking = false; solo = false; frontierTeam=null;
        if (message != null) Say(message);
    }
    void OnDestroy()
    {
        Finish(null);
        if (statusCallback != null) statusCallback.Dispose();
        Instance = null;
    }

    void OnGUI()
    {
        if (!marked) return;
        // The parchment is centered in the window; ultrawide screens have side bars.
        float contentWidth = Math.Min(Screen.width,Screen.height * 16f/9f);
        float panelWidth = Math.Min(410f,contentWidth * .30f);
        float center = Screen.width / 2f + contentWidth * .115f;
        GUILayout.BeginArea(new Rect(center-panelWidth/2f,Screen.height*.34f,panelWidth,145),GUI.skin.box);
        GUILayout.Label(notice);
        if (host && token.Length == 0) {
            if (soloAvailable) GUILayout.Label("The Captain will take your allied keep. Invite a friend to play co-op.");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(soloAvailable ? "Play with Captain (F9)" : "Start 2v4 (F9)")) HostStart(false);
            if (GUILayout.Button("Resume (F10)")) HostStart(true);
            GUILayout.EndHorizontal();
            if (Environment.GetCommandLineArgs().Contains("-sixKeepsTest")) {
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Test both seats (F11)")) LocalCheck(false);
                if (GUILayout.Button("Test checkpoint (F12)")) LocalCheck(true);
                GUILayout.EndHorizontal();
            }
        }
        GUILayout.EndArea();
    }

    [HarmonyPatch(typeof(FRONT_Multiplayer), "Update")]
    static class TrackSelectedMap
    {
        static void Postfix(FRONT_Multiplayer __instance, FileHeader ___selectedMPHeader)
        {
            frontLobby = __instance.currentLobby;
            selected = ___selectedMPHeader;
            if (Instance != null && Instance.soloAvailable && Instance.token.Length == 0 && frontLobby != null &&
                frontLobby.id == Instance.lobbyId && IsMap(frontLobby) && __instance.RefMultiplayerPlayButton != null &&
                !__instance.RefMultiplayerPlayButton.IsEnabled)
                __instance.RefMultiplayerPlayButton.IsEnabled = true;
        }
    }

    [HarmonyPatch(typeof(FRONT_Multiplayer), "ButtonClicked")]
    static class PlaySelectedMap
    {
        [HarmonyPriority(Priority.First)]
        static bool Prefix(FRONT_Multiplayer __instance,string param)
        {
            if (param != "Play" && param != "COOP_START") return true;
            var l = __instance.currentLobby;
            if (Instance == null || !IsMap(l) || !l.isHost || FRONT_Multiplayer.skirmishGame) return true;
            Instance.Poll();
            // The regular two-human path keeps the game's own ready checks.
            if (SteamMatchmaking.GetNumLobbyMembers(l.id) != 1) return true;
            Instance.HostStart(false);
            return false;
        }
    }

    [HarmonyPatch(typeof(Platform_Multiplayer), "HostStartGame")]
    static class StartSelectedMatch
    {
        static bool Prefix(Platform_Multiplayer __instance)
        {
            if (!IsMap(__instance.GetActiveLobby())) return true;
            if (Instance != null) { Instance.Poll(); Instance.HostStart(false); }
            return false;
        }
    }
}
