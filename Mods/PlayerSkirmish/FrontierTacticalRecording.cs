using System;
using System.Collections.Generic;
using System.Linq;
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

    private void RecordTerrainRow(int nativeTick, int y, int left, int right)
    {
        var runs = new List<int[]>();
        int start = left, previousKind = Int32.MinValue, previousHeight = -1, previousStructure = -1, observedStart = -1;
        for (int x = left; x < right; x++) {
            E.LogicDebugInfo tile;
            bool observed = GameWorld.TryReadTile(x, y, out tile);
            int kind = !observed ? -1 : tile.town_iron > 0 ? 4 : tile.town_stone_value > 0 ? 3 : tile.town_oasis > 0 ? 2 :
                tile.structure_layer != 0 ? 6 : MasonryKind(tile) != 0 ? 7 : (tile.logic_layer & MoatFlag) != 0 ? 8 :
                tile.path_connection_layer <= 0 ? 1 : 0;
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
        if(right>left)runs.Add(new[]{nativeTick,y,start,right,previousKind,previousHeight,previousStructure});
        string signature=String.Join(";",runs.Select(r=>r[2]+","+r[3]+","+r[4]+","+r[5]+","+r[6]));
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
            legend = new Dictionary<string,string> { { "-1", "Unobserved" }, { "0", "Open ground" }, { "1", "Blocked ground" },
                { "2", "Oasis" }, { "3", "Stone" }, { "4", "Iron" }, { "6", "Building footprint" },
                { "7", "Masonry" }, { "8", "Moat" } } };
    }
}
