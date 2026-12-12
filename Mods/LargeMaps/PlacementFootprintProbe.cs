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

    private sealed class PlacementAttempt
    {
        internal string Name;
        internal int Width, Seat, Mapper, MapperSize, CursorX, CursorY, ViewX, ViewY, Attempts;
        internal bool Passed, StartingStateValid, ClearFootprint, OwnedKeepAtCenter, AdjacentStockpile, HoverMutatedStructure;
        internal string FailureReason, InitialStockpiles, AddedBuildings;
        internal int HoverResult, PanResult, AlternateResult, RestoredResult, ClickResult;
        internal int PreviewImmediate, PreviewSettled;
        internal int ClickImmediateStructureChanges, SettledStructureChanges, CommittedStructureTiles, AddedMatchingCount;
        internal PlayerEconomy FundsBefore, FundsAtClick, FundsAfterTick, FundsAfter;
        internal PlacementTile[] Before, Immediate, Drawn, Panned, Alternate, Restored, Clicked, After;
        internal int PanViewX, PanViewY;
        internal int StockStructureInitialNonZero, StockPreviewChanges, StockStructureChanges;
        internal bool HasExtendedHover;
    }

    private const string PlacementHeader =
        "case\tmapper\tstage\tcursorX\tcursorY\tviewX\tviewY\tresult\tdx\tdy\tpacked\tstructure\tconstruction\talpha\tgraphic\theight\tgroundHeight\tlogic\tlogic2\twall\torganism";

    private const string SummaryHeader =
        "case\twidth\tseat\tmapper\tmapperSize\tcursorX\tcursorY\tviewX\tviewY\tattempts\t" +
        "passed\tfailureReason\tstartingStateValid\tclearFootprint\townedKeepAtCenter\t" +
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
    // window before measuring placement cost or no-op stability.
    private void SettlePlacementFunds(int mouseX, int mouseY, int viewX, int viewY)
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
                    return;
                }
            }
            else
            {
                stable = 0;
                previous = current;
            }
        }
        var end = Economy();
        throw new IOException(String.Format(
            "Startup native funds did not stabilize within {0} ticks (clock {1}, gold {2}, timber {3}, stone {4}).",
            MaxFundsSettleTicks, end.Clock, end.Gold,
            end.Stock(Enums.Goods.STORED_WOOD_PLANKS), end.Stock(Enums.Goods.STORED_STONE_BLOCKS)));
    }

    private void CheckStockpileControl(bool occupied)
    {
        checkApproaches = true;
        var loaded = Start();
        var board = new Battlefield();
        var stockpile = BuildOption.Find("stockpile");
        int mapper = (int)stockpile.Mapper;
        int viewX = StartX(1) + 7, viewY = StartY(1) - 4; // Matched relative cursor ((372,370) at width 800).
        int x = occupied ? StartX(1) : viewX, y = occupied ? StartY(1) : viewY;
        string name = occupied ? "stockpile-occupied" : "stockpile-valid";

        SettlePlacementFunds(x, y, viewX, viewY);
        var initial = board.Buildings().ToDictionary(b => b.Id);
        var homeStockpiles = initial.Values
            .Where(b => b.Owner == loaded.playerID && b.Type == (int)stockpile.Structure)
            .OrderBy(b => b.Id).ToList();

        E.DLL_StartMapAction(mapper);
        TickAt(x, y, viewX, viewY);
        var before = PlacementTiles(x, y);
        var fundsBefore = Economy();
        int center = PlacementRadius * PlacementSide + PlacementRadius;
        int size = E.DLL_GetMapperSize(mapper);
        int radius = size / 2;
        bool clear = size > 0 && radius <= PlacementRadius && IsClearFootprint(before, radius);
        Building obstructing;
        bool ownedKeep = initial.TryGetValue(before[center].Structure, out obstructing) &&
                         obstructing.Owner == loaded.playerID && obstructing.Type >= 40 && obstructing.Type <= 44;
        bool adjacent = homeStockpiles.Any(b => b.X == viewX && b.Y == viewY + 3);
        bool startingStateValid = size > 0 && radius <= PlacementRadius && Inside(x, y) &&
                                  adjacent && (occupied ? ownedKeep : clear);

        Console.WriteLine("{0}: width {1}, seat {2}, mapper {3}, size {4}, cursor ({5},{6}), camera ({7},{8}), rotation 0, zoom 1, viewport 32x32.",
            name, loaded.mapSize, loaded.playerID, mapper, size, x, y, viewX, viewY);
        Console.WriteLine("Initial stockpiles: " + String.Join(" ", homeStockpiles.Select(b => b.Id + "@" + b.X + "," + b.Y)));
        WritePlacementFunds("Before hover", fundsBefore);

        var stockConstBefore = SnapshotStockConstruction();
        var stockStructBefore = SnapshotStockStructure();
        int stockStructInitialNonZero = CountNonZero(stockStructBefore);

        var attempt = new PlacementAttempt
        {
            Name = name, Width = loaded.mapSize, Seat = loaded.playerID, Mapper = mapper, MapperSize = size,
            CursorX = x, CursorY = y, ViewX = viewX, ViewY = viewY, Attempts = 1,
            StartingStateValid = startingStateValid, ClearFootprint = clear,
            OwnedKeepAtCenter = ownedKeep, AdjacentStockpile = adjacent,
            InitialStockpiles = FormatStockpiles(homeStockpiles),
            FundsBefore = fundsBefore, Before = before,
            StockStructureInitialNonZero = stockStructInitialNonZero,
            HasExtendedHover = false
        };

        var failures = new List<string>();
        if (!startingStateValid)
            failures.Add(String.Format("Unexpected starting tile state (size={0}, adjacent={1}, clear={2}, ownedKeep={3}, centerStruct={4}).",
                size, adjacent, clear, ownedKeep, before[center].Structure));

        if (size > 0 && radius <= PlacementRadius && Inside(x, y))
        {
            attempt.HoverResult = E.DLL_MapAction(mapper, x, y, 0, loaded.playerID, true, true, 0);
            attempt.Immediate = PlacementTiles(x, y);
            attempt.StockPreviewChanges = CountStockConstructionDiff(stockConstBefore);
            TickAt(x, y, viewX, viewY);
            attempt.Drawn = PlacementTiles(x, y);
            attempt.FundsAtClick = Economy();
            attempt.PreviewImmediate = PreviewCount(before, attempt.Immediate);
            attempt.PreviewSettled = PreviewCount(before, attempt.Drawn);
            attempt.HoverMutatedStructure = StructureChanged(before, attempt.Immediate) || StructureChanged(before, attempt.Drawn);

            attempt.ClickResult = E.DLL_MapAction(mapper, x, y, 0, loaded.playerID, true, false, 1);
            attempt.Clicked = PlacementTiles(x, y);
            TickAt(x, y, viewX, viewY);
            attempt.FundsAfterTick = Economy();
            for (int tick = 1; tick < SettleTicks; tick++) TickAt(x, y, viewX, viewY);
            attempt.After = PlacementTiles(x, y);
            attempt.FundsAfter = Economy();
            attempt.StockStructureChanges = CountStockStructureDiff(stockStructBefore);

            var added = board.Buildings().Where(b => !initial.ContainsKey(b.Id)).OrderBy(b => b.Id).ToList();
            var addedById = added.ToDictionary(b => b.Id);
            var changed = attempt.After.Where((tile, i) => tile.Structure != before[i].Structure).ToArray();
            var matchingAdded = added.Where(b => b.Owner == loaded.playerID && b.Type == (int)stockpile.Structure).ToList();
            var stockpileIds = changed.Select(tile => tile.Structure).Distinct()
                .Where(id => addedById.ContainsKey(id) && addedById[id].Owner == loaded.playerID &&
                             addedById[id].Type == (int)stockpile.Structure).OrderBy(id => id).ToArray();

            attempt.ClickImmediateStructureChanges = CountStructureDiff(before, attempt.Clicked);
            attempt.SettledStructureChanges = changed.Length;
            attempt.CommittedStructureTiles = changed.Count(tile => stockpileIds.Contains(tile.Structure));
            attempt.AddedBuildings = FormatBuildings(added);
            attempt.AddedMatchingCount = matchingAdded.Count;

            Console.WriteLine("Hover {0}, click {1}, preview tiles {2}/{3} (immediate/settled, stock {4}), occupied tiles {5} (stock {6}), new stockpile IDs [{7}], added structures [{8}].",
                attempt.HoverResult, attempt.ClickResult, attempt.PreviewImmediate, attempt.PreviewSettled,
                attempt.StockPreviewChanges, attempt.CommittedStructureTiles, attempt.StockStructureChanges,
                String.Join(",", stockpileIds), attempt.AddedBuildings);
            foreach (var building in added)
                Console.WriteLine("New structure {0}: type {1}, seat {2}, anchor ({3},{4}).",
                    building.Id, building.Type, building.Owner, building.X, building.Y);
            WritePlacementFunds("Before click", attempt.FundsAtClick);
            WritePlacementFunds("After first tick", attempt.FundsAfterTick);
            WritePlacementFunds("After " + SettleTicks + " ticks", attempt.FundsAfter);

            if (attempt.HoverMutatedStructure)
                failures.Add("A stockpile hover changed native structure occupancy.");
            if (!SamePlacementFunds(fundsBefore, attempt.FundsAtClick))
                failures.Add("Native funds drifted between hover and click.");
            if (occupied)
            {
                if (attempt.PreviewImmediate != 0 || attempt.PreviewSettled != 0)
                    failures.Add(String.Format("Occupied stockpile control showed preview tiles ({0}/{1}).",
                        attempt.PreviewImmediate, attempt.PreviewSettled));
                if (attempt.StockPreviewChanges != 0)
                    failures.Add(String.Format("Occupied stockpile control wrote {0} preview tiles into the stock construction layer.",
                        attempt.StockPreviewChanges));
                if (attempt.ClickImmediateStructureChanges != 0 || attempt.SettledStructureChanges != 0)
                    failures.Add(String.Format("Occupied stockpile control changed structure_layer ({0} immediate, {1} settled).",
                        attempt.ClickImmediateStructureChanges, attempt.SettledStructureChanges));
                if (attempt.StockStructureChanges != 0)
                    failures.Add(String.Format("Occupied stockpile control changed {0} tiles in the stock structure layer.",
                        attempt.StockStructureChanges));
                if (added.Count != 0)
                    failures.Add("Occupied stockpile control added native structures: " + attempt.AddedBuildings);
                if (!SamePlacementFunds(attempt.FundsAtClick, attempt.FundsAfterTick) ||
                    !SamePlacementFunds(attempt.FundsAtClick, attempt.FundsAfter))
                    failures.Add("Occupied stockpile control changed native funds after click.");
            }
            else
            {
                if (attempt.PreviewImmediate == 0 || attempt.PreviewSettled == 0)
                    failures.Add(String.Format("Valid stockpile control showed no relocated preview tiles ({0}/{1}, stock buffer changed {2}).",
                        attempt.PreviewImmediate, attempt.PreviewSettled, attempt.StockPreviewChanges));
                if (attempt.CommittedStructureTiles == 0 || attempt.CommittedStructureTiles != attempt.SettledStructureChanges)
                    failures.Add(String.Format("Valid stockpile control committed {0}/{1} relocated structure tiles (added={2}, stock structure changes={3}).",
                        attempt.CommittedStructureTiles, attempt.SettledStructureChanges, attempt.AddedMatchingCount, attempt.StockStructureChanges));
            }
        }
        else
        {
            attempt.FundsAtClick = fundsBefore;
            attempt.FundsAfterTick = fundsBefore;
            attempt.FundsAfter = fundsBefore;
            attempt.AddedBuildings = "";
        }

        attempt.Passed = failures.Count == 0;
        attempt.FailureReason = String.Join(" ", failures);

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
        SettlePlacementFunds(mid, mid, mid, mid);
        var board = new Battlefield();
        var failedCases = new List<string>();

        using (var report = File.CreateText(Path.Combine(dir, "placement-tiles.tsv")))
        using (var summary = File.CreateText(Path.Combine(dir, "placement-summary.tsv")))
        {
            report.WriteLine(PlacementHeader);
            summary.WriteLine(SummaryHeader);

            var existing = board.Buildings().Where(b => b.Owner == loaded.playerID && b.Type == 10).OrderBy(b => b.Id).ToList();
            Console.WriteLine("Initial stockpiles: " + String.Join(" ", existing.Select(b => b.Id + "@" + b.X + "," + b.Y)));
            if (existing.Count == 0) throw new InvalidDataException("The stockpile adjacency control is missing.");

            var directions = new[] { new[] { 1, 0 }, new[] { 0, 1 }, new[] { -1, 0 }, new[] { 0, -1 } };
            var matchedStockpile = new[] { StartX(1) + 7, StartY(1) - 4 };
            var ringSites = from radius in Enumerable.Range(1, 9)
                            from anchor in existing
                            from axis in directions
                            select new[] { anchor.X + axis[0] * radius, anchor.Y + axis[1] * radius };
            var candidateSites = DeduplicateCandidates(new[] { matchedStockpile }.Concat(ringSites));

            var stockpileResult = ProbePlacementCase(report, summary, loaded, "stockpile-near-home",
                BuildOption.Find("stockpile"), candidateSites, existing);
            if (!stockpileResult.Passed) failedCases.Add("stockpile-near-home");

            var before = new[] { new[] { mid - 12, mid + 10 }, new[] { mid - 12, mid + 15 } };
            var hovelWest = ProbePlacementCase(report, summary, loaded, "hovel-west-of-seam",
                BuildOption.Find("hovel"), before, existing);
            if (!hovelWest.Passed) failedCases.Add("hovel-west-of-seam");

            var after = new[] { new[] { mid + 12, mid + 10 }, new[] { mid + 12, mid + 15 } };
            var hovelEast = ProbePlacementCase(report, summary, loaded, "hovel-east-of-seam",
                BuildOption.Find("hovel"), after, existing);
            if (!hovelEast.Passed) failedCases.Add("hovel-east-of-seam");

            var granary = new[] { new[] { mid + 21, mid + 22 }, new[] { mid + 27, mid + 22 } };
            var granaryEast = ProbePlacementCase(report, summary, loaded, "granary-east-of-seam",
                BuildOption.Find("granary"), granary, existing);
            if (!granaryEast.Passed) failedCases.Add("granary-east-of-seam");
        }

        if (failedCases.Count > 0)
            throw new IOException("Placement footprint controls failed: " + String.Join(", ", failedCases) + ".");
    }

    private PlacementAttempt ProbePlacementCase(StreamWriter report, StreamWriter summary,
        E.LoadMapReturnData loaded, string name, BuildOption build,
        IEnumerable<int[]> candidates, List<Building> initialStockpiles)
    {
        var board = new Battlefield();
        int mapper = (int)build.Mapper;
        int type = (int)build.Structure;
        int attempted = 0;
        PlacementAttempt representativeFailure = null;
        string stockpilesText = FormatStockpiles(initialStockpiles);

        foreach (int[] cursor in candidates)
        {
            int x = cursor[0], y = cursor[1];
            if (!Inside(x, y)) continue;
            attempted++;

            var initial = board.Buildings().ToDictionary(b => b.Id);
            E.DLL_StartMapAction(mapper);
            TickAt(x, y, x, y);
            int size = E.DLL_GetMapperSize(mapper);
            int radius = size / 2;
            var before = PlacementTiles(x, y);
            var fundsBefore = Economy();
            bool clear = size > 0 && radius <= PlacementRadius && IsClearFootprint(before, radius);
            var stockConstBefore = SnapshotStockConstruction();
            var stockStructBefore = SnapshotStockStructure();
            int stockStructInitialNonZero = CountNonZero(stockStructBefore);

            int hover = E.DLL_MapAction(mapper, x, y, 0, loaded.playerID, true, true, 0);
            var immediate = PlacementTiles(x, y);
            int stockPreviewChanges = CountStockConstructionDiff(stockConstBefore);
            TickAt(x, y, x, y);
            var drawn = PlacementTiles(x, y);

            int panX = x + 8, panY = y - 6;
            int panned = E.DLL_MapAction(mapper, x, y, 0, loaded.playerID, true, true, 0);
            TickAt(x, y, panX, panY);
            var pannedTiles = PlacementTiles(x, y);

            int alternate = (int)(build.Name == "granary" ? Enums.eMappers.MAPPER_HOVEL : Enums.eMappers.MAPPER_GRANARY);
            E.DLL_StartMapAction(alternate);
            int afterOther = E.DLL_MapAction(mapper, x, y, 0, loaded.playerID, true, true, 0);
            TickAt(x, y, x, y);
            var otherSelection = PlacementTiles(x, y);

            E.DLL_StartMapAction(mapper);
            int restored = E.DLL_MapAction(mapper, x, y, 0, loaded.playerID, true, true, 0);
            TickAt(x, y, x, y);
            var restoredTiles = PlacementTiles(x, y);
            var fundsAtClick = Economy();

            bool hoverMutated = new[] { immediate, drawn, pannedTiles, otherSelection, restoredTiles }
                .Any(sample => StructureChanged(before, sample));

            int placed = E.DLL_MapAction(mapper, x, y, 0, loaded.playerID, true, false, 1);
            var clicked = PlacementTiles(x, y);
            TickAt(x, y, x, y);
            var fundsAfterTick = Economy();
            int settleCount = attempted == 1 ? SettleTicks : 4;
            for (int tick = 1; tick < settleCount; tick++) TickAt(x, y, x, y);
            var end = PlacementTiles(x, y);
            var fundsAfter = Economy();
            int stockStructChanges = CountStockStructureDiff(stockStructBefore);

            var added = board.Buildings().Where(b => !initial.ContainsKey(b.Id)).OrderBy(b => b.Id).ToList();
            var addedById = added.ToDictionary(b => b.Id);
            var changed = end.Where((tile, i) => tile.Structure != before[i].Structure).ToArray();
            var matchingAdded = added.Where(b => b.Owner == loaded.playerID && b.Type == type).ToList();
            var matchingIds = changed.Select(tile => tile.Structure).Distinct()
                .Where(id => addedById.ContainsKey(id) && addedById[id].Owner == loaded.playerID &&
                             addedById[id].Type == type).OrderBy(id => id).ToArray();
            int committed = changed.Count(tile => matchingIds.Contains(tile.Structure));
            int previewImm = PreviewCount(before, immediate);
            int previewSet = PreviewCount(before, drawn);

            var failures = new List<string>();
            if (hoverMutated) failures.Add("A preview call changed native structure occupancy.");
            if (previewImm == 0 || previewSet == 0)
                failures.Add(String.Format("No relocated preview tiles ({0}/{1}, stock buffer changed {2}).",
                    previewImm, previewSet, stockPreviewChanges));
            if (committed == 0 || committed != changed.Length)
                failures.Add(String.Format("Committed {0}/{1} relocated structure tiles (added matching={2}, stock structure changes={3}).",
                    committed, changed.Length, matchingAdded.Count, stockStructChanges));

            bool adjacent = build.Name != "stockpile" ||
                            initialStockpiles.Any(b => Math.Abs(b.X - x) <= 5 && Math.Abs(b.Y - y) <= 5);
            var attempt = new PlacementAttempt
            {
                Name = name, Width = loaded.mapSize, Seat = loaded.playerID, Mapper = mapper, MapperSize = size,
                CursorX = x, CursorY = y, ViewX = x, ViewY = y, PanViewX = panX, PanViewY = panY, Attempts = attempted,
                Passed = failures.Count == 0,
                FailureReason = String.Join(" ", failures),
                StartingStateValid = size > 0 && radius <= PlacementRadius && clear,
                ClearFootprint = clear,
                OwnedKeepAtCenter = false,
                AdjacentStockpile = adjacent,
                InitialStockpiles = stockpilesText,
                HoverResult = hover, PanResult = panned, AlternateResult = afterOther, RestoredResult = restored,
                ClickResult = placed,
                PreviewImmediate = previewImm, PreviewSettled = previewSet,
                HoverMutatedStructure = hoverMutated,
                ClickImmediateStructureChanges = CountStructureDiff(before, clicked),
                SettledStructureChanges = changed.Length,
                CommittedStructureTiles = committed,
                AddedBuildings = FormatBuildings(added),
                AddedMatchingCount = matchingAdded.Count,
                FundsBefore = fundsBefore, FundsAtClick = fundsAtClick,
                FundsAfterTick = fundsAfterTick, FundsAfter = fundsAfter,
                Before = before, Immediate = immediate, Drawn = drawn,
                Panned = pannedTiles, Alternate = otherSelection, Restored = restoredTiles,
                Clicked = clicked, After = end,
                StockStructureInitialNonZero = stockStructInitialNonZero,
                StockPreviewChanges = stockPreviewChanges,
                StockStructureChanges = stockStructChanges,
                HasExtendedHover = true
            };

            if (attempt.Passed)
            {
                Console.WriteLine("{0}: width {1}, mapper {2}, native size {3}, cursor ({4},{5}), built IDs {6}, new tiles {7}, " +
                    "preview sprites immediately/tick/pan/alternate/restored {8}/{9}/{10}/{11}/{12}, attempts {13}.",
                    name, loaded.mapSize, mapper, size, x, y, String.Join(",", matchingIds), committed,
                    previewImm, previewSet, PreviewCount(before, pannedTiles),
                    PreviewCount(before, otherSelection), PreviewCount(before, restoredTiles), attempted);
                WritePlacementFunds(name + " before click", fundsAtClick);
                WritePlacementFunds(name + " after settle", fundsAfter);
                WriteAttempt(report, summary, attempt);
                return attempt;
            }

            // Stop immediately on split-brain side effects (building created, funds spent,
            // hover occupancy mutation, or stock structure corruption without relocated readback)
            // so failed runs do not spam phantom buildings across remaining candidates.
            bool sideEffect = hoverMutated || added.Count > 0 || stockStructChanges > 0 ||
                              !SamePlacementFunds(fundsAtClick, fundsAfter);
            if (sideEffect)
            {
                Console.WriteLine("{0} FAILED (side effect at attempt {1}): width {2}, cursor ({3},{4}), hover {5}, click {6}, " +
                    "preview {7}/{8} (stock {9}), relocated struct {10} (stock {11}), added [{12}], funds gold {13}->{14} timber {15}->{16}. {17}",
                    name, attempted, loaded.mapSize, x, y, hover, placed, previewImm, previewSet, stockPreviewChanges,
                    changed.Length, stockStructChanges, attempt.AddedBuildings,
                    fundsAtClick.Gold, fundsAfter.Gold,
                    fundsAtClick.Stock(Enums.Goods.STORED_WOOD_PLANKS), fundsAfter.Stock(Enums.Goods.STORED_WOOD_PLANKS),
                    attempt.FailureReason);
                WriteAttempt(report, summary, attempt);
                return attempt;
            }

            if (representativeFailure == null || (!representativeFailure.ClearFootprint && attempt.ClearFootprint))
                representativeFailure = attempt;
        }

        if (representativeFailure == null)
            throw new InvalidDataException("No in-bounds placement candidates existed for " + name + ".");

        representativeFailure.Attempts = attempted;
        Console.WriteLine("{0} FAILED ({1} unsuccessful candidates; representative cursor ({2},{3})): width {4}, hover {5}, click {6}, " +
            "preview {7}/{8} (stock {9}), relocated struct {10} (stock {11}), funds gold {12}->{13} timber {14}->{15}, clock {16}. {17}",
            name, attempted, representativeFailure.CursorX, representativeFailure.CursorY, loaded.mapSize,
            representativeFailure.HoverResult, representativeFailure.ClickResult,
            representativeFailure.PreviewImmediate, representativeFailure.PreviewSettled,
            representativeFailure.StockPreviewChanges, representativeFailure.SettledStructureChanges,
            representativeFailure.StockStructureChanges,
            representativeFailure.FundsAtClick.Gold, representativeFailure.FundsAfter.Gold,
            representativeFailure.FundsAtClick.Stock(Enums.Goods.STORED_WOOD_PLANKS),
            representativeFailure.FundsAfter.Stock(Enums.Goods.STORED_WOOD_PLANKS),
            representativeFailure.FundsAfter.Clock, representativeFailure.FailureReason);
        WriteAttempt(report, summary, representativeFailure);
        return representativeFailure;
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
        WritePlacement(report, a.Name, a.Mapper, "before", a.CursorX, a.CursorY, a.ViewX, a.ViewY, 0, a.Before);
        if (a.Immediate != null)
            WritePlacement(report, a.Name, a.Mapper, "hover-immediate", a.CursorX, a.CursorY, a.ViewX, a.ViewY, a.HoverResult, a.Immediate);
        if (a.Drawn != null)
            WritePlacement(report, a.Name, a.Mapper, "hover-after-tick", a.CursorX, a.CursorY, a.ViewX, a.ViewY, a.HoverResult, a.Drawn);
        if (a.HasExtendedHover && a.Panned != null)
            WritePlacement(report, a.Name, a.Mapper, "hover-after-pan", a.CursorX, a.CursorY, a.PanViewX, a.PanViewY, a.PanResult, a.Panned);
        if (a.HasExtendedHover && a.Alternate != null)
            WritePlacement(report, a.Name, a.Mapper, "hover-after-alternate-mapper", a.CursorX, a.CursorY, a.ViewX, a.ViewY, a.AlternateResult, a.Alternate);
        if (a.HasExtendedHover && a.Restored != null)
            WritePlacement(report, a.Name, a.Mapper, "hover-after-restoring-mapper", a.CursorX, a.CursorY, a.ViewX, a.ViewY, a.RestoredResult, a.Restored);
        if (a.Clicked != null)
            WritePlacement(report, a.Name, a.Mapper, "click-immediate", a.CursorX, a.CursorY, a.ViewX, a.ViewY, a.ClickResult, a.Clicked);
        if (a.After != null)
            WritePlacement(report, a.Name, a.Mapper, "placed", a.CursorX, a.CursorY, a.ViewX, a.ViewY, a.ClickResult, a.After);

        int center = PlacementRadius * PlacementSide + PlacementRadius;
        var cBefore = a.Before[center];
        int cAfterStruct = a.After != null ? a.After[center].Structure : cBefore.Structure;
        var fields = new object[]
        {
            a.Name, a.Width, a.Seat, a.Mapper, a.MapperSize, a.CursorX, a.CursorY, a.ViewX, a.ViewY, a.Attempts,
            a.Passed ? "true" : "false", SanitizeField(a.FailureReason),
            a.StartingStateValid ? "true" : "false", a.ClearFootprint ? "true" : "false",
            a.OwnedKeepAtCenter ? "true" : "false", a.AdjacentStockpile ? "true" : "false",
            SanitizeField(a.InitialStockpiles), a.HoverResult, a.ClickResult,
            a.PreviewImmediate, a.PreviewSettled, a.HoverMutatedStructure ? "true" : "false",
            a.ClickImmediateStructureChanges, a.SettledStructureChanges, a.CommittedStructureTiles,
            SanitizeField(a.AddedBuildings), a.AddedMatchingCount,
            a.FundsBefore.Clock, a.FundsBefore.Gold, a.FundsBefore.Stock(Enums.Goods.STORED_WOOD_PLANKS), a.FundsBefore.Stock(Enums.Goods.STORED_STONE_BLOCKS),
            a.FundsAtClick.Clock, a.FundsAtClick.Gold, a.FundsAtClick.Stock(Enums.Goods.STORED_WOOD_PLANKS), a.FundsAtClick.Stock(Enums.Goods.STORED_STONE_BLOCKS),
            a.FundsAfterTick.Clock, a.FundsAfterTick.Gold, a.FundsAfterTick.Stock(Enums.Goods.STORED_WOOD_PLANKS), a.FundsAfterTick.Stock(Enums.Goods.STORED_STONE_BLOCKS),
            a.FundsAfter.Clock, a.FundsAfter.Gold, a.FundsAfter.Stock(Enums.Goods.STORED_WOOD_PLANKS), a.FundsAfter.Stock(Enums.Goods.STORED_STONE_BLOCKS),
            cBefore.Offset, cBefore.Structure, cAfterStruct, cBefore.Height, cBefore.GroundHeight,
            cBefore.Logic, cBefore.Logic2, cBefore.Wall, cBefore.Organism,
            a.StockStructureInitialNonZero, a.StockPreviewChanges, a.StockStructureChanges
        };
        summary.WriteLine(String.Join("\t", fields.Select(v => v == null ? "" : v.ToString())));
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
