using System;
using System.Diagnostics;
using System.IO;
#if !AUTOSAVE_DATA_CONTROL
using System.Text;
using System.Threading;
using UnityEngine;
using CrusaderDE;
using Crusader.Game;
using E=EngineInterface;
#endif

internal sealed class AutosaveCadence
{
    internal readonly int Minutes;
    private long due, retry;
    internal static bool Supports(int minutes) {return minutes==0 || minutes==5 || minutes==10 || minutes==20;}
    internal AutosaveCadence(int minutes)
    {
        if(!Supports(minutes))
            throw new InvalidDataException("Unsupported autosave interval: "+minutes);
        Minutes=minutes;
    }
    internal void Start(long now) { due=now+Minutes*60000L; retry=now; }
    internal bool IsDue(long now) { return Minutes>0 && now>=due && now>=retry; }
    internal void Saved(long now) { due=now+Minutes*60000L; retry=now; }
    internal void Failed(long now) { retry=now+30000; }
}

internal static class AutosaveGuard
{
    private static void Verify(int expectedClock,uint expectedHash,Func<int> clock,Func<uint> hash)
    {
        int actual=clock(); uint stamp=hash();
        if(actual!=expectedClock || stamp!=expectedHash)
            throw new InvalidDataException("Native save changed or did not match the validated world: clock "+
                expectedClock+"/"+actual+", hash "+expectedHash.ToString("X8")+"/"+stamp.ToString("X8")+".");
    }
    internal static bool Save(int expectedClock,uint expectedHash,Func<int> clock,Func<uint> hash,Func<bool> write)
    {
        Verify(expectedClock,expectedHash,clock,hash);
        try { return write(); }
        finally { Verify(expectedClock,expectedHash,clock,hash); }
    }
}

internal static class AutosaveFiles
{
    // ConfigSettings.GetMpAutoSavePath returns a directory, not a file name.
    internal static string FromNativeDirectory(string directory)
    {
        return Path.Combine(Path.GetFullPath(directory),"autosave.msv");
    }
    // The native writer receives a sibling with the same native-save extension.
    // A failed write/replace leaves the previous normal autosave untouched.
    internal static bool WriteAtomic(string target,Func<string,bool> write)
    {
        target=Path.GetFullPath(target);
        string folder=Path.GetDirectoryName(target);
        Directory.CreateDirectory(folder);
        string temporary=Path.Combine(folder,"."+Path.GetFileNameWithoutExtension(target)+"-"+
            Guid.NewGuid().ToString("N")+Path.GetExtension(target));
        try {
            if(!write(temporary))return false;
            if(!File.Exists(temporary) || new FileInfo(temporary).Length==0)
                throw new IOException("The native autosave writer did not produce a snapshot.");
            if(File.Exists(target))File.Replace(temporary,target,null);
            else File.Move(temporary,target);
            return true;
        } finally {
            try {if(File.Exists(temporary))File.Delete(temporary);}
            catch(IOException){} catch(UnauthorizedAccessException){}
        }
    }
}

