using System;

// The 1600 tactical match has a fixed north-up view. Rebuild its native curtain
// sprite layer from the same four neighbours, heights and 16-tile repeats as DE.
internal sealed unsafe class WideWallSprites
{
    internal const int Atlas = 0xA0000;
    private readonly int width;
    private readonly int* flags;
    private readonly byte* heights;
    private readonly byte* ground;
    private readonly byte* stairs;
    private readonly short* structures;
    private readonly int* sprites;
    private readonly int[] rowStart;
    private readonly byte[] ours;
    private int nextRow;

    internal WideWallSprites(WideRuntime runtime, int width)
    {
        this.width=width;
        int cells=width*(width/2+1);
        flags=(int*)runtime.Layer(0x48f71b0,4*cells);
        heights=(byte*)runtime.Layer(0x4ddd350,cells);
        ground=(byte*)runtime.Layer(0x4e2b870,cells);
        stairs=(byte*)runtime.Layer(0x5001730,cells);
        structures=(short*)runtime.Layer(0x4b6aa50,2*cells);
        sprites=(int*)runtime.Layer(0x46848b0,4*cells);
        ours=new byte[cells];
        rowStart=new int[width+1];
        for(int y=0;y<width;y++) rowStart[y+1]=rowStart[y]+2*Math.Min(y+1,width-y);
    }

    // Every live edit (including destruction and its neighbours) is reflected
    // within 16 ticks. Loads and saves synchronise the entire display layer.
    internal void Advance()
    {
        int end=Math.Min(nextRow+width/16,width);
        RefreshRows(nextRow,end);
        nextRow=end==width ? 0 : end;
    }

    internal void RefreshAll()
    {
        RefreshRows(0,width);
        nextRow=0;
    }

    private int Left(int y) { return width/2-Math.Min(y+1,width-y); }

    private bool Joins(int index, bool low, int minimumHeight)
    {
        return low ? (flags[index]&2)!=0 :
            (flags[index]&0x102)==0x100 && (heights[index]>=minimumHeight || stairs[index]!=0);
    }

    private void RefreshRows(int first,int end)
    {
        // The native diamond has an impassable border. Skip its outer two
        // tiles so all four neighbours are real packed tiles even near a tip.
        for(int y=Math.Max(first,2);y<Math.Min(end,width-2);y++) {
            int left=Left(y), offset=rowStart[y]-left;
            int north=rowStart[y-1]-Left(y-1)-offset, south=rowStart[y+1]-Left(y+1)-offset;
            for(int index=rowStart[y]+2;index<rowStart[y+1]-2;index++) {
                if(structures[index]!=0 || (flags[index]&0x100)==0 || heights[index]<=ground[index]) {
                    // Only clear a frame we installed, and only if it is still present.
                    if(ours[index]!=0 && sprites[index]==(Atlas+ours[index]-1)) sprites[index]=0;
                    ours[index]=0;
                    continue;
                }
                int x=index-offset, minimum=heights[index]-16;
                bool low=(flags[index]&2)!=0;
                int mask=low ? 2 : 0x100;
                int frame;
                if(Joins(index+1,low,minimum) && Joins(index-1,low,minimum))
                    frame=16-(x&15);
                else if(Joins(index+north,low,minimum) && Joins(index+south,low,minimum))
                    frame=(y&15)==15 ? 0 : 31-(y&15);
                else if((flags[index+1]&mask)!=0) frame=47;
                else if((flags[index+south]&mask)!=0) frame=62;
                else frame=32;
                sprites[index]=Atlas+frame;
                ours[index]=(byte)(frame+1);
            }
        }
    }
}
