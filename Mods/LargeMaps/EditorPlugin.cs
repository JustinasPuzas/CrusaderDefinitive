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

[assembly: AssemblyFileVersion("0.2.0.0")]

[BepInPlugin("local.crusader.large-terrain", "Large terrain editor", "0.2.0")]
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
    private volatile bool undoRequested;
    private bool visible, confirmNew;
    private int newWorldWidth = 1600;
    private bool strokeActive;
    private int strokeAction = -1, lastAction = -1, lastX, lastY, lastSize;
    private bool dirty;
    private int originX = 400, originY = 400;
    private string path = "", notice = "";
    private string recoveryPath, projectFolder;
    private Rect panel = new Rect(12, 12, 680, 310);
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
        bool controlsVisible = editorActive && (visible || projectActive);
        Rect hitArea = visible ? panel : CollapsedPanel();
        bool hovered = hitArea.Contains(new Vector2(mouse.x, Screen.height - mouse.y));
        if (Input.GetMouseButtonDown(0)) pressedOnPanel = controlsVisible && hovered;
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
        panelHit = controlsVisible && (pressedOnPanel || hovered);
        if (undoRequested && !Rebuilding)
        {
            undoRequested = false;
            if (Active) Run(Undo);
        }
    }

    internal static bool OverControls()
    {
        return !ReferenceEquals(Instance, null) && Instance.panelHit;
    }

    private void OnGUI()
    {
        if (!InEditor) return;
        if (!visible)
        {
            if (!projectActive) return;
            string summary;
            lock (stateLock)
                summary = Rebuilding ? "Rebuilding native terrain window…" : notice.Length == 0 ?
                    "Terrain project active · " + lastStroke : notice;
            if (GUI.Button(CollapsedPanel(), summary + "\nOpen terrain controls (F8)")) visible = true;
            return;
        }
        panel.width = Mathf.Min(680, Screen.width);
        panel.height = Mathf.Min(310, Screen.height);
        Rect previous = panel;
        int width;
        lock (stateLock) width = Document == null ? newWorldWidth : Document.WorldWidth;
        panel = GUI.Window(GetInstanceID(), panel, DrawPanel, width + " terrain project — native 800 editor window   ·   Drag to move");
        panel.x = Mathf.Clamp(panel.x, 0, Screen.width - panel.width);
        panel.y = Mathf.Clamp(panel.y, 0, Screen.height - panel.height);
        if (panel.x != previous.x || panel.y != previous.y) positionChanged = true;
    }

    private Rect CollapsedPanel()
    {
        float width = Mathf.Min(680, Screen.width);
        return new Rect(Mathf.Clamp(panel.x, 0, Screen.width - width),
            Mathf.Clamp(panel.y, 0, Screen.height - 44), width, 44);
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
            int selectedWidth = GUILayout.Toolbar(newWorldWidth == 1600 ? 0 : 1, new string[] { "1600 terrain project", "3200 terrain project" }) == 0 ? 1600 : 3200;
            if (selectedWidth != newWorldWidth) { newWorldWidth = selectedWidth; confirmNew = false; }
            GUI.enabled = !EditorDirector.instance.mapChanged;
            if (GUILayout.Button(confirmNew ? "Confirm new terrain project" : "New terrain project"))
            {
                if (confirmNew) Run(delegate {
                    lock (stateLock)
                    {
                        Rebuilding = true; Document = new TerrainDocument(newWorldWidth);
                        originX = originY = newWorldWidth / 2 - 400;
                        dirty = true; projectActive = true;
                    }
                    Rebuild();
                });
                else confirmNew = true;
            }
            GUI.enabled = true;
            if (EditorDirector.instance.mapChanged) GUILayout.Label("Save the current map with the ordinary editor before starting or reopening a project.");
        }
        else
        {
            GUILayout.Label("Terrain and resource brushes · origin (" + originX + ", " + originY + ") · " + count + " brush applications" + (unsaved ? " · unsaved" : ""));
            GUILayout.BeginHorizontal();
            GUI.enabled = !Rebuilding;
            if (GUILayout.Button("West")) Pan(-200, 0);
            if (GUILayout.Button("East")) Pan(200, 0);
            if (GUILayout.Button("North")) Pan(0, -200);
            if (GUILayout.Button("South")) Pan(0, 200);
            if (GUILayout.Button("Centre")) Pan(document.WorldWidth / 2 - 400 - originX, document.WorldWidth / 2 - 400 - originY);
            if (GUILayout.Button("Save project")) Run(Save);
            GUI.enabled = true;
            GUILayout.EndHorizontal();
            GUILayout.Label("Visible global bounds (" + originX + "," + originY + ")–(" + (originX + 799) + "," + (originY + 799) + "). " + stroke);
            GUILayout.BeginHorizontal();
            lock (stateLock) GUI.enabled = !Rebuilding && document.CanUndo;
            if (GUILayout.Button("Undo last stroke")) Run(Undo);
            GUI.enabled = !Rebuilding;
            if (GUILayout.Button("Save and return to ordinary editor")) Run(ReturnToOrdinaryEditor);
            GUI.enabled = true;
            GUILayout.EndHorizontal();
        }
        path = GUILayout.TextField(path);
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Latest saved project")) Run(SelectLatest);
        GUI.enabled = !Rebuilding && (document != null || !EditorDirector.instance.mapChanged);
        if (GUILayout.Button("Reopen project")) Run(Open);
        GUI.enabled = !Rebuilding && document != null;
        if (GUILayout.Button("Export current 800 .map")) Run(delegate { ExportViewport(); });
        GUI.enabled = true;
        if (GUILayout.Button("Hide (F8)")) { visible = false; panelHit = false; }
        GUILayout.EndHorizontal();
        GUILayout.Label(Rebuilding ? "Rebuilding native terrain window…" : status.Length == 0 ? "Use the supported native terrain brushes. Export saves the current 800 window." : status);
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
        int maxOrigin;
        lock (stateLock) maxOrigin = Document.WorldWidth - 800;
        int nextX = Math.Max(0, Math.Min(maxOrigin, originX + dx));
        int nextY = Math.Max(0, Math.Min(maxOrigin, originY + dy));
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
            EndStrokeLocked();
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
            EndStrokeLocked();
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

    private string ExportViewport()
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
        return output;
    }

    private void ReturnToOrdinaryEditor()
    {
        Save();
        string output = ExportViewport();
        Detach();
        GameData.Instance.currentFileName = Path.GetFileNameWithoutExtension(output);
        E.SetUTF8MapName(Path.GetFileName(output));
        HUD_LoadSaveRequester.ClearSavedName(Path.GetFileNameWithoutExtension(output));
        EditorDirector.instance.mapChanged = false;
        visible = true;
        lock (stateLock) notice = "Project saved. Editing exported 800 map " + Path.GetFileName(output);
    }

    private void Undo()
    {
        bool changed;
        lock (stateLock)
        {
            EndStrokeLocked();
            changed = Document.Undo();
            if (changed) { dirty = true; Rebuilding = true; }
            else notice = "There is no stroke to undo in this session.";
        }
        if (changed) Rebuild();
    }

    private void Open()
    {
        TerrainDocument reopened = TerrainDocument.Load(Path.GetFullPath(path));
        lock (stateLock)
        {
            if (Document != null && dirty) SaveRecoveryLocked();
            Rebuilding = true;
            if (Document == null || Document.WorldWidth != reopened.WorldWidth)
                originX = originY = reopened.WorldWidth / 2 - 400;
            Document = reopened;
            strokeActive = false; strokeAction = lastAction = -1;
            originX = Math.Max(0, Math.Min(reopened.WorldWidth - 800, originX));
            originY = Math.Max(0, Math.Min(reopened.WorldWidth - 800, originY));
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
            if (!TerrainDocument.SupportsAction(item))
            {
                notice = "This tool is unavailable in terrain projects. Use the supported ground, water, resource or tree brushes.";
                return false;
            }
            // Hover previews never enter the document. The native palette uses
            // size zero for previews, independent of the selected brush size.
            if (preview || mouseState == 0) return true;
            if (mouseState == 3)
            {
                EndStrokeLocked();
                return false;
            }
            if (mouseState != 1 && mouseState != 2) return false;
            if (size < 1 || size > 9)
            {
                notice = "Choose one of the standard native brush sizes.";
                return false;
            }
            int worldX = originX + x, worldY = originY + y;
            if (!TerrainDocument.CanStampInView(item, x, y, size))
            {
                notice = "Pan the editor window so the entire brush fits inside its edge.";
                return false;
            }
            if (!Document.CanStamp(item, worldX, worldY, size))
            {
                notice = "The entire brush must fit inside the " + Document.WorldWidth + " terrain diamond.";
                return false;
            }
            if (mouseState == 1 || !strokeActive || strokeAction != item)
            {
                EndStrokeLocked();
                Document.BeginStroke();
                strokeActive = true;
                strokeAction = item;
                lastAction = -1;
            }
            if (lastAction == item && lastX == worldX && lastY == worldY && lastSize == size)
                return false;
            try { Document.Add(item, worldX, worldY, size); }
            catch (InvalidOperationException error) { notice = error.Message; return false; }
            lastAction = item; lastX = worldX; lastY = worldY; lastSize = size;
            dirty = true;
            lastStroke = "Last stroke (" + worldX + ", " + worldY + ").";
            notice = "";
            return true;
        }
    }

    private void EndStrokeLocked()
    {
        if (strokeActive && Document != null) Document.EndStroke();
        strokeActive = false;
        strokeAction = lastAction = -1;
    }

    internal void UnsupportedTool(string message)
    {
        lock (stateLock) notice = message;
    }

    internal void RequestUndo() { undoRequested = true; }

    // Call only with stateLock held. This path performs file I/O exclusively.
    private void SaveRecoveryLocked()
    {
        EndStrokeLocked();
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
            EndStrokeLocked();
            projectActive = false;
            undoRequested = false;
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
    private static bool Prefix()
    {
        if (!LargeTerrainToolbar.Active) return true;
        LargeTerrainToolbar.Instance.UnsupportedTool("Change project size by creating a new 1600 or 3200 project in the terrain controls.");
        return false;
    }
}

