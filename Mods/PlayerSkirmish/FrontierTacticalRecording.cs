using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Crusader.Game;
using E = EngineInterface;

public sealed unsafe partial class Captain
{
    // The native coordinate array is fixed by the pinned GameWorld API. A map's
    // display name is independent of its loaded extent and coordinate stride.
    private static readonly string replayBuild = System.Diagnostics.FileVersionInfo.GetVersionInfo(typeof(Captain).Assembly.Location).FileVersion ?? "development";
    private bool replayWorldPublisher = true;
    private int replayBattlefieldSeat, replayLoadedSize = GameWorld.NativeWidth;
    private string replayMatchId;
    internal string RecordingMatchId {get {return replayMatchId;}}
    private int replayStep, replayNativeTick, lastTacticalTick = -1;
    private readonly List<int[]> replayClockMap = new List<int[]>();
    private readonly List<int[]> terrainRuns = new List<int[]>(), terrainCoverage = new List<int[]>();
    private readonly Dictionary<int,string> terrainRowSignatures = new Dictionary<int,string>();
    private readonly List<TacticalChunk> tacticalChunks = new List<TacticalChunk>();
    private readonly List<RecordingGap> tacticalGaps = new List<RecordingGap>();
    private Dictionary<uint,long[]> tacticalLastUnits = new Dictionary<uint,long[]>();
    private long tacticalRecords;
    private readonly int[] replayEnemyMasks = new int[9];
    private const int TacticalRecordBudget = 400000;
    private sealed class RecordingGap { public int start, end; public string reason; }
    private sealed class TacticalChange { public int tick; public long[][] upsert; public uint[] removed; }
    private sealed class TacticalChunk
    {
        public int tick;
        public long[][] units;
        internal readonly List<TacticalChange> samples = new List<TacticalChange>();
    }

    internal void ConfigureRecording(string session, int battlefieldSeat, int loadedSize)
    {
        replayMatchId = String.IsNullOrWhiteSpace(session) ? Guid.NewGuid().ToString("N") : session;
        replayBattlefieldSeat = battlefieldSeat > 0 ? battlefieldSeat : seat;
        replayWorldPublisher = replayBattlefieldSeat == seat;
        replayLoadedSize = loadedSize;
    }

    internal void SetRecordingClock(int step, int nativeTick)
    {
        replayStep = step;
        replayNativeTick = nativeTick;
        if (!recordMatch) return;
        if (replayClockMap.Count == 0 ||
            replayClockMap[replayClockMap.Count - 1][1] - replayClockMap[replayClockMap.Count - 1][0] != nativeTick - step)
            replayClockMap.Add(new[] { step, nativeTick });
    }

    internal void ObserveRecordingStep(int step, E.PlayStateReturnData* hud, Battlefield board, bool finalCensus = false)
    {
        SetRecordingClock(step, hud->game_time);
        if (!recordMatch) return;
        try {
            ObserveReplayEconomy(hud);
            if (replayWorldPublisher && (finalCensus || lastTacticalTick < 0 || replayNativeTick - lastTacticalTick >= 20)) {
                for(int owner=1;owner<=8;owner++) {
                    int mask=0;
                    for(int other=1;other<=8;other++)
                        if(owner!=other && (hud->teams[owner-1]==0 || hud->teams[owner-1]!=hud->teams[other-1]))mask|=1<<other;
                    replayEnemyMasks[owner]=mask;
                }
                RecordTactical(board, finalCensus);
            }
        } catch (Exception error) {
            // Recording is observational. Bad data or a full managed buffer must
            // not interrupt controller orders or the native clock protocol.
            AddTacticalGap(replayNativeTick, replayNativeTick, "Observation unavailable: " + error.GetType().Name);
        }
    }

    internal void RecordReplayCheckpoint(int step, E.PlayStateReturnData* hud, Battlefield board, bool final)
    {
        if(!recordMatch)return;
        try {
            SetRecordingClock(step,hud->game_time);
            if(final)ObserveReplayEconomy(hud,true);
            if(step==1 || step%100==0 || final)RecordConstruction(step,board);
            if(step==1 || step%600==0 || final)Capture(step,hud,board);
        } catch(Exception error) {
            AddTacticalGap(hud->game_time,hud->game_time,"Checkpoint unavailable: "+error.GetType().Name);
        }
    }

