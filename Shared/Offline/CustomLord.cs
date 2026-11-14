using System;
using System.IO;
using System.Web.Script.Serialization;
using Crusader.Game;
using E = EngineInterface;

namespace Crusader.Offline
{
    public static class CustomLord
    {
        // A fresh match uses castle variant 0; ImportAIV indexes the player slot from zero.
        // Use the CPU lord identity expected by this skirmish's roster.
        public static void Register(int seat, int lordType, int team, string profilePath, string castlePath)
        {
            Register(seat,lordType,team,profilePath,castlePath,null);
        }

        public static void Register(int seat,int lordType,int team,string profilePath,string castlePath,short[] replacement)
        {
            GameWorld.CheckSeat(seat);
            if (team < 0 || team > GameWorld.MaxSeats) throw new ArgumentOutOfRangeException("team");
            var json = new JavaScriptSerializer();
            var profile = json.Deserialize<CustomisationFileManager.LordRoot>(File.ReadAllText(profilePath));
            var layout = json.Deserialize<AIVLoader.SaveData>(File.ReadAllText(castlePath));
            var tiles = replacement ?? layout.GetRawData();
            var config = E.CreateAILordConfigData(profile.lord);
            GameBuild.EnsureSupported();
            E.RegisterSkirmishUser(seat, lordType, 0, team);
            E.ImportAIV(seat - 1, 0, tiles, 1);
            E.setCustomLordConfig(ref config, seat);
        }
    }
}
