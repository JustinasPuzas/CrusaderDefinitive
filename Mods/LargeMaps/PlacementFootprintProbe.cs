using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Crusader.Game;
using E = EngineInterface;

internal sealed unsafe partial class WideMatchProbe
{
    internal struct PlacementTile
    {
        internal int Structure, Construction, Alpha, Graphic, Offset;
        internal int Height, GroundHeight, Logic, Logic2, Wall, Organism;
    }

    internal struct FundsSettleResult
    {
        internal bool Settled;
        internal int WaitedTicks;
        internal PlayerEconomy Snapshot;
        internal string Error;
    }

    internal struct WatchedTile
    {
        internal int X, Y, Structure;
    }

    private sealed class PlacementCaseDef
    {
        internal string Name;
        internal string BuildName;
        internal int ExpectedMapperSize;
        internal bool IsSeamCase;
        internal bool RequireAdjacentStockpile;
        internal Func<WideMatchProbe, int[][]> ResolveSites;
    }

    private static readonly PlacementCaseDef[] PlacementCaseDefs =
    {
        new PlacementCaseDef { Name = "stockpile-valid", BuildName = "stockpile", ExpectedMapperSize = 5, IsSeamCase = false, RequireAdjacentStockpile = true },
        new PlacementCaseDef { Name = "stockpile-occupied", BuildName = "stockpile", ExpectedMapperSize = 5, IsSeamCase = false, RequireAdjacentStockpile = true },
        new PlacementCaseDef
        {
            Name = "stockpile-near-home", BuildName = "stockpile", ExpectedMapperSize = 5, IsSeamCase = true, RequireAdjacentStockpile = true,
            ResolveSites = p => new[] { new[] { p.StartX(1) + 7, p.StartY(1) - 4 } }
        },
        new PlacementCaseDef
        {
            Name = "hovel-west-of-seam", BuildName = "hovel", ExpectedMapperSize = 4, IsSeamCase = true, RequireAdjacentStockpile = false,
            ResolveSites = p => new[] { new[] { p.mid - 12, p.mid + 10 }, new[] { p.mid - 12, p.mid + 15 } }
        },
        new PlacementCaseDef
        {
            Name = "hovel-east-of-seam", BuildName = "hovel", ExpectedMapperSize = 4, IsSeamCase = true, RequireAdjacentStockpile = false,
            ResolveSites = p => new[] { new[] { p.mid + 12, p.mid + 10 }, new[] { p.mid + 12, p.mid + 15 } }
        },
        new PlacementCaseDef
        {
            Name = "granary-east-of-seam", BuildName = "granary", ExpectedMapperSize = 4, IsSeamCase = true, RequireAdjacentStockpile = false,
            ResolveSites = p => new[] { new[] { p.mid + 21, p.mid + 22 }, new[] { p.mid + 27, p.mid + 22 } }
        }
    };

    private static int ExpectedMapperSizeForCase(string caseName, int structureType)
    {
        var def = PlacementCaseDefs.FirstOrDefault(d => d.Name == caseName);
        if (def != null) return def.ExpectedMapperSize;
        if (structureType == 10) return 5;
        if (structureType == 1 || structureType == 19) return 4;
        return -1;
    }

    private sealed class SeamCaseSpec
    {
        internal string Name;
        internal BuildOption Build;
        internal int[][] Sites;
        internal bool RequireAdjacentStockpile;
    }

    internal sealed class PlacementAttempt
    {
        internal string Name;
        internal int AttemptId, Width, Seat, Mapper, CursorX, CursorY, ViewX, ViewY, Attempts;
        internal int? MapperSize;
        internal bool ExpectedOccupied;
        internal int ExpectedMapperSize;
        internal bool? Passed, FundsSettled;
        internal bool HoverCollected, ClickCollected, RemoteRelocatedMutation, TransientClickSideEffect;
        internal bool StockConstructionDisagreement;
        internal bool? StartingStateValid, ClearFootprint, OwnedKeepAtCenter, AdjacentStockpile;
        internal bool? HoverMutatedStructure;
        internal string FailureReason, ClickSkippedReason, InitialStockpiles, AddedBuildings;
        internal string ObservedAddedBuildings, ObservedInitialBuildingChanges, InitialBuildingChanges;
        internal string ObservedStockPreviewPacked;
        internal int? HoverResult, PanResult, AlternateResult, RestoredResult, ClickResult;
        internal int? PreviewImmediate, PreviewSettled;
        internal int? PreviewPanImmediate, PreviewPan, PreviewAlternateImmediate, PreviewAlternate;
        internal int? PreviewRestoredImmediate, PreviewRestored;
        internal int? ClickImmediateStructureChanges, ClickAfterTickStructureChanges;
        internal int? SettledStructureChanges, CommittedStructureTiles, AddedMatchingCount;
        internal PlayerEconomy FundsBefore, FundsAtClick, FundsAfterTick, FundsAfter;
        internal PlacementTile[] Before, Immediate, Drawn, PannedImmediate, Panned;
        internal PlacementTile[] AlternateImmediate, Alternate, RestoredImmediate, Restored, Clicked, AfterFirstTick, After;
        internal int PanViewX, PanViewY;
        internal int? StockStructureInitialNonZero, StockPreviewChanges, StockHoverStructureChanges, StockStructureChanges;
        internal int? ObservedStockStructureChanges, ObservedWatchedStructureChanges;
        internal int? WatchedHoverStructureChanges, WatchedClickStructureChanges;
        internal int? ObservedStockPreviewChanges, ObservedStockPreviewMismatches;
        internal List<string> StockConstructionErrors = new List<string>();
        internal bool HasExtendedHover;
        internal int[] MatchingIds;
    }

    private const string PlacementHeader =
        "case\tattempt\tmapper\tstage\tcursorX\tcursorY\tviewX\tviewY\tresult\tdx\tdy\tpacked\tstructure\tconstruction\talpha\tgraphic\theight\tgroundHeight\tlogic\tlogic2\twall\torganism";

    private const string SummaryHeader =
        "case\tattempt\tcheckpoint\twidth\tseat\tmapper\tmapperSize\tcursorX\tcursorY\tviewX\tviewY\tattempts\t" +
        "passed\tfailureReason\tfundsSettled\thoverCollected\tclickCollected\tclickSkippedReason\t" +
        "startingStateValid\tclearFootprint\townedKeepAtCenter\t" +
        "adjacentStockpile\tinitialStockpiles\thoverResult\tpanResult\talternateResult\trestoredResult\tclickResult\t" +
        "previewImmediate\tpreviewSettled\tpreviewPanImmediate\tpreviewPan\tpreviewAlternateImmediate\tpreviewAlternate\tpreviewRestoredImmediate\tpreviewRestored\thoverMutatedStructure\t" +
        "clickImmediateStructureChanges\tclickAfterTickStructureChanges\tsettledStructureChanges\tcommittedStructureTiles\t" +
        "addedBuildings\taddedMatchingCount\t" +
        "clockBefore\tgoldBefore\ttimberBefore\tstoneBefore\t" +
        "clockAtClick\tgoldAtClick\ttimberAtClick\tstoneAtClick\t" +
        "clockAfterTick\tgoldAfterTick\ttimberAfterTick\tstoneAfterTick\t" +
        "clockAfter\tgoldAfter\ttimberAfter\tstoneAfter\t" +
        "centerPacked\tcenterStructureBefore\tcenterStructureAfter\tcenterHeight\t" +
        "centerGroundHeight\tcenterLogic\tcenterLogic2\tcenterWall\tcenterOrganism\t" +
        "stockStructureInitialNonZero\tstockPreviewChanges\tstockHoverStructureChanges\tstockStructureChanges\t" +
        "observedStockStructureChanges\tobservedWatchedStructureChanges\twatchedHoverStructureChanges\twatchedClickStructureChanges\t" +
        "observedAddedBuildings\tobservedInitialBuildingChanges\tinitialBuildingChanges\t" +
        "observedStockPreviewChanges\tobservedStockPreviewMismatches\tobservedStockPreviewPacked";

    private const int PlacementRadius = 12, PlacementSide = PlacementRadius * 2 + 1;
    private const int SettleTicks = 32, FundsStabilityTicks = 32, MaxFundsSettleTicks = 2000;
    private const int StockCells = 320800, StockConstructionLayerRva = 0x4411fb0, StockStructureLayerRva = 0x4b6aa50;

    internal static bool IsPlacementPhase(string phase)
    {
        return phase == "placement" || PlacementCaseDefs.Any(d => d.Name == phase);
    }

    internal bool TryRunPlacementPhase(string phase)
    {
        if (phase == "placement") { CheckPlacementFootprints(); return true; }
        if (phase == "stockpile-valid" || phase == "stockpile-occupied")
        {
            CheckStockpileControl(phase == "stockpile-occupied");
            return true;
        }
        var def = PlacementCaseDefs.FirstOrDefault(d => d.IsSeamCase && d.Name == phase);
        if (def != null) { CheckSingleSeamCase(def.Name); return true; }
        return false;
    }

    internal static void WritePlacementConstructorFailure(string workDir, int mapWidth, string phase, string errorMessage)
    {
        if (String.IsNullOrEmpty(workDir) || !Directory.Exists(workDir)) return;
        int center = mapWidth / 2;
        using (var report = File.CreateText(Path.Combine(workDir, "placement-tiles.tsv")))
        using (var summary = File.CreateText(Path.Combine(workDir, "placement-summary.tsv")))
        {
            report.WriteLine(PlacementHeader);
            report.Flush();
            summary.WriteLine(SummaryHeader);
            summary.Flush();
            string reason = "Match configuration failed: " + errorMessage;
            const string skipped = "Match configuration failed before placement sampling.";
            var targets = phase == "placement"
                ? PlacementCaseDefs.Where(d => d.IsSeamCase)
                : PlacementCaseDefs.Where(d => d.Name == phase);
            foreach (var def in targets)
            {
                WriteSetupFailure(summary, def.Name, mapWidth, 1, (int)BuildOption.Find(def.BuildName).Mapper,
                    center, center, center, center, null, reason, skipped);
            }
        }
    }

    private SeamCaseSpec[] BuildSeamCaseSpecs()
    {
        return PlacementCaseDefs
            .Where(d => d.IsSeamCase)
            .Select(d => new SeamCaseSpec
            {
                Name = d.Name,
                Build = BuildOption.Find(d.BuildName),
                Sites = d.ResolveSites(this),
                RequireAdjacentStockpile = d.RequireAdjacentStockpile
            })
            .ToArray();
    }

    private static List<int[]> ResolveCaseCandidates(SeamCaseSpec spec, List<Building> existingStockpiles)
    {
        IEnumerable<int[]> candidates = spec.Sites;
        if (spec.RequireAdjacentStockpile && existingStockpiles != null && existingStockpiles.Count > 0)
        {
            var directions = new[] { new[] { 1, 0 }, new[] { 0, 1 }, new[] { -1, 0 }, new[] { 0, -1 } };
            var ringSites = from radius in Enumerable.Range(1, 9)
                            from anchor in existingStockpiles
                            from axis in directions
                            select new[] { anchor.X + axis[0] * radius, anchor.Y + axis[1] * radius };
            candidates = spec.Sites.Concat(ringSites);
        }
        return DeduplicateCandidates(candidates).ToList();
    }

    private List<int[]> BuildAllReachableWatchSites(SeamCaseSpec[] specs, List<Building> existingStockpiles, params int[][] extraSites)
    {
        var sites = new List<int[]>();
        foreach (var spec in specs)
            sites.AddRange(ResolveCaseCandidates(spec, existingStockpiles));
        if (extraSites != null)
            foreach (var site in extraSites)
                if (site != null) sites.Add(site);
        return DeduplicateCandidates(sites).ToList();
    }

    private bool InsideActiveDiamond(int x, int y)
    {
        if (x < 0 || x >= width || y < 0 || y >= width) return false;
        int left = mid - Math.Min(y + 1, width - y);
        return x >= left && x < width - left;
    }

    // Validate the full (2 * PlacementRadius + 1) square sampling window against the
    // active map bounds before calling DLL_GetLayerDebug so custom keep sites near an
    // edge can never read outside the active tile array.
    internal bool SamplingWindowInBounds(int x, int y)
    {
        if (!Inside(x, y)) return false;
        for (int dy = -PlacementRadius; dy <= PlacementRadius; dy++)
            for (int dx = -PlacementRadius; dx <= PlacementRadius; dx++)
                if (!InsideActiveDiamond(x + dx, y + dy)) return false;
        return true;
    }

    private List<WatchedTile> SnapshotWatchedTiles(IEnumerable<int[]> sites, int currentX, int currentY)
    {
        var watched = new List<WatchedTile>();
        if (sites == null) return watched;
        var seen = new HashSet<long>();
        foreach (var site in DeduplicateCandidates(sites))
        {
            int wx = site[0], wy = site[1];
            if (wx == currentX && wy == currentY) continue;
            if (!SamplingWindowInBounds(wx, wy)) continue;
            for (int dy = -PlacementRadius; dy <= PlacementRadius; dy++)
                for (int dx = -PlacementRadius; dx <= PlacementRadius; dx++)
                {
                    int tx = wx + dx, ty = wy + dy;
                    if (Math.Abs(tx - currentX) <= PlacementRadius && Math.Abs(ty - currentY) <= PlacementRadius)
                        continue;
                    long key = ((long)tx << 32) | (uint)ty;
                    if (!seen.Add(key)) continue;
                    var hit = new E.LogicDebugInfo();
                    E.DLL_GetLayerDebug(tx, ty, (byte*)&hit);
                    watched.Add(new WatchedTile { X = tx, Y = ty, Structure = hit.structure_layer });
                }
        }
        return watched;
    }

    private static int CountWatchedRelocatedDiff(List<WatchedTile> watched)
    {
        if (watched == null || watched.Count == 0) return 0;
        int changed = 0;
        for (int i = 0; i < watched.Count; i++)
        {
            var cell = watched[i];
            var hit = new E.LogicDebugInfo();
            E.DLL_GetLayerDebug(cell.X, cell.Y, (byte*)&hit);
            if (hit.structure_layer != cell.Structure) changed++;
        }
        return changed;
    }

