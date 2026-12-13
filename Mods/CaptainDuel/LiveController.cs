using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Crusader.Game;
using E = EngineInterface;

namespace Crusader.Controllers
{
    // API 1. Compile the controller as a separate DLL against CaptainPeer.exe.
    public interface ILiveController
    {
        BuildRequest Decide(ControllerFrame frame);
    }

    public sealed class BuildRequest
    {
        public readonly string Building;
        public readonly int X,Y;

        public BuildRequest(string building,int x,int y)
        {
            Building=building; X=x; Y=y;
        }
    }

    public sealed class ControllerFrame
    {
        public readonly int Seat,MapSize;
        public readonly PlayerEconomy Economy;
        public readonly Battlefield Board;

        internal ControllerFrame(int seat,int mapSize,PlayerEconomy economy,Battlefield board)
        {
            Seat=seat; MapSize=mapSize; Economy=economy; Board=board;
        }
    }
}

internal sealed class LiveController
{
    private readonly Crusader.Controllers.ILiveController controller;
    private readonly PlayerOrders orders;
    private readonly int mapSize;

    internal static Crusader.Controllers.ILiveController Load(ControllerRegistry.Entry entry)
    {
        try {
            var assembly=Assembly.Load(entry.ReadApprovedAssembly());
            var type=assembly.GetType("CrusaderController",false,false);
            if(type==null || !type.IsPublic || type.IsAbstract ||
                !typeof(Crusader.Controllers.ILiveController).IsAssignableFrom(type) ||
                type.GetConstructor(Type.EmptyTypes)==null)
                throw ControllerRegistry.Incompatible(entry.Id,"expected a public CrusaderController implementing API 1");
            return (Crusader.Controllers.ILiveController)Activator.CreateInstance(type);
        }
        catch(BadImageFormatException) {throw ControllerRegistry.Incompatible(entry.Id,"invalid managed controller assembly");}
        catch(TypeLoadException) {throw ControllerRegistry.Incompatible(entry.Id,"controller type could not load");}
        catch(FileLoadException) {throw ControllerRegistry.Incompatible(entry.Id,"controller assembly could not load");}
        catch(FileNotFoundException) {throw ControllerRegistry.Incompatible(entry.Id,"controller dependency is missing");}
        catch(TargetInvocationException) {throw ControllerRegistry.Incompatible(entry.Id,"controller constructor failed");}
    }

    internal LiveController(Crusader.Controllers.ILiveController controller,int seat,int mapSize)
    {
        this.controller=controller;
        this.mapSize=mapSize;
        orders=new PlayerOrders(seat);
    }

    internal unsafe void Step(E.PlayStateReturnData* hud,Battlefield board)
    {
        if(hud->lord_alive[orders.LocalSeat-1]==0) return;
        var request=controller.Decide(new Crusader.Controllers.ControllerFrame(orders.LocalSeat,mapSize,new PlayerEconomy(hud),board));
        if(request==null) return;
        var building=BuildOption.Find(request.Building);
        if(building==null || request.X<0 || request.Y<0 || request.X>=mapSize || request.Y>=mapSize)
            return;
        orders.Build(building,request.X,request.Y);
    }
}
