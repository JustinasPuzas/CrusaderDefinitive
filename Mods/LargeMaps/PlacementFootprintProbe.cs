using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Crusader.Game;
using E = EngineInterface;

internal sealed unsafe partial class WideMatchProbe
{
    private struct PlacementTile
    {
        internal int Structure, Construction, Alpha, Graphic, Offset;
        internal int Height, GroundHeight, Logic, Logic2, Wall, Organism;
    }

    private struct FundsSettleResult
    {
        internal bool Settled;
        internal int WaitedTicks;
        internal PlayerEconomy Snapshot;
        internal string Error;
    }

    private sealed class PlacementAttempt
    {
        internal string Name;
        internal int Width, Seat, Mapper, MapperSize, CursorX, CursorY, ViewX, ViewY, Attempts;
        internal bool Passed, FundsSettled, HoverCollected, ClickCollected;
        internal bool StartingStateValid, ClearFootprint, OwnedKeepAtCenter, AdjacentStockpile;
        internal bool? HoverMutatedStructure;
        internal string FailureReason, ClickSkippedReason, InitialStockpiles, AddedBuildings;
        internal int? HoverResult, PanResult, AlternateResult, RestoredResult, ClickResult;
        internal int? PreviewImmediate, PreviewSettled;
        internal int? ClickImmediateStructureChanges, SettledStructureChanges, CommittedStructureTiles, AddedMatchingCount;
        internal PlayerEconomy FundsBefore, FundsAtClick, FundsAfterTick, FundsAfter;
        internal PlacementTile[] Before, Immediate, Drawn, Panned, Alternate, Restored, Clicked, After;
        internal int PanViewX, PanViewY;
        internal int StockStructureInitialNonZero;
        internal int? StockPreviewChanges, StockStructureChanges;
        internal bool HasExtendedHover;
        internal int[] MatchingIds;
    }

    private const string PlacementHeader =
        "case\tmapper\tstage\tcursorX\tcursorY\tviewX\tviewY\tresult\tdx\tdy\tpacked\tstructure\tconstruction\talpha\tgraphic\theight\tgroundHeight\tlogic\tlogic2\twall\torganism";

    private const string SummaryHeader =
        "case\twidth\tseat\tmapper\tmapperSize\tcursorX\tcursorY\tviewX\tviewY\tattempts\t" +
        "passed\tfailureReason\tfundsSettled\thoverCollected\tclickCollected\tclickSkippedReason\t" +
        "startingStateValid\tclearFootprint\townedKeepAtCenter\t" +
        "adjacentStockpile\tinitialStockpiles\thoverResult\tclickResult\t" +
        "previewImmediate\tpreviewSettled\thoverMutatedStructure\t" +
        "clickImmediateStructureChanges\tsettledStructureChanges\tcommittedStructureTiles\t" +
        "addedBuildings\taddedMatchingCount\t" +
        "clockBefore\tgoldBefore\ttimberBefore\tstoneBefore\t" +
        "clockAtClick\tgoldAtClick\ttimberAtClick\tstoneAtClick\t" +
        "clockAfterTick\tgoldAfterTick\ttimberAfterTick\tstoneAfterTick\t" +
        "clockAfter\tgoldAfter\ttimberAfter\tstoneAfter\t" +
        "centerPacked\tcenterStructureBefore\tcenterStructureAfter\tcenterHeight\t" +
        "centerGroundHeight\tcenterLogic\tcenterLogic2\tcenterWall\tcenterOrganism\t" +
        "stockStructureInitialNonZero\tstockPreviewChanges\tstockStructureChanges";

    private const int PlacementRadius = 12, PlacementSide = PlacementRadius * 2 + 1;
    private const int SettleTicks = 32, FundsStabilityTicks = 32, MaxFundsSettleTicks = 2000;
    private const int StockCells = 320800, StockConstructionLayerRva = 0x4411fb0, StockStructureLayerRva = 0x4b6aa50;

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

