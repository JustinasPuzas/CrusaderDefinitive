using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Crusader.Controllers;
using Crusader.Game;

// Fixture entry point. The stage compiles the unchanged strategy body under
// RushKeeperStrategy so this wrapper can record its native observations.
public sealed class CrusaderController : ILiveController
{
    private readonly RushKeeperStrategy strategy = new RushKeeperStrategy();
    private readonly string trace = Environment.GetEnvironmentVariable("RUSH_KEEPER_PICKER_TRACE");
    private readonly int granaryType = (int)BuildOption.Find("granary").Structure;
    private int firstGranary = -1;

    public BuildRequest Decide(ControllerFrame frame)
    {
        BuildRequest request = strategy.Decide(frame);
        int clock = frame.Economy.Clock;
        if (String.IsNullOrEmpty(trace) || clock > 1800 || firstGranary >= 0 && clock > firstGranary + 5)
            return request;
        var granary = frame.Board.Buildings().FirstOrDefault(b => b.Owner == frame.Seat && b.Type == granaryType);
        if (granary != null && firstGranary < 0) firstGranary = clock;
        int wood = frame.Economy.Stock(Enums.Goods.STORED_WOOD_PLANKS);
        File.AppendAllText(trace, String.Format(CultureInfo.InvariantCulture,
            "{0}\t{1}\t{2}\t{3}\t{4}\t{5}\t{6}\t{7}\t{8}\t{9}\n",
            clock, frame.Seat, wood, granary == null ? -1 : granary.Id,
            granary == null ? -1 : granary.X, granary == null ? -1 : granary.Y,
            request == null ? "" : request.Building, request == null ? -1 : request.X,
            request == null ? -1 : request.Y, frame.MapSize));
        return request;
    }
}