[HarmonyPatch(typeof(E), "StartMapperItem")]
internal static class SelectLargeTerrainBrush
{
    private static bool Prefix(int item, ref int __result)
    {
        if (!LargeTerrainToolbar.Active || LargeTerrainToolbar.Instance.Rebuilding || item == 0 || TerrainDocument.SupportsAction(item)) return true;
        LargeTerrainToolbar.Instance.UnsupportedTool("This tool cannot be saved in a terrain project. Use land, grass, dirt, rivers, stone, iron, trees or scrub; save and return for other tools.");
        __result = -1;
        return false;
    }
}

[HarmonyPatch(typeof(E), "DeleteBuilding")]
internal static class KeepLargeTerrainDeletionInHistory
{
    private static bool Prefix()
    {
        if (!LargeTerrainToolbar.Active) return true;
        LargeTerrainToolbar.Instance.UnsupportedTool("Use Undo last stroke in terrain controls. Save and return to the ordinary editor to use deletion tools.");
        return false;
    }
}

[HarmonyPatch(typeof(E), "GameAction", new Type[] { typeof(Enums.GameActionCommand), typeof(int), typeof(int), typeof(int) })]
internal static class GuardLargeTerrainGameActions
{
    private static bool Prefix(Enums.GameActionCommand command, ref int __result)
    {
        if (!LargeTerrainToolbar.Active) return true;
        if (command == Enums.GameActionCommand.Undo)
        {
            LargeTerrainToolbar.Instance.RequestUndo();
            __result = 0;
            return false;
        }
        if ((int)command < 2000 || (int)command > 2025) return true;
        LargeTerrainToolbar.Instance.UnsupportedTool("Scenario settings belong to the exported 800 map. Save and return to the ordinary editor before editing them.");
        __result = 0;
        return false;
    }
}

[HarmonyPatch]
internal static class KeepLargeTerrainMapConfiguration
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(E), "EditorChangeMap_Mode");
        yield return AccessTools.Method(typeof(E), "EditorChangeMap_GameType");
        yield return AccessTools.Method(typeof(E), "EditorChangeMap_KotH");
    }

    private static bool Prefix(ref int __result)
    {
        if (!LargeTerrainToolbar.Active) return true;
        LargeTerrainToolbar.Instance.UnsupportedTool("Save and return to the ordinary editor to change game mode or scenario settings.");
        __result = -1;
        return false;
    }
}

[HarmonyPatch(typeof(E), "PlaceMapperItem")]
internal static class RecordLargeTerrainBrush
{
    private static bool Prefix(int item, int x, int y, ref int size, int mouseState, bool constructingOnly)
    {
        if (!LargeTerrainToolbar.Active) return true;
        if (!constructingOnly && size == 0 && TerrainDocument.SupportsAction(item)) size = 1;
        return LargeTerrainToolbar.Instance.Record(item, x, y, size, mouseState, constructingOnly);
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
