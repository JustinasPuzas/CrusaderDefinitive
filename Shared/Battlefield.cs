using System;
using System.Collections.Generic;
using Crusader.Game;

public sealed class Building
{
    public int Id, Owner, Type, X, Y, Health, MaxHealth;
    public uint Serial;
}

public sealed class Soldier
{
    public int Id, Owner, Type, X, Y;
    public uint Serial;
    public uint Health, MaxHealth;
    public int Elevation;
    public int Distance(int x, int y) { return Math.Max(Math.Abs(X-x), Math.Abs(Y-y)); }
}

public sealed unsafe class Battlefield
{
    internal const int MaxBuildingSlots = 4000;
    private const int BuildingStride = 812;
    private const int MaxSeats = 8;
    private const int NativeMapWidth = 800;
    private readonly byte* buildings;
    private readonly byte* units;
    public Battlefield()
    {
        byte* image = (byte*)GameBuild.RequireSupportedModule().ToPointer();
        buildings = image + 0x64ccbb0 + 0x5c;
        units = image + 0x67e8400 + 0x65c;
    }
    internal Battlefield(byte* buildings, byte* units)
    {
        this.buildings = buildings;
        this.units = units;
    }
    private static bool IsValidBuildingSlot(int slot)
    {
        return slot >= 1 && slot < MaxBuildingSlots;
    }
    public List<Building> Buildings()
    {
        var result = new List<Building>();
        for (int slot = 1; slot < MaxBuildingSlots; slot++)
        {
            byte* b = buildings + slot * BuildingStride;
            if (*(short*)(b + 0xd0) != 2) continue;
            result.Add(new Building { Id = slot, Type = *(ushort*)(b + 0xd2), Owner = *(ushort*)(b + 0xd6),
                X = *(ushort*)(b + 0xee), Y = *(ushort*)(b + 0xf0), Health = *(short*)(b + 0x10c),
                MaxHealth=*(ushort*)(b+0x10e),Serial=*(uint*)(b+0xd8) });
        }
        return result;
    }
    private void ReadWorkplaceSlot(int slot,out int sleep,out int assigned,out int required)
    {
        if(!IsValidBuildingSlot(slot)) {
            sleep=assigned=required=-1;
            return;
        }
        byte* b=buildings+slot*BuildingStride;
        required=*(short*)(b+0x198);
        assigned=*(short*)(b+0x19a);
        if(required<0 || assigned<0 || assigned>required) {
            sleep=assigned=required=-1;
            return;
        }
        int flag=b[0x296];
        sleep=required>0 && (flag==0 || flag==1) ? flag : -1;
    }
    // A sleeping industry can release workers. Keep unknown rows distinct from
    // an awake workplace with genuine vacancies.
    public void ReadWorkplace(Building site,out int sleep,out int assigned,out int required)
    {
        if(site==null) {
            sleep=assigned=required=-1;
            return;
        }
        int slot=site.Id;
        ReadWorkplaceSlot(slot,out sleep,out assigned,out required);
    }

    public Dictionary<int,int[]> WorkplaceStaff(IList<Building> sites,Dictionary<uint,int> employer)
    {
        var result=new Dictionary<int,int[]>();
        if(sites==null)return result;
        foreach(var site in sites) {
            if(site==null)continue;
            int slot=site.Id;
            int owner=site.Owner;
            if(!IsValidBuildingSlot(slot)) {
                result[slot]=new[]{-1,-1,-1};
                continue;
            }
            int sleep,assigned,required;
            ReadWorkplaceSlot(slot,out sleep,out assigned,out required);
            result[slot]=new[]{sleep,assigned,required};
            if(employer==null || required<=0)continue;
            byte* b=buildings+slot*BuildingStride;
            for(int i=0;i<Math.Min(required,4);i++) {
                int id=*(ushort*)(b+0x19e+2*i);
                if(id<=0 || id>=10000)continue;
                byte* u=units+id*0x490;
                uint serial=*(uint*)(b+0x1a8+4*i);
                if(serial!=0 && *(uint*)(u+0x94)==serial && *(short*)(u+0x88)==2 && u[0x92]==owner)employer[serial]=slot;
            }
        }
        return result;
    }

