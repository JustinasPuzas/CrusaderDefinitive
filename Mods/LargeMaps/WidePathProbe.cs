#if WIDE_RUNTIME
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using Crusader.Game;
using E = EngineInterface;

internal sealed unsafe class WidePathProbe : NativeMapSession
{
    private const int Cells=WideRuntime.Width*(WideRuntime.Width/2+1);
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern IntPtr VirtualAlloc(IntPtr hint,UIntPtr bytes,uint allocation,uint protection);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate long Search(IntPtr context,int x,int y,int destX,int destY,int limit,int resume);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Pack(IntPtr context,int x,int y,int destX,int destY,int mode);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Move(IntPtr manager,int unit,int x,int y,int mode);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Neighbors(IntPtr context,int y,int packedTile);
    internal static void MoveGroup(IList<Soldier> squad,int targetX,int targetY)
    {
        byte* image=(byte*)GameBuild.RequireSupportedModule();
        IntPtr manager=(IntPtr)(image+0x67e8400);
        var move=(Move)Marshal.GetDelegateForFunctionPointer((IntPtr)(image+0x196280),typeof(Move));
        var live=new Battlefield().Army();
        for(int i=0;i<squad.Count;i++)
        {
            var unit=squad[i];
            if(unit.Owner!=1 || !live.Exists(u=>u.Id==unit.Id && u.Serial==unit.Serial && u.Owner==1))
                throw new IOException("Unit selection changed.");
            int x=targetX+i, y=targetY;
            if(x<0 || y<0 || x>=WideRuntime.Width || y>=WideRuntime.Width ||
                move(manager,unit.Id,x,y,0)!=1) throw new IOException("Ground order rejected for archer "+unit.Id);
        }
    }
    internal static void RebuildNavigation()
    {
        byte* image=(byte*)GameBuild.RequireSupportedModule();
        IntPtr context=(IntPtr)(image+0x60ad660);
        var recalc=(Neighbors)Marshal.GetDelegateForFunctionPointer((IntPtr)(image+0xd86f0),typeof(Neighbors));
        const int width=WideRuntime.Width;
        int first=0;
        for(int y=0;y<width;y++)
        {
            int length=2*Math.Min(y+1,width-y);
            // The four-tile native border is impassable. The adjacency
            // builder reads the surrounding footprint, including diagonals.
            if(y>=4 && y<width-4)
                for(int j=4;j<length-4;j++) recalc(context,y,first+j);
            first+=length;
        }
    }
    internal static void VerifyOrders(List<Soldier> archers)
    {
        byte* image=(byte*)GameBuild.RequireSupportedModule();
        var move=(Move)Marshal.GetDelegateForFunctionPointer((IntPtr)(image+0x196280),typeof(Move));
        var recalc=(Neighbors)Marshal.GetDelegateForFunctionPointer((IntPtr)(image+0xd86f0),typeof(Neighbors));
        // Ask the engine to rebuild local connectivity from the loaded terrain.
        // This editor-only diagnostic does not advance a skirmish simulation.
        for(int y=775;y<=805;y++) for(int x=739;x<=830;x++)
            recalc((IntPtr)(image+0x60ad660),y,Tile(x,y));
        for(int n=0;n<archers.Count;n++)
        {
            Soldier u=archers[n];
            int tx=816+n,ty=u.Y;
            E.LogicDebugInfo orig=new E.LogicDebugInfo(),dest=new E.LogicDebugInfo();
            E.DLL_GetLayerDebug(u.X,u.Y,(byte*)&orig); E.DLL_GetLayerDebug(tx,ty,(byte*)&dest);
            Console.WriteLine("From flags={0:X}, links={1:X}, component={2} to flags={3:X}, links={4:X}, component={5}.",
                orig.logic_layer,((int*)&orig)[30],((int*)&orig)[29],dest.logic_layer,((int*)&dest)[30],((int*)&dest)[29]);
            int result=move((IntPtr)(image+0x67e8400),u.Id,tx,ty,0);
            byte* slot=image+0x67e8400+u.Id*0x490;
            int steps=*(ushort*)(slot+0x754);
            if(result!=1 || *(ushort*)(slot+0x720)!=tx || *(ushort*)(slot+0x722)!=ty || steps!=tx-u.X)
                throw new IOException("Native unit "+u.Id+" rejected route: result="+result+", steps="+steps+", origin="+u.X+","+u.Y+
                    ", request field="+*(short*)(slot+0x744)+","+*(short*)(slot+0x746)+", nav state="+*(short*)(slot+0x74e));
            byte* packed=image+0x67e8400+0xb4fe78+1000*u.Id;
            for(int j=0;j<steps;j++)
                if(((packed[j/2]>>(4*(j%2)))&15)!=2) throw new IOException("Wrong direction in unit path.");
            Console.WriteLine("Archer {0} at ({1},{2}) accepted the order to ({3},{4}); {5} native eastward steps.",u.Id,u.X,u.Y,tx,ty,steps);
        }
    }
    internal static void Run(string work)
    {
        E.LoadMapReturnData data=new E.LoadMapReturnData();
        E.DLL_PreInitMap_Editor(1600,0,false,true,(byte*)&data);
        new WidePathProbe().Tick();
        string plan=Path.Combine(work,"wide-runtime.bin");
        var runtime=WideRuntime.Open(plan);
        ReserveQueue();
        byte* image=(byte*)GameBuild.RequireSupportedModule();
        byte* context=image+0x60ad660;
        var search=(Search)Marshal.GetDelegateForFunctionPointer((IntPtr)(image+0xda590),typeof(Search));
        var pack=(Pack)Marshal.GetDelegateForFunctionPointer((IntPtr)(image+0xe1640),typeof(Pack));
        byte* links=(byte*)runtime.Layer(0x51890d0,Cells);
        // Reproducible fixture: east/west links across the seam plus a south
        // turn in the far half. Live terrain creates this same adjacency layer.
        int x=790,y=940,endX=814,endY=948;
        for(int col=x;col<=endX;col++) links[Tile(col,y)]=(byte)((col==x?0:64)|(col==endX?16:4));
        for(int row=y+1;row<=endY;row++) links[Tile(endX,row)]=(byte)(row==endY?1:17);
        if(search((IntPtr)context,x,y,endX,endY,1000,0)!=1) throw new IOException("Native route search missed an open passage.");
        byte[] packed=new byte[1000];
        fixed(byte* buf=packed)
        {
            *(byte**)(context+0x155f60)=buf; *(int*)(context+0x155f68)=0;
            pack((IntPtr)context,x,y,endX,endY,1);
            int count=*(int*)(context+0x155f68);
            if(count!=32) throw new IOException("Wrong native plan length "+count);
            for(int i=0;i<count;i++)
            {
                int direction=(buf[i/2]>>(4*(i%2)))&15;
                if(direction!=(i<24?2:4)) throw new IOException("Incorrect native route step "+i+" = "+direction);
            }
            *(byte**)(context+0x155f60)=null;
            Console.WriteLine("Native search and packed directions cross x=800 at y=940, turn south and arrive after 32 steps.");
        }
        links[Tile(800,y)]=0;
        if(search((IntPtr)context,x,y,endX,endY,1000,0)!=0) throw new IOException("Native route crossed a blocked passage.");
        Console.WriteLine("Closing the passage at x=800 prevents the same route.");
    }
    internal static void ReserveQueue()
    {
        byte* image=(byte*)GameBuild.RequireSupportedModule();
        int offset=WideRuntime.Width==1600 ? 0x30000000 : 0x60000000;
        IntPtr queue=(IntPtr)(image+offset);
        if(VirtualAlloc(queue,(UIntPtr)(7*Cells),0x3000,4)!=queue)
            throw new IOException("Cannot reserve full-size native path queue.");
    }
    private static int Tile(int x,int y)
    {
        E.LogicDebugInfo cell=new E.LogicDebugInfo();
        E.DLL_GetLayerDebug(x,y,(byte*)&cell);
        return cell.mapOfset;
    }
}
#endif
