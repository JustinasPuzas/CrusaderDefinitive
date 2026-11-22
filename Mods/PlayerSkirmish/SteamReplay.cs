using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

// File recording belongs to the helper process. It never submits game orders.
internal sealed class SteamReplay
{
    private readonly string path,template,matchId,wholeMatch;
    private readonly Func<object> snapshot;
    private readonly object gate=new object();
    private object pendingSnapshot;
    private bool writing,reportedError;

    private SteamReplay(string path,string template,Func<object> snapshot,string matchId,string wholeMatch)
    {this.path=path;this.template=template;this.snapshot=snapshot;this.matchId=matchId;this.wholeMatch=wholeMatch;}

    internal static SteamReplay TryStart(int seat,string lord,string map,Func<object> snapshot,string session=null)
    {
        string root=Environment.GetEnvironmentVariable("FRONTIER_REPLAY_DIR");
        if(String.Equals(root,"off",StringComparison.OrdinalIgnoreCase))return null;
        try {
            string source=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"replay.html");
            if(!File.Exists(source))throw new FileNotFoundException("The replay viewer template is missing.",source);
            string template=File.ReadAllText(source,Encoding.UTF8);
            if(!template.Contains("__MATCH_DATA__"))throw new InvalidDataException("The replay viewer template has no match data slot.");
            if(String.IsNullOrWhiteSpace(root))root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CrusaderCaptain","Replays");
            Directory.CreateDirectory(root);
            string name=DateTime.UtcNow.ToString("yyyy-MM-dd_HH-mm-ss")+"_"+SafeName(map)+"_seat-"+seat+"_"+SafeName(lord)+"_"+Guid.NewGuid().ToString("N")+".html";
            Guid parsed;
            string matchId=null,whole=null;
            if(Guid.TryParse(session,out parsed)) {
                matchId=parsed.ToString("N");
                name=SafeName(map)+"_seat-"+seat+"_"+SafeName(lord)+"_"+matchId+".html";
                whole=Path.Combine(root,"Whole matches",SafeName(map)+" - "+matchId+".html");
            }
            var replay=new SteamReplay(Path.Combine(root,name),template,snapshot,matchId,whole);
            Console.WriteLine("Frontier replay recording to "+replay.path);
            return replay;
        } catch(Exception error) {
            Console.Error.WriteLine("Frontier replay unavailable: "+error.Message);
            return null;
        }
    }

    private static string SafeName(string value)
    {
        var invalid=Path.GetInvalidFileNameChars();
        string name=new String((value ?? "match").Select(c=>invalid.Contains(c) || Char.IsControl(c) ? '_' : c).Take(60).ToArray()).Trim(' ','.');
        return name.Length==0 ? "match" : name;
    }

    // The caller supplies an immutable snapshot. A slow disk coalesces pending
    // checkpoints while the native command loop continues on its own thread.
    internal void Save(bool waitForWrite=false)
    {
        object state;
        try {state=snapshot();}
        catch(Exception error) {ReportFailure(error);return;}
        lock(gate) {
            pendingSnapshot=state;
            if(!writing) {
                writing=true;
                ThreadPool.QueueUserWorkItem(WritePending);
            }
            if(!waitForWrite)return;
            DateTime deadline=DateTime.UtcNow.AddSeconds(15);
            while(writing) {
                TimeSpan remaining=deadline-DateTime.UtcNow;
                if(remaining<=TimeSpan.Zero) {
                    Console.Error.WriteLine("Frontier replay final checkpoint is still pending; the previous checkpoint remains available.");
                    return;
                }
                Monitor.Wait(gate,remaining);
            }
        }
    }

    private void WritePending(object unused)
    {
        for(;;) {
            object state;
            lock(gate) {
                state=pendingSnapshot;
                pendingSnapshot=null;
                if(state==null) {
                    writing=false;
                    Monitor.PulseAll(gate);
                    return;
                }
            }
            WriteSnapshot(state);
        }
    }

    private void ReportFailure(Exception error)
    {
        if(!reportedError)Console.Error.WriteLine("Frontier replay checkpoint failed: "+error.Message);
        reportedError=true;
    }

    private void WriteSnapshot(object state)
    {
        string pending=path+".pending";
        try {
            string payload=new JavaScriptSerializer{MaxJsonLength=int.MaxValue}.Serialize(state).Replace("<","\\u003c");
            File.WriteAllText(pending,template.Replace("__MATCH_DATA__",payload),new UTF8Encoding(false));
            if(wholeMatch==null)CommitFile(pending,path);
            else PublishWholeMatch(pending);
            reportedError=false;
        } catch(Exception error) {
            // A viewer or cloud synchronizer may briefly hold the destination.
            // Keep the valid checkpoint and let the next scheduled save retry.
            ReportFailure(error);
        } finally {
            try {if(File.Exists(pending))File.Delete(pending);}catch(IOException) {}catch(UnauthorizedAccessException) {}
        }
    }

    private static void CommitFile(string pending,string destination)
    {
        if(File.Exists(destination))File.Replace(pending,destination,null);
        else File.Move(pending,destination);
    }

    // Windows ReplaceFile can briefly deny a sibling reader even when that reader
    // permits deletion. Commit seats and read them for the archive under one mutex.
    private void PublishWholeMatch(string seatPending)
    {
        using(var mutex=new Mutex(false,@"Local\FrontierReplay-"+matchId)) {
            try {mutex.WaitOne();} catch(AbandonedMutexException) { /* previous writer exited */ }
            string temp=wholeMatch+".pending";
            try {
                CommitFile(seatPending,path);
                Directory.CreateDirectory(Path.GetDirectoryName(wholeMatch));
                int slot=template.IndexOf("__MATCH_DATA__",StringComparison.Ordinal);
                byte[] head=Encoding.UTF8.GetBytes(template.Substring(0,slot));
                byte[] tail=Encoding.UTF8.GetBytes(template.Substring(slot+"__MATCH_DATA__".Length));
                var inputs=Directory.GetFiles(Path.GetDirectoryName(path),"*_seat-?_*_"+matchId+".html")
                    .OrderBy(p=>p,StringComparer.OrdinalIgnoreCase).ToArray();
                if(inputs.Length==0)return;
                byte[] buffer=new byte[64*1024];
                using(var output=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None)) {
                    output.Write(head,0,head.Length);
                    byte[] open=Encoding.UTF8.GetBytes("{\"schemaVersion\":3,\"recordings\":[");
                    output.Write(open,0,open.Length);
                    for(int i=0;i<inputs.Length;i++) {
                        if(i>0)output.WriteByte((byte)',');
                        using(var input=new FileStream(inputs[i],FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)) {
                            long size=input.Length-head.Length-tail.Length;
                            if(size<=0)throw new InvalidDataException("Empty seat checkpoint.");
                            CheckWrapper(input,head,buffer);
                            CopyBytes(input,output,size,buffer);
                            CheckWrapper(input,tail,buffer);
                        }
                    }
                    output.WriteByte((byte)']');output.WriteByte((byte)'}');
                    output.Write(tail,0,tail.Length);
                }
                CommitFile(temp,wholeMatch);
            } finally {
                try { if(File.Exists(temp))File.Delete(temp); } finally { mutex.ReleaseMutex(); }
            }
        }
    }

    private static void CheckWrapper(Stream input,byte[] expected,byte[] buffer)
    {
        int offset=0;
        while(offset<expected.Length) {
            int count=input.Read(buffer,0,Math.Min(buffer.Length,expected.Length-offset));
            if(count==0)throw new EndOfStreamException();
            for(int i=0;i<count;i++)if(buffer[i]!=expected[offset+i])
                throw new InvalidDataException("Seat checkpoint uses a different viewer template.");
            offset+=count;
        }
    }

    private static void CopyBytes(Stream input,Stream output,long left,byte[] buffer)
    {
        while(left>0) {
            int count=input.Read(buffer,0,(int)Math.Min(left,buffer.Length));
            if(count==0)throw new EndOfStreamException();
            output.Write(buffer,0,count);
            left-=count;
        }
    }
}