#if !AUTOSAVE_DATA_CONTROL
// One local host schedules the selected interval. Native independent MP autosaves
// are disabled in the copied settings, without changing the lobby preference.
internal static unsafe class LocalAutosave
{
    private sealed class Request { internal int X,Y,RealX,RealY; }
    private sealed class Session
    {
        internal readonly object Gate=new object();
        internal readonly AutosaveCadence Cadence;
        internal readonly string Path;
        internal bool Started,Saving,VerifyNext;
        internal Request Pending;
        internal Session(int minutes,string path) {Cadence=new AutosaveCadence(minutes);Path=path;}
    }
    private static Session current;
    private static Session Current {get{return Interlocked.CompareExchange(ref current,null,null);}}
    private static long Now {get{return (long)(Stopwatch.GetTimestamp()*1000.0/Stopwatch.Frequency);}}
    internal static bool Configure(int minutes,string directory)
    {
        Interlocked.Exchange(ref current,null);
        if(!AutosaveCadence.Supports(minutes)) {
            CaptainDuelPlugin.DuelLog.LogWarning("Preserving the native autosave setting for this lobby: "+minutes+".");
            return false;
        }
        string path;
        try {path=AutosaveFiles.FromNativeDirectory(directory);}
        catch(ArgumentException error) {CaptainDuelPlugin.DuelLog.LogWarning("Preserving native autosaves: "+error.Message);return false;}
        catch(IOException error) {CaptainDuelPlugin.DuelLog.LogWarning("Preserving native autosaves: "+error.Message);return false;}
        var state=new Session(minutes,path);
        Interlocked.Exchange(ref current,state);
        CaptainDuelPlugin.DuelLog.LogInfo("Local controller autosave interval: "+minutes+" minutes.");
        return true;
    }
    internal static void Start()
    {
        var state=Current;if(state==null)return;
        lock(state.Gate) {state.Cadence.Start(Now);state.Started=true;}
    }
    internal static void Stop() {Interlocked.Exchange(ref current,null);}
    internal static bool NeedsAudit
    {
        get {
            var state=Current;if(state==null)return false;
            lock(state.Gate)return state.Started && (state.Pending!=null || state.VerifyNext);
        }
    }
    // Camera access belongs to Unity's main thread. Never hold Gate while a UI
    // getter could acquire the engine lock, which the simulation already owns.
    internal static void Update()
    {
        var state=Current;
        if(state==null || !CaptainDuelPlugin.Running)return;
        lock(state.Gate) {
            if(!state.Started || state.Saving || state.Pending!=null || !state.Cadence.IsDue(Now))return;
        }
        Request request;
        try {
            var screen=CameraControls2D.instance.getScreenXYForSaveCentring(
                (int)((float)(Screen.width/64)/PerfectPixelWithZoom.instance.getZoom()),
                (int)((float)(Screen.height/16)/PerfectPixelWithZoom.instance.getZoom()));
            int x=-1,y=-1;GameMap.instance.getRotationCentre(ref x,ref y);
            request=new Request {X=screen.x,Y=screen.y,RealX=x,RealY=y};
        } catch(Exception error) {
            lock(state.Gate)state.Cadence.Failed(Now);
            CaptainDuelPlugin.DuelLog.LogWarning("Could not prepare autosave: "+error.Message);
            return;
        }
        lock(state.Gate) {
            if(Current==state && !state.Saving && state.Pending==null && state.Cadence.IsDue(Now))
                state.Pending=request;
        }
    }
    // Called only after every exact-clock audit passed and before any pending
    // batch is sent/applied. All helpers are waiting; the host owns threadLock.
    internal static void SaveValidated(int clock,uint hash)
    {
        var state=Current;if(state==null || !CaptainDuelPlugin.Running)return;
        Request request;
        lock(state.Gate) {
            state.VerifyNext=false;
            request=state.Pending;
            if(request==null || state.Saving)return;
            state.Pending=null;state.Saving=true;
        }
        bool saved=false;
        try {
            var board=new Battlefield();
            saved=AutosaveFiles.WriteAtomic(state.Path,delegate(string path) {
                return AutosaveGuard.Save(clock,hash,
                    ()=>checked((int)GameWorld.ReadScore().game_time),
                    ()=>DuelState.Fingerprint(board,clock),
                    delegate {
                        byte[] name=Encoding.Unicode.GetBytes(path);
                        fixed(byte* p=name) return E.DLL_SaveSaveGame(p,name.Length,
                            request.X,request.Y,request.RealX,request.RealY,false,false,false)>0;
                    });
            });
            if(saved) CaptainDuelPlugin.DuelLog.LogInfo("Local controller autosave written at native "+clock+
                "; interval "+state.Cadence.Minutes+" minutes; hash "+hash.ToString("X8")+".");
            else CaptainDuelPlugin.DuelLog.LogWarning("Native autosave did not complete; retaining the previous snapshot and retrying.");
        } catch(InvalidDataException) {throw;}
        catch(IOException error) {CaptainDuelPlugin.DuelLog.LogWarning("Autosave failed; retaining the previous snapshot: "+error.Message);}
        catch(UnauthorizedAccessException error) {CaptainDuelPlugin.DuelLog.LogWarning("Autosave could not be written; retaining the previous snapshot: "+error.Message);}
        finally {
            lock(state.Gate) {
                state.Saving=false;state.VerifyNext=true;
                if(saved)state.Cadence.Saved(Now);else state.Cadence.Failed(Now);
            }
        }
    }
}
#endif
