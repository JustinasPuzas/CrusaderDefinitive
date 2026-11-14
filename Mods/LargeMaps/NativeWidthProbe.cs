using System;
using System.IO;
using System.Linq;
using System.Text;
using E = EngineInterface;

// Characterize the UNPATCHED simulation, separately from the copied geometry
// routines. Run only in the bounded disposable probe, on the hash-checked build.
internal sealed unsafe class NativeWidthProbe : NativeMapSession
{
    internal static void Run(string work, int width)
    {
        new NativeWidthProbe().Inspect(work,width);
    }

    private static E.LogicDebugInfo Tile(int x,int y)
    {
        E.LogicDebugInfo cell = new E.LogicDebugInfo();
        E.DLL_GetLayerDebug(x,y,(byte*)&cell);
        return cell;
    }

    private void Inspect(string work,int width)
    {
        E.LoadMapReturnData data = new E.LoadMapReturnData();
        E.DLL_PreInitMap_Editor(width,0,false,true,(byte*)&data);
        E.DLL_SetMPRandSeed(12345);
        Tick();
        int distant = width == 800 ? 500 : width/2+100;
        int[] xs = {width/2-100,width/2,width/2+100};
        int[] ys = {365,475};
        int seat=0;
        foreach(int y in ys)
            foreach(int x in xs)
            {
                E.DLL_SetEditorPlayer(++seat);
                E.DLL_StartMapAction(60);
                E.DLL_MapAction(60,x,y,0,seat,false,false,1);
                E.DLL_MapAction(60,x,y,0,seat,false,false,3);
                Tick();
            }
        E.DLL_StartMapAction(19);
        E.DLL_MapAction(19,distant,399,1,1,false,false,1);
        Tick();
        // Keep y within the native row table and the computed packed index
        // within the stock layer allocation, even for the large-world sample.
        var tile=Tile(distant,399);
        Console.WriteLine("Width {0}: click ({1},399), native offset={2}, farm flag={3}.",
            width,distant,tile.mapOfset,tile.logic2_layer&16);
        if (width>800)
        {
            int aliasX=width==1600 ? 100 : 101;
            int aliasY=width==1600 ? 400 : 401;
            var alias=Tile(aliasX,aliasY);
            Console.WriteLine("Distinct ({0},{1}) resolves to native offset {2}.",aliasX,aliasY,alias.mapOfset);
            if (alias.mapOfset!=tile.mapOfset) throw new InvalidDataException("Native mapping changed; re-audit this build.");
        }
        string file=Path.Combine(work,"native-width-"+width+".map");
        byte[] path=Encoding.Unicode.GetBytes(file),name=Encoding.Unicode.GetBytes(Path.GetFileName(file));
        fixed(byte* p=path, n=name)
        {
            if (E.DLL_SaveSaveGame(p,path.Length,400,400,400,400,false,false,true)<=0)
                throw new IOException("Native map save failed.");
            E.DLL_PreInitMap_Editor(160,0,false,true,(byte*)&data);
            if(E.DLL_LoadSaveGame(p,path.Length,(byte*)&data,true)<=0 || data.mapSize!=width)
                throw new IOException("Native editor reload failed.");
            Console.WriteLine("Saved {0:N0} bytes; editor reopens with width {1}.",new FileInfo(file).Length,data.mapSize);
            var setup=E.initMultiplayerGame(true,new byte[0]);
            for(int i=0;i<8;i++) setup.start_keep_location_order[i]=i<6?i:-10;
            setup.advanced_skirmish_options=1; setup.autosave=0; setup.starting_goods_level=1; setup.fairness=3;
            E.setMultiplayerStartingData(setup); E.InitAIVLoading();
            E.RegisterMPPlayer(1,"Width probe",1,true,-1);
            for(int i=2;i<=6;i++) E.RegisterSkirmishUser(i,0,0,i);
            E.DLL_LoadMapToPlay(-1,p,path.Length,(byte*)&data,false,n,name.Length,false,-1,0,false);
        }
        Console.WriteLine("Skirmish loader returned code {0}, width {1}.",data.errorCode,data.mapSize);
        if(data.errorCode!=1 || data.mapSize!=width) throw new InvalidDataException("Skirmish load failed.");
        E.StartMultiplayerGame(false);
        for(int i=0;i<110;i++) Tick();
        var board=new Battlefield();
        var keeps=board.Buildings().Where(b=>b.Type>=40 && b.Type<=44).ToList();
        int matched=0; seat=0;
        foreach(int y in ys)
            foreach(int x in xs)
            {
                ++seat;
                if(keeps.Any(b=>b.Owner==seat && Math.Abs(b.X-x)<=5 && Math.Abs(b.Y-y)<=5)) matched++;
            }
        Console.WriteLine("After 110 skirmish ticks, {0}/6 requested keeps at their requested world coordinates.",matched);
        var unit=board.Army(true).FirstOrDefault(u=>u.Owner==1);
        if(unit==null) Console.WriteLine("No human-controlled soldier or lord was available for a movement order.");
        else
        {
            int tx=width==800?unit.X+25:distant, ty=width==800?unit.Y+12:399;
            int id=unit.Id;
            E.DLL_GameAction((int)Enums.GameActionCommand.CloseTroopsPanel,0,0,0);
            // Use the same select, release and ground right-click sequence as the human UI.
            E.DLL_TroopSelection(1,false,false,0,null,false,false,0,null,10,10,false,1,&id);
            TickAt(-1,-1);
            E.DLL_TroopSelection(2,false,false,1,&id,true,true,0,null,200,200,false,0,null);
            TickAt(tx,ty);
            E.DLL_TroopSelection(3,false,false,1,&id,true,false,0,null,200,200,false,0,null);
            TickAt(tx,ty);
            E.DLL_TroopSelection(0,false,false,0,null,false,false,0,null,220,220,false,0,null);
            TickAt(tx,ty);
            bool confirmed=HasSelection(id);
            E.DLL_TroopSelection(0,true,false,0,null,false,false,0,null,220,220,false,0,null);
            TickAt(tx,ty);
            E.DLL_TroopSelection(0,false,true,0,null,false,false,0,null,220,220,false,0,null);
            TickAt(tx,ty);
            E.DLL_TroopSelection(0,false,false,0,null,false,false,0,null,220,220,false,0,null);
            for(int i=0;i<3200;i++) Tick();
            var final=board.Army(true).FirstOrDefault(u=>u.Serial==unit.Serial && u.Id==unit.Id);
            Console.WriteLine("Ground order ({0},{1}): selected={2}, start=({3},{4}), after 3200 ticks={5}.",
                tx,ty,confirmed,unit.X,unit.Y,final==null?"unit absent":String.Format("({0},{1})",final.X,final.Y));
            if(width==800 && (!confirmed || final==null || final.Distance(tx,ty)>5))
                throw new InvalidDataException("Stock movement control did not reach its destination.");
        }
        if(width==800 && (matched!=6 || (tile.logic2_layer&16)==0)) throw new InvalidDataException("Stock baseline failed.");
        if(width>800 && matched==6 && (tile.logic2_layer&16)!=0) throw new InvalidDataException("Mapping needs re-investigation.");
    }
}
