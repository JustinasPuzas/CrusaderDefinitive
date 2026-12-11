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
            new BuildOption("armourer", Mapper.MAPPER_ARMOURER, Structure.STRUCT_ARMOURERS_WORKSHOP),
            new BuildOption("fletcher", Mapper.MAPPER_FLETCHER, Structure.STRUCT_FLETCHERS_WORKSHOP),
            new BuildOption("bakery", Mapper.MAPPER_BAKER, Structure.STRUCT_BAKERS_WORKSHOP),
            new BuildOption("wheat", Mapper.MAPPER_WHEATFARM, Structure.STRUCT_WHEATFARM),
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

    // Create one for the seat the engine registered as local on this replica.
    // The caller checks lobby and HUD restrictions before submitting a request.
    public sealed class PlayerOrders
    {
        public readonly int LocalSeat;
        // Optional passive observer. Native commands are submitted exactly once.
        internal Action<Enums.Goods,bool> TradeSubmitted;

        public PlayerOrders(int localSeat)
        {
            GameWorld.CheckSeat(localSeat);
            GameBuild.EnsureSupported();
            LocalSeat = localSeat;
        }

        public void Build(BuildOption building, int x, int y)
        {
            RequestBuild(building, x, y);
        }

        internal int RequestBuild(BuildOption building, int x, int y)
        {
            if (building == null) throw new ArgumentNullException("building");
            if (!GameWorld.ContainsCoordinate(x, y)) throw new ArgumentOutOfRangeException("coordinates");
            E.DLL_StartMapAction((int)building.Mapper);
            return E.DLL_MapAction((int)building.Mapper, x, y, 0, LocalSeat, true, false, 1);
        }

        // Recruitable troop families accepted by GameActionCommand.MakeTroop:
        //   22..31: Barracks (archer..knight), Engineer's Guild (ladderman, engineer), Tunneler's Guild (miner/tunneler).
        //   70..76: Mercenary Post (Arab bow..fire thrower).
        //   78..85: Bedouin Stockade (camel lancer..demolisher).
        // ID 77 (CHIMP_TYPE_ARAB_BALLISTA / fire ballista) is excluded because the engine builds it as an
        // engineer siege piece via GameActionCommand.EngBuild_ArabBallista + MAPPER_ARAB_BALLISTA, not MakeTroop.
        public static bool IsRecruitable(Enums.eChimps troop)
        {
            int id = (int)troop;
            return (id >= 22 && id <= 31) || (id >= 70 && id <= 76) || (id >= 78 && id <= 85);
        }

        public void Recruit(Enums.eChimps troop, int count)
        {
            if (count != 1 && count != 5 && count != 1000) throw new ArgumentOutOfRangeException("count");
            if (!IsRecruitable(troop))
                throw new ArgumentOutOfRangeException("troop");
            E.DLL_GameAction((int)Enums.GameActionCommand.MakeTroop, count, (int)troop, 0);
        }

        public void Buy(Enums.Goods goods) { Trade(Enums.GameActionCommand.BuyGoods, goods); }
        public void Sell(Enums.Goods goods) { Trade(Enums.GameActionCommand.SellGoods, goods); }

        public void SetGateOpen(Building gate,bool open)
        {
            if(gate==null || gate.Owner!=LocalSeat || !TeamEnclosure.Gate(gate.Type) || gate.Id<1 || gate.Id>=4000)
                throw new ArgumentException("Expected a gatehouse owned by the local seat.","gate");
            var state=open?Enums.GameActionValues.OPEN_GATE:Enums.GameActionValues.CLOSE_GATE;
            E.DLL_GameAction((int)Enums.GameActionCommand.GateHouseState,gate.Id,(int)state,0);
        }

        private void Trade(Enums.GameActionCommand action, Enums.Goods goods)
        {
            if ((int)goods <= 0 || (int)goods >= (int)Enums.Goods.Count) throw new ArgumentOutOfRangeException("goods");
            E.DLL_GameAction((int)action, 0, (int)goods, 0);
            if (TradeSubmitted != null) TradeSubmitted(goods, action == Enums.GameActionCommand.BuyGoods);
        }

        private void CheckKeep(Building keep)
        {
            if (keep == null || keep.Owner != LocalSeat || keep.Type < 40 || keep.Type > 44 ||
                keep.Id < 1 || keep.Id >= 4000) throw new ArgumentException("Expected a keep owned by the local seat.", "keep");
        }

        public void OpenKeep(Building keep)
        {
            CheckKeep(keep);
            E.DLL_GameAction((int)Enums.GameActionCommand.SelectBuildingType, keep.Type, 0, 0);
            E.DLL_SetAppMode((int)Enums.AppModes.APP_MODE_IN_BUILDING, (int)Enums.InBuildingModes.INSIDE_KEEP);
        }

        public void CloseKeep()
        {
            E.DLL_SetAppMode((int)Enums.AppModes.APP_MODE_MAIN_GAME, 0);
        }

        public void SetTax(Building keep, int rate)
        {
            CheckKeep(keep);
            if (rate < 0 || rate > 11) throw new ArgumentOutOfRangeException("rate");
            E.DLL_GameAction((int)Enums.GameActionCommand.SetTaxRate, keep.Id, rate, 0);
        }
    }
}
