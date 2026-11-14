using System;
using System.IO;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using BepInEx;
using HarmonyLib;
using UnityEngine;
using CrusaderDE;
using E = EngineInterface;

[BepInPlugin("local.crusader.large-terrain", "Large terrain editor", "0.1.2")]
public sealed class LargeTerrainPlugin : BaseUnityPlugin
{
    internal static bool Ready;
    private void Awake()
    {
        string native = Path.Combine(Application.dataPath, "Plugins/x86_64/CrusaderDE.dll");
        using (var stream = File.OpenRead(native))
        using (var hash = SHA256.Create())
        {
            string value = BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
            if (value != "fbcb93195fc7efca9bdac5204852efdd76f9818f59a6711750d77c9cef2831e2")
            {
                Logger.LogWarning("Large terrain editor requires Crusader DE 2.8.2.");
                return;
            }
        }
        new Harmony("local.crusader.large-terrain").PatchAll(typeof(LargeTerrainPlugin).Assembly);
        Ready = true;
        Logger.LogInfo("Large terrain editor ready. Press F8 in the map editor.");
    }
}

// Both new and reopened editor maps call this after the game sets up its HUD.
// MainViewModel.Instance constructs the frontend if read during the splash screen.
[HarmonyPatch(typeof(EditorDirector), "InitEditorMode")]
internal static class AttachLargeTerrainToolbar
{
    private static void Postfix(EditorDirector __instance)
    {
        if (LargeTerrainPlugin.Ready && __instance.GetComponent<LargeTerrainToolbar>() == null)
            __instance.gameObject.AddComponent<LargeTerrainToolbar>();
    }
}

public sealed class LargeTerrainToolbar : MonoBehaviour
{
    internal static LargeTerrainToolbar Instance;
    private readonly object stateLock = new object();
    private TerrainDocument Document;
    internal volatile bool Rebuilding;
    private bool replayQueued, drainReplay, internalStop;
    private int generation;
    private volatile bool projectActive, editorActive, panelHit;
    private bool visible, confirmNew;
    private bool dirty;
    private int originX = 400, originY = 400;
    private string path = "", notice = "";
    private string recoveryPath, projectFolder;
    private Rect panel = new Rect(12, 12, 680, 258);
    private const string PanelX = "LargeTerrain.Toolbar.X", PanelY = "LargeTerrain.Toolbar.Y";
    private const float TitleHeight = 24;
    private bool pressedOnPanel, positionChanged;
    private string lastStroke = "";

    internal static bool Active
    {
        get { return !ReferenceEquals(Instance, null) && Instance.projectActive && Instance.editorActive; }
    }

    private static bool InEditor
    {
        get { return FatControler.currentScene == Enums.SceneIDS.ActualMainGame &&
                     EditorDirector.instance != null && MainViewModel.Instance.IsMapEditorMode; }
    }

