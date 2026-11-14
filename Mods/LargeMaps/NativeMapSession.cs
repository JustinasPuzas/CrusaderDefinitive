using E = EngineInterface;

// The editor and skirmish harnesses run the installed engine in a private process.
internal unsafe class NativeMapSession
{
    private readonly short[] tiles = new short[14700000];
    private readonly byte[] radar = new byte[4 * 802 * 802];
    private readonly byte[] state = new byte[3000000];
    private readonly byte[] chores = new byte[1000000];
    private readonly int[] selected = new int[20000];

    protected void Tick()
    {
        fixed (short* t = tiles) fixed (byte* r = radar, s = state, c = chores) fixed (int* units = selected)
            E.DLL_RunTick(t,r,false,400,400,false,false,false,s,false,false,false,false,false,false,false,false,
                0,0,32,32,128,128,1,1,false,false,400,400,c,units,false,-1,-1,0,32,0,32);
    }
}