    private void CheckStockpileControl(bool occupied)
    {
        checkApproaches = true;
        var loaded = Start();
        var board = new Battlefield();
        var stockpile = BuildOption.Find("stockpile");
        int viewX = StartX(1) + 7, viewY = StartY(1) - 4; // Matched relative cursor ((372,370) at width 800).
        int x = occupied ? StartX(1) : viewX, y = occupied ? StartY(1) : viewY;
        string name = occupied ? "stockpile-occupied" : "stockpile-valid";

        var settle = SettlePlacementFunds(x, y, viewX, viewY);
        var homeStockpiles = board.Buildings()
            .Where(b => b.Owner == loaded.playerID && b.Type == (int)stockpile.Structure)
            .OrderBy(b => b.Id).ToList();

        var attempt = SamplePlacementAttempt(
            loaded, board, name, stockpile, x, y, viewX, viewY, 1,
            occupied, false, settle, homeStockpiles, true, true);

        Console.WriteLine("{0}: width {1}, seat {2}, mapper {3}, size {4}, cursor ({5},{6}), camera ({7},{8}), rotation 0, zoom 1, viewport 32x32.",
            name, loaded.mapSize, loaded.playerID, attempt.Mapper, attempt.MapperSize, x, y, viewX, viewY);
        Console.WriteLine("Initial stockpiles: " + String.Join(" ", homeStockpiles.Select(b => b.Id + "@" + b.X + "," + b.Y)));
        WritePlacementFunds("Before hover", attempt.FundsBefore);
        LogAttemptOutcome(attempt);

        using (var report = File.CreateText(Path.Combine(dir, "placement-tiles.tsv")))
        using (var summary = File.CreateText(Path.Combine(dir, "placement-summary.tsv")))
        {
            report.WriteLine(PlacementHeader);
            summary.WriteLine(SummaryHeader);
            WriteAttempt(report, summary, attempt);
        }

        if (!attempt.Passed)
            throw new IOException("Unexpected native placement readback for " + name + ": " + attempt.FailureReason);
    }