    private void Awake()
    {
        Instance = this;
        panel.x = PlayerPrefs.GetFloat(PanelX, panel.x);
        panel.y = PlayerPrefs.GetFloat(PanelY, panel.y);
        string folder = Path.Combine(ConfigSettings.GetUserMapsPath(), "LargeTerrain");
        projectFolder = folder;
        recoveryPath = Path.Combine(folder, "Recovery.clterrain");
        path = Path.Combine(folder, "Terrain-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".clterrain");
    }

    private void Update()
    {
        // The simulation invokes the brush prefixes on its own thread. Cache
        // Unity state here so those prefixes only read ordinary CLR fields.
        editorActive = InEditor;
        if (Input.GetKeyDown(KeyCode.F8) && editorActive) visible = !visible;
        Vector3 mouse = Input.mousePosition;
        bool hovered = panel.Contains(new Vector2(mouse.x, Screen.height - mouse.y));
        if (Input.GetMouseButtonDown(0)) pressedOnPanel = visible && editorActive && hovered;
        if (!Input.GetMouseButton(0))
        {
            pressedOnPanel = false;
            if (positionChanged)
            {
                PlayerPrefs.SetFloat(PanelX, panel.x);
                PlayerPrefs.SetFloat(PanelY, panel.y);
                PlayerPrefs.Save();
                positionChanged = false;
            }
        }
        panelHit = visible && editorActive && (pressedOnPanel || hovered);
    }

    internal static bool OverControls()
    {
        return !ReferenceEquals(Instance, null) && Instance.panelHit;
    }

    private void OnGUI()
    {
        if (!visible || !InEditor) return;
        panel.width = Mathf.Min(680, Screen.width);
        panel.height = Mathf.Min(258, Screen.height);
        Rect previous = panel;
        panel = GUI.Window(GetInstanceID(), panel, DrawPanel, "1600 terrain project — native 800 editor window   ·   Drag to move");
        panel.x = Mathf.Clamp(panel.x, 0, Screen.width - panel.width);
        panel.y = Mathf.Clamp(panel.y, 0, Screen.height - panel.height);
        if (panel.x != previous.x || panel.y != previous.y) positionChanged = true;
    }

    private void DrawPanel(int windowID)
    {
        // Snapshot simulation-owned text and flags. Do not hold this lock while
        // issuing Unity or native engine calls from the main thread.
        TerrainDocument document;
        string status, stroke;
        bool unsaved;
        int count;
        lock (stateLock)
        {
            document = Document; status = notice; stroke = lastStroke;
            unsaved = dirty; count = document == null ? 0 : document.Count;
        }
        GUILayout.BeginArea(new Rect(6, TitleHeight, panel.width - 12, panel.height - TitleHeight));
        if (document == null)
        {
            GUILayout.Label("Creates a flat project and replaces this editor view. Save your current map first.");
            GUI.enabled = !EditorDirector.instance.mapChanged;
            if (GUILayout.Button(confirmNew ? "Confirm new terrain project" : "New terrain project"))
            {
                if (confirmNew) Run(delegate {
                    lock (stateLock) { Rebuilding = true; Document = new TerrainDocument(); dirty = true; projectActive = true; }
                    Rebuild();
                });
                else confirmNew = true;
            }
            GUI.enabled = true;
            if (EditorDirector.instance.mapChanged) GUILayout.Label("Save the current map with the ordinary editor before starting or reopening a project.");
        }
        else
        {
            GUILayout.Label("Single tile grass and dirt · origin (" + originX + ", " + originY + ") · " + count + " painted tiles" + (unsaved ? " · unsaved" : ""));
            GUILayout.BeginHorizontal();
            GUI.enabled = !Rebuilding;
            if (GUILayout.Button("West")) Pan(-200, 0);
            if (GUILayout.Button("East")) Pan(200, 0);
            if (GUILayout.Button("North")) Pan(0, -200);
            if (GUILayout.Button("South")) Pan(0, 200);
            if (GUILayout.Button("Centre")) Pan(400 - originX, 400 - originY);
            if (GUILayout.Button("Save project")) Run(Save);
            GUI.enabled = true;
            GUILayout.EndHorizontal();
            GUILayout.Label("Visible global bounds (" + originX + "," + originY + ")–(" + (originX + 799) + "," + (originY + 799) + "). " + stroke);
        }
        path = GUILayout.TextField(path);
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Latest saved project")) Run(SelectLatest);
        GUI.enabled = !Rebuilding && (document != null || !EditorDirector.instance.mapChanged);
        if (GUILayout.Button("Reopen project")) Run(Open);
        GUI.enabled = !Rebuilding && document != null;
        if (GUILayout.Button("Export current 800 .map")) Run(ExportViewport);
        GUI.enabled = true;
        if (GUILayout.Button("Hide (F8)")) { visible = false; panelHit = false; }
        GUILayout.EndHorizontal();
        GUILayout.Label(Rebuilding ? "Rebuilding native terrain window…" : status.Length == 0 ? "Use the smallest grass and dirt brushes. Save and reopen the .clterrain project here." : status);
        GUILayout.EndArea();
        GUI.DragWindow(new Rect(0, 0, panel.width, TitleHeight));
    }

    private void Run(Action action)
    {
        try { action(); }
        catch (Exception error) { lock (stateLock) notice = error.Message; Debug.LogError(error); }
    }

    private void Pan(int dx, int dy)
    {
        int nextX = Math.Max(0, Math.Min(800, originX + dx));
        int nextY = Math.Max(0, Math.Min(800, originY + dy));
        if (nextX == originX && nextY == originY) return;
        Run(delegate {
            lock (stateLock) { Rebuilding = true; originX = nextX; originY = nextY; }
            Rebuild();
        });
    }

    private void Rebuild()
    {
        TerrainDocument document;
        lock (stateLock)
        {
            Rebuilding = true;
            replayQueued = false;
            generation++;
            document = Document;
        }
        try
        {
            internalStop = true;
            try { EditorDirector.instance.stopGameSim(); }
            finally { internalStop = false; }
            MainViewModel.Instance.InitNewScene(Enums.SceneIDS.MapEditor);
            EditorDirector.instance.createNewMap(800, Enums.GameModes.BUILD, false);
            Director.instance.stopSimThread();
            lock (stateLock)
            {
                document.BeginReplay(originX, originY);
                drainReplay = false;
                replayQueued = true;
                notice = "Window rebuilt from the terrain project.";
            }
            Director.instance.startSimThread();
            // Only project strokes are persisted. A native 800 save would contain
            // the current window and cannot represent the continuous project.
            EditorDirector.instance.mapChanged = false;
        }
        catch { lock (stateLock) { Rebuilding = false; replayQueued = false; } throw; }
    }

    private void Save()
    {
        if (!path.EndsWith(".clterrain", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Use a .clterrain project filename.");
        string target = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(target));
        lock (stateLock)
        {
            if (Document == null) return;
            Document.Save(target);
            dirty = false;
            notice = "Saved " + Path.GetFileName(path);
        }
    }

    private void SelectLatest()
    {
        string latest = null;
        DateTime newest = DateTime.MinValue;
        if (Directory.Exists(projectFolder))
        {
            foreach (string candidate in Directory.GetFiles(projectFolder, "*.clterrain"))
            {
                DateTime modified = File.GetLastWriteTimeUtc(candidate);
                if (latest == null || modified > newest) { latest = candidate; newest = modified; }
            }
        }
        if (latest == null) throw new IOException("No terrain projects have been saved yet.");
        path = latest;
        lock (stateLock) notice = "Selected " + Path.GetFileName(path) + ". Click Reopen project.";
    }

    private void ExportViewport()
    {
        string title = Path.GetFileNameWithoutExtension(path) + "-view-" + originX + "-" + originY + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        string output = Path.Combine(ConfigSettings.GetUserMapsPath(), title + ".map");
        Vector2Int screen = CameraControls2D.instance.getScreenXYForSaveCentring(
            (int)((float)(Screen.width / 64) / PerfectPixelWithZoom.instance.getZoom()),
            (int)((float)(Screen.height / 16) / PerfectPixelWithZoom.instance.getZoom()));
        int centreX = -1, centreY = -1;
        GameMap.instance.getRotationCentre(ref centreX, ref centreY);
        if (!E.SaveSaveGame(output, screen.x, screen.y, centreX, centreY, false, false, true))
            throw new IOException("The engine could not export this window.");
        lock (stateLock) notice = "Exported current 800 window as " + Path.GetFileName(output);
    }

    private void Open()
    {
        TerrainDocument reopened = TerrainDocument.Load(Path.GetFullPath(path));
        lock (stateLock)
        {
            if (Document != null && dirty) SaveRecoveryLocked();
            Rebuilding = true;
            Document = reopened;
            dirty = false;
            projectActive = true;
        }
        Rebuild();
        lock (stateLock) notice = "Reopened " + Path.GetFileName(path);
    }

    internal bool Record(int item, int x, int y, int size, int mouseState, bool preview)
    {
        lock (stateLock)
        {
            if (Document == null || !projectActive) return true;
            if (panelHit || Rebuilding) return false;
            if (item != 18 && item != 19)
            {
                notice = "This project currently supports the grass and dirt brushes.";
                return false;
            }
            if (size != 1)
            {
                notice = "Select the smallest brush. This terrain project paints one tile at a time.";
                return false;
            }
            if (preview || mouseState == 0 || mouseState == 3) return true;
            if (mouseState != 1 && mouseState != 2) return false;
            int worldX = originX + x, worldY = originY + y;
            if (!TerrainDocument.IsViewEditable(x, y) || !Document.IsEditable(worldX, worldY))
            {
                notice = "This position falls outside the 1600 diamond.";
                return false;
            }
            Document.Add(item, worldX, worldY, size);
            dirty = true;
            lastStroke = "Last stroke (" + worldX + ", " + worldY + ").";
            notice = "";
            return true;
        }
    }

    // Call only with stateLock held. This path performs file I/O exclusively.
    private void SaveRecoveryLocked()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(recoveryPath));
        Document.Save(recoveryPath);
        dirty = false;
    }