    private static bool IsUnexpectedOccupancyMutation(PlacementAttempt attempt)
    {
        return attempt != null &&
               ((attempt.HoverMutatedStructure ?? false) ||
                (attempt.StockHoverStructureChanges ?? 0) > 0 ||
                (attempt.WatchedHoverStructureChanges ?? 0) > 0 ||
                attempt.RemoteRelocatedMutation);
    }

    private static bool HasAnyFundsChange(PlacementAttempt attempt)
    {
        if (attempt == null) return false;
        var baseline = attempt.FundsBefore ?? attempt.FundsAtClick;
        if (baseline == null) return false;
        if (attempt.FundsAtClick != null && !SamePlacementFunds(baseline, attempt.FundsAtClick)) return true;
        if (attempt.FundsAfterTick != null && !SamePlacementFunds(baseline, attempt.FundsAfterTick)) return true;
        if (attempt.FundsAfter != null && !SamePlacementFunds(baseline, attempt.FundsAfter)) return true;
        return false;
    }

    // Any unexpected activation/hover/remote occupancy write, transient click side effect,
    // stock construction disagreement, or failed click that wrote stock/relocated occupancy,
    // added buildings, or changed native funds (even transiently on tick 1) taints an
    // in-process simulation so neither fallback retries nor subsequent cases run on corrupted state.
    private static bool IsSimulationTainted(PlacementAttempt attempt)
    {
        if (attempt == null) return false;
        if (IsUnexpectedOccupancyMutation(attempt) ||
            attempt.TransientClickSideEffect ||
            attempt.StockConstructionDisagreement ||
            (attempt.WatchedClickStructureChanges ?? 0) > 0 ||
            !String.IsNullOrEmpty(attempt.InitialBuildingChanges))
            return true;
        if (attempt.Passed == true) return false;
        return HasAnyFundsChange(attempt) ||
               (attempt.StockStructureChanges ?? 0) > 0 ||
               (attempt.SettledStructureChanges ?? 0) > 0 ||
               (attempt.ClickImmediateStructureChanges ?? 0) > 0 ||
               (attempt.ClickAfterTickStructureChanges ?? 0) > 0 ||
               (attempt.Width != 800 && (attempt.StockPreviewChanges ?? 0) > 0) ||
               !String.IsNullOrEmpty(attempt.AddedBuildings) ||
               !String.IsNullOrEmpty(attempt.ObservedAddedBuildings);
    }

    // Skirmish starting_goods_level=3 delivers starting wood and gold incrementally
    // across early ticks. Wait until native funds remain unchanged for a full settle
    // window before measuring placement cost or no-op stability, without aborting
    // before diagnostic TSV files can be written.
    private FundsSettleResult SettlePlacementFunds(int mouseX, int mouseY, int viewX, int viewY)
    {
        var previous = Economy();
        int stable = 0;
        for (int waited = 1; waited <= MaxFundsSettleTicks; waited++)
        {
            TickAt(mouseX, mouseY, viewX, viewY);
            var current = Economy();
            if (SamePlacementFunds(previous, current))
            {
                stable++;
                if (stable >= FundsStabilityTicks)
                {
                    Console.WriteLine("Settled startup funds at clock {0}: gold {1}, timber {2}, stone {3} (waited {4} ticks).",
                        current.Clock, current.Gold, current.Stock(Enums.Goods.STORED_WOOD_PLANKS),
                        current.Stock(Enums.Goods.STORED_STONE_BLOCKS), waited);
                    return new FundsSettleResult { Settled = true, WaitedTicks = waited, Snapshot = current, Error = "" };
                }
            }
            else
            {
                stable = 0;
                previous = current;
            }
        }
        var end = Economy();
        string error = String.Format(
            "Startup native funds did not stabilize within {0} ticks (clock {1}, gold {2}, timber {3}, stone {4}).",
            MaxFundsSettleTicks, end.Clock, end.Gold,
            end.Stock(Enums.Goods.STORED_WOOD_PLANKS), end.Stock(Enums.Goods.STORED_STONE_BLOCKS));
        Console.WriteLine(error);
        return new FundsSettleResult { Settled = false, WaitedTicks = MaxFundsSettleTicks, Snapshot = end, Error = error };
    }

