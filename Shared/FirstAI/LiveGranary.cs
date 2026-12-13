using System;
using System.Linq;
using Crusader.Controllers;
using Crusader.Game;

// Build separately from the offline Reedkeeper and from the Frontier helpers.
public sealed class CrusaderController : ILiveController
{
    private readonly BuildOption granary=BuildOption.Find("granary");
    private int candidate,nextAttempt;
    private bool confirmed;

    public BuildRequest Decide(ControllerFrame frame)
    {
        int clock=frame.Economy.Clock;
        if(confirmed || clock<120 || clock<nextAttempt) return null;

        var buildings=frame.Board.Buildings();
        var result=buildings.FirstOrDefault(b=>b.Owner==frame.Seat && b.Type==(int)granary.Structure);
        int wood=frame.Economy.Stock(Enums.Goods.STORED_WOOD_PLANKS);
        if(result!=null) {
            Console.WriteLine("Rush Keeper seat {0} granary confirmed at ({1},{2}), clock {3}, timber {4}.",
                frame.Seat,result.X,result.Y,clock,wood);
            confirmed=true;
            return null;
        }

        var keep=buildings.FirstOrDefault(b=>b.Owner==frame.Seat && b.Type>=40 && b.Type<=44);
        if(keep==null || wood<10 || candidate>=48) return null;
        var location=candidate++;
        int x=keep.X+(location%12)-6+(location/12<2 ? 8 : -12);
        int y=keep.Y+(location/12%2==0 ? -10 : 10);
        EngineInterface.LogicDebugInfo tile;
        nextAttempt=clock+30;
        if(!GameWorld.TryReadTile(x,y,out tile) || tile.structure_layer!=0 || tile.path_connection_layer<=0) return null;
        Console.WriteLine("Rush Keeper seat {0} requesting granary at ({1},{2}), clock {3}, timber {4}.",
            frame.Seat,x,y,clock,wood);
        return new BuildRequest("granary",x,y);
    }
}
