using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

// Keep approved DLLs outside the BepInEx plugin scanner. Lobby data never supplies a path.
internal sealed class ControllerRegistry
{
    internal const int Api = 1;
    internal const int Protocol = 0x4C414931; // LAI1
    private const int MaxDllBytes = 8 * 1024 * 1024;
    private const string ManifestFile = "enabled.tsv";
    private static readonly Regex StableId = new Regex(@"\A[a-z][a-z0-9-]*(?:\.[a-z][a-z0-9-]*)+\z");
    private static readonly Regex Digest = new Regex(@"\A[a-f0-9]{64}\z");
    internal static readonly ControllerRegistry Empty = new ControllerRegistry(new Entry[0]);

    internal sealed class Entry
    {
        internal readonly string Id, Name, Hash, Path;
        internal readonly int Version;
        internal string Problem;

        internal Entry(string id,int version,string hash,string name,string folder)
        {
            Id=id; Version=version; Hash=hash; Name=name;
            Path=System.IO.Path.Combine(folder,id+".dll");
        }

        internal string Row
        {
            get {return Id+"\t"+Version.ToString(CultureInfo.InvariantCulture)+"\t"+Hash+"\t"+Name;}
        }

        internal byte[] ReadApprovedAssembly()
        {
            try {
                using(var file=File.OpenRead(Path)) {
                    if(file.Length<1 || file.Length>MaxDllBytes)
                        throw Incompatible(Id,"controller assembly size is outside the supported range");
                    using(var reader=new BinaryReader(file)) {
                        byte[] bytes=reader.ReadBytes((int)file.Length);
                        if(!String.Equals(Hash,HashBytes(bytes),StringComparison.Ordinal))
                            throw Incompatible(Id,"controller assembly SHA-256 differs from local approval");
                        return bytes;
                    }
                }
            }
            catch(InvalidDataException) {throw;}
            catch(IOException) {throw Unavailable(Id);}
            catch(UnauthorizedAccessException) {throw Unavailable(Id);}
        }

        internal Entry Require()
        {
            if(Problem!=null) throw new InvalidDataException(Problem);
            return this;
        }
    }

    private readonly Entry[] entries;
    internal readonly string Manifest;
    internal IEnumerable<string> PickerNames {get {return entries.Select(e=>e.Name).Distinct(StringComparer.OrdinalIgnoreCase);}}
    internal IEnumerable<string> Problems {get {return entries.Select(e=>e.Problem).Where(p=>p!=null).Distinct();}}

    private ControllerRegistry(Entry[] entries)
    {
        this.entries=entries;
        Manifest=entries.Length==0 || entries.Any(e=>e.Problem!=null) ? "" :
            HashBytes(Encoding.UTF8.GetBytes("live-ai-1\n"+String.Join("\n",entries.OrderBy(e=>e.Id,StringComparer.Ordinal).Select(e=>e.Row))));
    }

    internal static string DirectoryFor(string peerPath)
    {
        var peerFolder=new FileInfo(peerPath).Directory;
        var plugins=peerFolder.Parent;
        if(plugins==null || plugins.Parent==null ||
            !String.Equals(plugins.Name,"plugins",StringComparison.OrdinalIgnoreCase) ||
            !String.Equals(plugins.Parent.Name,"BepInEx",StringComparison.OrdinalIgnoreCase)) return null;
        return Path.Combine(plugins.Parent.FullName,"config","FrontierControllers");
    }

