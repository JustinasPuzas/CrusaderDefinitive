using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;

internal static class ControllerRegistrationProbe
{
    private const string Id="sample.rush-keeper", Name="The Rush Keeper";

    private static string Hash(byte[] bytes)
    {
        using(var sha=SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
    }

    private static void Check(bool success,string problem)
    {
        if(!success) throw new InvalidOperationException(problem);
    }

    private static void Reject(string expected,Action action)
    {
        try {action();}
        catch(InvalidDataException e) {
            Check(e.Message.StartsWith(expected+" ",StringComparison.Ordinal),e.Message);
            return;
        }
        throw new InvalidOperationException("Accepted "+expected);
    }

    public static int Main(string[] args)
    {
        try {
            AppDomain.CurrentDomain.AssemblyResolve+=(sender,e)=>{
                var path=Path.Combine(args[2],"Managed",new AssemblyName(e.Name).Name+".dll");
                return File.Exists(path)?Assembly.LoadFrom(path):null;
            };
            byte[] sample=File.ReadAllBytes(args[0]);
            string helper=Path.Combine(args[1],"BepInEx","plugins","CaptainDuel","CaptainPeer.exe");
            string controllerRoot=ControllerRegistry.DirectoryFor(helper);
            Directory.CreateDirectory(controllerRoot);
            string file=Path.Combine(controllerRoot,Id+".dll");
            string allowlist=Path.Combine(controllerRoot,"enabled.tsv"), hash=Hash(sample);
            string row=Id+"\t1\t"+hash+"\t"+Name;
            Func<ControllerRegistry> read=()=>ControllerRegistry.Read(helper,new[]{"The Copper Rider","The Red Jackal"});
            Check(read().ForProfile(Name)==null,"An unregistered profile claimed a live seat.");
            File.WriteAllLines(allowlist,new[]{row});
            Reject("[controller-unavailable]",()=>read().ForProfile(Name));
            File.WriteAllBytes(file,sample);
            var registry=read();
            var entry=registry.ForProfile(Name.ToUpperInvariant());
            Check(entry.Id==Id && registry.Manifest.Length==64 && !registry.Problems.Any(),"Valid registration failed.");
            using(var stream=new MemoryStream()) {
                var writer=new BinaryWriter(stream);
                ControllerSelection.Write(writer,registry.Manifest,new Dictionary<int,ControllerRegistry.Entry>{{2,entry}});
                writer.Flush();
                byte[] data=stream.ToArray();
                var seats=ControllerSelection.Read(new BinaryReader(new MemoryStream(data)),read());
                Check(seats.Count==1 && seats[2].Id==Id,"Controller switched seats in transfer.");
                Reject("[controller-unavailable]",()=>ControllerSelection.Read(new BinaryReader(new MemoryStream(data)),ControllerRegistry.Empty));
                Reject("[controller-incompatible]",()=>registry.RequireManifest(new string('0',64)));
            }
            File.WriteAllLines(allowlist,new[]{row,row});
            Reject("[controller-duplicate]",()=>read().ForProfile(Name));
            File.WriteAllLines(allowlist,new[]{row,"different.rush-keeper\t1\t"+hash+"\t"+Name.ToUpperInvariant()});
            Reject("[controller-duplicate]",()=>read().ForProfile(Name));
            foreach(string reserved in new[]{"The Copper Rider","The Red Jackal"}) {
                File.WriteAllLines(allowlist,new[]{row.Replace(Name,reserved)});
                Reject("[controller-duplicate]",()=>read().ForProfile(reserved));
            }
            File.WriteAllLines(allowlist,new[]{row.Replace("\t1\t","\t2\t")});
            Reject("[controller-incompatible]",()=>read().ForProfile(Name));
            File.WriteAllLines(allowlist,new[]{row.Replace(Id,"../sample.rush-keeper")});
            Reject("[controller-incompatible]",()=>read());
            File.WriteAllLines(allowlist,new[]{row});
            File.WriteAllBytes(file,new byte[]{0,1,2});
            Reject("[controller-incompatible]",()=>read().ForProfile(Name));
            Reject("[controller-incompatible]",()=>entry.ReadApprovedAssembly());
            File.WriteAllBytes(file,sample);
            File.WriteAllLines(allowlist,new[]{"# locally enabled",row});
            Check(read().Manifest==registry.Manifest,"Whitespace/comment normalization changed the digest.");
            var production=Assembly.LoadFrom(args[3]);
            // The helper is the entry assembly in a match. Resolve its API to
            // the same assembly here where the data probe is the entry point.
            AppDomain.CurrentDomain.AssemblyResolve+=(sender,e)=>e.Name==production.FullName?production:null;
            const BindingFlags members=BindingFlags.Static | BindingFlags.NonPublic;
            var registryType=production.GetType("ControllerRegistry",true);
            var live=registryType.GetMethod("Read",members).Invoke(null,new object[]{helper,new string[0]});
            var approved=registryType.GetMethod("ForProfile",BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(live,new object[]{Name});
            var loaded=production.GetType("LiveController",true).GetMethod("Load",members).Invoke(null,new[]{approved});
            Check(production.GetType("Crusader.Controllers.ILiveController",true).IsInstanceOfType(loaded),
                "The independently compiled sample did not bind to the production helper contract.");
            Console.WriteLine("PASS: empty opt-in, seat and manifest round-trip, duplicate ID/name and reserved names, missing files/peers, API and byte hash mismatch, fixed DLL path, production assembly load.");
            return 0;
        }
        catch(Exception error) {Console.Error.WriteLine(error);return 1;}
    }
}
