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

    internal sealed class PlacementAttempt
    {
        internal string Name;
        internal int AttemptId, Width, Seat, Mapper, CursorX, CursorY, ViewX, ViewY, Attempts;
        internal int? MapperSize;
        internal bool? Passed, FundsSettled;
        internal bool HoverCollected, ClickCollected;
        internal bool? StartingStateValid, ClearFootprint, OwnedKeepAtCenter, AdjacentStockpile;
        internal bool? HoverMutatedStructure;
        internal string FailureReason, ClickSkippedReason, InitialStockpiles, AddedBuildings;
        internal int? HoverResult, PanResult, AlternateResult, RestoredResult, ClickResult;
        internal int? PreviewImmediate, PreviewSettled;
        internal int? PreviewPanImmediate, PreviewPan, PreviewAlternateImmediate, PreviewAlternate;
        internal int? PreviewRestoredImmediate, PreviewRestored;
        internal int? ClickImmediateStructureChanges, SettledStructureChanges, CommittedStructureTiles, AddedMatchingCount;
        internal PlayerEconomy FundsBefore, FundsAtClick, FundsAfterTick, FundsAfter;
        internal PlacementTile[] Before, Immediate, Drawn, PannedImmediate, Panned;
        internal PlacementTile[] AlternateImmediate, Alternate, RestoredImmediate, Restored, Clicked, After;
        internal int PanViewX, PanViewY;
        internal int? StockStructureInitialNonZero, StockPreviewChanges, StockHoverStructureChanges, StockStructureChanges;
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
        "clickImmediateStructureChanges\tsettledStructureChanges\tcommittedStructureTiles\t" +
        "addedBuildings\taddedMatchingCount\t" +
        "clockBefore\tgoldBefore\ttimberBefore\tstoneBefore\t" +
        "clockAtClick\tgoldAtClick\ttimberAtClick\tstoneAtClick\t" +
        "clockAfterTick\tgoldAfterTick\ttimberAfterTick\tstoneAfterTick\t" +
        "clockAfter\tgoldAfter\ttimberAfter\tstoneAfter\t" +
        "centerPacked\tcenterStructureBefore\tcenterStructureAfter\tcenterHeight\t" +
        "centerGroundHeight\tcenterLogic\tcenterLogic2\tcenterWall\tcenterOrganism\t" +
        "stockStructureInitialNonZero\tstockPreviewChanges\tstockHoverStructureChanges\tstockStructureChanges";

    private const int PlacementRadius = 12, PlacementSide = PlacementRadius * 2 + 1;
    private const int SettleTicks = 32, FundsStabilityTicks = 32, MaxFundsSettleTicks = 2000;
    private const int StockCells = 320800, StockConstructionLayerRva = 0x4411fb0, StockStructureLayerRva = 0x4b6aa50;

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
            if (phase == "stockpile-valid" || phase == "stockpile-occupied")
            {
                WriteSetupFailure(summary, phase, mapWidth, 1, (int)BuildOption.Find("stockpile").Mapper,
                    center, center, center, center, null, reason, skipped);
            }
            else if (phase == "placement")
            {
                var cases = new[]
                {
                    Tuple.Create("stockpile-near-home", (int)BuildOption.Find("stockpile").Mapper),
                    Tuple.Create("hovel-west-of-seam", (int)BuildOption.Find("hovel").Mapper),
                    Tuple.Create("hovel-east-of-seam", (int)BuildOption.Find("hovel").Mapper),
                    Tuple.Create("granary-east-of-seam", (int)BuildOption.Find("granary").Mapper)
                };
                foreach (var entry in cases)
                {
                    WriteSetupFailure(summary, entry.Item1, mapWidth, 1, entry.Item2,
                        center, center, center, center, null, reason, skipped);
                }
            }
        }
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

    private static bool IsUnexpectedOccupancyMutation(PlacementAttempt attempt)
    {
        return attempt != null &&
               ((attempt.HoverMutatedStructure ?? false) || (attempt.StockHoverStructureChanges ?? 0) > 0);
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
                var failed = SamplePlacementAttempt(
                    report, summary, loaded, board, name, stockpile, x, y, viewX, viewY, 1, 1,
                    occupied, false, null, "Keep check failed: " + keepError,
                    earlyStockpiles, true, true, true);
                throw new IOException("Unexpected native placement readback for " + name + ": " + failed.FailureReason);
            }

            if (!SamplingWindowInBounds(x, y))
            {
                var oobStockpiles = board.Buildings()
                    .Where(b => b.Owner == loaded.playerID && b.Type == (int)stockpile.Structure)
                    .OrderBy(b => b.Id).ToList();
                var oobAttempt = SamplePlacementAttempt(
                    report, summary, loaded, board, name, stockpile, x, y, viewX, viewY, 1, 1,
                    occupied, false, null, null, oobStockpiles, true, true, true);
                throw new IOException("Unexpected native placement readback for " + name + ": " + oobAttempt.FailureReason);
            }

            var settle = SettlePlacementFunds(x, y, viewX, viewY);
            var homeStockpiles = board.Buildings()
                .Where(b => b.Owner == loaded.playerID && b.Type == (int)stockpile.Structure)
                .OrderBy(b => b.Id).ToList();

            var attempt = SamplePlacementAttempt(
                report, summary, loaded, board, name, stockpile, x, y, viewX, viewY, 1, 1,
                occupied, false, settle, null, homeStockpiles, true, true, true);

            Console.WriteLine("{0}: width {1}, seat {2}, mapper {3}, size {4}, cursor ({5},{6}), camera ({7},{8}), rotation 0, zoom 1, viewport 32x32.",
                name, loaded.mapSize, loaded.playerID, attempt.Mapper, FmtNullable(attempt.MapperSize), x, y, viewX, viewY);
            Console.WriteLine("Initial stockpiles: " + String.Join(" ", homeStockpiles.Select(b => b.Id + "@" + b.X + "," + b.Y)));
            if (attempt.FundsBefore != null) WritePlacementFunds("Before hover", attempt.FundsBefore);
            LogAttemptOutcome(attempt);

            if (attempt.Passed != true)
                throw new IOException("Unexpected native placement readback for " + name + ": " + attempt.FailureReason);
        }
    }

    private void CheckPlacementFootprints()
    {
        checkApproaches = true;
        var stockpileOption = BuildOption.Find("stockpile");
        var hovelOption = BuildOption.Find("hovel");
        var granaryOption = BuildOption.Find("granary");
        var matchedStockpile = new[] { StartX(1) + 7, StartY(1) - 4 };
        var hovelWestSites = new[] { new[] { mid - 12, mid + 10 }, new[] { mid - 12, mid + 15 } };
        var hovelEastSites = new[] { new[] { mid + 12, mid + 10 }, new[] { mid + 12, mid + 15 } };
        var granaryEastSites = new[] { new[] { mid + 21, mid + 22 }, new[] { mid + 27, mid + 22 } };
        var setupSpecs = new[]
        {
            Tuple.Create("stockpile-near-home", stockpileOption, matchedStockpile, true),
            Tuple.Create("hovel-west-of-seam", hovelOption, hovelWestSites[0], false),
            Tuple.Create("hovel-east-of-seam", hovelOption, hovelEastSites[0], false),
            Tuple.Create("granary-east-of-seam", granaryOption, granaryEastSites[0], false)
        };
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
                foreach (var spec in setupSpecs)
                {
                    WriteSetupFailure(summary, spec.Item1, width, LocalSeat, (int)spec.Item2.Mapper,
                        spec.Item3[0], spec.Item3[1], spec.Item3[0], spec.Item3[1], null,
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
                foreach (var spec in setupSpecs)
                {
                    SamplePlacementAttempt(
                        report, summary, loaded, board, spec.Item1, spec.Item2,
                        spec.Item3[0], spec.Item3[1], spec.Item3[0], spec.Item3[1],
                        1, 1, false, true, null, "Keep check failed: " + keepError,
                        earlyStockpiles, spec.Item4, false, true);
                    failedCases.Add(spec.Item1);
                }
            }
            else
            {
                var settle = SettlePlacementFunds(mid, mid, mid, mid);
                var existing = board.Buildings()
                    .Where(b => b.Owner == loaded.playerID && b.Type == (int)stockpileOption.Structure)
                    .OrderBy(b => b.Id).ToList();
                Console.WriteLine("Initial stockpiles: " + String.Join(" ", existing.Select(b => b.Id + "@" + b.X + "," + b.Y)));

                if (!settle.Settled)
                {
                    foreach (var spec in setupSpecs)
                    {
                        SamplePlacementAttempt(
                            report, summary, loaded, board, spec.Item1, spec.Item2,
                            spec.Item3[0], spec.Item3[1], spec.Item3[0], spec.Item3[1],
                            1, 1, false, true, settle, null, existing, spec.Item4, false, true);
                        failedCases.Add(spec.Item1);
                    }
                }
                else
                {
                    string taintedByCase = null;
                    if (existing.Count == 0)
                    {
                        var missingStockpile = SamplePlacementAttempt(
                            report, summary, loaded, board, "stockpile-near-home", stockpileOption,
                            matchedStockpile[0], matchedStockpile[1], matchedStockpile[0], matchedStockpile[1],
                            1, 1, false, true, settle, null, existing, true, false, true);
                        Console.WriteLine("stockpile-near-home FAILED (setup): " + missingStockpile.FailureReason);
                        failedCases.Add("stockpile-near-home");
                        if (IsUnexpectedOccupancyMutation(missingStockpile))
                            taintedByCase = "stockpile-near-home";
                    }
                    else
                    {
                        var directions = new[] { new[] { 1, 0 }, new[] { 0, 1 }, new[] { -1, 0 }, new[] { 0, -1 } };
                        var ringSites = from radius in Enumerable.Range(1, 9)
                                        from anchor in existing
                                        from axis in directions
                                        select new[] { anchor.X + axis[0] * radius, anchor.Y + axis[1] * radius };
                        var candidateSites = DeduplicateCandidates(new[] { matchedStockpile }.Concat(ringSites));
                        var stockpileResult = ProbePlacementCase(report, summary, loaded, board, settle,
                            "stockpile-near-home", stockpileOption, candidateSites, existing, true);
                        if (stockpileResult.Passed != true) failedCases.Add("stockpile-near-home");
                        if (IsUnexpectedOccupancyMutation(stockpileResult))
                            taintedByCase = "stockpile-near-home";
                    }

                    // Independent seam controls run when the simulation has not suffered an
                    // unexpected mapper-activation/hover occupancy mutation; once tainted,
                    // remaining cases are explicitly reported as uncollected without running
                    // further hovers or clicks against the mutated native state.
                    var independentCases = new[]
                    {
                        Tuple.Create("hovel-west-of-seam", hovelOption, hovelWestSites),
                        Tuple.Create("hovel-east-of-seam", hovelOption, hovelEastSites),
                        Tuple.Create("granary-east-of-seam", granaryOption, granaryEastSites)
                    };
                    foreach (var spec in independentCases)
                    {
                        if (!String.IsNullOrEmpty(taintedByCase))
                        {
                            string skipReason = "Skipped because prior case '" + taintedByCase +
                                                "' mutated native structure occupancy during mapper activation or hover.";
                            string failReason = "Phase simulation tainted by unexpected occupancy mutation during " +
                                                taintedByCase + "; case left uncollected.";
                            Console.WriteLine("{0} UNCOLLECTED: {1}", spec.Item1, failReason);
                            WriteSetupFailure(summary, spec.Item1, loaded.mapSize, loaded.playerID,
                                (int)spec.Item2.Mapper, spec.Item3[0][0], spec.Item3[0][1],
                                spec.Item3[0][0], spec.Item3[0][1], true, failReason, skipReason);
                            failedCases.Add(spec.Item1);
                            continue;
                        }
                        var caseResult = ProbePlacementCase(report, summary, loaded, board, settle,
                            spec.Item1, spec.Item2, spec.Item3, existing, false);
                        if (caseResult.Passed != true) failedCases.Add(spec.Item1);
                        if (IsUnexpectedOccupancyMutation(caseResult))
                            taintedByCase = spec.Item1;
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
        List<Building> initialStockpiles, bool requireAdjacentStockpile)
    {
        int attempted = 0;
        PlacementAttempt representativeFailure = null;
        int[] firstCandidate = null;

        foreach (int[] cursor in candidates)
        {
            if (firstCandidate == null) firstCandidate = cursor;
            int x = cursor[0], y = cursor[1];
            if (!SamplingWindowInBounds(x, y)) continue;
            attempted++;

            var attempt = SamplePlacementAttempt(
                report, summary, loaded, board, name, build, x, y, x, y, attempted, attempted,
                false, true, settle, null, initialStockpiles, requireAdjacentStockpile, false, false);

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

            // Stop immediately on split-brain side effects (mapper-activation or hover
            // occupancy mutation in either buffer, stock preview write with zero relocated
            // preview, building created, funds spent, or stock structure corruption without
            // relocated readback) so failed runs do not spam phantom buildings.
            bool sideEffect = IsUnexpectedOccupancyMutation(attempt) ||
                              ((attempt.PreviewImmediate ?? 0) == 0 && (attempt.StockPreviewChanges ?? 0) > 0) ||
                              !String.IsNullOrEmpty(attempt.AddedBuildings) ||
                              (attempt.StockStructureChanges ?? 0) > 0 ||
                              (attempt.ClickCollected && attempt.FundsAtClick != null && attempt.FundsAfter != null &&
                               !SamePlacementFunds(attempt.FundsAtClick, attempt.FundsAfter));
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
                false, true, settle, null, initialStockpiles, requireAdjacentStockpile, false, false);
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

    // Unified native hover/click readback sampler shared by stock controls and wide
    // seam placement probes with one consistent 32-tick settle window. Validates full
    // radius-12 window bounds before reading native tiles, guards mapper activations
    // and every hover/tick against BOTH relocated and stock structure mutations, and
    // flushes every completed observation before issuing the next native call.
    internal PlacementAttempt SamplePlacementAttempt(
        StreamWriter report, StreamWriter summary,
        E.LoadMapReturnData loaded, Battlefield board, string name, BuildOption build,
        int x, int y, int viewX, int viewY, int attemptId, int totalAttempts,
        bool occupied, bool extendedHover,
        FundsSettleResult? settle, string setupError,
        List<Building> initialStockpiles,
        bool requireAdjacentStockpile, bool strictStockpileControl,
        bool emitFinalCheckpoint)
    {
        int mapper = (int)build.Mapper;
        int type = (int)build.Structure;
        var initial = board.Buildings().ToDictionary(b => b.Id);
        bool windowInBounds = SamplingWindowInBounds(x, y);
        bool canStartAction = windowInBounds && String.IsNullOrEmpty(setupError) && settle.HasValue && settle.Value.Settled;

        var stockStructBefore = SnapshotStockStructure();
        int stockStructInitialNonZero = CountNonZero(stockStructBefore);
        PlayerEconomy preFunds = (settle.HasValue && settle.Value.Snapshot != null) ? settle.Value.Snapshot : Economy();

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

        // Capture true pre-activation baseline BEFORE calling DLL_StartMapAction or its tick.
        var preActivationTiles = PlacementTiles(x, y);
        int? size = null;
        PlacementTile[] before = preActivationTiles;
        PlayerEconomy fundsBefore = preFunds;
        string activationMutationStage = null;
        int activationRelDiff = 0, activationStockDiff = 0;

        if (canStartAction)
        {
            E.DLL_StartMapAction(mapper);
            size = E.DLL_GetMapperSize(mapper);
            var afterActivate = PlacementTiles(x, y);
            activationRelDiff = CountStructureDiff(preActivationTiles, afterActivate);
            activationStockDiff = CountStockStructureDiff(stockStructBefore);
            if (activationRelDiff > 0 || activationStockDiff > 0)
            {
                activationMutationStage = "mapper-activation";
            }
            else
            {
                TickAt(x, y, viewX, viewY);
                size = E.DLL_GetMapperSize(mapper);
                var postTickTiles = PlacementTiles(x, y);
                activationRelDiff = CountStructureDiff(preActivationTiles, postTickTiles);
                activationStockDiff = CountStockStructureDiff(stockStructBefore);
                if (activationRelDiff > 0 || activationStockDiff > 0)
                {
                    activationMutationStage = "mapper-activation-tick";
                }
                else
                {
                    before = postTickTiles;
                    fundsBefore = Economy();
                }
            }
        }
        else
        {
            size = E.DLL_GetMapperSize(mapper);
            fundsBefore = Economy();
        }

        int center = PlacementRadius * PlacementSide + PlacementRadius;
        int radius = (size.HasValue && size.Value > 0) ? size.Value / 2 : -1;
        bool clear = before != null && size.HasValue && size.Value > 0 && radius <= PlacementRadius && IsClearFootprint(before, radius);
        Building obstructing;
        bool ownedKeep = before != null &&
                         initial.TryGetValue(before[center].Structure, out obstructing) &&
                         obstructing.Owner == loaded.playerID && obstructing.Type >= 40 && obstructing.Type <= 44;
        bool adjacent = !requireAdjacentStockpile ||
                        (strictStockpileControl
                            ? initialStockpiles.Any(b => b.X == viewX && b.Y == viewY + 3)
                            : initialStockpiles.Count > 0 &&
                              initialStockpiles.Any(b => Math.Abs(b.X - x) <= 9 && Math.Abs(b.Y - y) <= 9));
        bool startingStateValid = String.IsNullOrEmpty(setupError) && String.IsNullOrEmpty(activationMutationStage) &&
                                  windowInBounds && size.HasValue && size.Value > 0 &&
                                  radius <= PlacementRadius && adjacent && (occupied ? ownedKeep : clear);

        var attempt = new PlacementAttempt
        {
            Name = name, AttemptId = attemptId, Width = loaded.mapSize, Seat = loaded.playerID,
            Mapper = mapper, MapperSize = size,
            CursorX = x, CursorY = y, ViewX = viewX, ViewY = viewY, Attempts = totalAttempts,
            Passed = null,
            FundsSettled = settle.HasValue ? (bool?)settle.Value.Settled : null,
            HoverCollected = false, ClickCollected = false,
            StartingStateValid = startingStateValid, ClearFootprint = clear,
            OwnedKeepAtCenter = ownedKeep, AdjacentStockpile = adjacent,
            InitialStockpiles = FormatStockpiles(initialStockpiles),
            AddedBuildings = "", ClickSkippedReason = "", FailureReason = "",
            FundsBefore = fundsBefore, Before = before,
            StockStructureInitialNonZero = stockStructInitialNonZero,
            HasExtendedHover = extendedHover
        };

        if (!String.IsNullOrEmpty(activationMutationStage))
        {
            attempt.StockHoverStructureChanges = activationStockDiff;
            attempt.HoverMutatedStructure = true;
        }

        WritePlacement(report, name, attemptId, mapper, "before", x, y, viewX, viewY, 0, before);
        WriteSummaryRow(summary, attempt, "before");

        if (!String.IsNullOrEmpty(activationMutationStage))
            return AbortOnHoverMutation(summary, attempt, activationMutationStage, activationRelDiff, activationStockDiff, emitFinalCheckpoint);

        var failures = new List<string>();
        if (!String.IsNullOrEmpty(setupError))
        {
            attempt.ClickSkippedReason = "Skipped funds settle, hover, and click because keep check failed.";
            attempt.Passed = false;
            attempt.FailureReason = setupError;
            if (emitFinalCheckpoint) WriteSummaryRow(summary, attempt, "final");
            return attempt;
        }

        if (!settle.HasValue || !settle.Value.Settled)
        {
            attempt.ClickSkippedReason = "Startup funds did not settle.";
            failures.Add(settle.HasValue ? settle.Value.Error : "Startup native funds were not settled.");
            attempt.Passed = false;
            attempt.FailureReason = String.Join(" ", failures);
            if (emitFinalCheckpoint) WriteSummaryRow(summary, attempt, "final");
            return attempt;
        }

        if (!startingStateValid)
        {
            int centerStruct = before != null ? before[center].Structure : -1;
            attempt.ClickSkippedReason = "Skipped hover and click because starting tile state was invalid.";
            if (requireAdjacentStockpile && initialStockpiles.Count == 0)
                failures.Add("Initial home stockpile is missing.");
            failures.Add(String.Format("Unexpected starting tile state (windowInBounds={0}, size={1}, adjacent={2}, clear={3}, ownedKeep={4}, centerStruct={5}).",
                windowInBounds, FmtNullable(size), adjacent, clear, ownedKeep, centerStruct));
            attempt.Passed = false;
            attempt.FailureReason = String.Join(" ", failures);
            if (emitFinalCheckpoint) WriteSummaryRow(summary, attempt, "final");
            return attempt;
        }

        // Hover sampling: check BOTH relocated and stock structure buffers immediately
        // after every mapper transition, every hover call, and every tick; flush every
        // completed observation before issuing the next native call.
        var stockConstBefore = SnapshotStockConstruction();
        attempt.StockPreviewChanges = 0;
        attempt.StockHoverStructureChanges = 0;
        attempt.HoverMutatedStructure = false;

        int relDiff, stockDiff;
        int hover = E.DLL_MapAction(mapper, x, y, 0, loaded.playerID, true, true, 0);
        var immediate = PlacementTiles(x, y);
        bool mutated = CheckAndRecordHoverBuffer(attempt, before, immediate, stockConstBefore, stockStructBefore, out relDiff, out stockDiff);
        attempt.HoverResult = hover;
        attempt.Immediate = immediate;
        attempt.PreviewImmediate = PreviewCount(before, immediate);
        WritePlacement(report, name, attemptId, mapper, "hover-immediate", x, y, viewX, viewY, hover, immediate);
        WriteSummaryRow(summary, attempt, "hover-immediate");
        if (mutated)
            return AbortOnHoverMutation(summary, attempt, "hover-immediate", relDiff, stockDiff, emitFinalCheckpoint);

        TickAt(x, y, viewX, viewY);
        var drawn = PlacementTiles(x, y);
        mutated = CheckAndRecordHoverBuffer(attempt, before, drawn, stockConstBefore, stockStructBefore, out relDiff, out stockDiff);
        attempt.Drawn = drawn;
        attempt.PreviewSettled = PreviewCount(before, drawn);
        WritePlacement(report, name, attemptId, mapper, "hover-after-tick", x, y, viewX, viewY, hover, drawn);
        WriteSummaryRow(summary, attempt, "hover-after-tick");
        if (mutated)
            return AbortOnHoverMutation(summary, attempt, "hover-after-tick", relDiff, stockDiff, emitFinalCheckpoint);

        if (extendedHover)
        {
            int panX = x + 8, panY = y - 6;
            int panned = E.DLL_MapAction(mapper, x, y, 0, loaded.playerID, true, true, 0);
            var pannedImm = PlacementTiles(x, y);
            mutated = CheckAndRecordHoverBuffer(attempt, before, pannedImm, stockConstBefore, stockStructBefore, out relDiff, out stockDiff);
            attempt.PanViewX = panX; attempt.PanViewY = panY;
            attempt.PanResult = panned;
            attempt.PannedImmediate = pannedImm;
            attempt.PreviewPanImmediate = PreviewCount(before, pannedImm);
            WritePlacement(report, name, attemptId, mapper, "hover-after-pan-immediate", x, y, viewX, viewY, panned, pannedImm);
            WriteSummaryRow(summary, attempt, "hover-after-pan-immediate");
            if (mutated)
                return AbortOnHoverMutation(summary, attempt, "hover-after-pan-immediate", relDiff, stockDiff, emitFinalCheckpoint);

            TickAt(x, y, panX, panY);
            var pannedTiles = PlacementTiles(x, y);
            mutated = CheckAndRecordHoverBuffer(attempt, before, pannedTiles, stockConstBefore, stockStructBefore, out relDiff, out stockDiff);
            attempt.Panned = pannedTiles;
            attempt.PreviewPan = PreviewCount(before, pannedTiles);
            WritePlacement(report, name, attemptId, mapper, "hover-after-pan", x, y, panX, panY, panned, pannedTiles);
            WriteSummaryRow(summary, attempt, "hover-after-pan");
            if (mutated)
                return AbortOnHoverMutation(summary, attempt, "hover-after-pan", relDiff, stockDiff, emitFinalCheckpoint);

            int alternate = (int)(build.Name == "granary" ? Enums.eMappers.MAPPER_HOVEL : Enums.eMappers.MAPPER_GRANARY);
            E.DLL_StartMapAction(alternate);
            var afterAltActivate = PlacementTiles(x, y);
            mutated = CheckAndRecordHoverBuffer(attempt, before, afterAltActivate, stockConstBefore, stockStructBefore, out relDiff, out stockDiff);
            if (mutated)
                return AbortOnHoverMutation(summary, attempt, "alternate-mapper-activation", relDiff, stockDiff, emitFinalCheckpoint);

            int afterOther = E.DLL_MapAction(mapper, x, y, 0, loaded.playerID, true, true, 0);
            var otherImm = PlacementTiles(x, y);
            mutated = CheckAndRecordHoverBuffer(attempt, before, otherImm, stockConstBefore, stockStructBefore, out relDiff, out stockDiff);
            attempt.AlternateResult = afterOther;
            attempt.AlternateImmediate = otherImm;
            attempt.PreviewAlternateImmediate = PreviewCount(before, otherImm);
            WritePlacement(report, name, attemptId, mapper, "hover-after-alternate-mapper-immediate", x, y, panX, panY, afterOther, otherImm);
            WriteSummaryRow(summary, attempt, "hover-after-alternate-mapper-immediate");
            if (mutated)
                return AbortOnHoverMutation(summary, attempt, "hover-after-alternate-mapper-immediate", relDiff, stockDiff, emitFinalCheckpoint);

            TickAt(x, y, viewX, viewY);
            var otherSelection = PlacementTiles(x, y);
            mutated = CheckAndRecordHoverBuffer(attempt, before, otherSelection, stockConstBefore, stockStructBefore, out relDiff, out stockDiff);
            attempt.Alternate = otherSelection;
            attempt.PreviewAlternate = PreviewCount(before, otherSelection);
            WritePlacement(report, name, attemptId, mapper, "hover-after-alternate-mapper", x, y, viewX, viewY, afterOther, otherSelection);
            WriteSummaryRow(summary, attempt, "hover-after-alternate-mapper");
            if (mutated)
                return AbortOnHoverMutation(summary, attempt, "hover-after-alternate-mapper", relDiff, stockDiff, emitFinalCheckpoint);

            E.DLL_StartMapAction(mapper);
            var afterRestoreActivate = PlacementTiles(x, y);
            mutated = CheckAndRecordHoverBuffer(attempt, before, afterRestoreActivate, stockConstBefore, stockStructBefore, out relDiff, out stockDiff);
            if (mutated)
                return AbortOnHoverMutation(summary, attempt, "restoring-mapper-activation", relDiff, stockDiff, emitFinalCheckpoint);

            int restored = E.DLL_MapAction(mapper, x, y, 0, loaded.playerID, true, true, 0);
            var restoredImm = PlacementTiles(x, y);
            mutated = CheckAndRecordHoverBuffer(attempt, before, restoredImm, stockConstBefore, stockStructBefore, out relDiff, out stockDiff);
            attempt.RestoredResult = restored;
            attempt.RestoredImmediate = restoredImm;
            attempt.PreviewRestoredImmediate = PreviewCount(before, restoredImm);
            WritePlacement(report, name, attemptId, mapper, "hover-after-restoring-mapper-immediate", x, y, viewX, viewY, restored, restoredImm);
            WriteSummaryRow(summary, attempt, "hover-after-restoring-mapper-immediate");
            if (mutated)
                return AbortOnHoverMutation(summary, attempt, "hover-after-restoring-mapper-immediate", relDiff, stockDiff, emitFinalCheckpoint);

            TickAt(x, y, viewX, viewY);
            var restoredTiles = PlacementTiles(x, y);
            mutated = CheckAndRecordHoverBuffer(attempt, before, restoredTiles, stockConstBefore, stockStructBefore, out relDiff, out stockDiff);
            attempt.Restored = restoredTiles;
            attempt.PreviewRestored = PreviewCount(before, restoredTiles);
            WritePlacement(report, name, attemptId, mapper, "hover-after-restoring-mapper", x, y, viewX, viewY, restored, restoredTiles);
            WriteSummaryRow(summary, attempt, "hover-after-restoring-mapper");
            if (mutated)
                return AbortOnHoverMutation(summary, attempt, "hover-after-restoring-mapper", relDiff, stockDiff, emitFinalCheckpoint);
        }

        attempt.FundsAtClick = Economy();
        attempt.HoverCollected = true;

        // Click sampling: flush click-immediate before the first post-click tick and flush
        // click-after-tick immediately after reading fundsAfterTick before remaining ticks.
        int click = E.DLL_MapAction(mapper, x, y, 0, loaded.playerID, true, false, 1);
        var clicked = PlacementTiles(x, y);
        attempt.ClickResult = click;
        attempt.Clicked = clicked;
        attempt.ClickImmediateStructureChanges = CountStructureDiff(before, clicked);
        WritePlacement(report, name, attemptId, mapper, "click-immediate", x, y, viewX, viewY, click, clicked);
        WriteSummaryRow(summary, attempt, "click-immediate");

        TickAt(x, y, viewX, viewY);
        var fundsAfterTick = Economy();
        attempt.FundsAfterTick = fundsAfterTick;
        WriteSummaryRow(summary, attempt, "click-after-tick");

        for (int tick = 1; tick < SettleTicks; tick++) TickAt(x, y, viewX, viewY);
        var after = PlacementTiles(x, y);
        var fundsAfter = Economy();
        int stockStructChanges = CountStockStructureDiff(stockStructBefore);

        var added = board.Buildings().Where(b => !initial.ContainsKey(b.Id)).OrderBy(b => b.Id).ToList();
        var addedById = added.ToDictionary(b => b.Id);
        var changed = after.Where((tile, i) => tile.Structure != before[i].Structure).ToArray();
        var matchingAdded = added.Where(b => b.Owner == loaded.playerID && b.Type == type).ToList();
        var matchingIds = changed.Select(tile => tile.Structure).Distinct()
            .Where(id => addedById.ContainsKey(id) && addedById[id].Owner == loaded.playerID &&
                         addedById[id].Type == type).OrderBy(id => id).ToArray();
        int committed = changed.Count(tile => matchingIds.Contains(tile.Structure));

        attempt.ClickCollected = true;
        attempt.After = after;
        attempt.FundsAfter = fundsAfter;
        attempt.StockStructureChanges = stockStructChanges;
        attempt.SettledStructureChanges = changed.Length;
        attempt.CommittedStructureTiles = committed;
        attempt.AddedBuildings = FormatBuildings(added);
        attempt.AddedMatchingCount = matchingAdded.Count;
        attempt.MatchingIds = matchingIds;

        if (strictStockpileControl && !SamePlacementFunds(fundsBefore, attempt.FundsAtClick))
            failures.Add("Native funds drifted between hover and click.");

        if (occupied)
        {
            if (attempt.PreviewImmediate != 0 || attempt.PreviewSettled != 0)
                failures.Add(String.Format("Occupied stockpile control showed preview tiles ({0}/{1}).",
                    attempt.PreviewImmediate, attempt.PreviewSettled));
            if ((attempt.StockPreviewChanges ?? 0) != 0)
                failures.Add(String.Format("Occupied stockpile control wrote {0} preview tiles into the stock construction layer.",
                    attempt.StockPreviewChanges));
            if (attempt.ClickImmediateStructureChanges != 0 || attempt.SettledStructureChanges != 0)
                failures.Add(String.Format("Occupied stockpile control changed structure_layer ({0} immediate, {1} settled).",
                    attempt.ClickImmediateStructureChanges, attempt.SettledStructureChanges));
            if (stockStructChanges != 0)
                failures.Add(String.Format("Occupied stockpile control changed {0} tiles in the stock structure layer.",
                    stockStructChanges));
            if (added.Count != 0)
                failures.Add("Occupied stockpile control added native structures: " + attempt.AddedBuildings);
            if (!SamePlacementFunds(attempt.FundsAtClick, fundsAfterTick) ||
                !SamePlacementFunds(attempt.FundsAtClick, fundsAfter))
                failures.Add("Occupied stockpile control changed native funds after click.");
        }
        else
        {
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
            if (committed == 0 || committed != changed.Length || matchingIds.Length != matchingAdded.Count)
                failures.Add(String.Format("Committed {0}/{1} relocated structure tiles (placed IDs={2}, added matching={3}, stock structure changes={4}).",
                    committed, changed.Length, matchingIds.Length, matchingAdded.Count, stockStructChanges));
        }

        attempt.Passed = failures.Count == 0;
        attempt.FailureReason = String.Join(" ", failures);

        WritePlacement(report, name, attemptId, mapper, "placed", x, y, viewX, viewY, click, after);
        WriteSummaryRow(summary, attempt, emitFinalCheckpoint ? "final" : "placed");
        return attempt;
    }

    private static bool CheckAndRecordHoverBuffer(
        PlacementAttempt attempt, PlacementTile[] before, PlacementTile[] sample,
        uint[] stockConstBefore, ushort[] stockStructBefore,
        out int relocatedChanges, out int stockStructChanges)
    {
        relocatedChanges = CountStructureDiff(before, sample);
        int stockPrev = CountStockConstructionDiff(stockConstBefore);
        stockStructChanges = CountStockStructureDiff(stockStructBefore);
        attempt.StockPreviewChanges = Math.Max(attempt.StockPreviewChanges ?? 0, stockPrev);
        attempt.StockHoverStructureChanges = Math.Max(attempt.StockHoverStructureChanges ?? 0, stockStructChanges);
        bool mutated = relocatedChanges > 0 || stockStructChanges > 0;
        if (mutated) attempt.HoverMutatedStructure = true;
        return mutated;
    }

    private static PlacementAttempt AbortOnHoverMutation(
        StreamWriter summary, PlacementAttempt attempt, string stageLabel,
        int relocatedChanges, int stockStructChanges, bool emitFinalCheckpoint)
    {
        string detail = String.Format("{0} mutated native structure occupancy (relocated={1}, stock={2}).",
            stageLabel, relocatedChanges, stockStructChanges);
        attempt.ClickSkippedReason = "Stopped hover and skipped click because " + detail;
        attempt.Passed = false;
        attempt.FailureReason = "A preview or mapper call (" + stageLabel + ") changed native structure occupancy (relocated=" +
                                relocatedChanges + ", stock=" + stockStructChanges + ").";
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

    private static bool IsClearFootprint(PlacementTile[] tiles, int radius)
    {
        return tiles.Where((tile, i) => Math.Abs(i % PlacementSide - PlacementRadius) <= radius &&
                                        Math.Abs(i / PlacementSide - PlacementRadius) <= radius)
                    .All(tile => tile.Structure == 0 && tile.Wall == 0 && tile.Organism == 0);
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

    private static int CountStockConstructionDiff(uint[] before)
    {
        byte* image = (byte*)GameBuild.RequireSupportedModule().ToPointer();
        uint* layer = (uint*)(image + StockConstructionLayerRva);
        int changed = 0;
        for (int i = 0; i < StockCells; i++) if (layer[i] != before[i]) changed++;
        return changed;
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
            FmtNullable(a.ClickImmediateStructureChanges), FmtNullable(a.SettledStructureChanges), FmtNullable(a.CommittedStructureTiles),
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
            FmtNullable(a.StockStructureChanges)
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