    internal void Detach()
    {
        if (internalStop) return;
        lock (stateLock)
        {
            if (Document == null) return;
            if (dirty) SaveRecoveryLocked();
            projectActive = false;
            replayQueued = false;
            Rebuilding = false;
            generation++;
            Document = null;
            notice = "Project detached. Reopen its .clterrain file to continue.";
        }
    }

    internal void SaveFromOrdinaryMenu() { Run(Save); }
    private void OnApplicationQuit()
    {
        Run(delegate { lock (stateLock) { if (Document != null && dirty) SaveRecoveryLocked(); } });
    }

    internal void CompletedTick()
    {
        TerrainDocument document;
        int currentGeneration;
        lock (stateLock)
        {
            if (!replayQueued) return;
            if (drainReplay)
            {
                replayQueued = false;
                Rebuilding = false;
                return;
            }
            document = Document;
            currentGeneration = generation;
        }
        try
        {
            // The hook executes with the engine lock already held. Keep the
            // state lock released while the backend enqueues native commands.
            bool complete = document.ReplayBatch();
            lock (stateLock)
            {
                if (generation == currentGeneration && replayQueued && complete) drainReplay = true;
            }
        }
        catch (Exception error)
        {
            lock (stateLock)
            {
                if (generation != currentGeneration) return;
                notice = "Terrain rebuild failed: " + error.Message;
                replayQueued = false;
                Rebuilding = false;
            }
        }
    }
}

