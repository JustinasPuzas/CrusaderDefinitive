"""Replay clock alignment, successful tile coverage, and bounded tactical history."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from Shared.game import framework_dir

PROBE = r'''
using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;
using E = EngineInterface;
public unsafe class EngineInterface {
 public struct PlayStateReturnData {public int game_time;public fixed short teams[8];}
 public struct LogicDebugInfo {public int town_iron,town_stone_value,town_oasis,structure_layer,logic_layer,path_connection_layer,default_height_layer;}
}
namespace Crusader.Game {
 public static class GameWorld {
  public const int NativeWidth=800;
  public static int FirstStructure=7;
  public static bool TryReadTile(int x,int y,out E.LogicDebugInfo tile) {
   tile=new E.LogicDebugInfo{path_connection_layer=1,default_height_layer=8,structure_layer=x==0?FirstStructure:x==1?8:0};return x!=2;
  }
 }
}
public sealed class Soldier {
 public int Owner,Type,X,Y,Elevation;public uint Serial,Health=100,MaxHealth=100;
}
public sealed class Battlefield {
 public readonly List<Soldier> Units=new List<Soldier>();
 public List<Soldier> Army(bool includeLords=false){return Units;}
}
public sealed unsafe partial class Captain {
 private int seat=2,mapMin=0,mapMax=800;private bool recordMatch=true,OnlineBuildUp=false;
 private const int MoatFlag=16;
 private static int MasonryKind(E.LogicDebugInfo t){return 0;}
 private void ObserveMasonryTile(int tick,int x,int y,E.LogicDebugInfo t){}
 private void ObserveReplayEconomy(E.PlayStateReturnData* hud,bool final=false){}
 private void RecordConstruction(int step,Battlefield b){}
 private void Capture(int step,E.PlayStateReturnData* h,Battlefield b){}
 public static void Main() {
  var c=new Captain();c.ConfigureRecording("test-session",2,800);
  c.SetRecordingClock(1,2);c.SetRecordingClock(2,3);c.SetRecordingClock(3,7);
  if(c.replayClockMap.Count!=2 || c.replayClockMap[1][1]!=7)throw new Exception("Clock offsets were lost");
  c.RecordTerrainRow(7,5,0,5);
  if(c.terrainCoverage.Count!=2 || c.terrainCoverage[0][3]!=2 || c.terrainCoverage[1][2]!=3)throw new Exception("Failed tile was claimed as observed");
  if(!c.terrainRuns.Any(r=>r[4]==-1 && r[2]==2 && r[3]==3))throw new Exception("Unknown run missing");
  if(!c.terrainRuns.Any(r=>r.Length==7 && r[2]==0 && r[3]==1 && r[6]==7) ||
     !c.terrainRuns.Any(r=>r.Length==7 && r[2]==1 && r[3]==2 && r[6]==8))throw new Exception("Adjacent building identities were merged");
  if(!c.terrainRuns.Any(r=>r[4]==-1 && r[6]==-1) || !c.terrainRuns.Any(r=>r[4]==0 && r[6]==0))throw new Exception("Unknown and empty structure IDs were lost");
  Crusader.Game.GameWorld.FirstStructure=9;
  int priorRuns=c.terrainRuns.Count;
  c.RecordTerrainRow(9,5,0,5);
  if(c.terrainRuns.Count<=priorRuns || !c.terrainRuns.Any(r=>r[0]==9 && r[6]==9))throw new Exception("Building identity change did not invalidate the row signature");
  var board=new Battlefield();
  for(uint n=1;n<=10000;n++)board.Units.Add(new Soldier{Owner=n%2==0?2:6,Type=22,Serial=n,X=(int)(n%700),Y=(int)(n%600)});
  c.replayEnemyMasks[2]=1<<6;c.replayEnemyMasks[6]=1<<2;
  c.replayNativeTick=10;c.RecordTactical(board);
  // Fill the first interval before a scheduled keyframe. The current census must survive thinning.
  for(int step=1;step<=60;step++){
   foreach(var u in board.Units)u.X++;
   c.replayNativeTick=10+20*step;c.RecordTactical(board);
  }
  if(c.tacticalRecords>TacticalRecordBudget)throw new Exception("Busy interval exceeded its budget");
  if(c.tacticalChunks[c.tacticalChunks.Count-1].tick<10)throw new Exception("Latest anchor lost");
  // A long recording with large full censuses must retain the first and newest keyframes.
  for(int k=2;k<=65;k++){
   c.replayNativeTick=10+k*1200;c.RecordTactical(board);
  }
  if(c.tacticalRecords>TacticalRecordBudget)throw new Exception("Keyframes exceeded their budget");
  if(c.tacticalChunks[0].tick!=10 || c.tacticalChunks[c.tacticalChunks.Count-1].tick!=78010)throw new Exception("First or newest anchor lost");
  if(c.tacticalChunks[c.tacticalChunks.Count-1].units.Length!=10000)throw new Exception("Newest census truncated");
  if(c.tacticalGaps.Count==0)throw new Exception("Thinning had no coverage record");
  Console.WriteLine(new JavaScriptSerializer{MaxJsonLength=int.MaxValue}.Serialize(new{passed=true,records=c.tacticalRecords,chunks=c.tacticalChunks.Count,gaps=c.tacticalGaps.Count,clockMap=c.replayClockMap,coverage=c.terrainCoverage}));
 }
}
'''

class TacticalRecordingTest(unittest.TestCase):
    def test_clock_coverage_and_budget(self):
        fw = framework_dir()
        with tempfile.TemporaryDirectory(prefix='frontier-tactical-data-') as directory:
            work = Path(directory)
            source = work / 'Probe.cs'
            source.write_text(PROBE, encoding='utf-8')
            exe = work / 'Probe.exe'
            command = [str(fw/'csc.exe'), '/nologo', '/unsafe', '/platform:x64', '/out:'+str(exe),
                       '/r:'+str(fw/'System.Web.Extensions.dll'), str(source),
                       str(ROOT/'Mods/PlayerSkirmish/FrontierTacticalRecording.cs')]
            subprocess.run(command, check=True, capture_output=True, text=True)
            result = subprocess.run([str(exe)], check=True, capture_output=True, text=True, timeout=30)
            data = json.loads(result.stdout)
            self.assertTrue(data['passed'])
            self.assertLessEqual(data['records'], 400000)
            self.assertEqual(data['clockMap'], [[1,2],[3,7]])
            self.assertEqual(data['coverage'], [[7,5,0,2],[7,5,3,5],[9,5,0,2],[9,5,3,5]])

if __name__ == '__main__':
    unittest.main()