    public List<long[]> WorkerRecords(Dictionary<uint,int> employers)
    {
        var workers=new List<long[]>();
        for(int id=1;id<10000;id++) {
            byte* u=units+id*0x490;
            int owner=u[0x92];
            if(owner<1 || owner>8 || *(short*)(u+0x88)!=2 || *(ushort*)(u+0x29c)==1)continue;
            int type=*(ushort*)(u+0x8a);
            uint serial=*(uint*)(u+0x94);
            int workplace;
            bool employed=employers.TryGetValue(serial,out workplace);
            if(type==51 || type==52)continue; // Dogs and livestock use companion slots in some workplaces.
            if(!employed && !(type==1 || type>=3 && type<=21 && type!=5 || type==33 || type==34 || type==36 || type==53))continue;
            workers.Add(new long[]{owner,type,*(ushort*)(u+0xc0),*(ushort*)(u+0xc2),serial,workplace,0,*(ushort*)(u+0x2bc),*(ushort*)(u+0x384),*(ushort*)(u+0x334),*(uint*)(u+0x364)});
        }
        return workers;
    }

    public static bool IsBlessableCivilian(int chimpType)
    {
        return chimpType == 1 ||
            (chimpType >= 3 && chimpType <= 21 && chimpType != 5 && chimpType != 9) ||
            chimpType == 33 || chimpType == 34 || chimpType == 35 || chimpType == 36 || chimpType == 53;
    }

    public List<int> CivilianPositions(int owner)
    {
        var positions = new List<int>();
        if (units == null || owner < 1 || owner > MaxSeats) return positions;
        for (int id = 1; id < 10000; id++)
        {
            byte* u = units + id * 0x490;
            if (u[0x92] != owner || *(short*)(u + 0x88) != 2 || *(ushort*)(u + 0x29c) == 1) continue;
            int type = *(ushort*)(u + 0x8a);
            if (!IsBlessableCivilian(type)) continue;
            int x = *(ushort*)(u + 0xc0), y = *(ushort*)(u + 0xc2);
            if (x >= 0 && x < NativeMapWidth && y >= 0 && y < NativeMapWidth)
                positions.Add(x * NativeMapWidth + y);
        }
        return positions;
    }

    // The army census omits farmers, carriers and other civilians. Check live
    // unit positions before issuing a player order that can close on a worker.
    internal int CountLivingDeerNear(int x, int y, int radius)
    {
        return CountLivingDeerNear(x, y, radius, null);
    }

    internal int CountLivingDeerNear(int x, int y, int radius, Func<int, int, bool> safePoint)
    {
        int count = 0;
        for (int id = 1; id < 10000; id++) {
            byte* unit = units + id * 0x490;
            if (*(short*)(unit + 0x88) != 2 || *(ushort*)(unit + 0x29c) == 1 ||
                *(ushort*)(unit + 0x8a) != (int)Enums.eChimps.CHIMP_TYPE_DEER) continue;
            int deerX = *(ushort*)(unit + 0xc0), deerY = *(ushort*)(unit + 0xc2);
            if (Math.Max(Math.Abs(deerX - x), Math.Abs(deerY - y)) > radius) continue;
            if (safePoint != null && !safePoint(deerX, deerY)) continue;
            count++;
        }
        return count;
    }

    public bool GateOccupied(Building gate)
    {
        for(int id=1;id<10000;id++) {
            byte* unit=units+id*0x490;
            if(*(short*)(unit+0x88)!=2 || *(ushort*)(unit+0x29c)==1)continue;
            int x=*(ushort*)(unit+0xc0),y=*(ushort*)(unit+0xc2);
            if(x<gate.X-1 || x>gate.X+7 || y<gate.Y-1 || y>gate.Y+7)continue;
            EngineInterface.LogicDebugInfo ground;
            if(GameWorld.TryReadTile(x,y,out ground) && ground.structure_layer==gate.Id)return true;
        }
        return false;
    }
    public List<Soldier> Army(bool includeLords=false)
    {
        var result = new List<Soldier>();
        for (int id = 1; id < 10000; id++)
        {
            byte* u = units + id * 0x490;
            if (*(short*)(u + 0x88) != 2 || *(ushort*)(u + 0x29c) == 1) continue;
            int type = *(ushort*)(u + 0x8a);
            if (!((includeLords && type==55) || (type >= 22 && type <= 32) || type == 37 || (type >= 39 && type <= 41) ||
                  (type >= 58 && type <= 61) || (type >= 70 && type <= 85))) continue;
            result.Add(new Soldier { Id=id, Serial=*(uint*)(u+0x94), Owner=u[0x92], Type=type,
                X=*(ushort*)(u + 0xc0), Y=*(ushort*)(u + 0xc2),Elevation=*(short*)(u+0xb6),
                Health=*(uint*)(u+0x3c4),MaxHealth=*(uint*)(u+0x3c8) });
        }
        return result;
    }
}