    private object RecordingMapInfo()
    {
        var rows = new List<int[]>();
        int min = Math.Max(0, mapMin), max = Math.Min(GameWorld.NativeWidth, mapMax);
        for (int y = min; y < max; y++) {
            int wing = Math.Min(y + 1, GameWorld.NativeWidth - y);
            int left = Math.Max(min, GameWorld.NativeWidth / 2 - wing);
            int right = Math.Min(max, GameWorld.NativeWidth / 2 + wing);
            if (right > left) rows.Add(new[] { y, left, right });
        }
        return new { width = GameWorld.NativeWidth, height = GameWorld.NativeWidth,
            loadedSize = replayLoadedSize, playableRows = rows.ToArray(),
            footprintSource = "Expected native isometric diamond clipped to the loaded extent; terrain coverage confirms successful tile observations" };
    }

    private static long[] TacticalUnit(Soldier unit)
    {
        return new long[] { unit.Owner, unit.Type, unit.X, unit.Y, unit.Serial,
            unit.Health, unit.MaxHealth, unit.Elevation };
    }

    private void RecordTactical(Battlefield board, bool finalCensus)
    {
        int tick = replayNativeTick;
        var observed = board.Army(true).Where(u => u.Owner >= 1 && u.Owner <= 8 && !(OnlineBuildUp && u.Type != LordChimp)).ToList();
        var chunk = tacticalChunks.LastOrDefault();
        bool keyframe = finalCensus || chunk == null || tick - chunk.tick >= 1200;
        bool worldSample = keyframe || lastTacticalTick < 0 || tick / 100 != lastTacticalTick / 100;
        // A coarse spatial index keeps this scan linear in the unit count. Teams
        // use the actual HUD allegiance through the controller's opponent set.
        var bins = new Dictionary<int,int>();
        foreach (var u in observed) {
            int cell = (u.X / 32) * 32 + u.Y / 32, owners;
            bins.TryGetValue(cell, out owners);
            bins[cell] = owners | (1 << u.Owner);
        }
        var next = new Dictionary<uint,long[]>(tacticalLastUnits);
        var live = new HashSet<uint>();
        var changed = new List<long[]>();
        foreach (var unit in observed) {
            live.Add(unit.Serial);
            bool engaged = false;
            for (int dx = -1; dx <= 1 && !engaged; dx++) for (int dy = -1; dy <= 1 && !engaged; dy++) {
                int owners;
                if (bins.TryGetValue((unit.X / 32 + dx) * 32 + unit.Y / 32 + dy, out owners))
                    engaged = (owners & replayEnemyMasks[unit.Owner]) != 0;
            }
            long[] old;
            if (!keyframe && !worldSample && !engaged && tacticalLastUnits.ContainsKey(unit.Serial)) continue;
            var row = TacticalUnit(unit);
            if (keyframe || !tacticalLastUnits.TryGetValue(unit.Serial, out old) || !row.SequenceEqual(old)) changed.Add(row);
            next[unit.Serial] = row;
        }
        var removed = tacticalLastUnits.Keys.Where(id => !live.Contains(id)).ToArray();
        foreach (uint id in removed) next.Remove(id);
        if (keyframe) {
            chunk = new TacticalChunk { tick = tick, units = observed.Select(TacticalUnit).ToArray() };
            tacticalChunks.Add(chunk);
            tacticalRecords += chunk.units.Length;
            next = chunk.units.ToDictionary(u => (uint)u[4]);
        } else if (changed.Count > 0 || removed.Length > 0) {
            chunk.samples.Add(new TacticalChange { tick = tick, upsert = changed.ToArray(), removed = removed });
            tacticalRecords += changed.Count + removed.Length;
        }
        tacticalLastUnits = next;
        lastTacticalTick = tick;
        BoundTacticalHistory();
    }

    private void AddTacticalGap(int start, int end, string reason)
    {
        if (tacticalGaps.Count > 0) {
            var prior = tacticalGaps[tacticalGaps.Count - 1];
            if (prior.reason == reason && start <= prior.end + 1) { prior.end = Math.Max(end, prior.end); return; }
        }
        tacticalGaps.Add(new RecordingGap { start = start, end = end, reason = reason });
    }

