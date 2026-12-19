using System;
using System.Collections.Generic;
using System.Linq;
using E = EngineInterface;
using Mapper = Enums.eMappers;
using Structure = Enums.eStructs;

namespace Crusader.Game
{
    public sealed class BuildOption
    {
        public readonly string Name, DisplayName;
        public readonly Mapper Mapper;
        public readonly Structure Structure;

        private BuildOption(string name, Mapper mapper, Structure structure, string displayName = null)
        {
            Name = name;
            DisplayName = displayName ?? name;
            Mapper = mapper;
            Structure = structure;
        }

        // The placement tool ID and the resulting battlefield structure ID differ.
        public static readonly IList<BuildOption> Catalog = Array.AsReadOnly(new[] {
            new BuildOption("granary", Mapper.MAPPER_GRANARY, Structure.STRUCT_GRANARY),
            new BuildOption("inn", Mapper.MAPPER_INN, Structure.STRUCT_INN),
            new BuildOption("market", Mapper.MAPPER_TRADEPOST, Structure.STRUCT_TRADEPOST),
            new BuildOption("post", Mapper.MAPPER_BARRACKS_WOOD, Structure.STRUCT_BARRACKS_WOOD, "mercenary post"),
            new BuildOption("hovel", Mapper.MAPPER_HOVEL, Structure.STRUCT_HOVEL),
            new BuildOption("woodcutter", Mapper.MAPPER_WOODSMAN, Structure.STRUCT_WOODCUTTERS_HUT),
            new BuildOption("orchard", Mapper.MAPPER_APPLEFARM, Structure.STRUCT_APPLEFARM),
            new BuildOption("hunter", Mapper.MAPPER_HUNTER, Structure.STRUCT_HUNTERS_HUT),
            new BuildOption("iron", Mapper.MAPPER_IRON_MINE, Structure.STRUCT_IRON_MINE, "iron mine"),
            new BuildOption("quarry", Mapper.MAPPER_QUARRY, Structure.STRUCT_QUARRY),
            new BuildOption("ox", Mapper.MAPPER_OXENBASE, Structure.STRUCT_OXEN_BASE, "ox tether"),
            new BuildOption("armoury", Mapper.MAPPER_ARMOURY, Structure.STRUCT_ARMOURY),
            new BuildOption("engineers", Mapper.MAPPER_ENGINEERS_GUILD, Structure.STRUCT_ENGINEERS_GUILD),
            new BuildOption("barracks", Mapper.MAPPER_BARRACKS_STONE, Structure.STRUCT_BARRACKS_STONE),
            new BuildOption("tower", Mapper.MAPPER_TOWER1, Structure.STRUCT_TOWER1),
            new BuildOption("stockade", Mapper.MAPPER_BEDOUIN_STOCKADE, Structure.STRUCT_BEDOUIN_STOCKADE),
            new BuildOption("garden", Mapper.MAPPER_GARDEN1, Structure.STRUCT_GARDEN),
            new BuildOption("dancingbear", Mapper.MAPPER_DANCING_BEAR, Structure.STRUCT_DANCING_BEAR, "dancing bear"),
            new BuildOption("maypole", Mapper.MAPPER_MAYPOLE, Structure.STRUCT_MAYPOLE),
            new BuildOption("cesspit", Mapper.MAPPER_CESS_PIT1, Structure.STRUCT_CESS_PIT, "cess pit"),
            new BuildOption("dunkingstool", Mapper.MAPPER_DUNKING_STOOL, Structure.STRUCT_DUNKING_STOOL, "dunking stool"),
            new BuildOption("dungeon", Mapper.MAPPER_DUNGEON, Structure.STRUCT_DUNGEON),
            new BuildOption("gallows", Mapper.MAPPER_GALLOWS, Structure.STRUCT_GALLOWS),
            new BuildOption("chapel", Mapper.MAPPER_CHURCH1, Structure.STRUCT_CHURCH1),
            new BuildOption("church", Mapper.MAPPER_CHURCH2, Structure.STRUCT_CHURCH2),
            new BuildOption("cathedral", Mapper.MAPPER_CHURCH3, Structure.STRUCT_CHURCH3),
            new BuildOption("armourer", Mapper.MAPPER_ARMOURER, Structure.STRUCT_ARMOURERS_WORKSHOP),
            new BuildOption("poleturner", Mapper.MAPPER_POLETURNER, Structure.STRUCT_POLETURNERS_WORKSHOP),
            new BuildOption("blacksmith", Mapper.MAPPER_BLACKSMITH, Structure.STRUCT_BLACKSMITHS_WORKSHOP),
            new BuildOption("fletcher", Mapper.MAPPER_FLETCHER, Structure.STRUCT_FLETCHERS_WORKSHOP),
            new BuildOption("bakery", Mapper.MAPPER_BAKER, Structure.STRUCT_BAKERS_WORKSHOP),
            new BuildOption("brewer", Mapper.MAPPER_BREWER, Structure.STRUCT_BREWERS_WORKSHOP, "brewery"),
            new BuildOption("wheat", Mapper.MAPPER_WHEATFARM, Structure.STRUCT_WHEATFARM),
            new BuildOption("hops", Mapper.MAPPER_HOPSFARM, Structure.STRUCT_HOPSFARM, "hops farm"),
            new BuildOption("dairy", Mapper.MAPPER_CATTLEFARM, Structure.STRUCT_CATTLEFARM),
            new BuildOption("tanner", Mapper.MAPPER_TANNER, Structure.STRUCT_TANNERS_WORKSHOP),
            new BuildOption("mill", Mapper.MAPPER_MILL, Structure.STRUCT_MILL),
            new BuildOption("stockpile", Mapper.MAPPER_STORES, Structure.STRUCT_GOODS_YARD)
        });

