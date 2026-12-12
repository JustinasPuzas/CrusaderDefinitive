using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Crusader.Game;
using Crusader.Online;
using E=EngineInterface;

// Wire version, game data, roster and rules are identical on all three replicas.
internal static class TeamMatch
{
    internal const int Port=37282;
    internal const string MapTitle="Border Patrol";
    internal const int Speed=40;
    internal const int Protocol=0x43415032;
    internal static readonly string[] Names={"","Host","The Captain","Ally"};

    internal static string MapPath(string data)
    {
        return Path.Combine(data,"StreamingAssets","Maps",MapTitle+".map");
    }
    internal static byte[] MapHash(string data)
    {
        using(var file=File.OpenRead(MapPath(data)))
        using(var sha=SHA256.Create()) return sha.ComputeHash(file);
    }
    internal static void Prepare(int seat)
    {
        var setup=E.initMultiplayerGame(false,new byte[0]);
        setup.starting_gamespeed=Speed;
        setup.starting_goods_level=1;
        setup.fairness=3;
        setup.advanced_skirmish_options=1;
        setup.advopt_pre_build=0;
        setup.advopt_enemy_hps=1;
        setup.autosave=0;
        for(int i=0;i<8;i++) setup.start_keep_location_order[i]=i<3 ? i : -10;
        E.setMultiplayerStartingData(setup);
        E.DLL_GameAction((int)Enums.GameActionCommand.MPConfig,Speed,0,0);
        E.InitAIVLoading();
        for(int i=1;i<=3;i++) E.RegisterMPPlayer(i,Names[i],i==2?0:1,i==seat,-1);
        E.DLL_SetMPRandSeed(1234);
    }
    internal static void Start(int seed)
    {
        E.SetMPRandSeed(seed);
        E.DLL_StartMultiplayerGameSynced();
    }
    internal static unsafe E.LoadMapReturnData LoadNative(string data)
    {
        var loaded=GameWorld.LoadSkirmishMap(MapPath(data));
        E.SetUTF8MapName(MapTitle);
        return loaded;
    }
    internal static void CheckMap(E.LoadMapReturnData map,int seat)
    {
        if(map.mapSize<=0 || map.playerID!=seat || map.computer_register0!=0 ||
           map.computer_register1!=0 || map.computer_register2!=0)
            throw new InvalidDataException("Incorrect player assignment on Border Patrol (seat "+seat+", engine "+map.playerID+").");
    }
}

// Each channel receives the whole native output buffer including destination IDs.
// Compact the valid prefix only. All input is validated before native dispatch.
internal static class TeamFrames
{
    internal const byte Audit=4;
    internal sealed class Report
    {
        internal int Clock;
        internal uint Hash;
        internal byte[] Orders;
    }
    internal static Report Make(int clock,byte flags,byte[] native,Battlefield board)
    {
        return new Report {Clock=clock,Hash=(flags&Audit)!=0?DuelState.Fingerprint(board,clock):0,Orders=OrderBatch.Pack(native)};
    }
    private static void Write(DuelWire wire,Report report,byte flags)
    {
        wire.Output.Write(report.Clock);
        if((flags&Audit)!=0) wire.Output.Write(report.Hash);
        wire.WriteBlock(report.Orders);
        wire.Output.Flush();
    }
    private static Report Read(DuelWire wire,byte flags)
    {
        var r=new Report {Clock=wire.Input.ReadInt32(),Hash=(flags&Audit)!=0?wire.Input.ReadUInt32():0,Orders=wire.ReadBlock()};
        OrderBatch.Validate(r.Orders);
        return r;
    }
    private static void Release(DuelWire wire,Report host,Report other)
    {
        wire.WriteBlock(host.Orders);
        wire.WriteBlock(other.Orders);
        wire.Output.Flush();
    }
    internal static void Host(DuelWire captain,DuelWire guest,Report host,byte flags)
    {
        captain.Output.Write(flags);
        captain.Output.Flush();
        guest.Output.Write(flags);
        guest.Output.Flush();
        var bot=Read(captain,flags);
        var ally=Read(guest,flags);
        if((flags&Audit)!=0 && (host.Clock!=bot.Clock || host.Clock!=ally.Clock || host.Hash!=bot.Hash || host.Hash!=ally.Hash))
            throw new InvalidDataException("The three battlefields diverged at "+host.Clock+"/"+bot.Clock+"/"+ally.Clock+".");
        Release(captain,host,ally);
        Release(guest,host,bot);
        OrderBatch.Apply(bot.Orders,2,1);
        OrderBatch.Apply(ally.Orders,3,1);
    }
    internal static void Client(int seat,DuelWire wire,Report local,byte flags)
    {
        Write(wire,local,flags);
        byte[] host=wire.ReadBlock(),other=wire.ReadBlock();
        OrderBatch.Validate(host); OrderBatch.Validate(other);
        OrderBatch.Apply(host,1,seat);
        OrderBatch.Apply(other,5-seat,seat);
    }
}