    private string TryCheckKeeps(string when)
    {
        try
        {
            CheckKeeps(when);
            return "";
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private void CheckStockpileControl(bool occupied)
    {
        checkApproaches = true;
        var stockpile = BuildOption.Find("stockpile");
        int mapper = (int)stockpile.Mapper;
        int viewX = StartX(1) + 7, viewY = StartY(1) - 4; // Matched relative cursor ((372,370) at width 800).
        int x = occupied ? StartX(1) : viewX, y = occupied ? StartY(1) : viewY;
        string name = occupied ? "stockpile-occupied" : "stockpile-valid";
        var allSpecs = BuildSeamCaseSpecs();
        int[][] controlWatchExtras = { new[] { StartX(1), StartY(1) }, new[] { viewX, viewY } };

        using (var report = File.CreateText(Path.Combine(dir, "placement-tiles.tsv")))
        using (var summary = File.CreateText(Path.Combine(dir, "placement-summary.tsv")))
        {
            report.WriteLine(PlacementHeader);
            report.Flush();
            summary.WriteLine(SummaryHeader);
            summary.Flush();

            E.LoadMapReturnData loaded;
            try
            {
                loaded = Start(false, false);
            }
            catch (Exception ex)
            {
                WriteSetupFailure(summary, name, width, LocalSeat, mapper, x, y, viewX, viewY, null,
                    "Match startup failed: " + ex.Message,
                    "Match startup failed before placement sampling.");
                throw;
            }

            var board = new Battlefield();
            string keepError = TryCheckKeeps("Skirmish after reopening the map");
            if (!String.IsNullOrEmpty(keepError))
            {
                var earlyStockpiles = board.Buildings()
                    .Where(b => b.Owner == loaded.playerID && b.Type == (int)stockpile.Structure)
                    .OrderBy(b => b.Id).ToList();
                var earlyWatch = BuildAllReachableWatchSites(allSpecs, earlyStockpiles, controlWatchExtras);
                var failed = SamplePlacementAttempt(
                    report, summary, loaded, board, name, stockpile, x, y, viewX, viewY, 1, 1,
                    occupied, false, null, "Keep check failed: " + keepError,
                    earlyStockpiles, true, true, true, earlyWatch);
                throw new IOException("Unexpected native placement readback for " + name + ": " + failed.FailureReason);
            }

            if (!SamplingWindowInBounds(x, y))
            {
                var oobStockpiles = board.Buildings()
                    .Where(b => b.Owner == loaded.playerID && b.Type == (int)stockpile.Structure)
                    .OrderBy(b => b.Id).ToList();
                var oobWatch = BuildAllReachableWatchSites(allSpecs, oobStockpiles, controlWatchExtras);
                var oobAttempt = SamplePlacementAttempt(
                    report, summary, loaded, board, name, stockpile, x, y, viewX, viewY, 1, 1,
                    occupied, false, null, null, oobStockpiles, true, true, true, oobWatch);
                throw new IOException("Unexpected native placement readback for " + name + ": " + oobAttempt.FailureReason);
            }

            var settle = SettlePlacementFunds(x, y, viewX, viewY);
            var homeStockpiles = board.Buildings()
                .Where(b => b.Owner == loaded.playerID && b.Type == (int)stockpile.Structure)
                .OrderBy(b => b.Id).ToList();
            var watchSites = BuildAllReachableWatchSites(allSpecs, homeStockpiles, controlWatchExtras);

            var attempt = SamplePlacementAttempt(
                report, summary, loaded, board, name, stockpile, x, y, viewX, viewY, 1, 1,
                occupied, false, settle, null, homeStockpiles, true, true, true, watchSites);

            Console.WriteLine("{0}: width {1}, seat {2}, mapper {3}, size {4}, cursor ({5},{6}), camera ({7},{8}), rotation 0, zoom 1, viewport 32x32.",
                name, loaded.mapSize, loaded.playerID, attempt.Mapper, FmtNullable(attempt.MapperSize), x, y, viewX, viewY);
            Console.WriteLine("Initial stockpiles: " + String.Join(" ", homeStockpiles.Select(b => b.Id + "@" + b.X + "," + b.Y)));
            if (attempt.FundsBefore != null) WritePlacementFunds("Before hover", attempt.FundsBefore);
            LogAttemptOutcome(attempt);

            if (attempt.Passed != true)
                throw new IOException("Unexpected native placement readback for " + name + ": " + attempt.FailureReason);
        }
    }

    // Runs a single seam placement case in its own fresh simulation process so wide
    // relocation/stock-buffer failures on one case never taint any other case.
    private void CheckSingleSeamCase(string caseName)
    {
        var allSpecs = BuildSeamCaseSpecs();
        var spec = allSpecs.FirstOrDefault(s => s.Name == caseName);
        if (spec == null) throw new ArgumentException("Unknown placement case: " + caseName);
        RunSeamSuite(new[] { spec }, allSpecs);
    }

    private void CheckPlacementFootprints()
    {
        var allSpecs = BuildSeamCaseSpecs();
        RunSeamSuite(allSpecs, allSpecs);
    }

    private void RunSeamSuite(SeamCaseSpec[] specs, SeamCaseSpec[] allSpecs)
    {
        checkApproaches = true;
        var stockpileOption = BuildOption.Find("stockpile");
        var failedCases = new List<string>();

        using (var report = File.CreateText(Path.Combine(dir, "placement-tiles.tsv")))
        using (var summary = File.CreateText(Path.Combine(dir, "placement-summary.tsv")))
        {
            report.WriteLine(PlacementHeader);
            report.Flush();
            summary.WriteLine(SummaryHeader);
            summary.Flush();

            E.LoadMapReturnData loaded;
            try
            {
                loaded = Start(false, false);
            }
            catch (Exception ex)
            {
                foreach (var spec in specs)
                {
                    WriteSetupFailure(summary, spec.Name, width, LocalSeat, (int)spec.Build.Mapper,
                        spec.Sites[0][0], spec.Sites[0][1], spec.Sites[0][0], spec.Sites[0][1], null,
                        "Match startup failed: " + ex.Message,
                        "Match startup failed before placement sampling.");
                }
                throw;
            }

            var board = new Battlefield();
            string keepError = TryCheckKeeps("Skirmish after reopening the map");
            if (!String.IsNullOrEmpty(keepError))
            {
                var earlyStockpiles = board.Buildings()
                    .Where(b => b.Owner == loaded.playerID && b.Type == (int)stockpileOption.Structure)
                    .OrderBy(b => b.Id).ToList();
                var earlyWatch = BuildAllReachableWatchSites(allSpecs, earlyStockpiles);
                foreach (var spec in specs)
                {
                    SamplePlacementAttempt(
                        report, summary, loaded, board, spec.Name, spec.Build,
                        spec.Sites[0][0], spec.Sites[0][1], spec.Sites[0][0], spec.Sites[0][1],
                        1, 1, false, true, null, "Keep check failed: " + keepError,
                        earlyStockpiles, spec.RequireAdjacentStockpile, false, true, earlyWatch);
                    failedCases.Add(spec.Name);
                }
            }
            else
            {
                var settle = SettlePlacementFunds(mid, mid, mid, mid);
                var existing = board.Buildings()
                    .Where(b => b.Owner == loaded.playerID && b.Type == (int)stockpileOption.Structure)
                    .OrderBy(b => b.Id).ToList();
                Console.WriteLine("Initial stockpiles: " + String.Join(" ", existing.Select(b => b.Id + "@" + b.X + "," + b.Y)));
                // Cover every reachable fallback window across all specs before any action runs.
                var watchSites = BuildAllReachableWatchSites(allSpecs, existing);

                if (!settle.Settled)
                {
                    foreach (var spec in specs)
                    {
                        SamplePlacementAttempt(
                            report, summary, loaded, board, spec.Name, spec.Build,
                            spec.Sites[0][0], spec.Sites[0][1], spec.Sites[0][0], spec.Sites[0][1],
                            1, 1, false, true, settle, null, existing, spec.RequireAdjacentStockpile, false, true, watchSites);
                        failedCases.Add(spec.Name);
                    }
                }
                else
                {
                    string taintedByCase = null;
                    string taintDetail = null;
                    foreach (var spec in specs)
                    {
                        if (!String.IsNullOrEmpty(taintedByCase))
                        {
                            string skipReason = "Skipped because prior case '" + taintedByCase +
                                                "' mutated native occupancy (" + taintDetail + ").";
                            string failReason = "Phase simulation tainted by unexpected occupancy write during " +
                                                taintedByCase + " (" + taintDetail + "); case left uncollected.";
                            Console.WriteLine("{0} UNCOLLECTED: {1}", spec.Name, failReason);
                            WriteSetupFailure(summary, spec.Name, loaded.mapSize, loaded.playerID,
                                (int)spec.Build.Mapper, spec.Sites[0][0], spec.Sites[0][1],
                                spec.Sites[0][0], spec.Sites[0][1], true, failReason, skipReason);
                            failedCases.Add(spec.Name);
                            continue;
                        }

                        PlacementAttempt caseResult;
                        if (spec.RequireAdjacentStockpile && existing.Count == 0)
                        {
                            caseResult = SamplePlacementAttempt(
                                report, summary, loaded, board, spec.Name, spec.Build,
                                spec.Sites[0][0], spec.Sites[0][1], spec.Sites[0][0], spec.Sites[0][1],
                                1, 1, false, true, settle, null, existing, true, false, true, watchSites);
                            Console.WriteLine("{0} FAILED (setup): {1}", spec.Name, caseResult.FailureReason);
                        }
                        else
                        {
                            var candidates = ResolveCaseCandidates(spec, existing);
                            caseResult = ProbePlacementCase(report, summary, loaded, board, settle,
                                spec.Name, spec.Build, candidates, existing, spec.RequireAdjacentStockpile, watchSites);
                        }

                        if (caseResult.Passed != true) failedCases.Add(spec.Name);
                        if (IsSimulationTainted(caseResult))
                        {
                            taintedByCase = spec.Name;
                            taintDetail = IsUnexpectedOccupancyMutation(caseResult)
                                ? "mapper-activation/hover/remote occupancy mutation"
                                : "click wrote unexpected or transient stock/relocated occupancy or buildings";
                        }
                    }
                }
            }
        }

        if (failedCases.Count > 0)
            throw new IOException("Placement footprint controls failed: " + String.Join(", ", failedCases) + ".");
    }

    private PlacementAttempt ProbePlacementCase(StreamWriter report, StreamWriter summary,
        E.LoadMapReturnData loaded, Battlefield board, FundsSettleResult settle,
        string name, BuildOption build, IEnumerable<int[]> candidates,
        List<Building> initialStockpiles, bool requireAdjacentStockpile,
        List<int[]> watchSites)
    {
        int attempted = 0;
        PlacementAttempt representativeFailure = null;
        int[] firstCandidate = null;
        var candidateList = candidates.ToList();
        var combinedWatch = DeduplicateCandidates((watchSites ?? new List<int[]>()).Concat(candidateList)).ToList();

        foreach (int[] cursor in candidateList)
        {
            if (firstCandidate == null) firstCandidate = cursor;
            int x = cursor[0], y = cursor[1];
            if (!SamplingWindowInBounds(x, y)) continue;
            attempted++;

            var attempt = SamplePlacementAttempt(
                report, summary, loaded, board, name, build, x, y, x, y, attempted, attempted,
                false, true, settle, null, initialStockpiles, requireAdjacentStockpile, false, false, combinedWatch);

            if (attempt.Passed == true)
            {
                Console.WriteLine("{0}: width {1}, mapper {2}, native size {3}, cursor ({4},{5}), built IDs {6}, new tiles {7}, " +
                    "preview sprites immediately/tick/pan/alternate/restored {8}/{9}/{10}/{11}/{12}, attempts {13}.",
                    name, loaded.mapSize, attempt.Mapper, FmtNullable(attempt.MapperSize), x, y,
                    String.Join(",", attempt.MatchingIds ?? new int[0]), attempt.CommittedStructureTiles ?? 0,
                    attempt.PreviewImmediate ?? 0, attempt.PreviewSettled ?? 0,
                    attempt.PreviewPan ?? 0, attempt.PreviewAlternate ?? 0, attempt.PreviewRestored ?? 0, attempted);
                if (attempt.FundsAtClick != null) WritePlacementFunds(name + " before click", attempt.FundsAtClick);
                if (attempt.FundsAfter != null) WritePlacementFunds(name + " after settle", attempt.FundsAfter);
                WriteSummaryRow(summary, attempt, "final");
                return attempt;
            }

            // Stop immediately on split-brain side effects (mapper-activation/hover/remote
            // occupancy mutation, stock construction disagreement, stock preview write with zero
            // relocated preview, building created, any funds change including transient tick-1
            // changes, or stock/relocated structure write without clean pass) so failed runs do
            // not spam phantom buildings or drift to fallback sites.
            bool sideEffect = IsSimulationTainted(attempt) ||
                              (loaded.mapSize != 800 && (attempt.StockPreviewChanges ?? 0) > 0) ||
                              ((attempt.PreviewImmediate ?? 0) == 0 && (attempt.StockPreviewChanges ?? 0) > 0);
            if (sideEffect)
            {
                Console.WriteLine("{0} FAILED (side effect at attempt {1}): width {2}, cursor ({3},{4}), hover {5}, click {6}, " +
                    "preview {7}/{8} (stock {9}), relocated struct {10} (stock hover {11}, click {12}), added [{13}]. {14}",
                    name, attempted, loaded.mapSize, x, y, FmtNullable(attempt.HoverResult), FmtNullable(attempt.ClickResult),
                    FmtNullable(attempt.PreviewImmediate), FmtNullable(attempt.PreviewSettled), FmtNullable(attempt.StockPreviewChanges),
                    FmtNullable(attempt.SettledStructureChanges), FmtNullable(attempt.StockHoverStructureChanges),
                    FmtNullable(attempt.StockStructureChanges), attempt.AddedBuildings, attempt.FailureReason);
                WriteSummaryRow(summary, attempt, "final");
                return attempt;
            }

            if (representativeFailure == null ||
                (representativeFailure.ClearFootprint != true && attempt.ClearFootprint == true))
                representativeFailure = attempt;
        }

        if (representativeFailure == null)
        {
            int fx = firstCandidate != null ? firstCandidate[0] : mid;
            int fy = firstCandidate != null ? firstCandidate[1] : mid;
            representativeFailure = SamplePlacementAttempt(
                report, summary, loaded, board, name, build, fx, fy, fx, fy, 1, 0,
                false, true, settle, null, initialStockpiles, requireAdjacentStockpile, false, false, combinedWatch);
            representativeFailure.FailureReason = "No placement candidates with an in-bounds radius-" +
                                                  PlacementRadius + " sampling window existed for " + name + ".";
        }

        representativeFailure.Attempts = attempted;
        Console.WriteLine("{0} FAILED ({1} unsuccessful candidates; representative cursor ({2},{3})): width {4}, hover {5}, click {6}, " +
            "preview {7}/{8} (stock {9}), relocated struct {10} (stock hover {11}, click {12}). {13}",
            name, attempted, representativeFailure.CursorX, representativeFailure.CursorY, loaded.mapSize,
            FmtNullable(representativeFailure.HoverResult), FmtNullable(representativeFailure.ClickResult),
            FmtNullable(representativeFailure.PreviewImmediate), FmtNullable(representativeFailure.PreviewSettled),
            FmtNullable(representativeFailure.StockPreviewChanges), FmtNullable(representativeFailure.SettledStructureChanges),
            FmtNullable(representativeFailure.StockHoverStructureChanges), FmtNullable(representativeFailure.StockStructureChanges),
            representativeFailure.FailureReason);
        WriteSummaryRow(summary, representativeFailure, "final");
        return representativeFailure;
    }

    // Unified native hover/click readback sampler shared by stock controls and seam
    // placement probes with one consistent 32-tick settle window. Captures current live
    // funds per attempt, validates radius-12 bounds before tile reads, flushes explicit
    // pre-activation and activation readbacks before every tick/action, and guards local
    // relocated tiles, watched remote seam windows, and stock structure buffers.
    internal PlacementAttempt SamplePlacementAttempt(
        StreamWriter report, StreamWriter summary,
        E.LoadMapReturnData loaded, Battlefield board, string name, BuildOption build,
        int x, int y, int viewX, int viewY, int attemptId, int totalAttempts,
        bool occupied, bool extendedHover,
        FundsSettleResult? settle, string setupError,
        List<Building> initialStockpiles,
        bool requireAdjacentStockpile, bool strictStockpileControl,
        bool emitFinalCheckpoint, List<int[]> watchSites = null)
    {
        int mapper = (int)build.Mapper;
        int type = (int)build.Structure;
        var initial = board.Buildings().ToDictionary(b => b.Id);
        bool windowInBounds = SamplingWindowInBounds(x, y);
        bool canStartAction = windowInBounds && String.IsNullOrEmpty(setupError) && settle.HasValue && settle.Value.Settled;

        var stockStructBefore = SnapshotStockStructure();
        var stockConstBefore = SnapshotStockConstruction();
        int stockStructInitialNonZero = CountNonZero(stockStructBefore);
        PlayerEconomy preFunds = Economy();

        if (!windowInBounds)
        {
            var oob = new PlacementAttempt
            {
                Name = name, AttemptId = attemptId, Width = loaded.mapSize, Seat = loaded.playerID,
                Mapper = mapper, MapperSize = null,
                CursorX = x, CursorY = y, ViewX = viewX, ViewY = viewY, Attempts = totalAttempts,
                Passed = null,
                FundsSettled = settle.HasValue ? (bool?)settle.Value.Settled : null,
                HoverCollected = false, ClickCollected = false,
                StartingStateValid = false, ClearFootprint = false,
                OwnedKeepAtCenter = false, AdjacentStockpile = false,
                InitialStockpiles = FormatStockpiles(initialStockpiles),
                AddedBuildings = "",
                ClickSkippedReason = "Skipped sampling, hover, and click because sampling window extends outside active map bounds.",
                FailureReason = String.IsNullOrEmpty(setupError)
                    ? String.Format("Sampling window (radius {0}) around ({1},{2}) extends outside active map bounds (width {3}).",
                        PlacementRadius, x, y, width)
                    : setupError + " Sampling window also extends outside active map bounds.",
                FundsBefore = preFunds, Before = null,
                StockStructureInitialNonZero = stockStructInitialNonZero,
                HasExtendedHover = extendedHover
            };
            WriteSummaryRow(summary, oob, "before");
            oob.Passed = false;
            if (emitFinalCheckpoint) WriteSummaryRow(summary, oob, "final");
            return oob;
        }

        // Capture and immediately flush pre-activation baseline BEFORE DLL_StartMapAction
        // or its tick so interruptions or activation mutations preserve full evidence.
        int expectedSize = ExpectedMapperSizeForCase(name, type);
        var preActivationTiles = PlacementTiles(x, y);
        var watchedBefore = SnapshotWatchedTiles(watchSites, x, y);
        var attempt = new PlacementAttempt
        {
            Name = name, AttemptId = attemptId, Width = loaded.mapSize, Seat = loaded.playerID,
            Mapper = mapper, MapperSize = null,
            ExpectedOccupied = occupied, ExpectedMapperSize = expectedSize,
            CursorX = x, CursorY = y, ViewX = viewX, ViewY = viewY, Attempts = totalAttempts,
            Passed = null,
            FundsSettled = settle.HasValue ? (bool?)settle.Value.Settled : null,
            HoverCollected = false, ClickCollected = false,
            InitialStockpiles = FormatStockpiles(initialStockpiles),
            AddedBuildings = "", ClickSkippedReason = "", FailureReason = "",
            FundsBefore = preFunds, Before = preActivationTiles,
            StockStructureInitialNonZero = stockStructInitialNonZero,
            HasExtendedHover = extendedHover
        };
        WritePlacement(report, name, attemptId, mapper, "pre-activation", x, y, viewX, viewY, 0, preActivationTiles);
        WriteSummaryRow(summary, attempt, "pre-activation");

        int prePackedMismatches = CountPackedAddressMismatches(preActivationTiles, x, y, loaded.mapSize);
        if (prePackedMismatches > 0)
        {
            attempt.StartingStateValid = false;
            attempt.ClickSkippedReason = "Stopped before activation because pre-activation reported invalid packed tile addresses.";
            attempt.Passed = false;
            attempt.FailureReason = String.Format(
                "Stage pre-activation native packed tile addresses disagreed with width-{0} diamond geometry ({1} mismatches).",
                loaded.mapSize, prePackedMismatches);
            if (emitFinalCheckpoint) WriteSummaryRow(summary, attempt, "final");
            return attempt;
        }

        PlacementTile[] before = preActivationTiles;
        if (canStartAction)
        {
            PlacementTile[] afterActivate;
            if (!TryRunActivationStage(report, summary, attempt, preActivationTiles, stockConstBefore, stockStructBefore, watchedBefore,
                    mapper, mapper, x, y, viewX, viewY, "mapper-activation", true, true, emitFinalCheckpoint, out afterActivate))
                return attempt;

            TickAt(x, y, viewX, viewY);
            attempt.MapperSize = E.DLL_GetMapperSize(mapper);
            var postTickTiles = PlacementTiles(x, y);
            int tickRelDiff, tickRemoteDiff, tickStockDiff, tickConstDiff, tickConstMismatch;
            bool tickMutated = CheckAllBuffers(attempt, preActivationTiles, postTickTiles, stockConstBefore,
                stockStructBefore, watchedBefore, "mapper-activation-tick", false,
                out tickRelDiff, out tickRemoteDiff, out tickStockDiff, out tickConstDiff, out tickConstMismatch);
            int tickPackedMismatches = CountPackedAddressMismatches(postTickTiles, x, y, loaded.mapSize);
            if (tickMutated || tickPackedMismatches > 0 || tickConstDiff > 0 || tickConstMismatch > 0)
            {
                WritePlacement(report, name, attemptId, mapper, "mapper-activation-tick", x, y, viewX, viewY, 0, postTickTiles);
                WriteSummaryRow(summary, attempt, "mapper-activation-tick");
                if (tickMutated)
                    return AbortOnHoverMutation(summary, attempt, "mapper-activation-tick",
                        tickRelDiff, tickRemoteDiff, tickStockDiff, emitFinalCheckpoint);
                if (tickPackedMismatches > 0)
                    return AbortOnPackedMismatch(summary, attempt, "mapper-activation-tick", tickPackedMismatches, emitFinalCheckpoint);
                attempt.StockConstructionDisagreement = true;
                return AbortOnActivationStockConstruction(summary, attempt, "mapper-activation-tick",
                    tickConstDiff, tickConstMismatch, emitFinalCheckpoint);
            }
            before = postTickTiles;
            attempt.Before = before;
        }
        else
        {
            attempt.MapperSize = E.DLL_GetMapperSize(mapper);
        }

        int center = PlacementRadius * PlacementSide + PlacementRadius;
        int? size = attempt.MapperSize;
        bool sizeMatches = size.HasValue && expectedSize > 0 && size.Value == expectedSize && FootprintFitsWindow(size.Value);
        bool clear = before != null && sizeMatches && IsClearFootprint(before, size.Value);
        Building obstructing;
        bool ownedKeep = before != null &&
                         initial.TryGetValue(before[center].Structure, out obstructing) &&
                         obstructing.Owner == loaded.playerID && obstructing.Type >= 40 && obstructing.Type <= 44;
        bool cursorMatches = !strictStockpileControl ||
                             (occupied ? (x == viewX - 7 && y == viewY + 4) : (x == viewX && y == viewY));
        bool adjacent = !requireAdjacentStockpile ||
                        (strictStockpileControl
                            ? (occupied
                                ? initialStockpiles.Any(b => b.X == viewX && b.Y == viewY + 3)
                                : initialStockpiles.Any(b => b.X == x && b.Y == y + 3))
                            : initialStockpiles.Count > 0 &&
                              initialStockpiles.Any(b => Math.Abs(b.X - x) <= 9 && Math.Abs(b.Y - y) <= 9));
        bool startingStateValid = String.IsNullOrEmpty(setupError) && windowInBounds && cursorMatches &&
                                  sizeMatches && adjacent && (occupied ? ownedKeep : clear);

        attempt.StartingStateValid = startingStateValid;
        attempt.ClearFootprint = clear;
        attempt.OwnedKeepAtCenter = ownedKeep;
        attempt.AdjacentStockpile = adjacent;

        var failures = new List<string>();
        if (!String.IsNullOrEmpty(setupError))
        {
            attempt.ClickSkippedReason = "Skipped funds settle, hover, and click because keep check failed.";
            attempt.Passed = false;
            attempt.FailureReason = setupError;
            WritePlacement(report, name, attemptId, mapper, "before", x, y, viewX, viewY, 0, before);
            WriteSummaryRow(summary, attempt, "before");
            if (emitFinalCheckpoint) WriteSummaryRow(summary, attempt, "final");
            return attempt;
        }

        if (!settle.HasValue || !settle.Value.Settled)
        {
            attempt.ClickSkippedReason = "Startup funds did not settle.";
            failures.Add(settle.HasValue ? settle.Value.Error : "Startup native funds were not settled.");
            attempt.Passed = false;
            attempt.FailureReason = String.Join(" ", failures);
            WritePlacement(report, name, attemptId, mapper, "before", x, y, viewX, viewY, 0, before);
            WriteSummaryRow(summary, attempt, "before");
            if (emitFinalCheckpoint) WriteSummaryRow(summary, attempt, "final");
            return attempt;
        }

        if (!startingStateValid)
        {
            int centerStruct = before != null ? before[center].Structure : -1;
            attempt.ClickSkippedReason = "Skipped hover and click because starting tile state was invalid.";
            if (!sizeMatches)
                failures.Add(String.Format("Unexpected native mapper size {0} (expected {1} for {2}).",
                    FmtNullable(size), expectedSize, name));
            if (requireAdjacentStockpile && initialStockpiles.Count == 0)
                failures.Add("Initial home stockpile is missing.");
            failures.Add(String.Format("Unexpected starting tile state (windowInBounds={0}, cursorMatches={1}, size={2}, expectedSize={3}, adjacent={4}, clear={5}, ownedKeep={6}, centerStruct={7}).",
                windowInBounds, cursorMatches, FmtNullable(size), expectedSize, adjacent, clear, ownedKeep, centerStruct));
            attempt.Passed = false;
            attempt.FailureReason = String.Join(" ", failures);
            WritePlacement(report, name, attemptId, mapper, "before", x, y, viewX, viewY, 0, before);
            WriteSummaryRow(summary, attempt, "before");
            if (emitFinalCheckpoint) WriteSummaryRow(summary, attempt, "final");
            return attempt;
        }

        WritePlacement(report, name, attemptId, mapper, "before", x, y, viewX, viewY, 0, before);
        WriteSummaryRow(summary, attempt, "before");

        // Hover sampling: guard local relocated tiles, watched remote seam windows,
        // stock construction and structure buffers, and packed diamond addresses
        // immediately after every mapper transition, hover call, and tick.
        if (!TryRunHoverAction(report, summary, attempt, before, stockConstBefore, stockStructBefore, watchedBefore,
                mapper, x, y, viewX, viewY, "hover-immediate", emitFinalCheckpoint,
                (res, tiles, prev) => { attempt.HoverResult = res; attempt.Immediate = tiles; attempt.PreviewImmediate = prev; }))
            return attempt;
        if (!TryRunHoverTick(report, summary, attempt, before, stockConstBefore, stockStructBefore, watchedBefore,
                mapper, x, y, viewX, viewY, attempt.HoverResult.Value, "hover-after-tick", emitFinalCheckpoint,
                (tiles, prev) => { attempt.Drawn = tiles; attempt.PreviewSettled = prev; }))
            return attempt;

        if (extendedHover)
        {
            int panX = x + 8, panY = y - 6;
            attempt.PanViewX = panX;
            attempt.PanViewY = panY;

            if (!TryRunHoverAction(report, summary, attempt, before, stockConstBefore, stockStructBefore, watchedBefore,
                    mapper, x, y, viewX, viewY, "hover-after-pan-immediate", emitFinalCheckpoint,
                    (res, tiles, prev) => { attempt.PanResult = res; attempt.PannedImmediate = tiles; attempt.PreviewPanImmediate = prev; }))
                return attempt;
            if (!TryRunHoverTick(report, summary, attempt, before, stockConstBefore, stockStructBefore, watchedBefore,
                    mapper, x, y, panX, panY, attempt.PanResult.Value, "hover-after-pan", emitFinalCheckpoint,
                    (tiles, prev) => { attempt.Panned = tiles; attempt.PreviewPan = prev; }))
                return attempt;

            int alternate = (int)(build.Name == "granary" ? Enums.eMappers.MAPPER_HOVEL : Enums.eMappers.MAPPER_GRANARY);
            PlacementTile[] altActivateTiles;
            if (!TryRunActivationStage(report, summary, attempt, before, stockConstBefore, stockStructBefore, watchedBefore,
                    alternate, mapper, x, y, panX, panY, "alternate-mapper-activation", false, false, emitFinalCheckpoint, out altActivateTiles))
                return attempt;

            if (!TryRunHoverAction(report, summary, attempt, before, stockConstBefore, stockStructBefore, watchedBefore,
                    mapper, x, y, panX, panY, "hover-after-alternate-mapper-immediate", emitFinalCheckpoint,
                    (res, tiles, prev) => { attempt.AlternateResult = res; attempt.AlternateImmediate = tiles; attempt.PreviewAlternateImmediate = prev; }))
                return attempt;
            if (!TryRunHoverTick(report, summary, attempt, before, stockConstBefore, stockStructBefore, watchedBefore,
                    mapper, x, y, viewX, viewY, attempt.AlternateResult.Value, "hover-after-alternate-mapper", emitFinalCheckpoint,
                    (tiles, prev) => { attempt.Alternate = tiles; attempt.PreviewAlternate = prev; }))
                return attempt;

            PlacementTile[] restoreActivateTiles;
            if (!TryRunActivationStage(report, summary, attempt, before, stockConstBefore, stockStructBefore, watchedBefore,
                    mapper, mapper, x, y, viewX, viewY, "restoring-mapper-activation", false, false, emitFinalCheckpoint, out restoreActivateTiles))
                return attempt;

            if (!TryRunHoverAction(report, summary, attempt, before, stockConstBefore, stockStructBefore, watchedBefore,
                    mapper, x, y, viewX, viewY, "hover-after-restoring-mapper-immediate", emitFinalCheckpoint,
                    (res, tiles, prev) => { attempt.RestoredResult = res; attempt.RestoredImmediate = tiles; attempt.PreviewRestoredImmediate = prev; }))
                return attempt;
            if (!TryRunHoverTick(report, summary, attempt, before, stockConstBefore, stockStructBefore, watchedBefore,
                    mapper, x, y, viewX, viewY, attempt.RestoredResult.Value, "hover-after-restoring-mapper", emitFinalCheckpoint,
                    (tiles, prev) => { attempt.Restored = tiles; attempt.PreviewRestored = prev; }))
                return attempt;
        }

        attempt.FundsAtClick = Economy();
        attempt.HoverCollected = true;

        // Suppress the placement click on a width-800 stock control whose hover checkpoints
        // already failed the expected stock construction footprint check.
        if (strictStockpileControl && loaded.mapSize == 800 && attempt.StockConstructionDisagreement)
        {
            attempt.ClickSkippedReason = "Stopped before click because width-800 stock control failed hover stock construction footprint check.";
            attempt.Passed = false;
            attempt.FailureReason = String.Join(" ", attempt.StockConstructionErrors);
            if (emitFinalCheckpoint) WriteSummaryRow(summary, attempt, "final");
            return attempt;
        }

        // Click sampling: capture and flush local tiles, individual and peak stock construction
        // and structure occupancy, individual and peak watched relocated occupancy, currently live
        // added buildings, current initial-building differences, and cumulative verdict state
        // immediately after click, after tick 1, and after settle.
        int click = E.DLL_MapAction(mapper, x, y, 0, loaded.playerID, true, false, 1);
        var observedAdded = new List<Building>();
        var slotReuses = new List<string>();
        var allInitialChanges = new List<string>();

        attempt.ClickResult = click;
        var immSnap = CaptureClickStage(
            attempt, board, initial, before, stockConstBefore, stockStructBefore, watchedBefore,
            observedAdded, slotReuses, allInitialChanges, x, y, loaded.playerID, type, "click-immediate", true);
        attempt.Clicked = immSnap.Tiles;
        attempt.ClickImmediateStructureChanges = immSnap.LocalDiff;
        WritePlacement(report, name, attemptId, mapper, "click-immediate", x, y, viewX, viewY, click, immSnap.Tiles);
        WriteSummaryRow(summary, attempt, "click-immediate");

        TickAt(x, y, viewX, viewY);
        var fundsAfterTick = Economy();
        var tickSnap = CaptureClickStage(
            attempt, board, initial, before, stockConstBefore, stockStructBefore, watchedBefore,
            observedAdded, slotReuses, allInitialChanges, x, y, loaded.playerID, type, "click-after-tick", false);
        attempt.AfterFirstTick = tickSnap.Tiles;
        attempt.FundsAfterTick = fundsAfterTick;
        attempt.ClickAfterTickStructureChanges = tickSnap.LocalDiff;
        WritePlacement(report, name, attemptId, mapper, "click-after-tick", x, y, viewX, viewY, click, tickSnap.Tiles);
        WriteSummaryRow(summary, attempt, "click-after-tick");

        for (int tick = 1; tick < SettleTicks; tick++) TickAt(x, y, viewX, viewY);
        var fundsAfter = Economy();
        var settledSnap = CaptureClickStage(
            attempt, board, initial, before, stockConstBefore, stockStructBefore, watchedBefore,
            observedAdded, slotReuses, allInitialChanges, x, y, loaded.playerID, type, "placed", false);

        var clicked = immSnap.Tiles;
        var afterFirstTick = tickSnap.Tiles;
        var after = settledSnap.Tiles;
        int clickImmLocalDiff = immSnap.LocalDiff;
        int clickTickLocalDiff = tickSnap.LocalDiff;
        int clickImmStockDiff = immSnap.StockDiff;
        int clickTickStockDiff = tickSnap.StockDiff;
        int settledStockDiff = settledSnap.StockDiff;
        int clickImmRemoteDiff = immSnap.RemoteDiff;
        int clickTickRemoteDiff = tickSnap.RemoteDiff;
        int settledRemoteDiff = settledSnap.RemoteDiff;
        int stockStructPeak = attempt.StockStructureChanges ?? 0;
        int remoteClickPeak = attempt.WatchedClickStructureChanges ?? 0;

        var disappearedAdded = new List<Building>();
        foreach (var b in immSnap.StageAdded)
        {
            Building atTick, atSettle;
            if (!tickSnap.AllBuildings.TryGetValue(b.Id, out atTick) || !SameBuildingMeta(b, atTick) ||
                !settledSnap.AllBuildings.TryGetValue(b.Id, out atSettle) || !SameBuildingMeta(b, atSettle))
                if (!disappearedAdded.Any(d => SameBuildingMeta(d, b))) disappearedAdded.Add(b);
        }
        foreach (var b in tickSnap.StageAdded)
        {
            Building atSettle;
            if (!settledSnap.AllBuildings.TryGetValue(b.Id, out atSettle) || !SameBuildingMeta(b, atSettle))
                if (!disappearedAdded.Any(d => SameBuildingMeta(d, b))) disappearedAdded.Add(b);
        }
        var settledAdded = settledSnap.StageAdded;
        var settledById = settledAdded.ToDictionary(b => b.Id);
        var changed = after.Where((tile, i) => tile.Structure != before[i].Structure).ToArray();
        var matchingAdded = settledAdded.Where(b => b.Owner == loaded.playerID && b.Type == type).ToList();
        var everMatchingAdded = observedAdded.Where(b => b.Owner == loaded.playerID && b.Type == type).ToList();
        var matchingIds = changed.Select(tile => tile.Structure).Distinct()
            .Where(id => settledById.ContainsKey(id) && settledById[id].Owner == loaded.playerID &&
                         settledById[id].Type == type).OrderBy(id => id).ToArray();
        var matchingIdSet = new HashSet<int>(matchingIds);
        int committed = changed.Count(tile => matchingIdSet.Contains(tile.Structure));

        attempt.ClickCollected = true;
        attempt.After = after;
        attempt.FundsAfter = fundsAfter;
        attempt.SettledStructureChanges = changed.Length;
        attempt.CommittedStructureTiles = committed;
        attempt.MatchingIds = matchingIds;

        int packedMismatches = CountPackedAddressMismatches(before, x, y, loaded.mapSize) +
                               CountPackedAddressMismatches(clicked, x, y, loaded.mapSize) +
                               CountPackedAddressMismatches(afterFirstTick, x, y, loaded.mapSize) +
                               CountPackedAddressMismatches(after, x, y, loaded.mapSize);
        if (packedMismatches > 0)
            failures.Add(String.Format("Native packed tile addresses disagreed with width-{0} diamond geometry ({1} mismatches).",
                loaded.mapSize, packedMismatches));

        if (remoteClickPeak > 0)
        {
            attempt.RemoteRelocatedMutation = true;
            attempt.TransientClickSideEffect = true;
            failures.Add(String.Format("Placement click unexpectedly mutated watched relocated structure tiles (immediate={0}, afterTick={1}, settled={2}).",
                clickImmRemoteDiff, clickTickRemoteDiff, settledRemoteDiff));
        }
        if (allInitialChanges.Count > 0)
        {
            attempt.TransientClickSideEffect = true;
            failures.Add("Initial native buildings disappeared or mutated during click: " + String.Join("; ", allInitialChanges));
        }
        if (slotReuses.Count > 0)
        {
            attempt.TransientClickSideEffect = true;
            failures.Add("Added native building slot reused with changed metadata: " + String.Join("; ", slotReuses));
        }

        if (attempt.StockConstructionErrors.Count > 0)
        {
            attempt.StockConstructionDisagreement = true;
            failures.AddRange(attempt.StockConstructionErrors);
        }

        if (!SamePlacementFunds(preFunds, attempt.FundsAtClick))
            failures.Add("Native funds drifted between hover and click.");

        if (occupied)
        {
            if (attempt.PreviewImmediate != 0 || attempt.PreviewSettled != 0)
                failures.Add(String.Format("Occupied stockpile control showed preview tiles ({0}/{1}).",
                    attempt.PreviewImmediate, attempt.PreviewSettled));
            if ((attempt.StockPreviewChanges ?? 0) != 0)
                failures.Add(String.Format("Occupied stockpile control wrote {0} preview tiles into the stock construction layer.",
                    attempt.StockPreviewChanges));
            if (CountConstructionDiffOutsideFootprint(before, clicked, 0) > 0 ||
                CountConstructionDiffOutsideFootprint(before, afterFirstTick, 0) > 0 ||
                CountConstructionDiffOutsideFootprint(before, after, 0) > 0)
            {
                attempt.StockConstructionDisagreement = true;
                failures.Add("Occupied stockpile control changed local construction layer during click.");
            }
            if (clickImmLocalDiff != 0 || clickTickLocalDiff != 0 || changed.Length != 0)
            {
                attempt.TransientClickSideEffect = true;
                failures.Add(String.Format("Occupied stockpile control changed structure_layer ({0} immediate, {1} afterTick, {2} settled).",
                    clickImmLocalDiff, clickTickLocalDiff, changed.Length));
            }
            if (stockStructPeak != 0)
            {
                attempt.TransientClickSideEffect = true;
                failures.Add(String.Format("Occupied stockpile control changed stock structure layer ({0} immediate, {1} afterTick, {2} settled).",
                    clickImmStockDiff, clickTickStockDiff, settledStockDiff));
            }
            if (observedAdded.Count != 0)
            {
                attempt.TransientClickSideEffect = true;
                failures.Add("Occupied stockpile control added native structures: " + attempt.AddedBuildings);
            }
            if (!SamePlacementFunds(attempt.FundsAtClick, fundsAfterTick) ||
                !SamePlacementFunds(attempt.FundsAtClick, fundsAfter))
                failures.Add("Occupied stockpile control changed native funds after click.");
        }
        else
        {
            int sz = size.Value;
            int minOff, maxOff;
            FootprintBounds(sz, out minOff, out maxOff);
            int expectedPreviewTiles = sz * sz;
            if ((attempt.PreviewImmediate ?? 0) == 0 || (attempt.PreviewSettled ?? 0) == 0)
                failures.Add(String.Format("No relocated preview tiles ({0}/{1}, stock buffer changed {2}).",
                    attempt.PreviewImmediate, attempt.PreviewSettled, attempt.StockPreviewChanges));
            if (extendedHover && ((attempt.PreviewPanImmediate ?? 0) == 0 ||
                                  (attempt.PreviewPan ?? 0) == 0 ||
                                  (attempt.PreviewAlternateImmediate ?? 0) == 0 ||
                                  (attempt.PreviewAlternate ?? 0) == 0 ||
                                  (attempt.PreviewRestoredImmediate ?? 0) == 0 ||
                                  (attempt.PreviewRestored ?? 0) == 0))
                failures.Add(String.Format("Extended hover preview missing ({0}/{1}, {2}/{3}, {4}/{5}).",
                    attempt.PreviewPanImmediate, attempt.PreviewPan,
                    attempt.PreviewAlternateImmediate, attempt.PreviewAlternate,
                    attempt.PreviewRestoredImmediate, attempt.PreviewRestored));

            if (loaded.mapSize == 800)
            {
                if ((attempt.StockPreviewChanges ?? -1) != expectedPreviewTiles)
                    failures.Add(String.Format("Width-800 stock preview changes ({0}) disagreed with expected full {1}x{1} preview ({2}).",
                        FmtNullable(attempt.StockPreviewChanges), sz, expectedPreviewTiles));
            }
            else if ((attempt.StockPreviewChanges ?? 0) != 0)
            {
                attempt.StockConstructionDisagreement = true;
                failures.Add(String.Format("Wide width {0} wrote {1} preview tiles into the stock construction layer.",
                    loaded.mapSize, attempt.StockPreviewChanges));
            }

            int clickConstOut = CountConstructionDiffOutsideFootprint(before, clicked, sz) +
                                CountConstructionDiffOutsideFootprint(before, afterFirstTick, sz) +
                                CountConstructionDiffOutsideFootprint(before, after, sz);
            if (clickConstOut > 0)
            {
                attempt.StockConstructionDisagreement = true;
                failures.Add(String.Format("Placement click wrote {0} local construction tiles outside permitted [{1}..{2}] footprint.",
                    clickConstOut, minOff, maxOff));
            }

            var hoverStages = new List<KeyValuePair<string, PlacementTile[]>>
            {
                new KeyValuePair<string, PlacementTile[]>("hover-immediate", attempt.Immediate),
                new KeyValuePair<string, PlacementTile[]>("hover-after-tick", attempt.Drawn)
            };
            if (extendedHover)
            {
                hoverStages.Add(new KeyValuePair<string, PlacementTile[]>("hover-after-pan-immediate", attempt.PannedImmediate));
                hoverStages.Add(new KeyValuePair<string, PlacementTile[]>("hover-after-pan", attempt.Panned));
                hoverStages.Add(new KeyValuePair<string, PlacementTile[]>("hover-after-alternate-mapper-immediate", attempt.AlternateImmediate));
                hoverStages.Add(new KeyValuePair<string, PlacementTile[]>("hover-after-alternate-mapper", attempt.Alternate));
                hoverStages.Add(new KeyValuePair<string, PlacementTile[]>("hover-after-restoring-mapper-immediate", attempt.RestoredImmediate));
                hoverStages.Add(new KeyValuePair<string, PlacementTile[]>("hover-after-restoring-mapper", attempt.Restored));
            }
            foreach (var hs in hoverStages)
            {
                int outPrev = CountPreviewOutsideFootprint(before, hs.Value, sz);
                int inPrev = PreviewCount(before, hs.Value) - outPrev;
                int outConst = CountConstructionDiffOutsideFootprint(before, hs.Value, sz);
                int inConst = CountConstructionDiffInsideFootprint(before, hs.Value, sz);
                if (outPrev > 0)
                    failures.Add(String.Format("Preview stage {0} drew {1} tiles outside permitted [{2}..{3}] footprint for mapperSize={4}.",
                        hs.Key, outPrev, minOff, maxOff, sz));
                else if (inPrev != expectedPreviewTiles)
                    failures.Add(String.Format("Preview stage {0} drew {1}/{2} tiles inside [{3}..{4}] footprint for mapperSize={5}.",
                        hs.Key, inPrev, expectedPreviewTiles, minOff, maxOff, sz));
                if (outConst > 0 || inConst != expectedPreviewTiles)
                    failures.Add(String.Format("Preview stage {0} construction layer drew {1}/{2} inside and {3} outside [{4}..{5}] footprint for mapperSize={6}.",
                        hs.Key, inConst, expectedPreviewTiles, outConst, minOff, maxOff, sz));
            }

            if (disappearedAdded.Count > 0)
            {
                attempt.TransientClickSideEffect = true;
                failures.Add("Placement click transiently added buildings that cleared or changed before settle: " + FormatBuildings(disappearedAdded));
            }
            var unexpectedAdded = observedAdded.Where(b => b.Owner != loaded.playerID || b.Type != type).ToList();
            if (unexpectedAdded.Count > 0)
            {
                attempt.TransientClickSideEffect = true;
                failures.Add("Placement click added unexpected buildings (expected seat " + loaded.playerID + ", type " + type + "): " + FormatBuildings(unexpectedAdded));
            }
            int clickImmOutside = CountStructureDiffOutsideFootprint(before, clicked, sz);
            int clickTickOutside = CountStructureDiffOutsideFootprint(before, afterFirstTick, sz);
            int settledOutside = CountStructureDiffOutsideFootprint(before, after, sz);
            if (clickImmOutside > 0 || clickTickOutside > 0)
            {
                attempt.TransientClickSideEffect = true;
                failures.Add(String.Format("Placement click wrote structure tiles outside permitted [{0}..{1}] footprint (immediate={2}, afterTick={3}).",
                    minOff, maxOff, clickImmOutside, clickTickOutside));
            }
            if (settledOutside > 0)
            {
                attempt.TransientClickSideEffect = true;
                failures.Add(String.Format("Placed footprint wrote {0} structure tiles outside permitted [{1}..{2}] footprint for mapperSize={3}.",
                    settledOutside, minOff, maxOff, sz));
            }

            // Verify monotonic tile-identity progression across click-immediate -> click-after-tick -> placed.
            int transientLocalTiles = 0;
            int foreignLocalTiles = 0;
            for (int i = 0; i < before.Length; i++)
            {
                int bStruct = before[i].Structure;
                int cStruct = clicked[i].Structure;
                int tStruct = afterFirstTick[i].Structure;
                int aStruct = after[i].Structure;
                if (cStruct != bStruct)
                {
                    if (tStruct != cStruct || aStruct != cStruct) transientLocalTiles++;
                    if (!matchingIdSet.Contains(cStruct)) foreignLocalTiles++;
                }
                else if (tStruct != bStruct)
                {
                    if (aStruct != tStruct) transientLocalTiles++;
                    if (!matchingIdSet.Contains(tStruct)) foreignLocalTiles++;
                }
            }
            if (transientLocalTiles > 0 || foreignLocalTiles > 0)
            {
                attempt.TransientClickSideEffect = true;
                failures.Add(String.Format(
                    "Placement click produced transient or foreign relocated tile writes before settle (transient={0}, foreign={1}, immediate={2}, afterTick={3}, settled={4}).",
                    transientLocalTiles, foreignLocalTiles, clickImmLocalDiff, clickTickLocalDiff, changed.Length));
            }

            // Reconcile native stock structure buffer stage-by-stage:
            // At width 800, local structure readback and stock 0x4b6aa50 describe the exact same cells.
            // At wide widths (> 800), stock 0x4b6aa50 must remain completely untouched.
            var expImmStock = BuildExpectedStageStockMap(loaded.mapSize, before, clicked, sz, matchingIdSet);
            var expTickStock = BuildExpectedStageStockMap(loaded.mapSize, before, afterFirstTick, sz, matchingIdSet);
            var expSettledStock = BuildExpectedStageStockMap(loaded.mapSize, before, after, sz, matchingIdSet);
            int transientStockCells = 0;
            int stockMismatchImm = 0, stockMismatchTick = 0, stockMismatchSettled = 0;
            for (int i = 0; i < StockCells; i++)
            {
                ushort b0 = stockStructBefore[i];
                ushort s1 = immSnap.StockStructure[i];
                ushort s2 = tickSnap.StockStructure[i];
                ushort s3 = settledSnap.StockStructure[i];
                if ((s1 != b0 && (s2 != s1 || s3 != s1)) || (s2 != b0 && s3 != s2))
                    transientStockCells++;
                ushort e1, e2, e3;
                ushort want1 = expImmStock.TryGetValue(i, out e1) ? e1 : b0;
                ushort want2 = expTickStock.TryGetValue(i, out e2) ? e2 : b0;
                ushort want3 = expSettledStock.TryGetValue(i, out e3) ? e3 : b0;
                if (s1 != want1) stockMismatchImm++;
                if (s2 != want2) stockMismatchTick++;
                if (s3 != want3) stockMismatchSettled++;
            }
            if (transientStockCells > 0 || stockMismatchImm > 0 || stockMismatchTick > 0 || stockMismatchSettled > 0)
            {
                attempt.TransientClickSideEffect = true;
                failures.Add(String.Format(
                    "Placement click stock structure buffer disagreed with stage-by-stage native expectation (width={0}, transient={1}, mismatches imm={2}/tick={3}/settled={4}, stock diffs={5}/{6}/{7}, peak={8}).",
                    loaded.mapSize, transientStockCells, stockMismatchImm, stockMismatchTick, stockMismatchSettled,
                    clickImmStockDiff, clickTickStockDiff, settledStockDiff, stockStructPeak));
            }

            if (committed == 0 || committed != changed.Length || matchingIds.Length != matchingAdded.Count ||
                everMatchingAdded.Count != matchingAdded.Count)
                failures.Add(String.Format("Committed {0}/{1} relocated structure tiles (placed IDs={2}, settled matching={3}, ever matching={4}, stock structure changes={5}).",
                    committed, changed.Length, matchingIds.Length, matchingAdded.Count, everMatchingAdded.Count, stockStructPeak));

            var changedById = new Dictionary<int, List<int[]>>();
            for (int i = 0; i < before.Length; i++)
            {
                if (after[i].Structure == before[i].Structure || after[i].Structure <= 0) continue;
                int dx = i % PlacementSide - PlacementRadius;
                int dy = i / PlacementSide - PlacementRadius;
                List<int[]> pts;
                if (!changedById.TryGetValue(after[i].Structure, out pts))
                {
                    pts = new List<int[]>();
                    changedById[after[i].Structure] = pts;
                }
                pts.Add(new[] { x + dx, y + dy });
            }
            foreach (var b in matchingAdded)
            {
                List<int[]> pts;
                if (!changedById.TryGetValue(b.Id, out pts) || pts.Count == 0)
                {
                    failures.Add(String.Format("Matching building {0}@{1},{2} has no placed tiles in sampling grid.", b.Id, b.X, b.Y));
                    continue;
                }
                int minAbsX = pts.Min(p => p[0]);
                int minAbsY = pts.Min(p => p[1]);
                bool anchorInTiles = pts.Any(p => p[0] == b.X && p[1] == b.Y);
                bool anchorInFootprint = InsideFootprint(b.X - x, b.Y - y, sz);
                if (!anchorInFootprint || !anchorInTiles || b.X != minAbsX || b.Y != minAbsY)
                    failures.Add(String.Format("Building {0} anchor ({1},{2}) disagrees with placed tiles (top-left ({3},{4}), inFootprint={5}, inTiles={6}).",
                        b.Id, b.X, b.Y, minAbsX, minAbsY, anchorInFootprint, anchorInTiles));
            }

            // Require complete controlled placement geometry by case/structure type
            // (4 quadrant 2x2 stockpiles = 16 tiles; 1 4x4 hovel/granary = 16 tiles).
            ValidateCompleteControlledPlacement(name, type, sz, x, y, matchingAdded, changedById, committed, failures);
        }

        attempt.Passed = failures.Count == 0;
        attempt.FailureReason = String.Join(" ", failures);

        WritePlacement(report, name, attemptId, mapper, "placed", x, y, viewX, viewY, click, after);
        WriteSummaryRow(summary, attempt, emitFinalCheckpoint ? "final" : "placed");
        return attempt;
    }

    private bool TryRunActivationStage(
        StreamWriter report, StreamWriter summary, PlacementAttempt attempt,
        PlacementTile[] baseline, uint[] stockConstBefore, ushort[] stockStructBefore,
        List<WatchedTile> watchedBefore,
        int actionMapper, int displayMapper, int x, int y, int camX, int camY,
        string stageName, bool updateMapperSize, bool forbidStockConstructionChanges, bool emitFinalCheckpoint,
        out PlacementTile[] observed)
    {
        E.DLL_StartMapAction(actionMapper);
        if (updateMapperSize) attempt.MapperSize = E.DLL_GetMapperSize(displayMapper);
        observed = PlacementTiles(x, y);
        int relDiff, remoteDiff, stockDiff, constDiff, constMismatch;
        bool mutated = CheckAllBuffers(attempt, baseline, observed, stockConstBefore,
            stockStructBefore, watchedBefore, stageName, false,
            out relDiff, out remoteDiff, out stockDiff, out constDiff, out constMismatch);
        int packedMismatches = CountPackedAddressMismatches(observed, x, y, attempt.Width);
        WritePlacement(report, attempt.Name, attempt.AttemptId, displayMapper, stageName, x, y, camX, camY, 0, observed);
        WriteSummaryRow(summary, attempt, stageName);
        if (mutated)
        {
            AbortOnHoverMutation(summary, attempt, stageName, relDiff, remoteDiff, stockDiff, emitFinalCheckpoint);
            return false;
        }
        if (packedMismatches > 0)
        {
            AbortOnPackedMismatch(summary, attempt, stageName, packedMismatches, emitFinalCheckpoint);
            return false;
        }
        if (forbidStockConstructionChanges && (constDiff > 0 || constMismatch > 0))
        {
            attempt.StockConstructionDisagreement = true;
            AbortOnActivationStockConstruction(summary, attempt, stageName, constDiff, constMismatch, emitFinalCheckpoint);
            return false;
        }
        return true;
    }

    private bool TryRunHoverAction(
        StreamWriter report, StreamWriter summary, PlacementAttempt attempt,
        PlacementTile[] before, uint[] stockConstBefore, ushort[] stockStructBefore,
        List<WatchedTile> watchedBefore,
        int mapper, int x, int y, int camX, int camY,
        string stageName, bool emitFinalCheckpoint,
        Action<int, PlacementTile[], int> record)
    {
        int result = E.DLL_MapAction(mapper, x, y, 0, attempt.Seat, true, true, 0);
        var sample = PlacementTiles(x, y);
        int relDiff, remoteDiff, stockDiff, constDiff, constMismatch;
        bool mutated = CheckAllBuffers(attempt, before, sample, stockConstBefore,
            stockStructBefore, watchedBefore, stageName, true,
            out relDiff, out remoteDiff, out stockDiff, out constDiff, out constMismatch);
        int packedMismatches = CountPackedAddressMismatches(sample, x, y, attempt.Width);
        record(result, sample, PreviewCount(before, sample));
        WritePlacement(report, attempt.Name, attempt.AttemptId, mapper, stageName, x, y, camX, camY, result, sample);
        WriteSummaryRow(summary, attempt, stageName);
        if (mutated)
        {
            AbortOnHoverMutation(summary, attempt, stageName, relDiff, remoteDiff, stockDiff, emitFinalCheckpoint);
            return false;
        }
        if (packedMismatches > 0)
        {
            AbortOnPackedMismatch(summary, attempt, stageName, packedMismatches, emitFinalCheckpoint);
            return false;
        }
        return true;
    }

    private bool TryRunHoverTick(
        StreamWriter report, StreamWriter summary, PlacementAttempt attempt,
        PlacementTile[] before, uint[] stockConstBefore, ushort[] stockStructBefore,
        List<WatchedTile> watchedBefore,
        int mapper, int x, int y, int camX, int camY, int actionResult,
        string stageName, bool emitFinalCheckpoint,
        Action<PlacementTile[], int> record)
    {
        TickAt(x, y, camX, camY);
        var sample = PlacementTiles(x, y);
        int relDiff, remoteDiff, stockDiff, constDiff, constMismatch;
        bool mutated = CheckAllBuffers(attempt, before, sample, stockConstBefore,
            stockStructBefore, watchedBefore, stageName, true,
            out relDiff, out remoteDiff, out stockDiff, out constDiff, out constMismatch);
        int packedMismatches = CountPackedAddressMismatches(sample, x, y, attempt.Width);
        record(sample, PreviewCount(before, sample));
        WritePlacement(report, attempt.Name, attempt.AttemptId, mapper, stageName, x, y, camX, camY, actionResult, sample);
        WriteSummaryRow(summary, attempt, stageName);
        if (mutated)
        {
            AbortOnHoverMutation(summary, attempt, stageName, relDiff, remoteDiff, stockDiff, emitFinalCheckpoint);
            return false;
        }
        if (packedMismatches > 0)
        {
            AbortOnPackedMismatch(summary, attempt, stageName, packedMismatches, emitFinalCheckpoint);
            return false;
        }
        return true;
    }

    private static void RecordStockConstructionObservation(
        PlacementAttempt attempt, PlacementTile[] before, PlacementTile[] sample,
        uint[] stockConstBefore, string stageLabel, bool isHoverStage,
        out int stockConstChanges, out int stockConstMismatches)
    {
        string stockConstPacked;
        InspectStockConstruction(attempt.Width, attempt.CursorX, attempt.CursorY, sample, stockConstBefore,
            out stockConstChanges, out stockConstMismatches, out stockConstPacked);
        attempt.ObservedStockPreviewChanges = stockConstChanges;
        attempt.ObservedStockPreviewMismatches = stockConstMismatches;
        attempt.ObservedStockPreviewPacked = stockConstPacked;
        attempt.StockPreviewChanges = Math.Max(attempt.StockPreviewChanges ?? 0, stockConstChanges);
        if (stockConstMismatches > 0)
        {
            attempt.StockConstructionDisagreement = true;
            attempt.StockConstructionErrors.Add(String.Format(
                "Stage {0} stock construction layer disagreed with width-{1} expectation (changed={2}, mismatches={3}, packed=[{4}]).",
                stageLabel, attempt.Width, stockConstChanges, stockConstMismatches, stockConstPacked));
        }

        if (attempt.Width == 800 && before != null && sample != null)
        {
            int sz = attempt.ExpectedMapperSize;
            int inConst = sz > 0 ? CountConstructionDiffInsideFootprint(before, sample, sz) : 0;
            int outConst = CountConstructionDiffOutsideFootprint(before, sample, attempt.ExpectedOccupied ? 0 : sz);
            if (isHoverStage)
            {
                if (attempt.ExpectedOccupied)
                {
                    if (stockConstChanges != 0 || inConst != 0 || outConst != 0)
                    {
                        attempt.StockConstructionDisagreement = true;
                        attempt.StockConstructionErrors.Add(String.Format(
                            "Stage {0} width-800 occupied hover unexpectedly wrote stock construction layer (stock={1}, local={2}, packed=[{3}]).",
                            stageLabel, stockConstChanges, inConst + outConst, stockConstPacked));
                    }
                }
                else if (sz > 0)
                {
                    int want = sz * sz;
                    if (stockConstChanges != want || inConst != want || outConst != 0)
                    {
                        int minOff, maxOff;
                        FootprintBounds(sz, out minOff, out maxOff);
                        attempt.StockConstructionDisagreement = true;
                        attempt.StockConstructionErrors.Add(String.Format(
                            "Stage {0} width-800 stock construction footprint mismatch (expected {1} cells inside [{2}..{3}], observed stock={4}, localInFootprint={5}, localOutsideFootprint={6}).",
                            stageLabel, want, minOff, maxOff, stockConstChanges, inConst, outConst));
                    }
                }
            }
            else if (stageLabel != "mapper-activation" && stageLabel != "mapper-activation-tick")
            {
                if (attempt.ExpectedOccupied)
                {
                    if (stockConstChanges != 0 || outConst != 0)
                    {
                        attempt.StockConstructionDisagreement = true;
                        attempt.StockConstructionErrors.Add(String.Format(
                            "Stage {0} width-800 occupied stage unexpectedly wrote stock construction layer (stock={1}, local={2}).",
                            stageLabel, stockConstChanges, outConst));
                    }
                }
                else if (sz > 0 && outConst > 0)
                {
                    int minOff, maxOff;
                    FootprintBounds(sz, out minOff, out maxOff);
                    attempt.StockConstructionDisagreement = true;
                    attempt.StockConstructionErrors.Add(String.Format(
                        "Stage {0} width-800 wrote {1} construction cells outside permitted [{2}..{3}] footprint.",
                        stageLabel, outConst, minOff, maxOff));
                }
            }
        }
    }

    private static bool CheckAllBuffers(
        PlacementAttempt attempt, PlacementTile[] before, PlacementTile[] sample,
        uint[] stockConstBefore, ushort[] stockStructBefore,
        List<WatchedTile> watchedBefore, string stageLabel, bool isHoverStage,
        out int relocatedChanges, out int remoteRelocatedChanges, out int stockStructChanges,
        out int stockConstChanges, out int stockConstMismatches)
    {
        relocatedChanges = CountStructureDiff(before, sample);
        remoteRelocatedChanges = CountWatchedRelocatedDiff(watchedBefore);
        RecordStockConstructionObservation(attempt, before, sample, stockConstBefore, stageLabel, isHoverStage,
            out stockConstChanges, out stockConstMismatches);
        stockStructChanges = CountStockStructureDiff(stockStructBefore);
        attempt.ObservedStockStructureChanges = stockStructChanges;
        attempt.ObservedWatchedStructureChanges = remoteRelocatedChanges;
        attempt.StockHoverStructureChanges = Math.Max(attempt.StockHoverStructureChanges ?? 0, stockStructChanges);
        attempt.WatchedHoverStructureChanges = Math.Max(attempt.WatchedHoverStructureChanges ?? 0, remoteRelocatedChanges);
        bool mutated = relocatedChanges > 0 || remoteRelocatedChanges > 0 || stockStructChanges > 0;
        if (mutated)
        {
            attempt.HoverMutatedStructure = true;
            if (remoteRelocatedChanges > 0) attempt.RemoteRelocatedMutation = true;
        }
        else if (!attempt.HoverMutatedStructure.HasValue)
        {
            attempt.HoverMutatedStructure = false;
        }
        return mutated;
    }

    private static PlacementAttempt AbortOnPackedMismatch(
        StreamWriter summary, PlacementAttempt attempt, string stageLabel,
        int mismatches, bool emitFinalCheckpoint)
    {
        attempt.ClickSkippedReason = String.Format("Stopped before click because {0} reported {1} invalid packed tile addresses.",
            stageLabel, mismatches);
        attempt.Passed = false;
        attempt.FailureReason = String.Format(
            "Stage {0} native packed tile addresses disagreed with width-{1} diamond geometry ({2} mismatches).",
            stageLabel, attempt.Width, mismatches);
        if (emitFinalCheckpoint) WriteSummaryRow(summary, attempt, "final");
        return attempt;
    }

    private static PlacementAttempt AbortOnActivationStockConstruction(
        StreamWriter summary, PlacementAttempt attempt, string stageLabel,
        int constChanges, int constMismatches, bool emitFinalCheckpoint)
    {
        attempt.ClickSkippedReason = String.Format("Stopped before hover and click because {0} unexpectedly wrote stock construction layer.",
            stageLabel);
        attempt.Passed = false;
        attempt.FailureReason = String.Format(
            "Stage {0} unexpectedly wrote stock construction layer before hover (width={1}, changed={2}, mismatches={3}, packed=[{4}]).",
            stageLabel, attempt.Width, constChanges, constMismatches, attempt.ObservedStockPreviewPacked);
        if (emitFinalCheckpoint) WriteSummaryRow(summary, attempt, "final");
        return attempt;
    }

    private static PlacementAttempt AbortOnHoverMutation(
        StreamWriter summary, PlacementAttempt attempt, string stageLabel,
        int relocatedChanges, int remoteRelocatedChanges, int stockStructChanges, bool emitFinalCheckpoint)
    {
        string detail = String.Format("{0} mutated native structure occupancy (relocated={1}, remoteRelocated={2}, stock={3}).",
            stageLabel, relocatedChanges, remoteRelocatedChanges, stockStructChanges);
        attempt.ClickSkippedReason = "Stopped hover and skipped click because " + detail;
        attempt.Passed = false;
        attempt.FailureReason = "A preview or mapper call (" + stageLabel + ") changed native structure occupancy (relocated=" +
                                relocatedChanges + ", remoteRelocated=" + remoteRelocatedChanges + ", stock=" + stockStructChanges + ").";
        if (emitFinalCheckpoint) WriteSummaryRow(summary, attempt, "final");
        return attempt;
    }

    private static void WriteSetupFailure(
        StreamWriter summary, string name, int width, int seat, int mapper,
        int cursorX, int cursorY, int viewX, int viewY, bool? fundsSettled,
        string failureReason, string clickSkippedReason)
    {
        var failed = new PlacementAttempt
        {
            Name = name, AttemptId = 0, Width = width, Seat = seat,
            Mapper = mapper, MapperSize = null,
            CursorX = cursorX, CursorY = cursorY, ViewX = viewX, ViewY = viewY, Attempts = 0,
            Passed = false, FailureReason = failureReason,
            FundsSettled = fundsSettled, HoverCollected = false, ClickCollected = false,
            ClickSkippedReason = clickSkippedReason,
            StartingStateValid = null, ClearFootprint = null,
            OwnedKeepAtCenter = null, AdjacentStockpile = null,
            InitialStockpiles = "", AddedBuildings = ""
        };
        WriteSummaryRow(summary, failed, "setup-failed");
    }

    private static void LogAttemptOutcome(PlacementAttempt a)
    {
        Console.WriteLine("Hover {0}, click {1}, preview tiles {2}/{3} (immediate/settled, stock {4}), occupied tiles {5} (stock hover {6}, click {7}), new IDs [{8}], added structures [{9}].",
            FmtNullable(a.HoverResult), FmtNullable(a.ClickResult),
            FmtNullable(a.PreviewImmediate), FmtNullable(a.PreviewSettled), FmtNullable(a.StockPreviewChanges),
            FmtNullable(a.CommittedStructureTiles), FmtNullable(a.StockHoverStructureChanges),
            FmtNullable(a.StockStructureChanges),
            String.Join(",", a.MatchingIds ?? new int[0]), a.AddedBuildings);
        if (!String.IsNullOrEmpty(a.ClickSkippedReason))
            Console.WriteLine("Click skipped: " + a.ClickSkippedReason);
        if (a.FundsAtClick != null) WritePlacementFunds("Before click", a.FundsAtClick);
        if (a.FundsAfterTick != null) WritePlacementFunds("After first tick", a.FundsAfterTick);
        if (a.FundsAfter != null) WritePlacementFunds("After " + SettleTicks + " ticks", a.FundsAfter);
    }

    private static IEnumerable<int[]> DeduplicateCandidates(IEnumerable<int[]> candidates)
    {
        var seen = new HashSet<long>();
        foreach (var pair in candidates)
        {
            long key = ((long)pair[0] << 32) | (uint)pair[1];
            if (seen.Add(key)) yield return pair;
        }
    }

    private static void FootprintBounds(int mapperSize, out int minOffset, out int maxOffset)
    {
        minOffset = -(mapperSize / 2);
        maxOffset = minOffset + mapperSize - 1;
    }

    private static bool FootprintFitsWindow(int mapperSize)
    {
        if (mapperSize <= 0) return false;
        int minOff, maxOff;
        FootprintBounds(mapperSize, out minOff, out maxOff);
        return minOff >= -PlacementRadius && maxOff <= PlacementRadius;
    }

    private static bool InsideFootprint(int dx, int dy, int mapperSize)
    {
        int minOff, maxOff;
        FootprintBounds(mapperSize, out minOff, out maxOff);
        return dx >= minOff && dx <= maxOff && dy >= minOff && dy <= maxOff;
    }

    private static int CountPreviewOutsideFootprint(PlacementTile[] before, PlacementTile[] after, int mapperSize)
    {
        if (before == null || after == null || mapperSize <= 0) return 0;
        int count = 0;
        for (int i = 0; i < before.Length; i++)
        {
            if (before[i].Construction == after[i].Construction && before[i].Alpha == after[i].Alpha) continue;
            int dx = i % PlacementSide - PlacementRadius;
            int dy = i / PlacementSide - PlacementRadius;
            if (!InsideFootprint(dx, dy, mapperSize)) count++;
        }
        return count;
    }

    private static int CountStructureDiffOutsideFootprint(PlacementTile[] before, PlacementTile[] after, int mapperSize)
    {
        if (before == null || after == null || mapperSize <= 0) return 0;
        int count = 0;
        for (int i = 0; i < before.Length; i++)
        {
            if (before[i].Structure == after[i].Structure) continue;
            int dx = i % PlacementSide - PlacementRadius;
            int dy = i / PlacementSide - PlacementRadius;
            if (!InsideFootprint(dx, dy, mapperSize)) count++;
        }
        return count;
    }

    private static bool IsClearFootprint(PlacementTile[] tiles, int mapperSize)
    {
        if (tiles == null || !FootprintFitsWindow(mapperSize)) return false;
        for (int i = 0; i < tiles.Length; i++)
        {
            int dx = i % PlacementSide - PlacementRadius;
            int dy = i / PlacementSide - PlacementRadius;
            if (!InsideFootprint(dx, dy, mapperSize)) continue;
            if (tiles[i].Structure != 0 || tiles[i].Wall != 0 || tiles[i].Organism != 0)
                return false;
        }
        return true;
    }

    private static bool SameBuildingMeta(Building a, Building b)
    {
        return a != null && b != null &&
               a.Id == b.Id && a.Type == b.Type && a.Owner == b.Owner &&
               a.X == b.X && a.Y == b.Y;
    }

    private static string FormatBuilding(Building b)
    {
        return String.Format("{0}:{1}:{2}@{3},{4}", b.Id, b.Type, b.Owner, b.X, b.Y);
    }

    private static void RecordObservedAdded(List<Building> observed, IEnumerable<Building> stageAdded, List<string> slotReuses)
    {
        foreach (var b in stageAdded)
        {
            if (observed.Any(e => SameBuildingMeta(e, b))) continue;
            var prior = observed.FirstOrDefault(e => e.Id == b.Id);
            if (prior != null)
                slotReuses.Add(FormatBuilding(prior) + " -> " + FormatBuilding(b));
            observed.Add(b);
        }
    }

    private sealed class ClickStageSnapshot
    {
        internal PlacementTile[] Tiles;
        internal ushort[] StockStructure;
        internal int LocalDiff, StockDiff, RemoteDiff;
        internal Dictionary<int, Building> AllBuildings;
        internal List<Building> StageAdded;
        internal List<string> StageInitialChanges;
    }

    private ClickStageSnapshot CaptureClickStage(
        PlacementAttempt attempt, Battlefield board, Dictionary<int, Building> initial,
        PlacementTile[] before, uint[] stockConstBefore, ushort[] stockStructBefore, List<WatchedTile> watchedBefore,
        List<Building> observedAdded, List<string> slotReuses, List<string> allInitialChanges,
        int x, int y, int seat, int structureType, string stageLabel, bool isFirstClickStage)
    {
        var tiles = PlacementTiles(x, y);
        var stockSnap = SnapshotStockStructure();
        int localDiff = CountStructureDiff(before, tiles);
        int stockDiff = CountUshortDiff(stockStructBefore, stockSnap);
        int remoteDiff = CountWatchedRelocatedDiff(watchedBefore);
        int stockConstChanges, stockConstMismatches;
        RecordStockConstructionObservation(attempt, before, tiles, stockConstBefore, stageLabel, false,
            out stockConstChanges, out stockConstMismatches);

        var allBuildings = board.Buildings().ToDictionary(b => b.Id);
        var stageAdded = allBuildings.Values.Where(b => !initial.ContainsKey(b.Id)).OrderBy(b => b.Id).ToList();
        var stageInitialChanges = CheckInitialBuildingsIntact(initial, allBuildings);
        foreach (var change in stageInitialChanges)
            if (!allInitialChanges.Contains(change)) allInitialChanges.Add(change);
        RecordObservedAdded(observedAdded, stageAdded, slotReuses);

        attempt.ObservedStockStructureChanges = stockDiff;
        attempt.StockStructureChanges = isFirstClickStage
            ? stockDiff
            : Math.Max(attempt.StockStructureChanges ?? 0, stockDiff);
        attempt.ObservedWatchedStructureChanges = remoteDiff;
        attempt.WatchedClickStructureChanges = isFirstClickStage
            ? remoteDiff
            : Math.Max(attempt.WatchedClickStructureChanges ?? 0, remoteDiff);
        if (remoteDiff > 0) attempt.RemoteRelocatedMutation = true;

        attempt.ObservedAddedBuildings = FormatBuildings(stageAdded);
        attempt.AddedBuildings = FormatBuildings(observedAdded);
        attempt.AddedMatchingCount = observedAdded.Count(b => b.Owner == seat && b.Type == structureType);
        attempt.ObservedInitialBuildingChanges = String.Join(";", stageInitialChanges);
        attempt.InitialBuildingChanges = String.Join(";", allInitialChanges);

        return new ClickStageSnapshot
        {
            Tiles = tiles, StockStructure = stockSnap,
            LocalDiff = localDiff, StockDiff = stockDiff, RemoteDiff = remoteDiff,
            AllBuildings = allBuildings, StageAdded = stageAdded,
            StageInitialChanges = stageInitialChanges
        };
    }

    private static int CountConstructionDiffInsideFootprint(PlacementTile[] before, PlacementTile[] after, int mapperSize)
    {
        if (before == null || after == null || mapperSize <= 0) return 0;
        int count = 0;
        for (int i = 0; i < before.Length; i++)
        {
            if (before[i].Construction == after[i].Construction) continue;
            int dx = i % PlacementSide - PlacementRadius;
            int dy = i / PlacementSide - PlacementRadius;
            if (InsideFootprint(dx, dy, mapperSize)) count++;
        }
        return count;
    }

    private static int CountConstructionDiffOutsideFootprint(PlacementTile[] before, PlacementTile[] after, int mapperSize)
    {
        if (before == null || after == null) return 0;
        int count = 0;
        for (int i = 0; i < before.Length; i++)
        {
            if (before[i].Construction == after[i].Construction) continue;
            if (mapperSize <= 0)
            {
                count++;
                continue;
            }
            int dx = i % PlacementSide - PlacementRadius;
            int dy = i / PlacementSide - PlacementRadius;
            if (!InsideFootprint(dx, dy, mapperSize)) count++;
        }
        return count;
    }

    private static void InspectStockConstruction(
        int mapWidth, int cx, int cy, PlacementTile[] sample, uint[] stockConstBefore,
        out int changedCount, out int mismatchCount, out string packedList)
    {
        changedCount = 0;
        mismatchCount = 0;
        packedList = "";
        if (stockConstBefore == null) return;

        Dictionary<int, uint> expectedByOffset = null;
        if (mapWidth == 800 && sample != null)
        {
            expectedByOffset = new Dictionary<int, uint>(sample.Length);
            for (int i = 0; i < sample.Length; i++)
            {
                int dx = i % PlacementSide - PlacementRadius;
                int dy = i / PlacementSide - PlacementRadius;
                int off = PackedDiamondAddress(cx + dx, cy + dy, 800);
                if (off >= 0 && off < StockCells)
                    expectedByOffset[off] = (uint)sample[i].Construction;
            }
        }

        byte* image = (byte*)GameBuild.RequireSupportedModule().ToPointer();
        uint* layer = (uint*)(image + StockConstructionLayerRva);
        var packed = new List<string>();
        for (int i = 0; i < StockCells; i++)
        {
            uint cur = layer[i];
            uint b0 = stockConstBefore[i];
            if (cur != b0)
            {
                changedCount++;
                if (packed.Count < 64) packed.Add(i.ToString());
            }
            uint expVal;
            uint want = (expectedByOffset != null && expectedByOffset.TryGetValue(i, out expVal)) ? expVal : b0;
            if (cur != want) mismatchCount++;
        }
        if (changedCount > 64) packed.Add("+" + (changedCount - 64));
        packedList = String.Join(";", packed);
    }

    internal static int PackedDiamondAddress(int x, int y, int mapWidth)
    {
        int half = mapWidth / 2;
        int rowStart;
        if (y < half)
        {
            rowStart = y * (y + 1);
        }
        else
        {
            int k = y - half;
            rowStart = half * (half + 1) + k * (2 * half + 1 - k);
        }
        int left = half - Math.Min(y + 1, mapWidth - y);
        return rowStart + (x - left);
    }

    private static int CountPackedAddressMismatches(PlacementTile[] tiles, int cx, int cy, int mapWidth)
    {
        if (tiles == null || mapWidth <= 0) return 0;
        int mismatches = 0;
        for (int i = 0; i < tiles.Length; i++)
        {
            int dx = i % PlacementSide - PlacementRadius;
            int dy = i / PlacementSide - PlacementRadius;
            if (tiles[i].Offset != PackedDiamondAddress(cx + dx, cy + dy, mapWidth))
                mismatches++;
        }
        return mismatches;
    }

    private static Dictionary<int, ushort> BuildExpectedStageStockMap(
        int mapWidth, PlacementTile[] before, PlacementTile[] stageTiles,
        int mapperSize, HashSet<int> matchingIdSet)
    {
        var expected = new Dictionary<int, ushort>();
        if (mapWidth != 800 || before == null || stageTiles == null) return expected;
        for (int i = 0; i < before.Length; i++)
        {
            int sStruct = stageTiles[i].Structure;
            if (sStruct == before[i].Structure || !matchingIdSet.Contains(sStruct)) continue;
            int dx = i % PlacementSide - PlacementRadius;
            int dy = i / PlacementSide - PlacementRadius;
            if (!InsideFootprint(dx, dy, mapperSize)) continue;
            int off = before[i].Offset;
            if (off >= 0 && off < StockCells)
                expected[off] = (ushort)sStruct;
        }
        return expected;
    }

    private static void ValidateCompleteControlledPlacement(
        string caseName, int structureType, int mapperSize, int x, int y,
        List<Building> matchingAdded, Dictionary<int, List<int[]>> changedById,
        int committedTiles, List<string> failures)
    {
        int expectedSize = ExpectedMapperSizeForCase(caseName, structureType);
        if (expectedSize <= 0)
        {
            failures.Add(String.Format("Unsupported placement case/structure type ({0}, type={1}).", caseName, structureType));
            return;
        }
        if (mapperSize != expectedSize)
            failures.Add(String.Format("Unexpected mapper size {0} for {1} (expected {2}).", mapperSize, caseName, expectedSize));

        if (structureType == 10)
        {
            int[][] quadrants = { new[] { -2, -2 }, new[] { 1, -2 }, new[] { -2, 1 }, new[] { 1, 1 } };
            if (matchingAdded.Count != 4 || committedTiles != 16)
                failures.Add(String.Format(
                    "Incomplete stockpile placement (expected 4 buildings and 16 tiles across four 2x2 quadrants; got {0} buildings and {1} tiles).",
                    matchingAdded.Count, committedTiles));
            foreach (var q in quadrants)
            {
                int ax = x + q[0], ay = y + q[1];
                var match = matchingAdded.Where(b => b.X == ax && b.Y == ay).ToList();
                if (match.Count != 1)
                {
                    failures.Add(String.Format("Expected 1 stockpile building at quadrant anchor ({0},{1}), found {2}.", ax, ay, match.Count));
                    continue;
                }
                List<int[]> pts;
                if (!changedById.TryGetValue(match[0].Id, out pts) || pts.Count != 4)
                {
                    failures.Add(String.Format("Stockpile building {0}@{1},{2} expected 4 tiles in 2x2 quadrant, found {3}.",
                        match[0].Id, ax, ay, pts == null ? 0 : pts.Count));
                    continue;
                }
                var actualSet = new HashSet<long>(pts.Select(p => ((long)p[0] << 32) | (uint)p[1]));
                for (int oy = 0; oy < 2; oy++)
                    for (int ox = 0; ox < 2; ox++)
                        if (!actualSet.Contains(((long)(ax + ox) << 32) | (uint)(ay + oy)))
                            failures.Add(String.Format("Stockpile building {0}@{1},{2} missing quadrant tile ({3},{4}).",
                                match[0].Id, ax, ay, ax + ox, ay + oy));
            }
        }
        else if (structureType == 1 || structureType == 19)
        {
            int ax = x - 2, ay = y - 2;
            if (matchingAdded.Count != 1 || committedTiles != 16)
                failures.Add(String.Format(
                    "Incomplete 4x4 placement (expected 1 building and 16 tiles; got {0} buildings and {1} tiles).",
                    matchingAdded.Count, committedTiles));
            var match = matchingAdded.Where(b => b.X == ax && b.Y == ay).ToList();
            if (match.Count != 1)
            {
                failures.Add(String.Format("Expected 1 4x4 building at anchor ({0},{1}), found {2}.", ax, ay, match.Count));
            }
            else
            {
                List<int[]> pts;
                if (!changedById.TryGetValue(match[0].Id, out pts) || pts.Count != 16)
                {
                    failures.Add(String.Format("4x4 building {0}@{1},{2} expected 16 tiles, found {3}.",
                        match[0].Id, ax, ay, pts == null ? 0 : pts.Count));
                }
                else
                {
                    var actualSet = new HashSet<long>(pts.Select(p => ((long)p[0] << 32) | (uint)p[1]));
                    for (int oy = 0; oy < 4; oy++)
                        for (int ox = 0; ox < 4; ox++)
                            if (!actualSet.Contains(((long)(ax + ox) << 32) | (uint)(ay + oy)))
                                failures.Add(String.Format("4x4 building {0}@{1},{2} missing tile ({3},{4}).",
                                    match[0].Id, ax, ay, ax + ox, ay + oy));
                }
            }
        }
    }

    private static List<string> CheckInitialBuildingsIntact(
        Dictionary<int, Building> initial, Dictionary<int, Building> current)
    {
        var issues = new List<string>();
        foreach (var kv in initial.OrderBy(p => p.Key))
        {
            Building cur;
            if (!current.TryGetValue(kv.Key, out cur))
                issues.Add("missing:" + FormatBuilding(kv.Value));
            else if (!SameBuildingMeta(kv.Value, cur))
                issues.Add("mutated:" + FormatBuilding(kv.Value) + "->" + FormatBuilding(cur));
        }
        return issues;
    }

    private static int CountUshortDiff(ushort[] before, ushort[] after)
    {
        int changed = 0;
        for (int i = 0; i < before.Length; i++)
            if (before[i] != after[i]) changed++;
        return changed;
    }

    private static int CountStructureDiff(PlacementTile[] before, PlacementTile[] after)
    {
        int count = 0;
        for (int i = 0; i < before.Length; i++)
            if (before[i].Structure != after[i].Structure) count++;
        return count;
    }

    private static bool SamePlacementFunds(PlayerEconomy before, PlayerEconomy after)
    {
        return before.Gold == after.Gold &&
               before.Stock(Enums.Goods.STORED_WOOD_PLANKS) == after.Stock(Enums.Goods.STORED_WOOD_PLANKS) &&
               before.Stock(Enums.Goods.STORED_STONE_BLOCKS) == after.Stock(Enums.Goods.STORED_STONE_BLOCKS);
    }

    private static void WritePlacementFunds(string stage, PlayerEconomy funds)
    {
        Console.WriteLine("{0}: clock {1}, gold {2}, timber {3}, stone {4}.", stage, funds.Clock, funds.Gold,
            funds.Stock(Enums.Goods.STORED_WOOD_PLANKS), funds.Stock(Enums.Goods.STORED_STONE_BLOCKS));
    }

    private static string FormatStockpiles(IEnumerable<Building> buildings)
    {
        return String.Join(";", buildings.Select(b => b.Id + "@" + b.X + "," + b.Y));
    }

    private static string FormatBuildings(IEnumerable<Building> buildings)
    {
        return String.Join(";", buildings.Select(b => String.Format("{0}:{1}:{2}@{3},{4}", b.Id, b.Type, b.Owner, b.X, b.Y)));
    }

    private static string FmtNullable(int? value)
    {
        return value.HasValue ? value.Value.ToString() : "";
    }

    private static string FmtNullable(bool? value)
    {
        return value.HasValue ? (value.Value ? "true" : "false") : "";
    }

    private static string[] FundsColumns(PlayerEconomy funds)
    {
        if (funds == null) return new[] { "", "", "", "" };
        return new[]
        {
            funds.Clock.ToString(),
            funds.Gold.ToString(),
            funds.Stock(Enums.Goods.STORED_WOOD_PLANKS).ToString(),
            funds.Stock(Enums.Goods.STORED_STONE_BLOCKS).ToString()
        };
    }

    private static uint[] SnapshotStockConstruction()
    {
        byte* image = (byte*)GameBuild.RequireSupportedModule().ToPointer();
        uint* layer = (uint*)(image + StockConstructionLayerRva);
        var copy = new uint[StockCells];
        for (int i = 0; i < StockCells; i++) copy[i] = layer[i];
        return copy;
    }

    private static ushort[] SnapshotStockStructure()
    {
        byte* image = (byte*)GameBuild.RequireSupportedModule().ToPointer();
        ushort* layer = (ushort*)(image + StockStructureLayerRva);
        var copy = new ushort[StockCells];
        for (int i = 0; i < StockCells; i++) copy[i] = layer[i];
        return copy;
    }

    private static int CountStockStructureDiff(ushort[] before)
    {
        byte* image = (byte*)GameBuild.RequireSupportedModule().ToPointer();
        ushort* layer = (ushort*)(image + StockStructureLayerRva);
        int changed = 0;
        for (int i = 0; i < StockCells; i++) if (layer[i] != before[i]) changed++;
        return changed;
    }

    private static int CountNonZero(ushort[] data)
    {
        int count = 0;
        for (int i = 0; i < data.Length; i++) if (data[i] != 0) count++;
        return count;
    }

    private PlacementTile[] PlacementTiles(int x, int y)
    {
        if (!SamplingWindowInBounds(x, y))
            throw new ArgumentOutOfRangeException("x", String.Format("Sampling window around ({0},{1}) extends outside map bounds (width {2}).", x, y, width));
        var result = new PlacementTile[PlacementSide * PlacementSide];
        for (int dy = -PlacementRadius; dy <= PlacementRadius; dy++)
            for (int dx = -PlacementRadius; dx <= PlacementRadius; dx++)
            {
                var hit = new E.LogicDebugInfo();
                E.DLL_GetLayerDebug(x + dx, y + dy, (byte*)&hit);
                result[(dy + PlacementRadius) * PlacementSide + dx + PlacementRadius] = new PlacementTile
                {
                    Structure = hit.structure_layer, Construction = hit.construction_gfx_layer,
                    Alpha = hit.alpha_gfx_layer, Graphic = hit.gfx_layer, Offset = hit.mapOfset,
                    Height = hit.height_layer, GroundHeight = hit.default_height_layer, Logic = hit.logic_layer,
                    Logic2 = hit.logic2_layer, Wall = hit.wall_gfx_layer, Organism = hit.organism_layer
                };
            }
        return result;
    }

    private static int PreviewCount(PlacementTile[] before, PlacementTile[] after)
    {
        return Enumerable.Range(0, before.Length).Count(i => before[i].Construction != after[i].Construction ||
                                                             before[i].Alpha != after[i].Alpha);
    }

    private static string SanitizeField(string text)
    {
        return String.IsNullOrEmpty(text) ? "" : text.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
    }

    private static void WriteSummaryRow(StreamWriter summary, PlacementAttempt a, string checkpoint)
    {
        int center = PlacementRadius * PlacementSide + PlacementRadius;
        bool hasBefore = a.Before != null;
        var cBefore = hasBefore ? a.Before[center] : new PlacementTile();
        int? cAfterStruct = a.After != null ? (int?)a.After[center].Structure : null;
        bool? passedField = (checkpoint == "final" || checkpoint == "setup-failed") ? a.Passed : null;
        var fields = new List<string>
        {
            a.Name, a.AttemptId.ToString(), checkpoint,
            a.Width.ToString(), a.Seat.ToString(), a.Mapper.ToString(), FmtNullable(a.MapperSize),
            a.CursorX.ToString(), a.CursorY.ToString(), a.ViewX.ToString(), a.ViewY.ToString(), a.Attempts.ToString(),
            FmtNullable(passedField), SanitizeField(a.FailureReason),
            FmtNullable(a.FundsSettled), a.HoverCollected ? "true" : "false",
            a.ClickCollected ? "true" : "false", SanitizeField(a.ClickSkippedReason),
            FmtNullable(a.StartingStateValid), FmtNullable(a.ClearFootprint),
            FmtNullable(a.OwnedKeepAtCenter), FmtNullable(a.AdjacentStockpile),
            SanitizeField(a.InitialStockpiles),
            FmtNullable(a.HoverResult), FmtNullable(a.PanResult), FmtNullable(a.AlternateResult),
            FmtNullable(a.RestoredResult), FmtNullable(a.ClickResult),
            FmtNullable(a.PreviewImmediate), FmtNullable(a.PreviewSettled),
            FmtNullable(a.PreviewPanImmediate), FmtNullable(a.PreviewPan),
            FmtNullable(a.PreviewAlternateImmediate), FmtNullable(a.PreviewAlternate),
            FmtNullable(a.PreviewRestoredImmediate), FmtNullable(a.PreviewRestored),
            FmtNullable(a.HoverMutatedStructure),
            FmtNullable(a.ClickImmediateStructureChanges), FmtNullable(a.ClickAfterTickStructureChanges),
            FmtNullable(a.SettledStructureChanges), FmtNullable(a.CommittedStructureTiles),
            SanitizeField(a.AddedBuildings), FmtNullable(a.AddedMatchingCount)
        };
        fields.AddRange(FundsColumns(a.FundsBefore));
        fields.AddRange(FundsColumns(a.FundsAtClick));
        fields.AddRange(FundsColumns(a.FundsAfterTick));
        fields.AddRange(FundsColumns(a.FundsAfter));
        fields.AddRange(new[]
        {
            hasBefore ? cBefore.Offset.ToString() : "",
            hasBefore ? cBefore.Structure.ToString() : "",
            FmtNullable(cAfterStruct),
            hasBefore ? cBefore.Height.ToString() : "",
            hasBefore ? cBefore.GroundHeight.ToString() : "",
            hasBefore ? cBefore.Logic.ToString() : "",
            hasBefore ? cBefore.Logic2.ToString() : "",
            hasBefore ? cBefore.Wall.ToString() : "",
            hasBefore ? cBefore.Organism.ToString() : "",
            FmtNullable(a.StockStructureInitialNonZero),
            FmtNullable(a.StockPreviewChanges),
            FmtNullable(a.StockHoverStructureChanges),
            FmtNullable(a.StockStructureChanges),
            FmtNullable(a.ObservedStockStructureChanges),
            FmtNullable(a.ObservedWatchedStructureChanges),
            FmtNullable(a.WatchedHoverStructureChanges),
            FmtNullable(a.WatchedClickStructureChanges),
            SanitizeField(a.ObservedAddedBuildings),
            SanitizeField(a.ObservedInitialBuildingChanges),
            SanitizeField(a.InitialBuildingChanges),
            FmtNullable(a.ObservedStockPreviewChanges),
            FmtNullable(a.ObservedStockPreviewMismatches),
            SanitizeField(a.ObservedStockPreviewPacked)
        });
        summary.WriteLine(String.Join("\t", fields));
        summary.Flush();
    }

    private static void WritePlacement(StreamWriter output, string name, int attemptId, int mapper, string stage,
                                       int x, int y, int viewX, int viewY, int status, PlacementTile[] tiles)
    {
        for (int i = 0; i < tiles.Length; i++)
        {
            var tile = tiles[i];
            output.WriteLine("{0}\t{1}\t{2}\t{3}\t{4}\t{5}\t{6}\t{7}\t{8}\t{9}\t{10}\t{11}\t{12}\t{13}\t{14}\t{15}\t{16}\t{17}\t{18}\t{19}\t{20}\t{21}",
                name, attemptId, mapper, stage, x, y, viewX, viewY, status,
                i % PlacementSide - PlacementRadius, i / PlacementSide - PlacementRadius,
                tile.Offset, tile.Structure, tile.Construction, tile.Alpha, tile.Graphic,
                tile.Height, tile.GroundHeight, tile.Logic, tile.Logic2, tile.Wall, tile.Organism);
        }
        output.Flush();
    }
}