    private void BoundTacticalHistory()
    {
        while(tacticalRecords>TacticalRecordBudget) {
            var latest=tacticalChunks[tacticalChunks.Count-1];
            var old=tacticalChunks.FirstOrDefault(c=>c!=latest && c.samples.Count>0);
            if(old!=null) {
                int next=tacticalChunks[tacticalChunks.IndexOf(old)+1].tick;
                tacticalRecords-=old.samples.Sum(change=>(long)change.upsert.Length+change.removed.Length);
                old.samples.Clear();
                AddTacticalGap(old.tick+1,next-1,"Intermediate tactical detail thinned to keep the recording bounded");
                continue;
            }
            if(tacticalChunks.Count>2) {
                old=tacticalChunks[1];
                tacticalRecords-=old.units.Length;
                tacticalChunks.RemoveAt(1);
                AddTacticalGap(old.tick,tacticalChunks[1].tick-1,"Older tactical keyframe thinned to keep the recording bounded");
                continue;
            }
            // A single busy interval may fill the budget before its next regular
            // keyframe. Promote the exact current census to a fresh anchor before
            // removing intermediate deltas, retaining both first and newest views.
            if(latest.samples.Count==0)break;
            int gapStart=latest.tick;
            tacticalRecords-=latest.samples.Sum(change=>(long)change.upsert.Length+change.removed.Length);
            latest.samples.Clear();
            var current=tacticalLastUnits.Values.ToArray();
            if(tacticalChunks.Count==1) {
                tacticalChunks.Add(new TacticalChunk{tick=replayNativeTick,units=current});
                tacticalRecords+=current.Length;
                gapStart++;
            } else {
                tacticalRecords-=latest.units.Length;
                latest.tick=replayNativeTick;
                latest.units=current;
                tacticalRecords+=current.Length;
            }
            AddTacticalGap(gapStart,replayNativeTick-1,"Busy tactical interval thinned to keep the recording bounded");
        }
    }

    internal delegate bool TerrainTileReader(int x, int y, out E.LogicDebugInfo tile);
    private static readonly TerrainTileReader NativeTerrainTileReader = GameWorld.TryReadTile;

    private const int TerrainCodeUnobserved = -1;
    private const int TerrainCodeOpen = 0;
    private const int TerrainCodeBlocked = 1;
    private const int TerrainCodeFertile = 2;
    private const int TerrainCodeStone = 3;
    private const int TerrainCodeIron = 4;
    private const int TerrainCodeTrees = 5;
    private const int TerrainCodeBuilding = 6;
    private const int TerrainCodeMasonry = 7;
    private const int TerrainCodeMoat = 8;
    private const int TerrainCodeWater = 9;
    private const int TerrainCodePitch = 10;

    // Native Crusader DE 2.8.2 logic_layer terrain flags:
    // Sea (MAPPER_SEA=4 -> 0x1), Cliff (MAPPER_ROCKY=10 -> 0x80), Stone (MAPPER_BOULDERS=12 -> 0x20000),
    // Iron (MAPPER_IRON=16 -> 0x80000), River (MAPPER_RIVER=14 -> 0x100000), Ford (MAPPER_FORD=15 -> 0x200000),
    // Marsh (MAPPER_MARSH=17 -> 0x20000000), Moat (MAPPER_DUGMOAT=45 -> 0x40000000), Pitch oil (MAPPER_OIL=49 -> 0x80000000).
    private const int TerrainSeaFlag = 0x00000001;
    private const int TerrainCliffFlag = 0x00000080;
    private const int TerrainRiverFlag = 0x00100000;
    private const int TerrainFordFlag = 0x00200000;
    private const int TerrainMarshFlag = 0x20000000;
    private const int TerrainPitchFlag = unchecked((int)0x80000000);
    private const int TerrainNaturalWaterFlags = TerrainSeaFlag | TerrainRiverFlag | TerrainFordFlag | TerrainMarshFlag;

    private static bool TerrainIron(E.LogicDebugInfo tile)
    {
        return (tile.logic_layer & StoneHaulSurvey.IronFlag) != 0 ||
            tile.logic_layer == 0 && tile.town_iron > 0;
    }

    private static bool TerrainStone(E.LogicDebugInfo tile)
    {
        return (tile.logic_layer & StoneHaulSurvey.StoneFlag) != 0 ||
            tile.logic_layer == 0 && tile.town_stone_value > 0;
    }

    private static bool TerrainPitch(E.LogicDebugInfo tile)
    {
        return (tile.logic_layer & TerrainPitchFlag) != 0;
    }

    private static bool TerrainWater(E.LogicDebugInfo tile)
    {
        return (tile.logic_layer & TerrainNaturalWaterFlags) != 0;
    }