[HarmonyPatch(typeof(E), "run")]
internal static class ReplayLargeTerrainBatch
{
    // run() can return before DLL_RunTick if no free buffer exists. Insert the
    // callback immediately after the actual native call, preserving its int
    // return value on the evaluation stack for the original following stloc.
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo nativeTick = AccessTools.Method(typeof(E), "DLL_RunTick");
        MethodInfo completed = AccessTools.Method(typeof(ReplayLargeTerrainBatch), "CompletedNativeTick");
        bool found = false;
        foreach (CodeInstruction instruction in instructions)
        {
            yield return instruction;
            if (instruction.Calls(nativeTick))
            {
                found = true;
                yield return new CodeInstruction(OpCodes.Call, completed);
            }
        }
        if (!found) throw new InvalidOperationException("Cannot locate the supported native tick call.");
    }

    private static void CompletedNativeTick()
    {
        LargeTerrainToolbar toolbar = LargeTerrainToolbar.Instance;
        if (!ReferenceEquals(toolbar, null)) toolbar.CompletedTick();
    }
}

[HarmonyPatch(typeof(EditorDirector), "changeMapSize")]
internal static class KeepLargeTerrainWindowSize
{
    private static bool Prefix() { return !LargeTerrainToolbar.Active; }
}

[HarmonyPatch(typeof(E), "PlaceMapperItem")]
internal static class RecordLargeTerrainBrush
{
    private static bool Prefix(int item, int x, int y, int size, int mouseState, bool constructingOnly)
    {
        return !LargeTerrainToolbar.Active || LargeTerrainToolbar.Instance.Record(item, x, y, size, mouseState, constructingOnly);
    }
}

[HarmonyPatch(typeof(EditorDirector), "performEditorClick")]
internal static class IgnoreLargeTerrainToolbarClick
{
    private static bool Prefix(ref bool __result)
    {
        if (!LargeTerrainToolbar.OverControls()) return true;
        __result = true;
        return false;
    }
}

[HarmonyPatch(typeof(EditorDirector), "performEditorConstantAction")]
internal static class IgnoreLargeTerrainToolbarDrag
{
    private static bool Prefix(ref bool __result)
    {
        if (!LargeTerrainToolbar.OverControls()) return true;
        __result = true;
        return false;
    }
}

[HarmonyPatch(typeof(HUD_IngameMenu), "SaveMapEditor")]
internal static class SaveLargeTerrainProject
{
    private static bool Prefix()
    {
        if (!LargeTerrainToolbar.Active) return true;
        LargeTerrainToolbar.Instance.SaveFromOrdinaryMenu();
        return false;
    }
}

[HarmonyPatch(typeof(EditorDirector), "stopGameSim")]
internal static class DetachLargeTerrainProject
{
    private static void Prefix()
    {
        if (!ReferenceEquals(LargeTerrainToolbar.Instance, null)) LargeTerrainToolbar.Instance.Detach();
    }
}
