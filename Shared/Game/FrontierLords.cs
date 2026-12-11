using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Crusader.Game
{
    public static class FrontierLords
    {
        public enum Specialty { General, Armour, Cavalry, Siege, Food }
        private static readonly Dictionary<string,Specialty> roster=new Dictionary<string,Specialty> {
            {"The Salt Widow",Specialty.Armour}, {"The Copper Rider",Specialty.Cavalry},
            {"The Bellfounder",Specialty.Siege}, {"The Orchard Keeper",Specialty.Food}
        };
        public static readonly IList<string> Names=Array.AsReadOnly(roster.Keys.ToArray());
        public static Specialty Role(string name) {return roster[name];}

        internal static string RulesPathOverride = null;

        public static string ReadRules()
        {
            string path=!String.IsNullOrEmpty(RulesPathOverride)
                ? RulesPathOverride
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "CrusaderCaptain","frontier-teams.ini");
            return ReadRules(path,Environment.GetEnvironmentVariable("FRONTIER_TEAM_RULES"));
        }

        internal static string ReadRules(string path,string envOverride)
        {
            if(!String.IsNullOrWhiteSpace(envOverride)) return envOverride;
            if(String.IsNullOrEmpty(path) || !File.Exists(path)) return "";
            try {return File.ReadAllText(path);}
            catch(IOException) {return "";}
            catch(UnauthorizedAccessException) {return "";}
        }

        public sealed class Rules
        {
            private readonly Dictionary<string,string> values=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            public Rules(string text)
            {
                foreach(string line in (text ?? "").Split('\n')) {
                    string[] pair=line.Split(new[]{'='},2);
                    if(pair.Length==2) values[pair[0].Trim()]=pair[1].Trim().ToLowerInvariant();
                }
            }

            private string Value(string key,string fallback)
            {
                string value;
                return values.TryGetValue(key,out value) ? value : fallback;
            }

            public int Number(string key,int fallback,int min,int max)
            {
                int value;
                return int.TryParse(Value(key,""),out value) && value>=min && value<=max ? value : fallback;
            }

            public int Leader(int team,IEnumerable<int> seats)
            {
                var members=seats.OrderBy(s=>s).ToList();
                int chosen=Number("team."+team+".leader",0,1,8);
                // A seat explicitly linked to a model takes precedence over an unlinked leader preference.
                var linked=members.Where(s=>{
                    string mode=Value("seat."+s,"");
                    return mode=="luna" || mode=="both";
                }).ToList();
                if(linked.Count==0) linked=members.Where(s=>Value("seat."+s,"")=="terra").ToList();
                if(linked.Count>0) return linked.Contains(chosen) ? chosen : linked.First();
                return members.Contains(chosen) ? chosen : members.First();
            }

            public string Adviser(int team,int leader)
            {
                string mode=Value("seat."+leader,Value("team."+team,Value("default","local")));
                return new[]{"both","luna","terra","local"}.Contains(mode) ? mode : "local";
            }
        }
    }
}