    private static bool TerrainFertile(E.LogicDebugInfo tile)
    {
        if (tile.path_connection_layer <= 0 ||
            (tile.logic_layer & (TerrainNaturalWaterFlags | TerrainCliffFlag)) != 0)
            return false;
        int ground = tile.logic2_layer & 0xFF;
        if (OrchardOasisTile(ground)) return true;
        return tile.logic_layer == 0 && ground == 0 && tile.town_oasis > 0;
    }

    internal static int ClassifyTerrainTile(bool observed, E.LogicDebugInfo tile)
    {
        if (!observed) return TerrainCodeUnobserved;
        if (tile.structure_layer != 0) return TerrainCodeBuilding;
        if (MasonryKind(tile) != 0) return TerrainCodeMasonry;
        if ((tile.logic_layer & MoatFlag) != 0) return TerrainCodeMoat;
        if (TerrainIron(tile)) return TerrainCodeIron;
        if (TerrainStone(tile)) return TerrainCodeStone;
        if (TerrainPitch(tile)) return TerrainCodePitch;
        if (EstateTree(tile)) return TerrainCodeTrees;
        if (TerrainFertile(tile)) return TerrainCodeFertile;
        if (TerrainWater(tile)) return TerrainCodeWater;
        return tile.path_connection_layer <= 0 ? TerrainCodeBlocked : TerrainCodeOpen;
    }

    private void RecordTerrainRow(int nativeTick, int y, int left, int right)
    {
        RecordTerrainRow(nativeTick, y, left, right, NativeTerrainTileReader);
    }

    internal void RecordTerrainRow(int nativeTick, int y, int left, int right, TerrainTileReader readTile)
    {
        if (right <= left) return;
        var reader = readTile ?? NativeTerrainTileReader;
        var runs = new List<int[]>();
        int start = left, previousKind = Int32.MinValue, previousHeight = -1, previousStructure = -1, observedStart = -1;
        for (int x = left; x < right; x++) {
            E.LogicDebugInfo tile;
            bool observed = reader(x, y, out tile);
            int kind = ClassifyTerrainTile(observed, tile);
            int height = observed ? tile.default_height_layer : -1;
            int structure = observed ? tile.structure_layer : -1;
            if (x > left && (kind != previousKind || height != previousHeight || structure != previousStructure)) {
                runs.Add(new[] { nativeTick, y, start, x, previousKind, previousHeight, previousStructure });
                start = x;
            }
            previousKind = kind; previousHeight = height; previousStructure = structure;
            if(observed) {
                if(observedStart<0)observedStart=x;
                ObserveMasonryTile(replayStep,x,y,tile);
            } else if(observedStart>=0) {
                terrainCoverage.Add(new[]{nativeTick,y,observedStart,x});
                observedStart=-1;
            }
        }
        if(observedStart>=0)terrainCoverage.Add(new[]{nativeTick,y,observedStart,right});
        runs.Add(new[]{nativeTick,y,start,right,previousKind,previousHeight,previousStructure});
        var sigBuilder = new StringBuilder(runs.Count * 16);
        for (int i = 0; i < runs.Count; i++) {
            if (i > 0) sigBuilder.Append(';');
            var r = runs[i];
            sigBuilder.Append(r[2]).Append(',').Append(r[3]).Append(',').Append(r[4]).Append(',').Append(r[5]).Append(',').Append(r[6]);
        }
        string signature = sigBuilder.ToString();
        string before;
        if(!terrainRowSignatures.TryGetValue(y,out before) || before!=signature) {
            terrainRuns.AddRange(runs);
            terrainRowSignatures[y]=signature;
        }
    }

    private object ReplayTacticalPayload()
    {
        return new { chunks = tacticalChunks.Select(c => new { c.tick, c.units, samples = c.samples.ToArray() }).ToArray(),
            gaps = tacticalGaps.Select(g => new { g.start, g.end, g.reason }).ToArray(),
            sampleTicks = 20, worldTicks = 100, keyframeTicks = 1200, maxUnitRecords = TacticalRecordBudget };
    }

    private object ReplayTerrainPayload()
    {
        return new { runs = terrainRuns.ToArray(), coverage = terrainCoverage.ToArray(),
            legend = new Dictionary<string,string> {
                { "-1", "Unobserved" }, { "0", "Open ground" }, { "1", "Blocked ground" },
                { "2", "Fertile farmland (oasis)" }, { "3", "Stone" }, { "4", "Iron" },
                { "5", "Trees" }, { "6", "Building footprint" }, { "7", "Masonry" },
                { "8", "Moat" }, { "9", "Water" }, { "10", "Pitch" }
            } };
    }
}