        public static BuildOption Find(string name)
        {
            return Catalog.FirstOrDefault(b => String.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));
        }
    }

    internal interface INativeOrderSink
    {
        int GameAction(int action, int structureId, int value, int value2);
        int StartMapAction(int mapper);
        int MapAction(int mapper, int x, int y, int brushSize, int playerId, bool inGameNotMapEditor, bool constructingOnly, int mouseState);
        void SetAppMode(int appMode, int appSubMode);
    }

    // Create one for the seat the engine registered as local on this replica.
    // The caller checks lobby and HUD restrictions before submitting a request.
    public sealed class PlayerOrders
    {
        private const int AllyOrderDefendKeep = 11;
        private const int MaxAllyAttackSlot = 6;
        private const int MaxRationLevel = 4;
        private const int MaxTaxRate = 11;
        private const int MaxMapMouseState = 3;
        private static readonly HashSet<int> ValidMappers = BuildValidMappers();

        public readonly int LocalSeat;
        private readonly INativeOrderSink sink;
        // Optional passive observer. Native commands are submitted exactly once.
        internal Action<Enums.Goods,bool> TradeSubmitted;

        public PlayerOrders(int localSeat)
        {
            GameWorld.CheckSeat(localSeat);
            GameBuild.EnsureSupported();
            LocalSeat = localSeat;
        }

        internal PlayerOrders(int localSeat, INativeOrderSink sink)
        {
            GameWorld.CheckSeat(localSeat);
            if (sink == null) throw new ArgumentNullException("sink");
            LocalSeat = localSeat;
            this.sink = sink;
        }

        private int DispatchGameAction(Enums.GameActionCommand command, int structureId, int value, int value2)
        {
            return sink != null ? sink.GameAction((int)command, structureId, value, value2)
                : E.DLL_GameAction((int)command, structureId, value, value2);
        }

        private int DispatchStartMapAction(Mapper mapper)
        {
            return sink != null ? sink.StartMapAction((int)mapper) : E.DLL_StartMapAction((int)mapper);
        }

        private int DispatchMapAction(Mapper mapper, int x, int y, bool constructingOnly, int mouseState)
        {
            return sink != null ? sink.MapAction((int)mapper, x, y, 0, LocalSeat, true, constructingOnly, mouseState)
                : E.DLL_MapAction((int)mapper, x, y, 0, LocalSeat, true, constructingOnly, mouseState);
        }

        private void DispatchAppMode(Enums.AppModes appMode, int subMode)
        {
            if (sink != null) sink.SetAppMode((int)appMode, subMode);
            else E.DLL_SetAppMode((int)appMode, subMode);
        }

        private static bool IsValidBuildingSlot(int slot)
        {
            return slot >= 1 && slot < Battlefield.MaxBuildingSlots;
        }

        private static bool IsKeepStructure(int type)
        {
            return type >= (int)Structure.STRUCT_KEEP_ONE && type <= (int)Structure.STRUCT_KEEP_FIVE;
        }

        private static bool IsSiegeBuildCommand(Enums.GameActionCommand command)
        {
            return command == Enums.GameActionCommand.EngBuild_Catapult ||
                command == Enums.GameActionCommand.EngBuild_Trebuchet ||
                command == Enums.GameActionCommand.EngBuild_SiegeTower ||
                command == Enums.GameActionCommand.EngBuild_Shield ||
                command == Enums.GameActionCommand.EngBuild_BatteringRam ||
                command == Enums.GameActionCommand.EngBuild_ArabBallista;
        }

        private static bool IsStance(Mapper stance)
        {
            return stance == Mapper.MAPPER_STANCE_STAND ||
                stance == Mapper.MAPPER_STANCE_DEFENSIVE ||
                stance == Mapper.MAPPER_STANCE_AGGRESSIVE;
        }

        private static bool IsCraftedWeapon(Enums.Goods weapon)
        {
            return weapon >= Enums.Goods.STORED_BOWS && weapon <= Enums.Goods.STORED_METAL_ARMOUR;
        }

        private static HashSet<int> BuildValidMappers()
        {
            var mappers = new HashSet<int>();
            foreach (Mapper value in Enum.GetValues(typeof(Mapper)))
                if (value > Mapper.MAPPER_NULL && value < Mapper.END_OF_MAPPERS)
                    mappers.Add((int)value);
            return mappers;
        }

        public static bool IsValidMapper(Mapper mapper)
        {
            return ValidMappers.Contains((int)mapper);
        }

        private static void CheckMapper(Mapper mapper)
        {
            if (!IsValidMapper(mapper))
                throw new ArgumentOutOfRangeException("mapper");
        }

        private static void CheckCoordinates(int x, int y)
        {
            if (!GameWorld.ContainsCoordinate(x, y)) throw new ArgumentOutOfRangeException("coordinates");
        }

        private static void CheckGoods(Enums.Goods goods)
        {
            if (goods <= Enums.Goods.STORED_NULL || goods >= Enums.Goods.Count)
                throw new ArgumentOutOfRangeException("goods");
        }

        private void CheckOtherSeat(int seat, string paramName)
        {
            GameWorld.CheckSeat(seat);
            if (seat == LocalSeat)
                throw new ArgumentException("Seat must differ from the local seat.", paramName);
        }

        public void Build(BuildOption building, int x, int y)
        {
            RequestBuild(building, x, y);
        }

        internal int RequestBuild(BuildOption building, int x, int y)
        {
            if (building == null) throw new ArgumentNullException("building");
            return PlaceMapTool(building.Mapper, x, y);
        }

        public void BeginMapTool(Mapper mapper)
        {
            CheckMapper(mapper);
            DispatchStartMapAction(mapper);
        }

        public int StepMapTool(Mapper mapper, int x, int y, int mouseState, bool constructingOnly = false)
        {
            CheckMapper(mapper);
            CheckCoordinates(x, y);
            if (mouseState < 0 || mouseState > MaxMapMouseState)
                throw new ArgumentOutOfRangeException("mouseState");
            return DispatchMapAction(mapper, x, y, constructingOnly, mouseState);
        }

        public int PlaceMapTool(Mapper mapper, int x, int y)
        {
            CheckMapper(mapper);
            CheckCoordinates(x, y);
            DispatchStartMapAction(mapper);
            return DispatchMapAction(mapper, x, y, false, 1);
        }

        public int DeleteBuilding(Building building)
        {
            if (building == null)
                throw new ArgumentException("Expected a non-keep building owned by the local seat.", "building");
            return DeleteBuilding(building, building.X, building.Y);
        }

        public int DeleteBuilding(Building building, int x, int y)
        {
            if (building == null || building.Owner != LocalSeat || !IsValidBuildingSlot(building.Id) || IsKeepStructure(building.Type))
                throw new ArgumentException("Expected a non-keep building owned by the local seat.", "building");
            CheckCoordinates(x, y);
            if (Math.Abs(x - building.X) > 5 || Math.Abs(y - building.Y) > 5)
                throw new ArgumentOutOfRangeException("coordinates");
            return PlaceMapTool(Mapper.MAPPER_DELETE, x, y);
        }

        // Recruitable troop families accepted by GameActionCommand.MakeTroop:
        //   22..31: Barracks (archer..knight), Engineer's Guild (ladderman, engineer), Tunneler's Guild (miner/tunneler).
        //   70..76: Mercenary Post (Arab bow..fire thrower).
        //   78..85: Bedouin Stockade (camel lancer..demolisher).
        // ID 77 (CHIMP_TYPE_ARAB_BALLISTA / fire ballista) is excluded because the engine builds it as an
        // engineer siege piece via GameActionCommand.EngBuild_ArabBallista + MAPPER_ARAB_BALLISTA, not MakeTroop.
        public static bool IsRecruitable(Enums.eChimps troop)
        {
            return troop >= Enums.eChimps.CHIMP_TYPE_ARCHER && troop <= Enums.eChimps.CHIMP_TYPE_MINER1 ||
                troop >= Enums.eChimps.CHIMP_TYPE_ARAB_BOW && troop <= Enums.eChimps.CHIMP_TYPE_ARAB_GRENADIER ||
                troop >= Enums.eChimps.CHIMP_TYPE_BEDOUIN_CAMEL_LANCER && troop <= Enums.eChimps.CHIMP_TYPE_BEDOUIN_DEMOLISHER;
        }

        public void Recruit(Enums.eChimps troop, int count)
        {
            if (count != 1 && count != 5 && count != 1000) throw new ArgumentOutOfRangeException("count");
            if (!IsRecruitable(troop))
                throw new ArgumentOutOfRangeException("troop");
            DispatchGameAction(Enums.GameActionCommand.MakeTroop, count, (int)troop, 0);
        }

        public void Buy(Enums.Goods goods) { Trade(Enums.GameActionCommand.BuyGoods, goods); }
        public void Sell(Enums.Goods goods) { Trade(Enums.GameActionCommand.SellGoods, goods); }

        private void DispatchAllyGoods(Enums.GameActionCommand command, int allySeat, Enums.Goods goods, int amount)
        {
            CheckOtherSeat(allySeat, "allySeat");
            CheckGoods(goods);
            if (amount <= 0) throw new ArgumentOutOfRangeException("amount");
            DispatchGameAction(command, allySeat, (int)goods, amount);
        }

        public void SendAllyGoods(int allySeat, Enums.Goods goods, int amount)
        {
            DispatchAllyGoods(Enums.GameActionCommand.Ally_SendGoods, allySeat, goods, amount);
        }

        public void RequestAllyGoods(int allySeat, Enums.Goods goods, int amount)
        {
            DispatchAllyGoods(Enums.GameActionCommand.Ally_RequestGoods, allySeat, goods, amount);
        }

        public void RequestAllyDefense(int allySeat)
        {
            CheckOtherSeat(allySeat, "allySeat");
            DispatchGameAction(Enums.GameActionCommand.Ally_Orders, AllyOrderDefendKeep, allySeat, 0);
        }

        public void RequestAllyAttack(int allySeat, int targetSeat, int targetOrderSlot)
        {
            CheckOtherSeat(allySeat, "allySeat");
            CheckOtherSeat(targetSeat, "targetSeat");
            if (targetSeat == allySeat)
                throw new ArgumentException("Target seat must differ from ally seat.", "targetSeat");
            if (targetOrderSlot < 1 || targetOrderSlot > MaxAllyAttackSlot)
                throw new ArgumentOutOfRangeException("targetOrderSlot");
            DispatchGameAction(Enums.GameActionCommand.Ally_Orders, targetOrderSlot, allySeat, targetSeat);
        }

        public void SetGateOpen(Building gate,bool open)
        {
            if(gate==null || gate.Owner!=LocalSeat || !TeamEnclosure.Gate(gate.Type) || !IsValidBuildingSlot(gate.Id))
                throw new ArgumentException("Expected a gatehouse owned by the local seat.","gate");
            var state=open?Enums.GameActionValues.OPEN_GATE:Enums.GameActionValues.CLOSE_GATE;
            DispatchGameAction(Enums.GameActionCommand.GateHouseState,gate.Id,(int)state,0);
        }

        // Verified DE 2.8.2 (b1cba4cf): GameAction(DrawbridgeState=1008, id, RAISE_DRAWBRIDGE=10 | LOWER_DRAWBRIDGE=11, 0).
        public void SetDrawbridgeRaised(int id, bool raised)
        {
            if (!IsValidBuildingSlot(id)) throw new ArgumentOutOfRangeException("id");
            var state = raised ? Enums.GameActionValues.RAISE_DRAWBRIDGE : Enums.GameActionValues.LOWER_DRAWBRIDGE;
            DispatchGameAction(Enums.GameActionCommand.DrawbridgeState, id, (int)state, 0);
        }

        public void SetDrawbridgeRaised(Building drawbridge, bool raised)
        {
            if (drawbridge == null || drawbridge.Owner != LocalSeat ||
                drawbridge.Type != (int)Structure.STRUCT_DRAWBRIDGE || !IsValidBuildingSlot(drawbridge.Id))
                throw new ArgumentException("Expected a drawbridge owned by the local seat.", "drawbridge");
            SetDrawbridgeRaised(drawbridge.Id, raised);
        }

        private void Trade(Enums.GameActionCommand action, Enums.Goods goods)
        {
            CheckGoods(goods);
            DispatchGameAction(action, 0, (int)goods, 0);
            if (TradeSubmitted != null) TradeSubmitted(goods, action == Enums.GameActionCommand.BuyGoods);
        }

        private void CheckKeep(Building keep)
        {
            if (keep == null || keep.Owner != LocalSeat || !IsKeepStructure(keep.Type) ||
                !IsValidBuildingSlot(keep.Id)) throw new ArgumentException("Expected a keep owned by the local seat.", "keep");
        }

        public void OpenBuilding(Structure structureType, Enums.InBuildingModes mode)
        {
            if (structureType <= Structure.STRUCT_NULL || !Enum.IsDefined(typeof(Structure), structureType))
                throw new ArgumentOutOfRangeException("structureType");
            if (mode <= Enums.InBuildingModes.INSIDE_NULL || !Enum.IsDefined(typeof(Enums.InBuildingModes), mode))
                throw new ArgumentOutOfRangeException("mode");
            DispatchGameAction(Enums.GameActionCommand.SelectBuildingType, (int)structureType, 0, 0);
            DispatchAppMode(Enums.AppModes.APP_MODE_IN_BUILDING, (int)mode);
        }

        public void CloseBuilding()
        {
            DispatchAppMode(Enums.AppModes.APP_MODE_MAIN_GAME, 0);
        }

        public void OpenKeep(Building keep)
        {
            CheckKeep(keep);
            OpenBuilding((Structure)keep.Type, Enums.InBuildingModes.INSIDE_KEEP);
        }

        public void CloseKeep()
        {
            CloseBuilding();
        }

        public void SetTax(Building keep, int rate)
        {
            CheckKeep(keep);
            if (rate < 0 || rate > MaxTaxRate) throw new ArgumentOutOfRangeException("rate");
            DispatchGameAction(Enums.GameActionCommand.SetTaxRate, keep.Id, rate, 0);
        }

        public void SetRationing(Building granary, int level)
        {
            if (granary == null || granary.Owner != LocalSeat ||
                granary.Type != (int)Structure.STRUCT_GRANARY || !IsValidBuildingSlot(granary.Id))
                throw new ArgumentException("Expected a granary owned by the local seat.", "granary");
            if (level < 0 || level > MaxRationLevel) throw new ArgumentOutOfRangeException("level");
            DispatchGameAction(Enums.GameActionCommand.SetRationing, granary.Id, level, 0);
        }

        public void SetNextWeaponMade(int structureId, Enums.Goods weapon)
        {
            if (!IsValidBuildingSlot(structureId)) throw new ArgumentOutOfRangeException("structureId");
            if (!IsCraftedWeapon(weapon)) throw new ArgumentOutOfRangeException("weapon");
            DispatchGameAction(Enums.GameActionCommand.SetNextWeaponMade, structureId, (int)weapon, 0);
        }

        public void CloseTroopsPanel()
        {
            DispatchGameAction(Enums.GameActionCommand.CloseTroopsPanel, 0, 0, 0);
        }

        public void SetTroopStance(Mapper stance)
        {
            if (!IsStance(stance)) throw new ArgumentOutOfRangeException("stance");
            DispatchGameAction(Enums.GameActionCommand.Troops_ChangeStance, -1, (int)stance, 0);
        }

        public void RechargeSiegeAmmo()
        {
            DispatchGameAction(Enums.GameActionCommand.AmmoRecharge, 0, 0, 0);
        }

        public void OrderAttackHere()
        {
            DispatchGameAction(Enums.GameActionCommand.Troops_AttackHere, 0, 0, 0);
        }

        public int RequestSiegeBuild(Enums.GameActionCommand buildCommand)
        {
            if (!IsSiegeBuildCommand(buildCommand)) throw new ArgumentOutOfRangeException("buildCommand");
            return DispatchGameAction(buildCommand, 0, 0, 0);
        }
    }
}
