using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using E = EngineInterface;

public sealed class Building
{
    public int Id, Owner, Type, X, Y, Health;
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
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string module);
    private readonly byte* buildings;
    private readonly byte* units;
    public Battlefield()
    {
        // Read-only observations from the 2.8.2 simulation loaded by this process.
        // The launcher verifies the native image hash before this layout is used.
        byte* image = (byte*)GetModuleHandle("CrusaderDE.dll").ToPointer();
        if (image == null) throw new InvalidOperationException("Simulation is not loaded.");
        buildings = image + 0x64ccbb0 + 0x5c;
        units = image + 0x67e8400 + 0x65c;
    }
    public List<Building> Buildings()
    {
        var result = new List<Building>();
        for (int slot = 1; slot < 4000; slot++)
        {
            byte* b = buildings + slot * 812;
            if (*(short*)(b + 0xd0) != 2) continue;
            result.Add(new Building { Id = slot, Type = *(ushort*)(b + 0xd2), Owner = *(ushort*)(b + 0xd6),
                X = *(ushort*)(b + 0xee), Y = *(ushort*)(b + 0xf0), Health = *(short*)(b + 0x10c) });
        }
        return result;
    }
    public List<Soldier> Army(bool includeLords=false)
    {
        var result = new List<Soldier>();
        for (int id = 1; id < 10000; id++)
        {
            byte* u = units + id * 0x490;
            if (*(short*)(u + 0x88) != 2 || *(ushort*)(u + 0x29c) == 1) continue;
            int type = *(ushort*)(u + 0x8a);
            if (!((includeLords && type==55) || (type >= 22 && type <= 32) || type == 37 || (type >= 39 && type <= 40) ||
                  (type >= 58 && type <= 61) || (type >= 70 && type <= 85))) continue;
            result.Add(new Soldier { Id=id, Serial=*(uint*)(u+0x94), Owner=u[0x92], Type=type,
                X=*(ushort*)(u + 0xc0), Y=*(ushort*)(u + 0xc2),Elevation=*(short*)(u+0xb6),
                Health=*(uint*)(u+0x3c4),MaxHealth=*(uint*)(u+0x3c8) });
        }
        return result;
    }
}