    private void CheckPlacementFootprints()
    {
        checkApproaches = true;
        var loaded = Start();
        var settle = SettlePlacementFunds(mid, mid, mid, mid);
        var board = new Battlefield();
        var failedCases = new List<string>();

        using (var report = File.CreateText(Path.Combine(dir, "placement-tiles.tsv")))
        using (var summary = File.CreateText(Path.Combine(dir, "placement-summary.tsv")))
        {
            report.WriteLine(PlacementHeader);
            summary.WriteLine(SummaryHeader);

            var stockpileOption = BuildOption.Find("stockpile");
            var hovelOption = BuildOption.Find("hovel");
            var granaryOption = BuildOption.Find("granary");
            var existing = board.Buildings()
                .Where(b => b.Owner == loaded.playerID && b.Type == (int)stockpileOption.Structure)
                .OrderBy(b => b.Id).ToList();
            Console.WriteLine("Initial stockpiles: " + String.Join(" ", existing.Select(b => b.Id + "@" + b.X + "," + b.Y)));

            var matchedStockpile = new[] { StartX(1) + 7, StartY(1) - 4 };
            var hovelWestSites = new[] { new[] { mid - 12, mid + 10 }, new[] { mid - 12, mid + 15 } };
            var hovelEastSites = new[] { new[] { mid + 12, mid + 10 }, new[] { mid + 12, mid + 15 } };
            var granaryEastSites = new[] { new[] { mid + 21, mid + 22 }, new[] { mid + 27, mid + 22 } };

            if (!settle.Settled)
            {
                var setupSpecs = new[]
                {
                    Tuple.Create("stockpile-near-home", stockpileOption, matchedStockpile, true),
                    Tuple.Create("hovel-west-of-seam", hovelOption, hovelWestSites[0], false),
                    Tuple.Create("hovel-east-of-seam", hovelOption, hovelEastSites[0], false),
                    Tuple.Create("granary-east-of-seam", granaryOption, granaryEastSites[0], false)
                };
                foreach (var spec in setupSpecs)
                {
                    var failed = SamplePlacementAttempt(
                        loaded, board, spec.Item1, spec.Item2, spec.Item3[0], spec.Item3[1],
                        spec.Item3[0], spec.Item3[1], 1, false, true, settle, existing, spec.Item4, false);
                    WriteAttempt(report, summary, failed);
                    failedCases.Add(spec.Item1);
                }
            }
            else
            {
                if (existing.Count == 0)
                {
                    var missingStockpile = SamplePlacementAttempt(
                        loaded, board, "stockpile-near-home", stockpileOption,
                        matchedStockpile[0], matchedStockpile[1], matchedStockpile[0], matchedStockpile[1],
                        1, false, true, settle, existing, true, false);
                    Console.WriteLine("stockpile-near-home FAILED (setup): " + missingStockpile.FailureReason);
                    WriteAttempt(report, summary, missingStockpile);
                    failedCases.Add("stockpile-near-home");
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
                    if (!stockpileResult.Passed) failedCases.Add("stockpile-near-home");
                }

                // Independent seam controls run even when stockpile setup or placement failed.
                var hovelWest = ProbePlacementCase(report, summary, loaded, board, settle,
                    "hovel-west-of-seam", hovelOption, hovelWestSites, existing, false);
                if (!hovelWest.Passed) failedCases.Add("hovel-west-of-seam");

                var hovelEast = ProbePlacementCase(report, summary, loaded, board, settle,
                    "hovel-east-of-seam", hovelOption, hovelEastSites, existing, false);
                if (!hovelEast.Passed) failedCases.Add("hovel-east-of-seam");

                var granaryEast = ProbePlacementCase(report, summary, loaded, board, settle,
                    "granary-east-of-seam", granaryOption, granaryEastSites, existing, false);
                if (!granaryEast.Passed) failedCases.Add("granary-east-of-seam");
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
            if (!Inside(x, y)) continue;
            attempted++;

            var attempt = SamplePlacementAttempt(
                loaded, board, name, build, x, y, x, y, attempted,
                false, true, settle, initialStockpiles, requireAdjacentStockpile, false);

            if (attempt.Passed)
            {
                Console.WriteLine("{0}: width {1}, mapper {2}, native size {3}, cursor ({4},{5}), built IDs {6}, new tiles {7}, " +
                    "preview sprites immediately/tick/pan/alternate/restored {8}/{9}/{10}/{11}/{12}, attempts {13}.",
                    name, loaded.mapSize, attempt.Mapper, attempt.MapperSize, x, y,
                    String.Join(",", attempt.MatchingIds ?? new int[0]), attempt.CommittedStructureTiles ?? 0,
                    attempt.PreviewImmediate ?? 0, attempt.PreviewSettled ?? 0,
                    PreviewCount(attempt.Before, attempt.Panned),
                    PreviewCount(attempt.Before, attempt.Alternate),
                    PreviewCount(attempt.Before, attempt.Restored), attempted);
                WritePlacementFunds(name + " before click", attempt.FundsAtClick);
                WritePlacementFunds(name + " after settle", attempt.FundsAfter);
                WriteAttempt(report, summary, attempt);
                return attempt;
            }

            // Stop immediately on split-brain side effects (hover occupancy mutation,
            // building created, funds spent, or stock structure corruption without relocated
            // readback) so failed runs do not spam phantom buildings across remaining candidates.
            bool sideEffect = (attempt.HoverMutatedStructure ?? false) ||
                              !String.IsNullOrEmpty(attempt.AddedBuildings) ||
                              (attempt.StockStructureChanges ?? 0) > 0 ||
                              (attempt.ClickCollected && !SamePlacementFunds(attempt.FundsAtClick, attempt.FundsAfter));
            if (sideEffect)
            {
                Console.WriteLine("{0} FAILED (side effect at attempt {1}): width {2}, cursor ({3},{4}), hover {5}, click {6}, " +
                    "preview {7}/{8} (stock {9}), relocated struct {10} (stock {11}), added [{12}]. {13}",
                    name, attempted, loaded.mapSize, x, y, FmtNullable(attempt.HoverResult), FmtNullable(attempt.ClickResult),
                    FmtNullable(attempt.PreviewImmediate), FmtNullable(attempt.PreviewSettled), FmtNullable(attempt.StockPreviewChanges),
                    FmtNullable(attempt.SettledStructureChanges), FmtNullable(attempt.StockStructureChanges),
                    attempt.AddedBuildings, attempt.FailureReason);
                WriteAttempt(report, summary, attempt);
                return attempt;
            }

            if (representativeFailure == null || (!representativeFailure.ClearFootprint && attempt.ClearFootprint))
                representativeFailure = attempt;
        }

        if (representativeFailure == null)
        {
            int fx = firstCandidate != null ? firstCandidate[0] : mid;
            int fy = firstCandidate != null ? firstCandidate[1] : mid;
            representativeFailure = SamplePlacementAttempt(
                loaded, board, name, build, fx, fy, fx, fy, 0,
                false, true, settle, initialStockpiles, requireAdjacentStockpile, false);
            representativeFailure.FailureReason = "No in-bounds placement candidates existed for " + name + ".";
        }

        representativeFailure.Attempts = attempted;
        Console.WriteLine("{0} FAILED ({1} unsuccessful candidates; representative cursor ({2},{3})): width {4}, hover {5}, click {6}, " +
            "preview {7}/{8} (stock {9}), relocated struct {10} (stock {11}). {12}",
            name, attempted, representativeFailure.CursorX, representativeFailure.CursorY, loaded.mapSize,
            FmtNullable(representativeFailure.HoverResult), FmtNullable(representativeFailure.ClickResult),
            FmtNullable(representativeFailure.PreviewImmediate), FmtNullable(representativeFailure.PreviewSettled),
            FmtNullable(representativeFailure.StockPreviewChanges), FmtNullable(representativeFailure.SettledStructureChanges),
            FmtNullable(representativeFailure.StockStructureChanges), representativeFailure.FailureReason);
        WriteAttempt(report, summary, representativeFailure);
        return representativeFailure;
    }

    // Unified native hover/click readback sampler shared by stock controls and wide
    // seam placement probes with one consistent 32-tick settle window. Never executes
    // a placement click when startup funds failed to settle, starting tile state is
    // invalid, or hover has already mutated structure occupancy.
    private PlacementAttempt SamplePlacementAttempt(
        E.LoadMapReturnData loaded, Battlefield board, string name, BuildOption build,
        int x, int y, int viewX, int viewY, int attempts, bool occupied, bool extendedHover,
        FundsSettleResult settle, List<Building> initialStockpiles,
        bool requireAdjacentStockpile, bool strictStockpileControl)
    {
        int mapper = (int)build.Mapper;
        int type = (int)build.Structure;
        var initial = board.Buildings().ToDictionary(b => b.Id);
        bool inBounds = Inside(x, y);
        var stockStructBefore = SnapshotStockStructure();
        int stockStructInitialNonZero = CountNonZero(stockStructBefore);

        int size = -1;
        PlacementTile[] before = null;
        PlayerEconomy fundsBefore = settle.Snapshot ?? Economy();
        if (inBounds && settle.Settled)
        {
            E.DLL_StartMapAction(mapper);
            TickAt(x, y, viewX, viewY);
            size = E.DLL_GetMapperSize(mapper);
            before = PlacementTiles(x, y);
            fundsBefore = Economy();
        }
        else if (inBounds)
        {
            size = E.DLL_GetMapperSize(mapper);
            before = PlacementTiles(x, y);
            fundsBefore = Economy();
        }

        int center = PlacementRadius * PlacementSide + PlacementRadius;
        int radius = size > 0 ? size / 2 : -1;
        bool clear = before != null && size > 0 && radius <= PlacementRadius && IsClearFootprint(before, radius);
        Building obstructing;
        bool ownedKeep = before != null &&
                         initial.TryGetValue(before[center].Structure, out obstructing) &&
                         obstructing.Owner == loaded.playerID && obstructing.Type >= 40 && obstructing.Type <= 44;
        bool adjacent = !requireAdjacentStockpile ||
                        (strictStockpileControl
                            ? initialStockpiles.Any(b => b.X == viewX && b.Y == viewY + 3)
                            : initialStockpiles.Count > 0 &&
                              initialStockpiles.Any(b => Math.Abs(b.X - x) <= 9 && Math.Abs(b.Y - y) <= 9));
        bool startingStateValid = inBounds && size > 0 && radius <= PlacementRadius &&
                                  adjacent && (occupied ? ownedKeep : clear);

        var attempt = new PlacementAttempt
        {
            Name = name, Width = loaded.mapSize, Seat = loaded.playerID, Mapper = mapper, MapperSize = size,
            CursorX = x, CursorY = y, ViewX = viewX, ViewY = viewY, Attempts = attempts,
            FundsSettled = settle.Settled, HoverCollected = false, ClickCollected = false,
            StartingStateValid = startingStateValid, ClearFootprint = clear,
            OwnedKeepAtCenter = ownedKeep, AdjacentStockpile = adjacent,
            InitialStockpiles = FormatStockpiles(initialStockpiles),
            AddedBuildings = "", ClickSkippedReason = "",
            FundsBefore = fundsBefore, Before = before,
            StockStructureInitialNonZero = stockStructInitialNonZero,
            HasExtendedHover = extendedHover
        };

        var failures = new List<string>();
        if (!settle.Settled)
        {
            attempt.ClickSkippedReason = "Startup funds did not settle.";
            failures.Add(settle.Error);
            attempt.Passed = false;
            attempt.FailureReason = String.Join(" ", failures);
            return attempt;
        }

        if (!startingStateValid)
        {
            int centerStruct = before != null ? before[center].Structure : -1;
            attempt.ClickSkippedReason = "Skipped hover and click because starting tile state was invalid.";
            if (requireAdjacentStockpile && initialStockpiles.Count == 0)
                failures.Add("Initial home stockpile is missing.");
            failures.Add(String.Format("Unexpected starting tile state (inBounds={0}, size={1}, adjacent={2}, clear={3}, ownedKeep={4}, centerStruct={5}).",
                inBounds, size, adjacent, clear, ownedKeep, centerStruct));
            attempt.Passed = false;
            attempt.FailureReason = String.Join(" ", failures);
            return attempt;
        }

        // Hover sampling (safe readback; checked for occupancy mutation before any click).
        var stockConstBefore = SnapshotStockConstruction();
        int hover = E.DLL_MapAction(mapper, x, y, 0, loaded.playerID, true, true, 0);
        var immediate = PlacementTiles(x, y);
        int stockPreviewChanges = CountStockConstructionDiff(stockConstBefore);
        TickAt(x, y, viewX, viewY);
        var drawn = PlacementTiles(x, y);

        bool hoverMutated = StructureChanged(before, immediate) || StructureChanged(before, drawn);
        attempt.HoverResult = hover;
        attempt.Immediate = immediate;
        attempt.Drawn = drawn;
        attempt.StockPreviewChanges = stockPreviewChanges;
        attempt.PreviewImmediate = PreviewCount(before, immediate);
        attempt.PreviewSettled = PreviewCount(before, drawn);

        if (extendedHover)
        {
            int panX = x + 8, panY = y - 6;
            int panned = E.DLL_MapAction(mapper, x, y, 0, loaded.playerID, true, true, 0);
            TickAt(x, y, panX, panY);
            var pannedTiles = PlacementTiles(x, y);

            int alternate = (int)(build.Name == "granary" ? Enums.eMappers.MAPPER_HOVEL : Enums.eMappers.MAPPER_GRANARY);
            E.DLL_StartMapAction(alternate);
            int afterOther = E.DLL_MapAction(mapper, x, y, 0, loaded.playerID, true, true, 0);
            TickAt(x, y, viewX, viewY);
            var otherSelection = PlacementTiles(x, y);

            E.DLL_StartMapAction(mapper);
            int restored = E.DLL_MapAction(mapper, x, y, 0, loaded.playerID, true, true, 0);
            TickAt(x, y, viewX, viewY);
            var restoredTiles = PlacementTiles(x, y);

            attempt.PanViewX = panX; attempt.PanViewY = panY;
            attempt.PanResult = panned; attempt.Panned = pannedTiles;
            attempt.AlternateResult = afterOther; attempt.Alternate = otherSelection;
            attempt.RestoredResult = restored; attempt.Restored = restoredTiles;
            hoverMutated |= StructureChanged(before, pannedTiles) ||
                            StructureChanged(before, otherSelection) ||
                            StructureChanged(before, restoredTiles);
        }

        attempt.FundsAtClick = Economy();
        attempt.HoverMutatedStructure = hoverMutated;
        attempt.HoverCollected = true;

        if (hoverMutated)
        {
            attempt.ClickSkippedReason = "Skipped click because hover mutated native structure occupancy.";
            failures.Add("A preview call changed native structure occupancy.");
            attempt.Passed = false;
            attempt.FailureReason = String.Join(" ", failures);
            return attempt;
        }

        // Click sampling with unified 32-tick settle window.
        int click = E.DLL_MapAction(mapper, x, y, 0, loaded.playerID, true, false, 1);
        var clicked = PlacementTiles(x, y);
        TickAt(x, y, viewX, viewY);
        var fundsAfterTick = Economy();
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
        attempt.ClickResult = click;
        attempt.Clicked = clicked;
        attempt.After = after;
        attempt.FundsAfterTick = fundsAfterTick;
        attempt.FundsAfter = fundsAfter;
        attempt.StockStructureChanges = stockStructChanges;
        attempt.ClickImmediateStructureChanges = CountStructureDiff(before, clicked);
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
            if (stockPreviewChanges != 0)
                failures.Add(String.Format("Occupied stockpile control wrote {0} preview tiles into the stock construction layer.",
                    stockPreviewChanges));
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
            if (attempt.PreviewImmediate == 0 || attempt.PreviewSettled == 0)
                failures.Add(String.Format("No relocated preview tiles ({0}/{1}, stock buffer changed {2}).",
                    attempt.PreviewImmediate, attempt.PreviewSettled, stockPreviewChanges));
            if (committed == 0 || committed != changed.Length)
                failures.Add(String.Format("Committed {0}/{1} relocated structure tiles (added matching={2}, stock structure changes={3}).",
                    committed, changed.Length, matchingAdded.Count, stockStructChanges));
        }

        attempt.Passed = failures.Count == 0;
        attempt.FailureReason = String.Join(" ", failures);
        return attempt;
    }

