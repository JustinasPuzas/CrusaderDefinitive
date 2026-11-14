using System;
using System.IO;

namespace MarchMarshal
{
    internal sealed class PeaceClock
    {
        internal int Remaining = -1, Maximum;
        internal bool Observed, Ended;
        private bool expected;
        internal bool Active {get {return !Ended && (expected || Remaining>0);}}

        internal PeaceClock(bool configured){expected=configured;}

        // Native render records consumed by GameMap.processTestMap and OnScreenText.
        // A 14 adds/updates the timer. A 15 removes it. Payload values use base 10,000.
        internal void Read(short[] tiles,int count)
        {
            if(count<0) {
                count=0;
                while(count<tiles.Length/21 && tiles[count*21]>=0) count++;
            }
            if(count>tiles.Length/21) throw new InvalidDataException("Invalid engine render count.");
            for(int j=0;j<count;j++) {
                int i=j*21, kind=tiles[i];
                if(tiles[i+3]!=(int)Enums.eOnScreenText.OST_PEACETIMER || (kind!=14 && kind!=15)) continue;
                if(kind==15) {if(Observed){Ended=true;Remaining=0;} continue;}
                Maximum=tiles[i+13]+10000*tiles[i+14];
                Remaining=tiles[i+11]+10000*tiles[i+12];
                if(Remaining>0) {Observed=true;Ended=false;}
                else if(Observed) Ended=true;
            }
        }
    }
}
