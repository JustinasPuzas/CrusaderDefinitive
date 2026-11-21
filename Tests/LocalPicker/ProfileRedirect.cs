using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

// Offline transformation of a private test copy. Never load the native game here.
internal static class ProfileRedirect
{
    private static IEnumerable<TypeDefinition> Types(TypeDefinition type)
    {
        yield return type;
        foreach (var nested in type.NestedTypes)
            foreach (var child in Types(nested)) yield return child;
    }

    private static bool PersistentPath(Instruction instruction)
    {
        var method = instruction.Operand as MethodReference;
        return instruction.OpCode == OpCodes.Call && method != null &&
            method.DeclaringType.FullName == "UnityEngine.Application" &&
            method.Name == "get_persistentDataPath";
    }

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length != 3) throw new ArgumentException("input-assembly output-assembly private-profile");
            string source = Path.GetFullPath(args[0]), target = Path.GetFullPath(args[1]);
            string profile = Path.GetFullPath(args[2]);
            if (String.Equals(source, target, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Input and private output must be different files.");
            if (File.Exists(target)) throw new IOException("Refusing to overwrite an existing output assembly.");
            var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(Path.GetDirectoryName(source));
            var parameters = new ReaderParameters { AssemblyResolver = resolver };
            using (var assembly = AssemblyDefinition.ReadAssembly(source, parameters))
            {
                var sites = assembly.MainModule.Types.SelectMany(Types)
                    .SelectMany(type => type.Methods).Where(method => method.HasBody)
                    .SelectMany(method => method.Body.Instructions.Where(PersistentPath)
                        .Select(instruction => new { Method = method, Instruction = instruction })).ToList();
                if (sites.Count != 19)
                    throw new InvalidDataException("Expected 19 persistent-path calls in DE 2.8.2, found " + sites.Count);
                foreach (var site in sites)
                {
                    Console.WriteLine(site.Method.FullName + " offset=" + site.Instruction.Offset);
                    site.Instruction.OpCode = OpCodes.Ldstr;
                    site.Instruction.Operand = profile;
                }
                assembly.Write(target);
            }
            using (var result = AssemblyDefinition.ReadAssembly(target, parameters))
            {
                int remaining = result.MainModule.Types.SelectMany(Types).SelectMany(type => type.Methods)
                    .Where(method => method.HasBody).Sum(method => method.Body.Instructions.Count(PersistentPath));
                if (remaining != 0) throw new InvalidDataException("Unredirected persistent-path call remains.");
            }
            Console.WriteLine("Replaced all 19 calls. Gameplay and input methods were otherwise retained.");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
