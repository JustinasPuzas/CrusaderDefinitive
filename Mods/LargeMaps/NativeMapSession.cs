using E = EngineInterface;

// The editor and skirmish harnesses run the installed engine in a private process.
internal unsafe class NativeMapSession
{
    private readonly short[] tiles = new short[14700000];
    private readonly byte[] radar = new byte[4 * 802 * 802];
    private readonly byte[] state = new byte[3000000];
    private readonly byte[] chores = new byte[1000000];
    private readonly int[] selected = new int[20000];
#if WIDE_PLAY
    internal WideCoop Link;
#endif

#if WIDE_RUNTIME
    protected WideWallSprites wallSprites;
#endif
    protected void Tick()
    {
        TickAt(400,400);
    }

    protected void TickAt(int mouseX,int mouseY,int cameraX=400,int cameraY=400)
    {
        fixed (short* t = tiles) fixed (byte* r = radar, s = state, c = chores) fixed (int* units = selected)
            E.DLL_RunTick(t,r,false,mouseX,mouseY,false,false,false,s,false,false,false,false,false,false,false,false,
                0,0,32,32,128,128,1,1,false,false,cameraX,cameraY,c,units,false,-1,-1,0,32,0,32);
#if WIDE_PLAY
        if(Link!=null) {
            fixed(byte* data=state) Link.Exchange(chores,((E.PlayStateReturnData*)data)->game_time);
        }
#endif
#if WIDE_RUNTIME
        if(wallSprites!=null) wallSprites.Advance();
#endif
    }

    protected bool HasSelection(int id)
    {
        fixed(byte* data=state)
        {
            int count=((E.PlayStateReturnData*)data)->numSelectedChimps;
            for(int i=0;i<count && i<selected.Length/2;i++)
                if(selected[i*2]==id) return true;
            return false;
        }
    }

    internal Crusader.Game.PlayerEconomy Economy()
    {
        fixed(byte* data=state)
            return new Crusader.Game.PlayerEconomy((E.PlayStateReturnData*)data);
    }
}
