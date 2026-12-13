using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using E=EngineInterface;

// Replay the public setup calls in lobby order so allied lords, castle variants
// and custom AI settings reach both native simulations before they load the map.
internal sealed class SkirmishRoster
{
    internal int Human, Captain;
    internal readonly string LeaderName;
    internal readonly bool AdaptiveMarshal;
    private readonly SortedDictionary<int,string> controllers = new SortedDictionary<int,string>();
#if LIVE_CONTROLLERS
    internal readonly Dictionary<int,ControllerRegistry.Entry> Live = new Dictionary<int,ControllerRegistry.Entry>();
#endif
    internal bool UsesBatch
    {
        get {
#if LIVE_CONTROLLERS
            if(Live.Count!=0) return true;
#endif
            return controllers.Count>1;
        }
    }
    internal bool HasMarshal { get { return controllers.ContainsValue("The March Marshal"); } }
    internal IEnumerable<int> Controllers { get { return controllers.Keys; } }
    internal bool Controls(int seat) { return controllers.ContainsKey(seat); }
    internal string NameOf(int seat) { return controllers[seat]; }
    internal void AddController(int seat,string name) { controllers[seat]=name; }
    private readonly int[] teams = new int[9];
    private readonly List<Entry> entries = new List<Entry>();
    private enum Kind : byte { Human, Captain, Cpu, Castle, Lord }
    private sealed class Entry
    {
        internal Kind Type;
        internal int Seat, A, B, Team;
        internal byte[] Payload;
        internal string Name;
    }
    internal SkirmishRoster(int human,int captain,string leaderName="The Captain",bool adaptiveMarshal=false) {
        Human=human; Captain=captain; LeaderName=leaderName; AdaptiveMarshal=adaptiveMarshal; AddController(captain,leaderName);
    }
    internal void Player(int seat,int team,int type,int subtype)
    {
        var kind=Controls(seat) ? Kind.Captain : seat==Human ? Kind.Human : Kind.Cpu;
        entries.Add(new Entry {Type=kind,Seat=seat,A=type,B=subtype,Team=team});
        teams[seat]=team;
    }
    internal void Castle(int slot,int index,short[] tiles,int custom)
    {
        var bytes=new byte[tiles.Length*2];
        Buffer.BlockCopy(tiles,0,bytes,0,bytes.Length);
        entries.Add(new Entry {Type=Kind.Castle,Seat=slot+1,A=index,B=custom,Payload=bytes});
    }
    internal void HumanPlayer(int seat,string name,int team,int lordType)
    {
        entries.Add(new Entry {Type=Kind.Human,Seat=seat,Name=name,A=lordType,Team=team});
        teams[seat]=team;
    }
    internal void Lord(int seat,E.AILordConfigTransferData data)
    {
        entries.Add(new Entry {Type=Kind.Lord,Seat=seat,Payload=E.Serialize(data)});
    }
    internal int[] Opponents()
    {
        return entries.Where(e=>e.Type<=Kind.Cpu && e.Seat!=Captain &&
            (teams[Captain]==0 || teams[Captain]!=e.Team)).Select(e=>e.Seat).ToArray();
    }
    internal int TeamOf(int seat) {return teams[seat];}
    internal int[] FrontierParty() {
        int team=teams[Captain];
        return Controllers.Where(s=>s==Captain || team>0 && teams[s]==team).ToArray();
    }
    internal void CheckControllerAuthority()
    {
        var claims=entries.Where(e=>e.Type<=Kind.Cpu && e.Seat==Captain).ToArray();
        if(Captain==Human || claims.Length!=1 || claims[0].Type!=Kind.Captain || !Controls(Captain))
            throw new InvalidDataException("An autonomous controller requires one explicit AI seat distinct from human seats.");
    }

    internal string HumanSeats()
    {
        return String.Join(",",entries.Where(e=>e.Type==Kind.Human).Select(e=>e.Seat).OrderBy(s=>s));
    }