    internal static ControllerRegistry Read(string peerPath,IEnumerable<string> reserved)
    {
        string folder=DirectoryFor(peerPath);
        if(folder==null) return Empty;
        string path=Path.Combine(folder,ManifestFile);
        if(!File.Exists(path)) return Empty;
        if(new FileInfo(path).Length>16384) throw Incompatible(ManifestFile,"allowlist is too large");
        var entries=new List<Entry>();
        foreach(string line in File.ReadLines(path,new UTF8Encoding(false,true))) {
            if(String.IsNullOrWhiteSpace(line) || line.StartsWith("#",StringComparison.Ordinal)) continue;
            var fields=line.Split('\t');
            int version;
            if(entries.Count>=32 || fields.Length!=4 || fields[0].Length>80 || !StableId.IsMatch(fields[0]) ||
                !Int32.TryParse(fields[1],NumberStyles.None,CultureInfo.InvariantCulture,out version) ||
                !Digest.IsMatch(fields[2]) || fields[3].Length<1 || fields[3].Length>80 ||
                fields[3]!=fields[3].Trim() || fields[3].Any(Char.IsControl))
                throw Incompatible(ManifestFile,"invalid controller row "+(entries.Count+1));
            entries.Add(new Entry(fields[0],version,fields[2],fields[3],folder));
        }
        var reservedNames=new HashSet<string>(reserved,StringComparer.OrdinalIgnoreCase);
        var idCounts=entries.ToLookup(e=>e.Id,StringComparer.Ordinal);
        var nameCounts=entries.ToLookup(e=>e.Name,StringComparer.OrdinalIgnoreCase);
        foreach(var entry in entries) {
            if(idCounts[entry.Id].Count()>1 || nameCounts[entry.Name].Count()>1 || reservedNames.Contains(entry.Name))
                entry.Problem="[controller-duplicate] "+entry.Id+" repeats an ID or a reserved/picker name.";
            else if(entry.Version!=Api)
                entry.Problem=Incompatible(entry.Id,"requires a different controller API").Message;
            else {
                try {entry.ReadApprovedAssembly();}
                catch(InvalidDataException e) {entry.Problem=e.Message;}
            }
        }
        return new ControllerRegistry(entries.ToArray());
    }

    internal Entry ForProfile(string name)
    {
        var entry=entries.FirstOrDefault(e=>String.Equals(e.Name,name,StringComparison.OrdinalIgnoreCase));
        return entry==null ? null : entry.Require();
    }

    internal Entry Require(string id,string hash)
    {
        var entry=entries.FirstOrDefault(e=>e.Id==id);
        if(entry==null) throw Unavailable(id);
        entry.Require();
        if(entry.Hash!=hash) throw Incompatible(id,"controller SHA-256 differs from the match");
        return entry;
    }

    internal void RequireManifest(string expected)
    {
        if(Manifest.Length==0 || Manifest!=expected)
            throw Incompatible("allowlist","locally enabled controller manifests differ");
    }

    internal static InvalidDataException Incompatible(string id,string reason)
    {
        return new InvalidDataException("[controller-incompatible] "+id+": "+reason+".");
    }

    private static InvalidDataException Unavailable(string id)
    {
        return new InvalidDataException("[controller-unavailable] "+id+" is missing or unavailable locally.");
    }

    private static string HashBytes(byte[] bytes)
    {
        using(var sha=SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
    }
}

internal static class ControllerSelection
{
    internal static void Write(BinaryWriter output,string manifest,IDictionary<int,ControllerRegistry.Entry> seats)
    {
        output.Write(manifest);
        output.Write(seats.Count);
        foreach(var pair in seats.OrderBy(p=>p.Key)) {
            output.Write(pair.Key);
            output.Write(pair.Value.Id);
            output.Write(pair.Value.Hash);
        }
    }

    internal static Dictionary<int,ControllerRegistry.Entry> Read(BinaryReader input,ControllerRegistry registry)
    {
        string manifest=input.ReadString();
        int count=input.ReadInt32();
        if(count<1 || count>7) throw ControllerRegistry.Incompatible("roster","invalid live controller count");
        var seats=new Dictionary<int,ControllerRegistry.Entry>();
        for(int i=0;i<count;++i) {
            int seat=input.ReadInt32();
            if(seat<1 || seat>8 || seats.ContainsKey(seat))
                throw ControllerRegistry.Incompatible("roster","invalid or repeated live controller seat");
            seats.Add(seat,registry.Require(input.ReadString(),input.ReadString()));
        }
        registry.RequireManifest(manifest);
        return seats;
    }
}
