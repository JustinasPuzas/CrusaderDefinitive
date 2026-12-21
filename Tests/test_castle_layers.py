"""Data-only castle rules. No game DLL is referenced, loaded or executed."""
from pathlib import Path
import os
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)


def _run(command, **kwargs):
    result = subprocess.run(
        command, capture_output=True, text=True, errors="replace",
        creationflags=NO_WINDOW, **kwargs)
    if result.stdout:
        sys.stdout.write(result.stdout)
        sys.stdout.flush()
    if result.stderr:
        sys.stderr.write(result.stderr)
        sys.stderr.flush()
    result.check_returncode()
    return result

class CastleLayerRules(unittest.TestCase):
    def test_data_only_rules(self):
        csc = Path(os.environ.get("WINDIR", "C:/Windows")) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
        if not csc.is_file():
            self.skipTest(".NET Framework compiler unavailable")
        with tempfile.TemporaryDirectory(prefix="castle-layer-rules-") as temp:
            for wide in (False, True):
                source = (ROOT / "Tests/CastleLayersRules.cs").read_text()
                if wide:
                    source = source.replace("NativeWidth=800", "NativeWidth=1600").replace("x<800 && y<800", "x<1600 && y<1600").replace("X=300,Y=300", "X=1300,Y=1300").replace("X=550,Y=300", "X=1500,Y=1300").replace("x>=288 && x<=318 && y>=288 && y<=318", "x>=1288 && x<=1318 && y>=1288 && y<=1318")
                stub = Path(temp) / "Rules.cs"
                stub.write_text(source)
                exe = Path(temp) / "Rules.exe"
                _run([str(csc), "/nologo", "/out:" + str(exe), str(stub), str(ROOT / "Tests/CastleGroundRoutesRules.cs"), str(ROOT / "Tests/StoneHaulSurveyRules.cs"), str(ROOT / "Shared/Game/StoneHaulSurvey.cs"), str(ROOT / "Shared/Game/TeamEnclosure.cs"), str(ROOT / "Shared/Game/CastleLayers.cs"), str(ROOT / "Shared/Game/CastleServicePolicy.cs"), str(ROOT / "Shared/Game/CastlePhase1Policy.cs"), str(ROOT / "Shared/Game/CastlePlanScratch.cs"), str(ROOT / "Shared/Game/CastlePhase2Planner.cs"), str(ROOT / "Shared/Game/CastlePhase3AlliedUnion.cs")])
                _run([str(exe)], timeout=30)

    def test_frontier_integration_contract(self):
        captain = (ROOT / "Mods/PlayerSkirmish/Captain.cs").read_text()
        layers = (ROOT / "Mods/PlayerSkirmish/FrontierCastleLayers.cs").read_text()
        castle = (ROOT / "Mods/PlayerSkirmish/Castle.cs").read_text()
        economy = (ROOT / "Mods/PlayerSkirmish/Frontier.cs").read_text()
        stone = (ROOT / "Mods/PlayerSkirmish/FrontierEconomy.cs").read_text()
        settlement = (ROOT / "Mods/PlayerSkirmish/FrontierSettlement.cs").read_text()
        self.assertIn("plan.Type==Quarry && hud->resources[GoodWood]<20", stone)
        self.assertIn("plan.Type==OxTether && hud->resources[GoodWood]<5", stone)
        self.assertIn("plan.Type==IronMine && hud->resources[GoodWood]<20", stone)
        self.assertIn("survey.QuarryFootprint(px,py,out stoneTiles,out heightSpread,out cursorOnStone)", stone)
        self.assertIn("survey.QuarryRoute(candidate.X,candidate.Y)", stone)
        self.assertIn("survey.IronMineFootprint(px,py,out ironTiles,out heightSpread,out cursorOnIron)", stone)
        self.assertIn("survey.IronMineRoute(candidate.X,candidate.Y)", stone)
        self.assertIn("SelectIronMineSite(", stone)
        self.assertIn("NearestServedQuarry(quarries,tether.X,tether.Y)", stone)
        self.assertIn("NearestServedQuarry(allQuarries,originX,originY)", stone)
        self.assertIn("survey.Tether(px,py,nearest)", stone)
        stone_candidate = stone.split("private bool StoneHaulCandidate", 1)[1].split("private bool StoneHaulPreSubmitValid", 1)[0]
        self.assertIn("WithinKeepEstate(home,buildings,x,y)", stone_candidate)
        self.assertIn("StockpileExpansionBlocked(plan.Type,x,y,buildings,stockpileReserve)", stone_candidate)
        self.assertIn("LayerPlacement(plan,buildings,ref x,ref y,null,stockpileReserve)", stone_candidate)
        self.assertNotIn("EstatePlacement(", stone_candidate)
        self.assertIn("StoneHaulSurvey.IronFlag", captain)
        self.assertIn("StoneHaulSurvey.StoneFlag", captain)
        self.assertIn("if(p.Type==Quarry || p.Type==OxTether || p.Type==IronMine)", captain)
        self.assertIn("StoneHaulPreSubmitValid(p,own,buildings,x,y,ground,out why)", captain)
        self.assertIn("bool stoneHaul = plan.Type == Quarry || plan.Type == OxTether || plan.Type == IronMine;", settlement)
        self.assertNotIn("status < 0 && !initialRecruit", settlement)
        self.assertIn("public bool AcceptsRawFailure { get { return true; } }", settlement)
        self.assertIn("StoneHaulSurvey.QuarryOriginOffset", settlement)
        self.assertIn("StoneHaulSurvey.IronMineOriginOffset", settlement)
        self.assertIn("StoneHaulSurvey.TetherOriginOffset", settlement)
        self.assertIn("Expires = hud->game_time + SettlementOrderWindow", settlement)
        self.assertLess(captain.index("if(HasObservedLayerBreach(buildings) && BuildCurtain"), captain.index("if(BuildLayerServices"))
        self.assertLess(captain.index("if(BuildLayerServices"), captain.index("if(NeedsLayerRepair(buildings) && BuildCurtain"))
        self.assertLess(captain.index("FundLayerServices(tick,hud)"), captain.index("TradeFrontierStone(tick,hud)"))
        self.assertIn("if(observedBreach && !observedRepair)continue", castle)
        self.assertIn("CastleServicePolicy.StoneReserve", castle)
        self.assertIn("layerRejectedSites", layers)
        self.assertIn("layerPlacementRetryAfter", layers)
        self.assertIn("!attempt.PriorIds.Contains(b.Id)", layers)
        self.assertIn("LayerGatePresent(site,buildings)", castle)
        self.assertIn("LayerGatePresent(p,buildings)", layers)
        breach = layers.split("private bool HasObservedLayerBreach", 1)[1].split("private bool LayerOptionalDefenseFunded", 1)[0]
        self.assertIn("p.Mapper==WallMapper && !p.TowerAccess", breach)
        self.assertIn("if(breach && name==\"barracks\")continue", layers)
        self.assertIn("service fallback", layers)
        self.assertIn("gateDiagnostics", layers)
        self.assertIn("routeDiagnostics", layers)
        self.assertIn("reachableCells=routes.Count", layers)
        self.assertIn("castleServiceChanges", captain)
        self.assertIn("shared!=null && !shared.LayerSealed", layers)
        self.assertIn("LayerFunctional(buildings,Terrain", layers)
        ready = layers.split("private bool InnerLayerReady", 1)[1].split("private int LayerGoal", 1)[0]
        self.assertNotIn("mannedMounts", ready)
        self.assertNotIn("CoreAccessReady", ready)
        self.assertIn("reliefHomeGuard.Contains", layers)
        self.assertIn("allyDefenses.Values.Any(a=>a.Helping)", layers)
        self.assertIn("LayerWidthBudget(buildings)+82", layers)
        self.assertIn("Terrain(u.X,u.Y).structure_layer==b.Id", layers)
        self.assertIn("ObserveLayerSite(site)", castle)
        self.assertIn("LayerDefenseSiteFunded(site,hud,own)", castle)
        self.assertIn("CurtainWallStartDeferred(", castle)
        self.assertIn("RecordLayerServiceRefusal(", layers)
        self.assertIn("TryLayerServiceExteriorFallback(", layers)
        self.assertIn("ActingKeepRoutes(", layers)
        self.assertIn("ServiceFootprintTouchesRoute(", layers)
        self.assertIn("OpeningTimberStartupBuildAllowed(", (ROOT / "Mods/PlayerSkirmish/FrontierEstate.cs").read_text())
        self.assertIn("BuildLoopWoodAffordable(", captain)
        self.assertIn("EarlyQuarryBuildPriority(", captain)
        self.assertIn("PreWallStoneExportReserve(", stone)
        self.assertIn("RecentQuarryStoneDelivery(", stone)
        self.assertIn("stoneSupplySurveyed", stone)
        self.assertIn("openingTimberStartup", stone)
        self.assertLess(captain.index("EnsureCastleLayers(tick,buildings)"), captain.index("SurveyStoneSupply(tick,hud,own)"))
        self.assertIn("WideRouteMargin", (ROOT / "Shared/Game/StoneHaulSurvey.cs").read_text())
        self.assertIn("QuarryMaxHeightDelta", (ROOT / "Shared/Game/StoneHaulSurvey.cs").read_text())
        self.assertIn("FinalizePerimeterEnclosure(", captain)
        self.assertIn("FinalizePerimeterEnclosure(", castle)
        self.assertIn("ChoppableWildTree(", (ROOT / "Mods/PlayerSkirmish/FrontierEstate.cs").read_text())
        self.assertIn("MaxFarmWalkSteps", (ROOT / "Mods/PlayerSkirmish/FrontierEstate.cs").read_text())
        self.assertIn("FrontierEstateExpansionAllowed(", stone)
        self.assertIn("FarmPlotFlag", (ROOT / "Shared/Game/TeamEnclosure.cs").read_text())
        self.assertIn("OnStandingFarmFootprint(", castle)
        self.assertIn("SiteOverlapsStandingFarm(", (ROOT / "Shared/Game/CastleLayers.cs").read_text())
        self.assertIn("ManufacturingSection", economy)
        self.assertIn('"FrontierCastleLayers"', (ROOT / "Mods/CaptainDuel/setup.py").read_text())
        self.assertIn('"FrontierClearance"', (ROOT / "Mods/CaptainDuel/setup.py").read_text())
        strategy = (ROOT / "Mods/PlayerSkirmish/Strategy.cs").read_text()
        self.assertLess(strategy.index("if(StationFrontierGuard(tick,ours)) return;"),
                        strategy.index("if(RunContestedBuildClearance(tick,ours,foes,buildings)) return;"))
        self.assertIn("NaturalBarrierEx(", (ROOT / "Shared/Game/TeamEnclosure.cs").read_text())
        self.assertIn("PlanRing1(", (ROOT / "Shared/Game/CastleLayers.cs").read_text())
        self.assertIn("private int LayerMoatDistance {get {return 2;}}", layers)
        self.assertIn("PeacePhasePolicy", captain)
        self.assertIn("IsBuildSiteContestedByClearance(", castle)
        self.assertIn("IsMoatSiteContestedByClearance(", (ROOT / "Mods/PlayerSkirmish/FrontierMoat.cs").read_text())
        self.assertIn("previousPerimeters", (ROOT / "Mods/PlayerSkirmish/FrontierCastleDefense.cs").read_text())
        self.assertIn("CurtainWallBlockedByUnbuiltTower(", castle)
        self.assertIn("PopulateFlushMoatBelt(", (ROOT / "Shared/Game/TeamEnclosure.cs").read_text())
        self.assertIn("!ClearancePartyReserved(unit)", (ROOT / "Mods/PlayerSkirmish/FrontierCavalry.cs").read_text())
        self.assertIn("!ClearancePartyReserved(u)", (ROOT / "Mods/PlayerSkirmish/FrontierCastleDefense.cs").read_text())
        self.assertIn("!ClearancePartyReserved(u)", (ROOT / "Mods/PlayerSkirmish/FrontierSiege.cs").read_text())
        self.assertIn("!ClearancePartyReserved(u)", strategy)