    internal int[] PlayerSeats()
    {
        return entries.Where(e=>e.Type==Kind.Human || e.Type==Kind.Captain).Select(e=>e.Seat).OrderBy(s=>s).ToArray();
    }
    internal int[] AlliedCpuSeats()
    {
        return entries.Where(e=>(e.Type==Kind.Cpu || e.Type==Kind.Captain && e.Seat!=Captain) && e.Team!=0 && e.Team==teams[Captain])
            .Select(e=>e.Seat).ToArray();
    }
    internal void Write(DuelWire wire,int localSeat,bool marshal)
    {
        wire.Output.Write(Human); wire.Output.Write(localSeat); wire.Output.Write(NameOf(localSeat)); wire.Output.Write(marshal); wire.Output.Write(entries.Count);
        foreach(var entry in entries) {
            wire.Output.Write((byte)entry.Type); wire.Output.Write(entry.Seat);
            wire.Output.Write(entry.A); wire.Output.Write(entry.B); wire.Output.Write(entry.Team);
            if(entry.Type==Kind.Human) wire.Output.Write(entry.Name??"");
            if(entry.Type==Kind.Captain) wire.Output.Write(NameOf(entry.Seat));
            if(entry.Payload!=null) wire.WriteBlock(entry.Payload);
        }
    }
    internal static SkirmishRoster ReadAndApply(DuelWire wire,string humanName)
    {
        int human=wire.Input.ReadInt32(), captain=wire.Input.ReadInt32();
        string leader=wire.Input.ReadString();
        bool marshal=wire.Input.ReadBoolean();
        int count=wire.Input.ReadInt32();
        if(human<1 || human>8 || captain<1 || captain>8 || human==captain || count<2 || count>512)
            throw new InvalidDataException("Invalid skirmish roster.");
        var roster=new SkirmishRoster(human,captain,leader,marshal);
        for(int i=0;i<count;i++) {
            var kind=(Kind)wire.Input.ReadByte();
            int seat=wire.Input.ReadInt32(), a=wire.Input.ReadInt32(), b=wire.Input.ReadInt32(), team=wire.Input.ReadInt32();
            if(seat<1 || seat>8) throw new InvalidDataException("Invalid skirmish seat.");
            if(kind<=Kind.Cpu && (seat==captain && kind!=Kind.Captain || seat==human && kind!=Kind.Human))
                throw new InvalidDataException("The peer seat or its human host has a conflicting role.");
            switch(kind) {
            case Kind.Human: case Kind.Captain: case Kind.Cpu:
                if(kind==Kind.Human) {
                    string name=wire.Input.ReadString();
                    if(name.Length==0) { name=humanName; a=-1; }
                    roster.HumanPlayer(seat,name,team,a);
                    E.RegisterMPPlayer(seat,name,team,false,a);
                } else {
                    if(kind==Kind.Captain) roster.AddController(seat,wire.Input.ReadString());
                    roster.Player(seat,team,a,b);
                    if(kind==Kind.Cpu) E.RegisterSkirmishUser(seat,a,b,team);
                    else E.RegisterMPPlayer(seat,roster.NameOf(seat),team,seat==captain,-1);
                }
                break;
            case Kind.Castle:
                var bytes=wire.ReadBlock();
                if(bytes.Length%2!=0) throw new InvalidDataException("Invalid castle data.");
                var tiles=new short[bytes.Length/2]; Buffer.BlockCopy(bytes,0,tiles,0,bytes.Length);
                E.ImportAIV(seat-1,a,tiles,b);
                break;
            case Kind.Lord:
                var config=wire.ReadBlock();
                if(config.Length!=Marshal.SizeOf(typeof(E.AILordConfigTransferData))) throw new InvalidDataException("Invalid lord configuration.");
                var data=E.Deserialize<E.AILordConfigTransferData>(config);
                E.setCustomLordConfig(ref data,seat);
                break;
            default: throw new InvalidDataException("Unknown skirmish setup command.");
            }
        }
        return roster;
    }
}