    private static void LogAttemptOutcome(PlacementAttempt a)
    {
        Console.WriteLine("Hover {0}, click {1}, preview tiles {2}/{3} (immediate/settled, stock {4}), occupied tiles {5} (stock {6}), new IDs [{7}], added structures [{8}].",
            FmtNullable(a.HoverResult), FmtNullable(a.ClickResult),
            FmtNullable(a.PreviewImmediate), FmtNullable(a.PreviewSettled), FmtNullable(a.StockPreviewChanges),
            FmtNullable(a.CommittedStructureTiles), FmtNullable(a.StockStructureChanges),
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

    private static bool StructureChanged(PlacementTile[] before, PlacementTile[] after)
    {
        for (int i = 0; i < before.Length; i++)
            if (before[i].Structure != after[i].Structure) return true;
        return false;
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

    private static void WriteAttempt(StreamWriter report, StreamWriter summary, PlacementAttempt a)
    {
        if (a.Before != null)
            WritePlacement(report, a.Name, a.Mapper, "before", a.CursorX, a.CursorY, a.ViewX, a.ViewY, 0, a.Before);
        if (a.Immediate != null && a.HoverResult.HasValue)
            WritePlacement(report, a.Name, a.Mapper, "hover-immediate", a.CursorX, a.CursorY, a.ViewX, a.ViewY, a.HoverResult.Value, a.Immediate);
        if (a.Drawn != null && a.HoverResult.HasValue)
            WritePlacement(report, a.Name, a.Mapper, "hover-after-tick", a.CursorX, a.CursorY, a.ViewX, a.ViewY, a.HoverResult.Value, a.Drawn);
        if (a.HasExtendedHover && a.Panned != null && a.PanResult.HasValue)
            WritePlacement(report, a.Name, a.Mapper, "hover-after-pan", a.CursorX, a.CursorY, a.PanViewX, a.PanViewY, a.PanResult.Value, a.Panned);
        if (a.HasExtendedHover && a.Alternate != null && a.AlternateResult.HasValue)
            WritePlacement(report, a.Name, a.Mapper, "hover-after-alternate-mapper", a.CursorX, a.CursorY, a.ViewX, a.ViewY, a.AlternateResult.Value, a.Alternate);
        if (a.HasExtendedHover && a.Restored != null && a.RestoredResult.HasValue)
            WritePlacement(report, a.Name, a.Mapper, "hover-after-restoring-mapper", a.CursorX, a.CursorY, a.ViewX, a.ViewY, a.RestoredResult.Value, a.Restored);
        if (a.Clicked != null && a.ClickResult.HasValue)
            WritePlacement(report, a.Name, a.Mapper, "click-immediate", a.CursorX, a.CursorY, a.ViewX, a.ViewY, a.ClickResult.Value, a.Clicked);
        if (a.After != null && a.ClickResult.HasValue)
            WritePlacement(report, a.Name, a.Mapper, "placed", a.CursorX, a.CursorY, a.ViewX, a.ViewY, a.ClickResult.Value, a.After);

        int center = PlacementRadius * PlacementSide + PlacementRadius;
        bool hasBefore = a.Before != null;
        var cBefore = hasBefore ? a.Before[center] : new PlacementTile();
        int? cAfterStruct = a.After != null ? (int?)a.After[center].Structure : null;
        var fields = new List<string>
        {
            a.Name, a.Width.ToString(), a.Seat.ToString(), a.Mapper.ToString(), a.MapperSize.ToString(),
            a.CursorX.ToString(), a.CursorY.ToString(), a.ViewX.ToString(), a.ViewY.ToString(), a.Attempts.ToString(),
            a.Passed ? "true" : "false", SanitizeField(a.FailureReason),
            a.FundsSettled ? "true" : "false", a.HoverCollected ? "true" : "false",
            a.ClickCollected ? "true" : "false", SanitizeField(a.ClickSkippedReason),
            a.StartingStateValid ? "true" : "false", a.ClearFootprint ? "true" : "false",
            a.OwnedKeepAtCenter ? "true" : "false", a.AdjacentStockpile ? "true" : "false",
            SanitizeField(a.InitialStockpiles), FmtNullable(a.HoverResult), FmtNullable(a.ClickResult),
            FmtNullable(a.PreviewImmediate), FmtNullable(a.PreviewSettled), FmtNullable(a.HoverMutatedStructure),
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
            a.StockStructureInitialNonZero.ToString(),
            FmtNullable(a.StockPreviewChanges),
            FmtNullable(a.StockStructureChanges)
        });
        summary.WriteLine(String.Join("\t", fields));
        summary.Flush();
    }

    private static void WritePlacement(StreamWriter output, string name, int mapper, string stage, int x, int y,
                                       int viewX, int viewY, int status, PlacementTile[] tiles)
    {
        for (int i = 0; i < tiles.Length; i++)
        {
            var tile = tiles[i];
            output.WriteLine("{0}\t{1}\t{2}\t{3}\t{4}\t{5}\t{6}\t{7}\t{8}\t{9}\t{10}\t{11}\t{12}\t{13}\t{14}\t{15}\t{16}\t{17}\t{18}\t{19}\t{20}",
                name, mapper, stage, x, y, viewX, viewY, status, i % PlacementSide - PlacementRadius, i / PlacementSide - PlacementRadius,
                tile.Offset, tile.Structure, tile.Construction, tile.Alpha, tile.Graphic,
                tile.Height, tile.GroundHeight, tile.Logic, tile.Logic2, tile.Wall, tile.Organism);
        }
        output.Flush();
    }
}
