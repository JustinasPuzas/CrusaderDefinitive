using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

#if TEST_BATTLEFIELD
namespace Crusader.Game
{
    public static class GameBuild
    {
        public static IntPtr RequireSupportedModule() { throw new NotSupportedException("Stub"); }
    }
    public static class GameWorld
    {
        public static bool TryReadTile(int x, int y, out EngineInterface.LogicDebugInfo tile)
        {
            tile = new EngineInterface.LogicDebugInfo();
            return false;
        }
    }
}

public static class Enums
{
    public enum eChimps { CHIMP_TYPE_DEER = 50 }
}

public static class EngineInterface
{
    public struct LogicDebugInfo { public int structure_layer; }
}

internal static class BattlefieldHardeningChecks
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception("FAIL: " + message);
    }

    public static unsafe int Main()
    {
        // With null native pointers, any out-of-bounds pointer dereference crashes immediately.
        var nullBoard = new Battlefield(null, null);
        int sleep, assigned, required;
        nullBoard.ReadWorkplace(null, out sleep, out assigned, out required);
        Require(sleep == -1 && assigned == -1 && required == -1, "null site must return -1 sentinels");

        int[] invalidIds = { int.MinValue, -1000, -1, 0, 4000, 4001, 99999, int.MaxValue };
        var oobSites = new List<Building> { null };
        for (int i = 0; i < invalidIds.Length; i++)
        {
            var bad = new Building { Id = invalidIds[i], Owner = 1 };
            oobSites.Add(bad);
            nullBoard.ReadWorkplace(bad, out sleep, out assigned, out required);
            Require(sleep == -1 && assigned == -1 && required == -1,
                "ReadWorkplace must return -1 sentinels for OOB id " + invalidIds[i]);
        }

        var emptyEmployer = new Dictionary<uint, int>();
        var nullResult = nullBoard.WorkplaceStaff(null, emptyEmployer);
        Require(nullResult.Count == 0 && emptyEmployer.Count == 0, "null sites list must return empty dictionary");

        var oobResult = nullBoard.WorkplaceStaff(oobSites, emptyEmployer);
        Require(oobResult.Count == invalidIds.Length, "WorkplaceStaff should skip null and record OOB sentinels");
        Require(emptyEmployer.Count == 0, "OOB sites must not populate employer map");
        for (int i = 0; i < invalidIds.Length; i++)
        {
            int[] row = oobResult[invalidIds[i]];
            Require(row.Length == 3 && row[0] == -1 && row[1] == -1 && row[2] == -1,
                "WorkplaceStaff must return [-1,-1,-1] for OOB id " + invalidIds[i]);
        }

        // Now allocate real synthetic native tables and test boundary valid slots 1 and 3999.
        IntPtr buildingsMem = Marshal.AllocHGlobal(4000 * 812);
        IntPtr unitsMem = Marshal.AllocHGlobal(10000 * 0x490);
        try
        {
            byte* bBase = (byte*)buildingsMem.ToPointer();
            byte* uBase = (byte*)unitsMem.ToPointer();
            for (int i = 0; i < 4000 * 812; i++) bBase[i] = 0;
            for (int i = 0; i < 10000 * 0x490; i++) uBase[i] = 0;

            // Valid boundary slot 1: awake workplace (required=2, assigned=1, sleepFlag=0) with live worker unit 5.
            byte* b1 = bBase + 1 * 812;
            *(short*)(b1 + 0x198) = 2;
            *(short*)(b1 + 0x19a) = 1;
            b1[0x296] = 0;
            *(ushort*)(b1 + 0x19e) = 5;
            *(uint*)(b1 + 0x1a8) = 0x12345678u;

            byte* u5 = uBase + 5 * 0x490;
            *(short*)(u5 + 0x88) = 2;
            u5[0x92] = 3;
            *(uint*)(u5 + 0x94) = 0x12345678u;

            // Valid upper boundary slot 3999: sleeping workplace (required=3, assigned=2, sleepFlag=1).
            byte* b3999 = bBase + 3999 * 812;
            *(short*)(b3999 + 0x198) = 3;
            *(short*)(b3999 + 0x19a) = 2;
            b3999[0x296] = 1;

            // Corrupt slot 2: assigned > required must still yield -1 sentinels.
            byte* b2 = bBase + 2 * 812;
            *(short*)(b2 + 0x198) = 1;
            *(short*)(b2 + 0x19a) = 4;
            b2[0x296] = 0;

            var board = new Battlefield(bBase, uBase);
            var site1 = new Building { Id = 1, Owner = 3 };
            var site2 = new Building { Id = 2, Owner = 3 };
            var site3999 = new Building { Id = 3999, Owner = 3 };

            board.ReadWorkplace(site1, out sleep, out assigned, out required);
            Require(sleep == 0 && assigned == 1 && required == 2, "slot 1 valid workplace readback failed");

            board.ReadWorkplace(site3999, out sleep, out assigned, out required);
            Require(sleep == 1 && assigned == 2 && required == 3, "slot 3999 valid workplace readback failed");

            board.ReadWorkplace(site2, out sleep, out assigned, out required);
            Require(sleep == -1 && assigned == -1 && required == -1, "corrupt slot 2 must return -1 sentinels");

            var employers = new Dictionary<uint, int>();
            var mixed = new List<Building>
            {
                null,
                new Building { Id = 0, Owner = 3 },
                site1,
                site2,
                site3999,
                new Building { Id = 4000, Owner = 3 },
                new Building { Id = -7, Owner = 3 },
            };
            var staff = board.WorkplaceStaff(mixed, employers);
            Require(staff[1][0] == 0 && staff[1][1] == 1 && staff[1][2] == 2, "mixed staff slot 1 mismatch");
            Require(staff[2][0] == -1 && staff[2][1] == -1 && staff[2][2] == -1, "mixed staff slot 2 mismatch");
            Require(staff[3999][0] == 1 && staff[3999][1] == 2 && staff[3999][2] == 3, "mixed staff slot 3999 mismatch");
            Require(staff[0][0] == -1 && staff[4000][0] == -1 && staff[-7][0] == -1, "mixed staff OOB mismatch");
            Require(employers.ContainsKey(0x12345678u) && employers[0x12345678u] == 1, "worker employer mapping failed");
        }
        finally
        {
            Marshal.FreeHGlobal(buildingsMem);
            Marshal.FreeHGlobal(unitsMem);
        }

        Console.WriteLine("PASS: Battlefield ReadWorkplace and WorkplaceStaff single-capture bounds checks verified.");
        return 0;
    }
}
#elif TEST_WIDERUNTIME
namespace Crusader.Game
{
    public static class GameBuild
    {
        public static IntPtr RequireSupportedModule() { throw new NotSupportedException("Stub"); }
    }
}

public static class Enums
{
    public enum eMappers { MAPPER_PEOPLE_ARCHERS = 1 }
    public enum eChimps { CHIMP_TYPE_ARCHER = 22 }
}

public sealed class Building { public int Id, Owner, Type, X, Y; }
public sealed class Soldier { public int Owner, Type, X, Y; }
public sealed class Battlefield
{
    public List<Building> Buildings() { return new List<Building>(); }
    public List<Soldier> Army() { return new List<Soldier>(); }
}
internal class NativeMapSession { protected void Tick() { } }

public static unsafe class EngineInterface
{
    public struct LoadMapReturnData { public int mapSize, errorCode; }
    public struct LogicDebugInfo { public int mapOfset, logic2_layer; }
    public static void DLL_PreInitMap_Editor(int w, int a, bool b, bool c, byte* d) { }
    public static void DLL_GetLayerDebug(int x, int y, byte* d) { }
    public static void DLL_StartMapAction(int tool) { }
    public static void DLL_MapAction(int t, int x, int y, int s, int p, bool a, bool b, int m) { }
    public static void DLL_SetEditorPlayer(int seat) { }
}

internal static class WideRuntimeHardeningChecks
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception("FAIL: " + message);
    }

    private static void ExpectInvalid(Action action, string label)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("FAIL: Expected InvalidDataException for " + label);
    }

    private static byte[] BuildSyntheticPlan(
        int width, int arena, int bytes, int gridRva, int scratchRva,
        int[][] layers, int[][] edits, byte[] trailing)
    {
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            w.Write(Encoding.ASCII.GetBytes("CLWIDE01"));
            w.Write(width);
            w.Write(arena);
            w.Write(bytes);
            w.Write(gridRva);
            w.Write(scratchRva);
            w.Write(layers.Length);
            for (int i = 0; i < layers.Length; i++)
            {
                w.Write(layers[i][0]);
                w.Write(layers[i][1]);
                w.Write(layers[i][2]);
            }
            w.Write(edits.Length);
            for (int i = 0; i < edits.Length; i++)
            {
                w.Write(edits[i][0]);
                w.Write(edits[i][1]);
                w.Write(edits[i][2]);
            }
            if (trailing != null && trailing.Length > 0) w.Write(trailing);
            return ms.ToArray();
        }
    }

    private static byte[] BuildHeaderOnlyPlan(int width, int arena, int bytes, int grid, int scratch, int count, int edits)
    {
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            w.Write(Encoding.ASCII.GetBytes("CLWIDE01"));
            w.Write(width);
            w.Write(arena);
            w.Write(bytes);
            w.Write(grid);
            w.Write(scratch);
            w.Write(count);
            w.Write(edits);
            return ms.ToArray();
        }
    }

    private static void TestWxRestoreAndFlushSeam()
    {
        var codePtr = new IntPtr(0x12341000);
        var codeLen = (UIntPtr)(uint)WideRuntime.TextLength;

        // 1. Happy path: PAGE_READWRITE (0x04) -> write -> restore previous (0x20) -> FlushInstructionCache(-1, code, len).
        var events = new List<string>();
        uint currentProt = 0x20u; // PAGE_EXECUTE_READ
        WideMapSections.ProtectMemory protect = delegate(IntPtr addr, UIntPtr len, uint prot, out uint prev)
        {
            Require(addr == codePtr && len == codeLen, "protect called with wrong region");
            Require(prot != 0x40u, "protect must never request PAGE_EXECUTE_READWRITE (0x40)");
            prev = currentProt;
            currentProt = prot;
            events.Add("protect:0x" + prot.ToString("X2"));
            return true;
        };
        WideMapSections.FlushCode flush = delegate(IntPtr proc, IntPtr addr, UIntPtr len)
        {
            Require(proc == new IntPtr(-1) && addr == codePtr && len == codeLen, "flush called with wrong arguments");
            Require(currentProt == 0x20u, "protection must be restored before flushing instruction cache");
            events.Add("flush");
            return true;
        };
        WideMapSections.WriteCodeRegion(codePtr, codeLen, delegate
        {
            Require(currentProt == 0x04u, "code must be PAGE_READWRITE (0x04) during write");
            events.Add("write");
        }, protect, flush);
        Require(events.Count == 4 &&
            events[0] == "protect:0x04" && events[1] == "write" &&
            events[2] == "protect:0x20" && events[3] == "flush",
            "unexpected W^X lifecycle sequence: " + string.Join(",", events.ToArray()));
        Require(currentProt == 0x20u, "final protection must be restored to PAGE_EXECUTE_READ");

        // 2. Exception during write must still restore protection and flush instruction cache.
        events.Clear();
        bool caughtWriteErr = false;
        try
        {
            WideMapSections.WriteCodeRegion(codePtr, codeLen, delegate
            {
                events.Add("write-throws");
                throw new InvalidOperationException("simulated patch error");
            }, protect, flush);
        }
        catch (InvalidOperationException) { caughtWriteErr = true; }
        Require(caughtWriteErr, "write exception must propagate");
        Require(events.Count == 4 && events[2] == "protect:0x20" && events[3] == "flush",
            "exception path must still restore protection and flush");

        // 3. Initial VirtualProtect failure must not invoke write or seal.
        bool wroteOnFail = false, flushedOnFail = false, caughtProtFail = false;
        try
        {
            WideMapSections.WriteCodeRegion(codePtr, codeLen,
                delegate { wroteOnFail = true; },
                delegate(IntPtr addr, UIntPtr len, uint prot, out uint prev) { prev = 0; return false; },
                delegate(IntPtr proc, IntPtr addr, UIntPtr len) { flushedOnFail = true; return true; });
        }
        catch (IOException) { caughtProtFail = true; }
        Require(caughtProtFail && !wroteOnFail && !flushedOnFail, "initial VirtualProtect failure must fail closed before writing");

        // 4. Restore failure or FlushInstructionCache failure must fail closed with IOException.
        int calls = 0;
        bool caughtRestoreFail = false, flushedAfterRestoreFailure = false;
        try
        {
            WideMapSections.WriteCodeRegion(codePtr, codeLen, delegate { },
                delegate(IntPtr addr, UIntPtr len, uint prot, out uint prev) { prev = 0x20u; return (++calls) == 1; },
                delegate(IntPtr proc, IntPtr addr, UIntPtr len) { flushedAfterRestoreFailure = true; return true; });
        }
        catch (IOException) { caughtRestoreFail = true; }
        Require(flushedAfterRestoreFailure, "restore failure must still flush");
        Require(caughtRestoreFail, "restore VirtualProtect failure must throw IOException");

        bool caughtFlushFail = false;
        try
        {
            WideMapSections.WriteCodeRegion(codePtr, codeLen, delegate { }, protect,
                delegate(IntPtr proc, IntPtr addr, UIntPtr len) { return false; });
        }
        catch (IOException) { caughtFlushFail = true; }
        Require(caughtFlushFail, "FlushInstructionCache failure must throw IOException");
    }

    public static int Main(string[] args)
    {
        // 1. W^X constants and full restore/flush lifecycle seam.
        Require(WideMapSections.PatchProtection == 0x04u, "PatchProtection must be PAGE_READWRITE (0x04)");
        Require(WideMapSections.PatchProtection != 0x40u, "PatchProtection must never be PAGE_EXECUTE_READWRITE (0x40)");
        Require(WideRuntime.TextStart == 0x1000, "TextStart mismatch");
        Require(WideRuntime.TextLength == 0x20900c, "TextLength mismatch");
        Require(WideRuntime.MaxSiteRva == 0x1000 + 0x20900c - 4, "MaxSiteRva mismatch");
        TestWxRestoreAndFlushSeam();

        int width = WideRuntime.Width;
        int arena = 0x10000000;
        int bytes = width == 3200 ? 0x24000000 : 0x09000000;
        int[][] okLayers = new[] { new[] { 0x48f71b0, arena + 0x200000, 0x10000 } };

        // 2. Boundary sites in ParsePlan must succeed, while VerifyPlanBytes must reject unpinned plans.
        byte[] boundaryPlan = BuildSyntheticPlan(
            width, arena, bytes, arena, arena + 0x100000, okLayers,
            new[] { new[] { 0x1000, 1, 2 }, new[] { 0x1000 + 0x20900c - 4, 3, 4 } }, null);
        var parsed = WideRuntime.ParsePlan(boundaryPlan);
        Require(parsed.Edits.Count == 2 && parsed.Edits[0].SiteRva == 0x1000 && parsed.Edits[1].SiteRva == 0x20a008,
            "Boundary .text sites should parse cleanly");
        Require(parsed.Layers.Count == 1 && parsed.Layers[0].StockRva == 0x48f71b0,
            "Layer entry struct mismatch");
        ExpectInvalid(delegate { WideRuntime.VerifyPlanBytes(boundaryPlan); }, "unpinned synthetic plan");

        // 3. Out-of-bounds RVA sites must all fail closed.
        int[] badSites = { int.MinValue, -4, 0, 0x0fff, 0x1000 + 0x20900c - 3, 0x1000 + 0x20900c, 0x40000000, int.MaxValue };
        for (int i = 0; i < badSites.Length; i++)
        {
            int badSite = badSites[i];
            byte[] badPlan = BuildSyntheticPlan(
                width, arena, bytes, arena, arena + 0x100000, okLayers,
                new[] { new[] { badSite, 0, 0 } }, null);
            ExpectInvalid(delegate { WideRuntime.ParsePlan(badPlan); }, "OOB site 0x" + badSite.ToString("X"));
        }

        // Duplicate site RVA.
        byte[] dupSite = BuildSyntheticPlan(
            width, arena, bytes, arena, arena + 0x100000, okLayers,
            new[] { new[] { 0x2000, 1, 2 }, new[] { 0x2000, 1, 3 } }, null);
        ExpectInvalid(delegate { WideRuntime.ParsePlan(dupSite); }, "duplicate site RVA");

        // 4. Negative, zero, unaligned, and overflowing arena/bytes/count/edits.
        ExpectInvalid(delegate { WideRuntime.ParsePlan(BuildSyntheticPlan(width, 0, bytes, 0, 0, okLayers, new int[0][], null)); }, "zero arena");
        ExpectInvalid(delegate { WideRuntime.ParsePlan(BuildSyntheticPlan(width, -0x10000, bytes, -0x10000, -0x10000, okLayers, new int[0][], null)); }, "negative arena");
        ExpectInvalid(delegate { WideRuntime.ParsePlan(BuildSyntheticPlan(width, 0x1000, bytes, 0x1000, 0x2000, okLayers, new int[0][], null)); }, "arena overlaps .text");
        ExpectInvalid(delegate { WideRuntime.ParsePlan(BuildSyntheticPlan(width, arena + 1, bytes, arena + 1, arena + 2, okLayers, new int[0][], null)); }, "unaligned arena");
        ExpectInvalid(delegate { WideRuntime.ParsePlan(BuildSyntheticPlan(width, arena, 0, arena, arena, okLayers, new int[0][], null)); }, "zero bytes");
        ExpectInvalid(delegate { WideRuntime.ParsePlan(BuildSyntheticPlan(width, arena, -4096, arena, arena, okLayers, new int[0][], null)); }, "negative bytes");
        ExpectInvalid(delegate { WideRuntime.ParsePlan(BuildSyntheticPlan(width, 0x70000000, 0x20000000, 0x70000000, 0x70001000, new int[0][], new int[0][], null)); }, "arena+bytes 32-bit overflow");
        ExpectInvalid(delegate { WideRuntime.ParsePlan(BuildSyntheticPlan(width, arena, 0x40000001, arena, arena + 0x1000, new int[0][], new int[0][], null)); }, "bytes exceeds max arena cap");
        ExpectInvalid(delegate { WideRuntime.ParsePlan(BuildSyntheticPlan(width, arena, 0x10000, arena, arena + 0x1000, new int[0][], new int[0][], null)); }, "arena too small for coarse+neighbors");
        ExpectInvalid(delegate { WideRuntime.ParsePlan(BuildSyntheticPlan(width, arena, bytes, arena - 4, arena + 0x1000, okLayers, new int[0][], null)); }, "gridRva below arena");
        ExpectInvalid(delegate { WideRuntime.ParsePlan(BuildSyntheticPlan(width, arena, bytes, arena, arena + bytes, okLayers, new int[0][], null)); }, "scratchRva at arenaEnd");
        ExpectInvalid(delegate { WideRuntime.ParsePlan(BuildHeaderOnlyPlan(width, arena, bytes, arena, arena + 0x1000, -1, 0)); }, "negative count");
        ExpectInvalid(delegate { WideRuntime.ParsePlan(BuildHeaderOnlyPlan(width, arena, bytes, arena, arena + 0x1000, int.MaxValue, 0)); }, "huge count");
        ExpectInvalid(delegate { WideRuntime.ParsePlan(BuildHeaderOnlyPlan(width, arena, bytes, arena, arena + 0x1000, 0, -1)); }, "negative edits");
        ExpectInvalid(delegate { WideRuntime.ParsePlan(BuildHeaderOnlyPlan(width, arena, bytes, arena, arena + 0x1000, 0, int.MaxValue)); }, "huge edits");

        // Layer bounds & overflow checks.
        ExpectInvalid(delegate { WideRuntime.ParsePlan(BuildSyntheticPlan(width, arena, bytes, arena, arena + 0x1000, new[] { new[] { 0x48f71b0, arena + 0x2000, -1 } }, new int[0][], null)); }, "negative layer size");
        ExpectInvalid(delegate { WideRuntime.ParsePlan(BuildSyntheticPlan(width, arena, bytes, arena, arena + 0x1000, new[] { new[] { 0x48f71b0, arena + 0x2000, int.MaxValue } }, new int[0][], null)); }, "overflow layer size");
        ExpectInvalid(delegate { WideRuntime.ParsePlan(BuildSyntheticPlan(width, arena, bytes, arena, arena + 0x1000, new[] { new[] { 0x48f71b0, arena - 0x1000, 0x1000 } }, new int[0][], null)); }, "layer below arena");
        ExpectInvalid(delegate { WideRuntime.ParsePlan(BuildSyntheticPlan(width, arena, bytes, arena, arena + 0x1000, new[] { new[] { 0x48f71b0, arena + bytes - 0x1000, 0x2000 } }, new int[0][], null)); }, "layer past arena end");
        ExpectInvalid(delegate { WideRuntime.ParsePlan(BuildSyntheticPlan(width, arena, bytes, arena, arena + 0x1000, new[] { new[] { 0x48f71b0, arena + 0x2000, 0x1000 }, new[] { 0x48f71b0, arena + 0x4000, 0x1000 } }, new int[0][], null)); }, "duplicate layer stock RVA");

        // Trailing data and wrong width/magic.
        ExpectInvalid(delegate { WideRuntime.ParsePlan(BuildSyntheticPlan(width, arena, bytes, arena, arena + 0x1000, okLayers, new int[0][], new byte[] { 0xAA })); }, "trailing byte");
        ExpectInvalid(delegate { WideRuntime.ParsePlan(BuildSyntheticPlan(width == 1600 ? 3200 : 1600, arena, bytes, arena, arena + 0x1000, okLayers, new int[0][], null)); }, "wrong width");
        byte[] badMagic = (byte[])boundaryPlan.Clone();
        badMagic[0] ^= 1;
        ExpectInvalid(delegate { WideRuntime.ParsePlan(badMagic); }, "wrong magic");

        // 5. Real pinned plan files passed on command line with explicit minimum count enforcement.
        int acceptedCount = 0, rejectedCount = 0, requireAccepted = 0, requireRejected = 0;
        for (int i = 0; i < args.Length; i++)
        {
            string spec = args[i];
            if (spec.StartsWith("require-accepted:", StringComparison.Ordinal))
            {
                requireAccepted = int.Parse(spec.Substring("require-accepted:".Length));
            }
            else if (spec.StartsWith("require-rejected:", StringComparison.Ordinal))
            {
                requireRejected = int.Parse(spec.Substring("require-rejected:".Length));
            }
            else if (spec.StartsWith("accept:", StringComparison.Ordinal))
            {
                string path = spec.Substring("accept:".Length);
                var ok = WideRuntime.LoadVerifiedPlan(path);
                Require(ok.Width == width && ok.Edits.Count > 0, "valid pinned plan did not parse: " + path);
                acceptedCount++;

                // Tampering 1 bit anywhere in the pinned plan must fail closed on hash verification.
                byte[] tampered = File.ReadAllBytes(path);
                tampered[tampered.Length - 1] ^= 0x01;
                string tamperedPath = path + ".tampered";
                try
                {
                    File.WriteAllBytes(tamperedPath, tampered);
                    ExpectInvalid(delegate { WideRuntime.LoadVerifiedPlan(tamperedPath); }, "1-bit tampered plan " + path);
                }
                finally
                {
                    if (File.Exists(tamperedPath)) File.Delete(tamperedPath);
                }
            }
            else if (spec.StartsWith("reject:", StringComparison.Ordinal))
            {
                string path = spec.Substring("reject:".Length);
                ExpectInvalid(delegate { WideRuntime.LoadVerifiedPlan(path); }, "rejected plan " + path);
                rejectedCount++;
            }
        }
        Require(acceptedCount >= requireAccepted,
            "expected at least " + requireAccepted + " accepted real plans, got " + acceptedCount);
        Require(rejectedCount >= requireRejected,
            "expected at least " + requireRejected + " rejected real plans, got " + rejectedCount);

        Console.WriteLine("PASS: WideRuntime width={0} integrity, RVA/header bounds, and W^X restore/flush verified (accepted={1}, rejected={2}).",
            width, acceptedCount, rejectedCount);
        return 0;
    }
}
#elif TEST_PRIVATELOBBY
namespace Crusader.Game
{
    public static class GameBuild
    {
        public static void EnsureSupported() { }
    }
    public static class GameWorld
    {
        public const int MaxSeats = 8;
        internal static void CheckSeat(int seat)
        {
            if (seat < 1 || seat > MaxSeats) throw new ArgumentOutOfRangeException("seat");
        }
    }
}

public static class EngineInterface
{
    public static void ReceiveChore(int sender, byte[] data, int length) { }
}

internal static class TeamMatch
{
    internal const int Port = 37282;
    internal const int Protocol = 0x43415032;
}

internal static class PrivateLobbyHardeningChecks
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception("FAIL: " + message);
    }

    private static bool BytesEqual(byte[] a, byte[] b)
    {
        if (a == null || b == null || a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    private static bool ContainsSubsequence(byte[] haystack, byte[] needle)
    {
        if (needle.Length == 0 || haystack.Length < needle.Length) return false;
        for (int i = 0; i <= haystack.Length - needle.Length; i++)
        {
            bool match = true;
            for (int j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j]) { match = false; break; }
            }
            if (match) return true;
        }
        return false;
    }

    private static byte[] MakeMapHash(byte seed)
    {
        var hash = new byte[32];
        for (int i = 0; i < 32; i++) hash[i] = (byte)(seed + i * 7);
        return hash;
    }

    private static void WaitUntil(Func<bool> predicate, int timeoutMs, string description)
    {
        var watch = Stopwatch.StartNew();
        while (!predicate())
        {
            if (watch.ElapsedMilliseconds > timeoutMs)
                throw new TimeoutException("Timed out waiting for: " + description);
            Thread.Sleep(5);
        }
    }

    private static void TestConstantTimeEquals()
    {
        Require(DuelWire.ConstantTimeEquals(new byte[0], new byte[0]), "empty arrays should be equal");
        Require(!DuelWire.ConstantTimeEquals(null, new byte[0]), "null left must be false");
        Require(!DuelWire.ConstantTimeEquals(new byte[0], null), "null right must be false");
        Require(!DuelWire.ConstantTimeEquals(null, null), "both null must be false");

        byte[] a = Encoding.ASCII.GetBytes("0123456789abcdef0123456789abcdef");
        byte[] b = (byte[])a.Clone();
        Require(DuelWire.ConstantTimeEquals(a, b), "identical 32-byte arrays should be equal");

        foreach (int idx in new[] { 0, 15, 31 })
        {
            byte[] mutated = (byte[])a.Clone();
            mutated[idx] ^= 0x01;
            Require(!DuelWire.ConstantTimeEquals(a, mutated), "single-bit diff at " + idx + " must be false");
        }
        byte[] prefix = new byte[31];
        Buffer.BlockCopy(a, 0, prefix, 0, 31);
        Require(!DuelWire.ConstantTimeEquals(a, prefix), "different length prefix must be false");
    }

    private static void TestInviteCodeAndBindAddress()
    {
        byte[] map = MakeMapHash(1);
        using (var h1 = new PrivateLobby(true, "127.0.0.1", "", map, 0, 3, 20))
        using (var h2 = new PrivateLobby(true, "127.0.0.1", "", map, 0, 3, 20))
        {
            Require(h1.Code.Length == 32 && h2.Code.Length == 32, "host invite code must be 32 hex chars (128-bit)");
            Require(PrivateLobby.IsValidInviteCode(h1.Code) && PrivateLobby.IsValidInviteCode(h2.Code), "host invite codes must be valid hex");
            Require(h1.Code != h2.Code, "two host invite codes must differ");
        }

        Require(!PrivateLobby.IsValidInviteCode(""), "empty code invalid");
        Require(!PrivateLobby.IsValidInviteCode("0123456789a"), "11-char code invalid");
        Require(!PrivateLobby.IsValidInviteCode("zzzzzzzzzzzz"), "non-hex code invalid");
        Require(PrivateLobby.IsValidInviteCode("0123456789ab"), "12-char hex code valid");

        Require(PrivateLobby.ResolveBindAddress("").Equals(IPAddress.Any), "blank bind must default to IPAddress.Any");
        Require(PrivateLobby.ResolveBindAddress("127.0.0.1").Equals(IPAddress.Loopback), "127.0.0.1 bind must resolve to Loopback");
        bool badBindThrew = false;
        try { PrivateLobby.ResolveBindAddress("not-an-ip"); } catch (IOException) { badBindThrew = true; }
        Require(badBindThrew, "invalid bind address must throw IOException");
        bool ipv6BindThrew = false;
        try { PrivateLobby.ResolveBindAddress("::1"); } catch (IOException) { ipv6BindThrew = true; }
        Require(ipv6BindThrew, "IPv6 bind address must throw IOException");

        // Live host bound explicitly to 127.0.0.1 must NOT bind 0.0.0.0.
        using (var host = new PrivateLobby(true, "127.0.0.1", "", map, 0, 3, 20))
        {
            host.Begin();
            Require(host.WaitUntilListening(3000), "host did not start listening");
            Require(host.BoundEndPoint.Address.Equals(IPAddress.Loopback), "host must bind explicit loopback interface");
            Require(host.BoundPort > 0, "ephemeral bound port must be > 0");
        }

        // Live host with invalid bind address must fail closed.
        using (var badHost = new PrivateLobby(true, "999.999.999.999", "", map, 0, 3, 20))
        {
            badHost.Begin();
            WaitUntil(delegate { return badHost.Closed; }, 3000, "invalid bind host closed");
            Require(!badHost.Ready && badHost.Status.Length > 0, "invalid bind host must report error and close");
        }
    }

    private static void TestIndependentFrameHmacFormatAndTamper()
    {
        byte[] sendKey = new byte[32];
        byte[] recvKey = new byte[32];
        for (int i = 0; i < 32; i++) { sendKey[i] = (byte)(i + 1); recvKey[i] = (byte)(i + 101); }

        byte[] payload = Encoding.ASCII.GetBytes("order-batch-payload-test-12345");
        byte[] wireBytes;
        using (var ms = new MemoryStream())
        using (var writerStream = new DuelFrameStream(ms))
        {
            writerStream.EnableAuthentication(sendKey, recvKey);
            writerStream.Write(payload, 0, payload.Length);
            writerStream.Flush();
            wireBytes = ms.ToArray();
        }

        // Independently recompute expected wire frame: [4-byte LE len][payload][32-byte HMAC(key, seqLE(0)||lenLE||payload)].
        Require(wireBytes.Length == 4 + payload.Length + 32, "unexpected authenticated frame length");
        byte[] macInput = new byte[8 + 4 + payload.Length];
        macInput[8] = (byte)(payload.Length & 0xff);
        macInput[9] = (byte)((payload.Length >> 8) & 0xff);
        macInput[10] = (byte)((payload.Length >> 16) & 0xff);
        macInput[11] = (byte)((payload.Length >> 24) & 0xff);
        Buffer.BlockCopy(payload, 0, macInput, 12, payload.Length);
        byte[] expectedTag;
        using (var h = new HMACSHA256(sendKey)) expectedTag = h.ComputeHash(macInput);
        byte[] actualTag = new byte[32];
        Buffer.BlockCopy(wireBytes, 4 + payload.Length, actualTag, 0, 32);
        Require(BytesEqual(expectedTag, actualTag), "frame HMAC tag did not match independent HMAC-SHA256");

        // Valid decode succeeds.
        using (var ms = new MemoryStream(wireBytes))
        using (var readerStream = new DuelFrameStream(ms))
        {
            readerStream.EnableAuthentication(recvKey, sendKey);
            var outBuf = new byte[payload.Length];
            int n = readerStream.Read(outBuf, 0, outBuf.Length);
            Require(n == payload.Length && BytesEqual(outBuf, payload), "valid authenticated frame decode failed");
        }

        // Payload bit flip must fail with InvalidDataException.
        byte[] tamperedPayload = (byte[])wireBytes.Clone();
        tamperedPayload[4 + 3] ^= 0x80;
        bool payloadRejected = false;
        using (var ms = new MemoryStream(tamperedPayload))
        using (var readerStream = new DuelFrameStream(ms))
        {
            readerStream.EnableAuthentication(recvKey, sendKey);
            try { readerStream.Read(new byte[payload.Length], 0, payload.Length); }
            catch (InvalidDataException) { payloadRejected = true; }
        }
        Require(payloadRejected, "tampered frame payload must be rejected");

        // Tag bit flip must fail with InvalidDataException.
        byte[] tamperedTag = (byte[])wireBytes.Clone();
        tamperedTag[tamperedTag.Length - 1] ^= 0x01;
        bool tagRejected = false;
        using (var ms = new MemoryStream(tamperedTag))
        using (var readerStream = new DuelFrameStream(ms))
        {
            readerStream.EnableAuthentication(recvKey, sendKey);
            try { readerStream.Read(new byte[payload.Length], 0, payload.Length); }
            catch (InvalidDataException) { tagRejected = true; }
        }
        Require(tagRejected, "tampered frame HMAC tag must be rejected");

        // Replay of frame #0 as frame #1 must fail with InvalidDataException (sequence mismatch).
        byte[] replayed = new byte[wireBytes.Length * 2];
        Buffer.BlockCopy(wireBytes, 0, replayed, 0, wireBytes.Length);
        Buffer.BlockCopy(wireBytes, 0, replayed, wireBytes.Length, wireBytes.Length);
        bool replayRejected = false;
        using (var ms = new MemoryStream(replayed))
        using (var readerStream = new DuelFrameStream(ms))
        {
            readerStream.EnableAuthentication(recvKey, sendKey);
            var first = new byte[payload.Length];
            Require(readerStream.Read(first, 0, first.Length) == payload.Length, "first frame must read");
            try { readerStream.Read(new byte[payload.Length], 0, payload.Length); }
            catch (InvalidDataException) { replayRejected = true; }
        }
        Require(replayRejected, "replayed frame must be rejected via sequence number");

        // Reflection back to sender (wrong directional key) must fail with InvalidDataException.
        bool reflectionRejected = false;
        using (var ms = new MemoryStream(wireBytes))
        using (var senderAsReader = new DuelFrameStream(ms))
        {
            senderAsReader.EnableAuthentication(sendKey, recvKey);
            try { senderAsReader.Read(new byte[payload.Length], 0, payload.Length); }
            catch (InvalidDataException) { reflectionRejected = true; }
        }
        Require(reflectionRejected, "reflected frame must be rejected by directional MAC key");

        // Invalid frame sizes (0, -1, MaxFramePayload + 1) must fail before allocation.
        foreach (int badLen in new[] { 0, -1, DuelWire.MaxFramePayload + 1 })
        {
            byte[] badHeader = BitConverter.GetBytes(badLen);
            bool badLenRejected = false;
            using (var ms = new MemoryStream(badHeader))
            using (var readerStream = new DuelFrameStream(ms))
            {
                readerStream.EnableAuthentication(recvKey, sendKey);
                try { readerStream.Read(new byte[16], 0, 16); }
                catch (InvalidDataException) { badLenRejected = true; }
            }
            Require(badLenRejected, "invalid frame length " + badLen + " must be rejected");
        }

        // Truncated frame must throw EndOfStreamException.
        byte[] truncated = new byte[wireBytes.Length - 5];
        Buffer.BlockCopy(wireBytes, 0, truncated, 0, truncated.Length);
        bool truncRejected = false;
        using (var ms = new MemoryStream(truncated))
        using (var readerStream = new DuelFrameStream(ms))
        {
            readerStream.EnableAuthentication(recvKey, sendKey);
            try { readerStream.Read(new byte[payload.Length], 0, payload.Length); }
            catch (EndOfStreamException) { truncRejected = true; }
        }
        Require(truncRejected, "truncated authenticated frame must throw EndOfStreamException");

        // Underlying stream write failure inside EmitFrame must propagate IOException after BeforeInnerWrite runs.
        bool beforeWriteCalled = false;
        bool writeFailed = false;
        using (var faulting = new FaultingWriteStream())
        using (var writerStream = new DuelFrameStream(faulting))
        {
            writerStream.EnableAuthentication(sendKey, recvKey);
            writerStream.BeforeInnerWrite = delegate { beforeWriteCalled = true; };
            writerStream.Write(payload, 0, payload.Length);
            try { writerStream.Flush(); }
            catch (IOException) { writeFailed = true; }
        }
        Require(beforeWriteCalled && writeFailed,
            "DuelFrameStream.EmitFrame must invoke BeforeInnerWrite and propagate underlying inner.Write IOException");
    }

    private sealed class FaultingWriteStream : Stream
    {
        public override bool CanRead { get { return false; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return true; } }
        public override long Length { get { throw new NotSupportedException(); } }
        public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
        public override void SetLength(long value) { throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new IOException("simulated underlying stream write failure");
        }
    }

    private static byte[] MakeNativeOrderBuffer(byte destination, byte[] payload)
    {
        var buf = new byte[5 + payload.Length + 4];
        byte[] lenBytes = BitConverter.GetBytes(payload.Length);
        Buffer.BlockCopy(lenBytes, 0, buf, 0, 4);
        buf[4] = destination;
        Buffer.BlockCopy(payload, 0, buf, 5, payload.Length);
        byte[] sentinel = BitConverter.GetBytes(-1);
        Buffer.BlockCopy(sentinel, 0, buf, 5 + payload.Length, 4);
        return buf;
    }

    private static void TestHandshakeOrderBatchAndNoPlaintextSecret()
    {
        byte[] map = MakeMapHash(7);
        using (var host = new PrivateLobby(true, "127.0.0.1", "", map, 0, 3, 20))
        {
            host.Begin();
            Require(host.WaitUntilListening(3000), "host did not bind");

            var proxy = new TcpListener(IPAddress.Loopback, 0);
            proxy.Start(1);
            int proxyPort = ((IPEndPoint)proxy.LocalEndpoint).Port;
            var captured = new MemoryStream();
            var capLock = new object();
            int tamperByteCountdown = -1;
            TcpClient proxyIn = null, proxyOut = null;

            var proxyThread = new Thread((ThreadStart)delegate
            {
                try
                {
                    proxyIn = proxy.AcceptTcpClient();
                    proxyOut = new TcpClient();
                    proxyOut.Connect(IPAddress.Loopback, host.BoundPort);
                    var sIn = proxyIn.GetStream();
                    var sOut = proxyOut.GetStream();
                    Action<Stream, Stream, bool> pump = delegate(Stream src, Stream dst, bool isHostToGuest)
                    {
                        var buf = new byte[65536];
                        try
                        {
                            for (;;)
                            {
                                int n = src.Read(buf, 0, buf.Length);
                                if (n <= 0) break;
                                lock (capLock) { if (captured.Length < 4096) captured.Write(buf, 0, n); }
                                if (isHostToGuest)
                                {
                                    // Target a known frame byte regardless of how TCP splits reads.
                                    int remaining = Thread.VolatileRead(ref tamperByteCountdown);
                                    if (remaining >= 0)
                                    {
                                        if (remaining < n)
                                        {
                                            buf[remaining] ^= 0x40;
                                            Interlocked.Exchange(ref tamperByteCountdown, -1);
                                        }
                                        else
                                        {
                                            Interlocked.Exchange(ref tamperByteCountdown, remaining - n);
                                        }
                                    }
                                }
                                dst.Write(buf, 0, n);
                                dst.Flush();
                            }
                        }
                        catch { }
                    };
                    var t1 = new Thread((ThreadStart)delegate { pump(sIn, sOut, false); }) { IsBackground = true };
                    var t2 = new Thread((ThreadStart)delegate { pump(sOut, sIn, true); }) { IsBackground = true };
                    t1.Start(); t2.Start();
                    t1.Join(5000); t2.Join(5000);
                }
                catch { }
                finally
                {
                    proxy.Stop();
                    if (proxyIn != null) try { proxyIn.Close(); } catch { }
                    if (proxyOut != null) try { proxyOut.Close(); } catch { }
                }
            }) { IsBackground = true };
            proxyThread.Start();

            using (var guest = new PrivateLobby(false, "127.0.0.1", host.Code, map, proxyPort, 3, 20))
            {
                guest.Begin();
                WaitUntil(delegate { return host.Ready && guest.Ready; }, 5000, "host and guest handshake ready");

                byte[] wireTranscript;
                lock (capLock) { wireTranscript = captured.ToArray(); }
                byte[] secretBytes = Encoding.ASCII.GetBytes(host.Code);
                Require(!ContainsSubsequence(wireTranscript, secretBytes),
                    "invite secret must NEVER appear in plaintext on the TCP handshake");

                using (var hostWire = host.Take())
                using (var guestWire = guest.Take())
                {
                    Require(hostWire != null && guestWire != null, "Take() must return live wires");
                    Require(hostWire.IsAuthenticated && guestWire.IsAuthenticated, "wires must have frame authentication active");

                    // 1. Primitive seed/protocol exchange (like TeamGame).
                    hostWire.Output.Write(12345678);
                    hostWire.Output.Flush();
                    Require(guestWire.Input.ReadInt32() == 12345678, "authenticated seed exchange failed");

                    guestWire.Output.Write(TeamMatch.Protocol);
                    guestWire.Output.Flush();
                    Require(hostWire.Input.ReadInt32() == TeamMatch.Protocol, "authenticated protocol ack failed");

                    // 2. Real OrderBatch.Pack -> DuelWire -> OrderBatch.Validate -> OrderBatch.Dispatch roundtrip.
                    byte[] expectedOrder = new byte[] { 0x19, 0x04, 0x77, 0x2A, 0x9F };
                    byte[] packedHost = Crusader.Online.OrderBatch.Pack(MakeNativeOrderBuffer(0, expectedOrder));
                    byte[] packedEmpty = Crusader.Online.OrderBatch.Pack(BitConverter.GetBytes(-1));
                    hostWire.WriteBlock(packedHost);
                    hostWire.WriteBlock(packedEmpty);
                    hostWire.Output.Flush();

                    byte[] receivedHost = guestWire.ReadBlock();
                    byte[] receivedEmpty = guestWire.ReadBlock();
                    Crusader.Online.OrderBatch.Validate(receivedHost);
                    Crusader.Online.OrderBatch.Validate(receivedEmpty);
                    var dispatched = new List<byte[]>();
                    Crusader.Online.OrderBatch.Dispatch(receivedHost, 1, 3, delegate(int sender, byte[] data)
                    {
                        Require(sender == 1, "unexpected order sender seat");
                        dispatched.Add(data);
                    });
                    Require(dispatched.Count == 1 && BytesEqual(dispatched[0], expectedOrder),
                        "authenticated OrderBatch dispatch mismatch");

                    // 3. Large multi-chunk block (> 256 KiB MaxFramePayload) in reverse direction.
                    var large = new byte[300 * 1024];
                    for (int i = 0; i < large.Length; i++) large[i] = (byte)((i * 31) & 0xff);
                    guestWire.WriteBlock(large);
                    guestWire.Output.Flush();
                    Require(BytesEqual(hostWire.ReadBlock(), large), "multi-chunk authenticated block roundtrip failed");

                    // 4. Live MITM bit-flip at known payload byte #5 of next OrderBatch frame regardless of TCP chunking.
                    Interlocked.Exchange(ref tamperByteCountdown, 5);
                    hostWire.WriteBlock(packedHost);
                    hostWire.Output.Flush();
                    bool liveTamperRejected = false;
                    try { guestWire.ReadBlock(); }
                    catch (InvalidDataException) { liveTamperRejected = true; }
                    Require(Thread.VolatileRead(ref tamperByteCountdown) == -1,
                        "live MITM tamper fixture must flip target byte regardless of TCP chunk boundaries");
                    Require(liveTamperRejected, "live MITM frame tampering over TCP must throw InvalidDataException");
                }
            }
        }
    }

    private static void TestMutualAuthRejectsSpoofedHost()
    {
        byte[] map = MakeMapHash(19);
        var rogue = new TcpListener(IPAddress.Loopback, 0);
        rogue.Start(1);
        int port = ((IPEndPoint)rogue.LocalEndpoint).Port;
        var rogueThread = new Thread((ThreadStart)delegate
        {
            try
            {
                using (var client = rogue.AcceptTcpClient())
                using (var wire = new DuelWire(client))
                {
                    wire.Output.Write(TeamMatch.Protocol);
                    wire.Output.Write(PrivateLobby.HandshakeVersion);
                    wire.Output.Write(new byte[PrivateLobby.NonceSize]);
                    wire.Output.Flush();
                    wire.Input.ReadInt32();
                    wire.Input.ReadByte();
                    DuelWire.ReadExact(wire.Input, PrivateLobby.NonceSize);
                    DuelWire.ReadExact(wire.Input, DuelWire.MacSize);
                    wire.Output.Write(true);
                    wire.Output.Write(new byte[DuelWire.MacSize]);
                    wire.Output.Flush();
                }
            }
            catch { }
            finally { rogue.Stop(); }
        }) { IsBackground = true };
        rogueThread.Start();

        using (var guest = new PrivateLobby(false, "127.0.0.1", "0123456789abcdef0123456789abcdef", map, port, 3, 20))
        {
            guest.Begin();
            WaitUntil(delegate { return guest.Closed; }, 4000, "guest rejects spoofed host");
            Require(!guest.Ready, "guest must reject spoofed host with invalid server proof");
        }
        rogueThread.Join(2000);
    }

    private static void TestOverallHandshakeDeadlineBlocksTrickleAttacker()
    {
        byte[] map = MakeMapHash(51);
        using (var host = new PrivateLobby(true, "127.0.0.1", "", map, 0, 5, 20, 500, 250))
        {
            host.Begin();
            Require(host.WaitUntilListening(3000), "deadline host did not bind");
            var sw = Stopwatch.StartNew();
            using (var trickle = new TcpClient())
            {
                trickle.Connect(IPAddress.Loopback, host.BoundPort);
                var stream = trickle.GetStream();
                // Read ServerHello (4 + 1 + 32 = 37 bytes), then trickle 1 byte every 70ms.
                var hello = new byte[37];
                int got = 0;
                while (got < hello.Length)
                {
                    int n = stream.Read(hello, got, hello.Length - got);
                    if (n <= 0) break;
                    got += n;
                }
                Require(got == 37, "trickle client did not receive ServerHello");
                try
                {
                    for (int i = 0; i < 69; i++)
                    {
                        Thread.Sleep(70);
                        stream.WriteByte(0x41);
                        stream.Flush();
                        if (host.FailedHandshakes >= 1) break;
                    }
                }
                catch (IOException) { }
                catch (SocketException) { }
            }
            WaitUntil(delegate { return host.FailedHandshakes >= 1; }, 2000, "trickle handshake aborted at overall deadline");
            sw.Stop();
            // Without an overall deadline, 69 * 70ms = 4830ms would keep the handshake open far past 250ms.
            Require(sw.ElapsedMilliseconds < 1500,
                "overall handshake deadline failed to abort trickle attacker quickly: " + sw.ElapsedMilliseconds + "ms");
        }
    }

    private static void TestConcurrentStallingPeerDoesNotBlockInvitedPeer()
    {
        byte[] map = MakeMapHash(73);
        using (var host = new PrivateLobby(true, "127.0.0.1", "", map, 0, 3, 20, 500, 3000))
        {
            host.Begin();
            Require(host.WaitUntilListening(3000), "concurrency host did not bind");

            // Attacker connects from distinct loopback IP 127.0.0.2 and stalls completely.
            using (var staller = new TcpClient(new IPEndPoint(IPAddress.Parse("127.0.0.2"), 0)))
            {
                staller.Connect(IPAddress.Loopback, host.BoundPort);
                // A second simultaneous connection from the same stalling IP must be rate-limited immediately.
                using (var dupStaller = new TcpClient(new IPEndPoint(IPAddress.Parse("127.0.0.2"), 0)))
                {
                    dupStaller.Connect(IPAddress.Loopback, host.BoundPort);
                    WaitUntil(delegate { return host.RejectedByRateLimit >= 1; }, 2000, "duplicate concurrent IP rejected");
                }

                // Invited peer connects from 127.0.0.1 while staller sits idle on 127.0.0.2 (3000ms deadline).
                var sw = Stopwatch.StartNew();
                using (var guest = new PrivateLobby(false, "127.0.0.1", host.Code, map, host.BoundPort, 3, 20, 500, 3000))
                {
                    guest.Begin();
                    WaitUntil(delegate { return host.Ready && guest.Ready; }, 1500, "invited peer authenticated alongside staller");
                    sw.Stop();
                    Require(sw.ElapsedMilliseconds < 1500,
                        "stalling peer head-of-line blocked invited peer: " + sw.ElapsedMilliseconds + "ms");
                    using (var hw = host.Take())
                    using (var gw = guest.Take())
                    {
                        Require(hw != null && gw != null && hw.IsAuthenticated && gw.IsAuthenticated,
                            "concurrent invited peer did not obtain authenticated wires");
                    }
                }
            }
        }
    }

    private static void TestPerIpQuarantinePreservesInvitedPeerAndRecovers()
    {
        byte[] map = MakeMapHash(91);
        byte[] wrongMap = (byte[])map.Clone();
        wrongMap[0] ^= 0x01;
        var attackerIp = IPAddress.Parse("127.0.0.2");

        // 1. Rogue peer on 127.0.0.2 hits per-IP failure cap (3) -> quarantined, while invited peer on 127.0.0.1 still succeeds.
        using (var host = new PrivateLobby(true, "127.0.0.1", "", map, 0, 3, 30, 5000, 1500))
        {
            host.Begin();
            Require(host.WaitUntilListening(3000), "quarantine host did not bind");
            int port = host.BoundPort;

            for (int attempt = 1; attempt <= 3; attempt++)
            {
                using (var rogue = new TcpClient(new IPEndPoint(attackerIp, 0)))
                {
                    rogue.Connect(IPAddress.Loopback, port);
                    rogue.Close();
                }
                int expected = attempt;
                WaitUntil(delegate { return host.FailedHandshakes >= expected; }, 2000, "rogue failure " + expected);
                if (attempt < 3)
                {
                    // Immediate retry during per-IP backoff window must be rejected without running a handshake.
                    int beforeReject = host.RejectedByRateLimit;
                    using (var spam = new TcpClient(new IPEndPoint(attackerIp, 0)))
                    {
                        spam.Connect(IPAddress.Loopback, port);
                        WaitUntil(delegate { return host.RejectedByRateLimit > beforeReject; }, 1000, "backoff rejection " + attempt);
                    }
                    // Wait out per-IP exponential backoff (30ms for attempt 1, 60ms for attempt 2) to trigger next attempt.
                    Thread.Sleep(attempt == 1 ? 50 : 90);
                }
            }

            // Rogue IP is now quarantined for 5000ms: a 4th attempt is dropped immediately without incrementing FailedHandshakes.
            int rejectedBefore = host.RejectedByRateLimit;
            using (var blocked = new TcpClient(new IPEndPoint(attackerIp, 0)))
            {
                blocked.Connect(IPAddress.Loopback, port);
                WaitUntil(delegate { return host.RejectedByRateLimit > rejectedBefore; }, 1000, "quarantined IP rejected");
            }
            Require(host.FailedHandshakes == 3, "quarantined IP must not execute further handshakes");
            Require(!host.Closed, "quarantining a rogue IP must NOT shut down the lobby for the invited peer");

            // Legitimate invited peer on 127.0.0.1 connects immediately while 127.0.0.2 is quarantined.
            using (var guest = new PrivateLobby(false, "127.0.0.1", host.Code, map, port, 3, 20, 500, 1500))
            {
                guest.Begin();
                WaitUntil(delegate { return host.Ready && guest.Ready; }, 3000, "invited peer accepted during rogue quarantine");
                using (var hw = host.Take())
                using (var gw = guest.Take())
                {
                    Require(hw != null && gw != null && hw.IsAuthenticated && gw.IsAuthenticated,
                        "invited peer must succeed while rogue IP is quarantined");
                }
            }
        }

        // 2. Same-IP cooldown recovery: 127.0.0.1 fails twice (wrong code + wrong map) -> quarantined -> recovers after peerBlockMs.
        using (var host2 = new PrivateLobby(true, "127.0.0.1", "", map, 0, 2, 25, 180, 1500))
        {
            host2.Begin();
            Require(host2.WaitUntilListening(3000), "recovery host did not bind");
            int port = host2.BoundPort;

            char flipped = host2.Code[0] == '0' ? '1' : '0';
            string wrongCode = flipped + host2.Code.Substring(1);
            using (var g1 = new PrivateLobby(false, "127.0.0.1", wrongCode, map, port, 2, 20, 180, 1500))
            {
                g1.Begin();
                WaitUntil(delegate { return g1.Closed; }, 3000, "wrong-code guest closed");
                Require(!g1.Ready, "wrong-code guest must fail");
            }
            WaitUntil(delegate { return host2.FailedHandshakes >= 1; }, 2000, "recovery failure 1");
            Thread.Sleep(45); // Wait past 25ms first backoff.

            using (var g2 = new PrivateLobby(false, "127.0.0.1", host2.Code, wrongMap, port, 2, 20, 180, 1500))
            {
                g2.Begin();
                WaitUntil(delegate { return g2.Closed; }, 3000, "wrong-map guest closed");
                Require(!g2.Ready, "wrong-map guest must fail");
            }
            WaitUntil(delegate { return host2.FailedHandshakes >= 2; }, 2000, "recovery failure 2");

            // Immediate retry during 180ms quarantine is rejected.
            int beforeQuarantine = host2.RejectedByRateLimit;
            using (var c3 = new TcpClient())
            {
                c3.Connect(IPAddress.Loopback, port);
                WaitUntil(delegate { return host2.RejectedByRateLimit > beforeQuarantine; }, 1000, "same-IP quarantine active");
            }

            // After cooldown expires, legitimate invited peer from 127.0.0.1 recovers and authenticates!
            Thread.Sleep(240);
            using (var gRecover = new PrivateLobby(false, "127.0.0.1", host2.Code, map, port, 2, 20, 180, 1500))
            {
                gRecover.Begin();
                WaitUntil(delegate { return host2.Ready && gRecover.Ready; }, 3000, "same-IP recovery after cooldown");
                using (var hw = host2.Take())
                using (var gw = gRecover.Take())
                {
                    Require(hw != null && gw != null && hw.IsAuthenticated && gw.IsAuthenticated,
                        "lobby must recover after peerBlockMs cooldown");
                }
            }
        }
    }

    private static TcpListener StartRelay(IPAddress upstreamBindIp, int hostPort, ManualResetEvent clientAuthReady, ManualResetEvent releaseClientAuth, out Thread relayThread)
    {
        var relay = new TcpListener(IPAddress.Loopback, 0);
        relay.Start(1);
        relayThread = new Thread((ThreadStart)delegate
        {
            TcpClient inbound = null, outbound = null;
            try
            {
                inbound = relay.AcceptTcpClient();
                outbound = new TcpClient(new IPEndPoint(upstreamBindIp, 0));
                outbound.Connect(IPAddress.Loopback, hostPort);
                var sIn = inbound.GetStream();
                var sOut = outbound.GetStream();

                // Forward ServerHello (37 bytes), hold ClientAuth (69 bytes) until barrier releases, then pump both directions.
                Action<Stream, Stream, byte[], int> readExact = delegate(Stream s, Stream dst, byte[] b, int count)
                {
                    int off = 0;
                    while (off < count)
                    {
                        int n = s.Read(b, off, count - off);
                        if (n <= 0) throw new EndOfStreamException();
                        off += n;
                    }
                    if (dst != null) { dst.Write(b, 0, count); dst.Flush(); }
                };

                var hello = new byte[37];
                readExact(sOut, sIn, hello, hello.Length);
                var auth = new byte[69];
                readExact(sIn, null, auth, auth.Length);
                if (clientAuthReady != null) clientAuthReady.Set();
                if (releaseClientAuth != null) releaseClientAuth.WaitOne(5000);
                sOut.Write(auth, 0, auth.Length);
                sOut.Flush();

                Action<Stream, Stream> pump = delegate(Stream src, Stream dst)
                {
                    var buf = new byte[4096];
                    try
                    {
                        for (;;)
                        {
                            int n = src.Read(buf, 0, buf.Length);
                            if (n <= 0) break;
                            dst.Write(buf, 0, n);
                            dst.Flush();
                        }
                    }
                    catch { }
                };
                var t1 = new Thread((ThreadStart)delegate { pump(sIn, sOut); }) { IsBackground = true };
                var t2 = new Thread((ThreadStart)delegate { pump(sOut, sIn); }) { IsBackground = true };
                t1.Start(); t2.Start();
                t1.Join(4000); t2.Join(4000);
            }
            catch { }
            finally
            {
                relay.Stop();
                if (inbound != null) try { inbound.Close(); } catch { }
                if (outbound != null) try { outbound.Close(); } catch { }
            }
        }) { IsBackground = true };
        relayThread.Start();
        return relay;
    }

    private static void TestConcurrentValidJoinsSelectExactlyOne()
    {
        byte[] map = MakeMapHash(103);

        // 1. Two concurrent valid guests from distinct loopback IPs synchronized at a barrier:
        //    exactly one guest becomes Ready and exchanges authenticated frames with host;
        //    the losing guest receives false and finishes with Ready == false && Closed == true.
        using (var host = new PrivateLobby(true, "127.0.0.1", "", map, 0, 5, 20, 500, 3000))
        using (var ready1 = new ManualResetEvent(false))
        using (var ready2 = new ManualResetEvent(false))
        using (var releaseBoth = new ManualResetEvent(false))
        {
            host.Begin();
            Require(host.WaitUntilListening(3000), "concurrent-join host did not bind");

            Thread rt1, rt2;
            var relay1 = StartRelay(IPAddress.Parse("127.0.0.1"), host.BoundPort, ready1, releaseBoth, out rt1);
            var relay2 = StartRelay(IPAddress.Parse("127.0.0.2"), host.BoundPort, ready2, releaseBoth, out rt2);
            int port1 = ((IPEndPoint)relay1.LocalEndpoint).Port;
            int port2 = ((IPEndPoint)relay2.LocalEndpoint).Port;

            using (var g1 = new PrivateLobby(false, "127.0.0.1", host.Code, map, port1, 5, 20, 500, 3000))
            using (var g2 = new PrivateLobby(false, "127.0.0.1", host.Code, map, port2, 5, 20, 500, 3000))
            {
                g1.Begin();
                g2.Begin();
                Require(ready1.WaitOne(3000) && ready2.WaitOne(3000), "both concurrent valid guests did not reach ClientAuth barrier");
                releaseBoth.Set();

                WaitUntil(delegate { return host.Ready && (g1.Ready || g1.Closed) && (g2.Ready || g2.Closed); },
                    4000, "concurrent valid joins did not resolve");

                Require(g1.Ready ^ g2.Ready,
                    "exactly one concurrent valid guest must become Ready (g1=" + g1.Ready + ", g2=" + g2.Ready + ")");
                var winner = g1.Ready ? g1 : g2;
                var loser = g1.Ready ? g2 : g1;
                Require(!loser.Ready && loser.Closed, "losing concurrent guest must fail cleanly and close");

                using (var hw = host.Take())
                using (var gw = winner.Take())
                {
                    Require(hw != null && gw != null && hw.IsAuthenticated && gw.IsAuthenticated,
                        "host and winning concurrent guest must obtain authenticated wires");
                    byte[] msg = Encoding.ASCII.GetBytes("winner-authenticated-payload");
                    hw.WriteBlock(msg);
                    hw.Output.Flush();
                    Require(BytesEqual(gw.ReadBlock(), msg), "winning concurrent guest wire roundtrip failed");
                }
            }
            rt1.Join(2000);
            rt2.Join(2000);
        }

        // 2. Deterministic reservation contention + reservation release on ack failure.
        using (var host = new PrivateLobby(true, "127.0.0.1", "", map, 0, 5, 20, 500, 3000))
        using (var ackEntered = new ManualResetEvent(false))
        using (var ackRelease = new ManualResetEvent(false))
        {
            int ackCalls = 0;
            host.BeforeSendServerAck = delegate
            {
                if (Interlocked.Increment(ref ackCalls) == 1)
                {
                    ackEntered.Set();
                    ackRelease.WaitOne(3000);
                    throw new IOException("simulated reply failure after reservation");
                }
            };
            host.Begin();
            Require(host.WaitUntilListening(3000), "reservation-release host did not bind");

            Thread rt2;
            var relay2 = StartRelay(IPAddress.Parse("127.0.0.2"), host.BoundPort, null, null, out rt2);
            int port2 = ((IPEndPoint)relay2.LocalEndpoint).Port;

            using (var g1 = new PrivateLobby(false, "127.0.0.1", host.Code, map, host.BoundPort, 5, 20, 500, 3000))
            using (var g2 = new PrivateLobby(false, "127.0.0.1", host.Code, map, port2, 5, 20, 500, 3000))
            {
                g1.Begin();
                Require(ackEntered.WaitOne(3000), "first valid guest did not reserve match slot");

                // While g1 holds the reservation (before host sends ack), g2 with a valid invite must be rejected immediately.
                g2.Begin();
                WaitUntil(delegate { return g2.Closed; }, 3000, "second guest rejected while first holds reservation");
                Require(!g2.Ready, "second guest must NOT become Ready while first guest holds reservation");

                // Now let g1's ack fail -> host must release the reservation so a third valid guest can succeed!
                ackRelease.Set();
                WaitUntil(delegate { return g1.Closed; }, 3000, "first guest closed after simulated ack failure");
                Require(!g1.Ready && !host.Ready && !host.Closed, "host must stay open after releasing failed reservation");

                Thread rt3;
                var relay3 = StartRelay(IPAddress.Parse("127.0.0.3"), host.BoundPort, null, null, out rt3);
                int port3 = ((IPEndPoint)relay3.LocalEndpoint).Port;
                using (var g3 = new PrivateLobby(false, "127.0.0.1", host.Code, map, port3, 5, 20, 500, 3000))
                {
                    g3.Begin();
                    WaitUntil(delegate { return host.Ready && g3.Ready; }, 3000, "third guest succeeded after reservation release");
                    using (var hw = host.Take())
                    using (var gw = g3.Take())
                    {
                        Require(hw != null && gw != null && hw.IsAuthenticated && gw.IsAuthenticated,
                            "guest after released reservation must get authenticated wire");
                    }
                }
                rt3.Join(2000);
            }
            rt2.Join(2000);
        }
    }

    private static void TestGlobalCooldownCeilingAndBoundaries()
    {
        // 1. Verify ComputeGlobalCooldownMs enforces BOTH <= MaxBackoffMs AND strictly < handshakeDeadlineMs / 2.0.
        int defaultCd = PrivateLobby.ComputeGlobalCooldownMs(
            PrivateLobby.DefaultBaseBackoffMs,
            PrivateLobby.DefaultPeerBlockMs,
            PrivateLobby.DefaultHandshakeDeadlineMs);
        Require(defaultCd == 2999,
            "default global cooldown must be 2999ms (< 6000/2 and <= MaxBackoffMs), got " + defaultCd);
        Require(2L * defaultCd < PrivateLobby.DefaultHandshakeDeadlineMs && defaultCd <= PrivateLobby.MaxBackoffMs,
            "default global cooldown violated bounds: " + defaultCd);

        // baseBackoffMs exceeding MaxBackoffMs must still be capped by both MaxBackoffMs and < deadline/2.
        Require(PrivateLobby.ComputeGlobalCooldownMs(5000, 100, 20000) == PrivateLobby.MaxBackoffMs,
            "baseBackoffMs > MaxBackoffMs must cap at MaxBackoffMs (4000)");
        Require(PrivateLobby.ComputeGlobalCooldownMs(5000, 0, 6000) == 2999,
            "baseBackoffMs > MaxBackoffMs with 6000ms deadline must cap at 2999ms");
        Require(PrivateLobby.ComputeGlobalCooldownMs(5000, 30000, 20000) == PrivateLobby.MaxBackoffMs,
            "both large baseBackoffMs and peerBlockMs must cap at MaxBackoffMs (4000)");

        // Boundaries around 2 * MaxBackoffMs = 8000ms.
        Require(PrivateLobby.ComputeGlobalCooldownMs(250, 30000, 8000) == 3999,
            "deadline=8000ms must cap strictly below 4000ms at 3999ms");
        Require(PrivateLobby.ComputeGlobalCooldownMs(250, 30000, 8001) == 4000,
            "deadline=8001ms must cap at MaxBackoffMs=4000ms (< 4000.5)");
        Require(PrivateLobby.ComputeGlobalCooldownMs(250, 30000, 8002) == 4000,
            "deadline=8002ms must cap at MaxBackoffMs=4000ms (< 4001.0)");

        // Below-ceiling desired values and zero desired.
        Require(PrivateLobby.ComputeGlobalCooldownMs(20, 180, 2000) == 180, "desired=180 below ceiling");
        Require(PrivateLobby.ComputeGlobalCooldownMs(180, 20, 2000) == 180, "baseBackoff=180 below ceiling");
        Require(PrivateLobby.ComputeGlobalCooldownMs(0, 0, 6000) == 0, "zero desired must yield 0");

        // Short-deadline boundary: deadlines <= 2ms cannot hold a positive cooldown strictly below half.
        Require(PrivateLobby.ComputeGlobalCooldownMs(250, 30000, 5) == 2, "deadline=5ms must yield 2ms");
        Require(PrivateLobby.ComputeGlobalCooldownMs(250, 30000, 4) == 1, "deadline=4ms must yield 1ms");
        Require(PrivateLobby.ComputeGlobalCooldownMs(250, 30000, 3) == 1, "deadline=3ms must yield 1ms");
        Require(PrivateLobby.ComputeGlobalCooldownMs(250, 30000, 2) == 0, "deadline=2ms must yield 0 (disabled)");
        Require(PrivateLobby.ComputeGlobalCooldownMs(250, 30000, 1) == 0, "deadline=1ms must yield 0 (disabled)");
        Require(PrivateLobby.ComputeGlobalCooldownMs(250, 30000, 0) == 0, "deadline=0ms must yield 0");
        Require(PrivateLobby.ComputeGlobalCooldownMs(250, 30000, -10) == 0, "negative deadline must yield 0");

        // Overflow / negative safety.
        Require(PrivateLobby.ComputeGlobalCooldownMs(int.MaxValue, int.MaxValue, int.MaxValue) == PrivateLobby.MaxBackoffMs,
            "int.MaxValue inputs must cap cleanly at MaxBackoffMs without overflow");
        Require(PrivateLobby.ComputeGlobalCooldownMs(-5, -10, 6000) == 0, "negative desired inputs must yield 0");

        byte[] map = MakeMapHash(131);

        // 2. Live burst with default deadline (6000ms), default baseBackoffMs (250ms), default peerBlockMs (30000ms).
        using (var hostDefault = new PrivateLobby(
            true, "127.0.0.1", "", map, 0,
            PrivateLobby.DefaultMaxFailedHandshakes,
            PrivateLobby.DefaultBaseBackoffMs,
            PrivateLobby.DefaultPeerBlockMs,
            PrivateLobby.DefaultHandshakeDeadlineMs,
            2, PrivateLobby.DefaultGlobalBurstWindowMs))
        {
            Require(hostDefault.GlobalCooldownDurationMs == 2999,
                "default-settings host GlobalCooldownDurationMs must be 2999");
            hostDefault.Begin();
            Require(hostDefault.WaitUntilListening(3000), "default-ceiling host did not bind");
            for (int i = 0; i < 2; i++)
            {
                using (var bad = new TcpClient(new IPEndPoint(IPAddress.Parse("127.0.0." + (50 + i)), 0)))
                {
                    bad.Connect(IPAddress.Loopback, hostDefault.BoundPort);
                    bad.Close();
                }
            }
            WaitUntil(delegate { return hostDefault.GlobalCooldownTriggers >= 1; }, 2000,
                "default-settings host did not trigger global cooldown");
            long rem = hostDefault.GlobalCooldownRemainingMs;
            Require(rem > 0 && rem <= 2999 && 2L * rem < PrivateLobby.DefaultHandshakeDeadlineMs && rem <= PrivateLobby.MaxBackoffMs,
                "default-settings host active cooldown violated ceiling (remaining=" + rem + "ms)");
        }

        // 3. Live burst with baseBackoffMs=5000 (> MaxBackoffMs) and handshakeDeadlineMs=20000 -> capped at MaxBackoffMs (4000ms).
        using (var hostMaxBackoff = new PrivateLobby(true, "127.0.0.1", "", map, 0, 5, 5000, 100, 20000, 2, 10000))
        {
            Require(hostMaxBackoff.GlobalCooldownDurationMs == PrivateLobby.MaxBackoffMs,
                "host with baseBackoffMs=5000 must cap GlobalCooldownDurationMs at MaxBackoffMs (4000)");
            hostMaxBackoff.Begin();
            Require(hostMaxBackoff.WaitUntilListening(3000), "max-backoff-ceiling host did not bind");
            for (int i = 0; i < 2; i++)
            {
                using (var bad = new TcpClient(new IPEndPoint(IPAddress.Parse("127.0.0." + (52 + i)), 0)))
                {
                    bad.Connect(IPAddress.Loopback, hostMaxBackoff.BoundPort);
                    bad.Close();
                }
            }
            WaitUntil(delegate { return hostMaxBackoff.GlobalCooldownTriggers >= 1; }, 2000,
                "max-backoff-ceiling host did not trigger global cooldown");
            long rem = hostMaxBackoff.GlobalCooldownRemainingMs;
            Require(rem > 2500 && rem <= PrivateLobby.MaxBackoffMs,
                "baseBackoffMs=5000 host cooldown must cap at MaxBackoffMs=4000 (remaining=" + rem + "ms)");
        }

        // 4. Live burst with handshakeDeadlineMs=2 -> too short for positive cooldown strictly below half, so global cooldown is skipped.
        using (var hostShort = new PrivateLobby(true, "127.0.0.1", "", map, 0, 5, 250, 30000, 2, 2, 10000))
        {
            Require(hostShort.GlobalCooldownDurationMs == 0,
                "short-deadline (2ms) host GlobalCooldownDurationMs must be 0");
            hostShort.Begin();
            Require(hostShort.WaitUntilListening(3000), "short-deadline host did not bind");
            for (int i = 0; i < 2; i++)
            {
                using (var bad = new TcpClient(new IPEndPoint(IPAddress.Parse("127.0.0." + (54 + i)), 0)))
                {
                    bad.Connect(IPAddress.Loopback, hostShort.BoundPort);
                    bad.Close();
                }
            }
            WaitUntil(delegate { return hostShort.FailedHandshakes >= 2; }, 2000,
                "short-deadline host did not record 2 failed handshakes");
            Require(hostShort.GlobalCooldownTriggers == 0 && !hostShort.IsGlobalCooldownActive && hostShort.GlobalCooldownRemainingMs == 0,
                "short-deadline (2ms) host must NOT arm global cooldown (triggers=" + hostShort.GlobalCooldownTriggers + ")");
        }
    }

    private sealed class ControlledCooldownHarness : IDisposable
    {
        public long NowMs;
        public PrivateLobby Host;
        public ManualResetEvent AcceptReadyForThird;
        public ManualResetEvent ReleaseThirdAccept;

        public ControlledCooldownHarness(byte[] map, int maxFailedHandshakes, int peerBlockMs, string ipA, string ipB)
        {
            NowMs = 1000;
            AcceptReadyForThird = new ManualResetEvent(false);
            ReleaseThirdAccept = new ManualResetEvent(false);
            Host = new PrivateLobby(true, "127.0.0.1", "", map, 0, maxFailedHandshakes, 20, peerBlockMs, 2000, 2, 2000);
            Host.ClockProvider = delegate { return Interlocked.Read(ref NowMs); };
            int acceptCalls = 0;
            Host.BeforeAcceptTcpClient = delegate
            {
                if (Interlocked.Increment(ref acceptCalls) == 3)
                {
                    AcceptReadyForThird.Set();
                    ReleaseThirdAccept.WaitOne(4000);
                }
            };
            Host.Begin();
            Require(Host.WaitUntilListening(3000), "controlled cooldown host did not bind");
            int port = Host.BoundPort;

            var cA = new TcpClient(new IPEndPoint(IPAddress.Parse(ipA), 0));
            var cB = new TcpClient(new IPEndPoint(IPAddress.Parse(ipB), 0));
            try
            {
                cA.Connect(IPAddress.Loopback, port);
                cB.Connect(IPAddress.Loopback, port);
                Require(AcceptReadyForThird.WaitOne(3000),
                    "controlled cooldown host did not reach synchronized 3rd AcceptTcpClient entry");
            }
            finally
            {
                cA.Close();
                cB.Close();
            }

            WaitUntil(delegate { return Host.GlobalCooldownTriggers >= 1; }, 2000,
                "controlled global cooldown did not trigger");
            Require(Host.IsGlobalCooldownActive && Host.GlobalCooldownRemainingMs == peerBlockMs,
                "controlled cooldown must be active at exact duration " + peerBlockMs + "ms (got " + Host.GlobalCooldownRemainingMs + ")");
        }

        public void AdvanceTo(long newMs)
        {
            Interlocked.Exchange(ref NowMs, newMs);
            Host.NotifyClockAdvanced();
        }

        public void Dispose()
        {
            ReleaseThirdAccept.Set();
            Host.Dispose();
            AcceptReadyForThird.Close();
            ReleaseThirdAccept.Close();
        }
    }

    private static void TestListenerShutdownAtomicWithHandoff()
    {
        byte[] map = MakeMapHash(137);

        // 1. Live shutdown smoke: overlapping accept loop with Handshake stopping TcpListener
        //    must exit cleanly without disposing the published wire (no sleep/scheduling assumptions).
        using (var host = new PrivateLobby(true, "127.0.0.1", "", map, 0, 5, 20, 500, 3000))
        using (var guestReachedAck = new ManualResetEvent(false))
        using (var secondAcceptReached = new ManualResetEvent(false))
        using (var releaseAck = new ManualResetEvent(false))
        {
            int acceptCalls = 0;
            host.BeforeAcceptTcpClient = delegate
            {
                if (Interlocked.Increment(ref acceptCalls) == 2)
                {
                    secondAcceptReached.Set();
                }
            };
            host.BeforeSendServerAck = delegate
            {
                guestReachedAck.Set();
                releaseAck.WaitOne(3000);
            };
            host.Begin();
            Require(host.WaitUntilListening(3000), "atomic-shutdown host did not bind");

            using (var guest = new PrivateLobby(false, "127.0.0.1", host.Code, map, host.BoundPort, 5, 20, 500, 3000))
            {
                try
                {
                    guest.Begin();
                    Require(guestReachedAck.WaitOne(3000), "guest did not reach BeforeSendServerAck");
                    Require(secondAcceptReached.WaitOne(3000), "accept loop did not re-enter 2nd AcceptTcpClient");
                    releaseAck.Set();

                    Require(host.WaitUntilRunExited(3000), "host accept thread did not exit after listener shutdown");
                    WaitUntil(delegate { return host.Ready && guest.Ready; }, 3000,
                        "atomic-shutdown host and guest did not both become Ready");
                    Require(host.Ready && !host.Closed,
                        "host must remain Ready and NOT Closed after overlapping listener shutdown");

                    using (var hw = host.Take())
                    using (var gw = guest.Take())
                    {
                        Require(hw != null && gw != null && hw.IsAuthenticated && gw.IsAuthenticated,
                            "host Take() must return the published authenticated wire after accept shutdown");
                        byte[] ping = Encoding.ASCII.GetBytes("atomic-shutdown-live-ok");
                        hw.WriteBlock(ping);
                        hw.Output.Flush();
                        Require(BytesEqual(gw.ReadBlock(), ping), "host->guest payload failed after listener shutdown");
                        byte[] pong = Encoding.ASCII.GetBytes("atomic-shutdown-reply-ok");
                        gw.WriteBlock(pong);
                        gw.Output.Flush();
                        Require(BytesEqual(hw.ReadBlock(), pong), "guest->host payload failed after listener shutdown");
                    }
                }
                finally
                {
                    releaseAck.Set();
                }
            }
        }

        // 2. Deterministic accept-thread exceptions overlapping handoff across all Run() catch paths
        //    (ObjectDisposedException, InvalidOperationException, SocketException, and IOException -> FailAndDispose)
        //    must NEVER clear Ready, Status, or connected.
        for (int mode = 0; mode < 4; mode++)
        {
            int currentMode = mode;
            bool expectShutdownInterruption = (currentMode < 3);
            using (var host = new PrivateLobby(true, "127.0.0.1", "", map, 0, 5, 20, 500, 3000))
            using (var secondAcceptPaused = new ManualResetEvent(false))
            using (var triggerAcceptError = new ManualResetEvent(false))
            {
                int acceptCalls = 0;
                host.BeforeAcceptTcpClient = delegate
                {
                    if (Interlocked.Increment(ref acceptCalls) == 2)
                    {
                        secondAcceptPaused.Set();
                        triggerAcceptError.WaitOne(3000);
                        if (currentMode == 0) throw new ObjectDisposedException("TcpListener");
                        if (currentMode == 1) throw new InvalidOperationException("TcpListener stopped");
                        if (currentMode == 2) throw new SocketException(10004);
                        throw new IOException("simulated late accept error");
                    }
                };
                host.Begin();
                Require(host.WaitUntilListening(3000), "deterministic-overlap host did not bind");

                using (var guest = new PrivateLobby(false, "127.0.0.1", host.Code, map, host.BoundPort, 5, 20, 500, 3000))
                {
                    try
                    {
                        guest.Begin();
                        Require(secondAcceptPaused.WaitOne(3000), "accept loop did not pause before 2nd accept");
                        WaitUntil(delegate { return host.Ready && guest.Ready; }, 3000,
                            "host and guest did not finish handshake before simulated accept exception");
                        triggerAcceptError.Set();

                        Require(host.WaitUntilRunExited(3000),
                            "host Run() did not exit after simulated accept exception (mode=" + currentMode + ")");
                        Require(host.Ready && !host.Closed,
                            "late accept exception must NOT dispose published Ready host (mode=" + currentMode + ")");
                        Require(host.Status.StartsWith("Friend connected"),
                            "late accept exception must NOT overwrite Ready Status (got '" + host.Status + "')");
                        if (expectShutdownInterruption)
                        {
                            Require(host.AcceptShutdownInterruptions == 1,
                                "accept shutdown exception after Ready must be counted as clean interruption (mode=" + currentMode + ")");
                        }
                        using (var hw = host.Take())
                        using (var gw = guest.Take())
                        {
                            Require(hw != null && gw != null && hw.IsAuthenticated && gw.IsAuthenticated,
                                "Take() must still return live authenticated wire after late accept exception (mode=" + currentMode + ")");
                            hw.Output.Write(77700 + currentMode);
                            hw.Output.Flush();
                            Require(gw.Input.ReadInt32() == 77700 + currentMode, "wire roundtrip failed after late accept exception");
                        }
                    }
                    finally
                    {
                        triggerAcceptError.Set();
                    }
                }
            }
        }
    }

    private static void TestPendingWorkerTeardownSynchronization()
    {
        // 1. Direct DuelWire guard: closing a TcpClient before GetStream() clears Client on .NET Framework;
        //    DuelWire must throw ObjectDisposedException (never NullReferenceException).
        bool nullClientThrew = false;
        try { new DuelWire(null); }
        catch (ArgumentNullException) { nullClientThrew = true; }
        Require(nullClientThrew, "new DuelWire(null) must throw ArgumentNullException");

        var closedClient = new TcpClient(AddressFamily.InterNetwork);
        closedClient.Close();
        Require(closedClient.Client == null, "closed TcpClient without GetStream() must have null underlying Socket");
        bool closedClientThrewDisposed = false;
        try { new DuelWire(closedClient); }
        catch (ObjectDisposedException) { closedClientThrewDisposed = true; }
        Require(closedClientThrewDisposed,
            "new DuelWire(closedTcpClient) must throw ObjectDisposedException instead of NullReferenceException");

        byte[] map = MakeMapHash(143);

        // 2. Competing winning handoff closes a pending worker's TcpClient BEFORE that worker reaches TryCreateWire.
        //    The delayed worker must observe teardown cleanly under gate without crashing the CLR thread.
        using (var host = new PrivateLobby(true, "127.0.0.1", "", map, 0, 5, 20, 500, 3000))
        using (var worker1Paused = new ManualResetEvent(false))
        using (var releaseWorker1 = new ManualResetEvent(false))
        {
            int workerCalls = 0;
            host.BeforeHostWorkerHandshake = delegate
            {
                if (Interlocked.Increment(ref workerCalls) == 1)
                {
                    worker1Paused.Set();
                    releaseWorker1.WaitOne(4000);
                }
            };
            host.Begin();
            Require(host.WaitUntilListening(3000), "teardown-handoff host did not bind");

            using (var pendingPeer = new TcpClient(new IPEndPoint(IPAddress.Parse("127.0.0.2"), 0)))
            using (var winner = new PrivateLobby(false, "127.0.0.1", host.Code, map, host.BoundPort, 5, 20, 500, 3000))
            {
                try
                {
                    pendingPeer.Connect(IPAddress.Loopback, host.BoundPort);
                    Require(worker1Paused.WaitOne(3000), "pending host worker #1 did not pause before TryCreateWire");
                    Require(host.ActiveHandshakes == 1, "expected 1 active pending handshake before competing guest");

                    // Competing valid guest wins handoff and closes pendingPeer's server-side TcpClient while worker #1 is paused.
                    winner.Begin();
                    WaitUntil(delegate { return host.Ready && winner.Ready; }, 3000,
                        "competing guest did not complete handoff while worker #1 was paused");
                    Require(host.ActiveHandshakes == 1, "paused worker #1 should still be tracked until released");

                    // Resume paused worker #1 against its already-closed TcpClient.
                    releaseWorker1.Set();
                    WaitUntil(delegate { return host.ActiveHandshakes == 0; }, 3000,
                        "preempted pending worker #1 did not unwind cleanly after competing handoff");
                    Require(host.Ready && !host.Closed && host.FailedHandshakes == 0,
                        "preempted pending worker must not disrupt Ready host or record failure");

                    using (var hw = host.Take())
                    using (var gw = winner.Take())
                    {
                        Require(hw != null && gw != null && hw.IsAuthenticated && gw.IsAuthenticated,
                            "winning handoff after overlapping pending-worker teardown must yield live wires");
                        byte[] ping = Encoding.ASCII.GetBytes("handoff-overlap-ping");
                        hw.WriteBlock(ping);
                        hw.Output.Flush();
                        Require(BytesEqual(gw.ReadBlock(), ping), "host->guest payload failed after worker teardown overlap");
                        byte[] pong = Encoding.ASCII.GetBytes("handoff-overlap-pong");
                        gw.WriteBlock(pong);
                        gw.Output.Flush();
                        Require(BytesEqual(hw.ReadBlock(), pong), "guest->host payload failed after worker teardown overlap");
                    }
                }
                finally
                {
                    releaseWorker1.Set();
                }
            }
        }

        // 3. Lobby cancellation (host.Dispose()) closes a pending worker's TcpClient BEFORE that worker reaches TryCreateWire.
        using (var host2 = new PrivateLobby(true, "127.0.0.1", "", map, 0, 5, 20, 500, 3000))
        using (var workerPaused = new ManualResetEvent(false))
        using (var releaseWorker = new ManualResetEvent(false))
        {
            host2.BeforeHostWorkerHandshake = delegate
            {
                workerPaused.Set();
                releaseWorker.WaitOne(4000);
            };
            host2.Begin();
            Require(host2.WaitUntilListening(3000), "teardown-dispose host did not bind");

            using (var pendingPeer = new TcpClient(new IPEndPoint(IPAddress.Parse("127.0.0.3"), 0)))
            {
                try
                {
                    pendingPeer.Connect(IPAddress.Loopback, host2.BoundPort);
                    Require(workerPaused.WaitOne(3000), "pending host worker did not pause before Dispose()");
                    Require(host2.ActiveHandshakes == 1, "expected 1 active pending handshake before Dispose()");

                    host2.Dispose();
                    Require(host2.Closed && !host2.Ready, "host2 must be Closed immediately after Dispose()");

                    releaseWorker.Set();
                    WaitUntil(delegate { return host2.ActiveHandshakes == 0; }, 3000,
                        "cancelled pending worker did not unwind cleanly after Dispose()");
                    Require(host2.WaitUntilRunExited(3000), "disposed host2 accept loop did not exit");
                    Require(host2.Closed && !host2.Ready && host2.FailedHandshakes == 0,
                        "cancelled pending worker must not crash or record failure after Dispose()");
                }
                finally
                {
                    releaseWorker.Set();
                }
            }
        }
    }

    private static void TestHostContainsInvalidFrameAndRecovers()
    {
        byte[] map = MakeMapHash(149);

        // Mode 0: invalid authenticated frame length (MaxFramePayload + 1 -> DuelWire InvalidDataException).
        // Mode 1: tampered HMAC tag on GuestReadyToken (DuelWire InvalidDataException).
        // In both cases the host handshake worker must contain InvalidDataException without crashing
        // the CLR process, release reservedClient, keep its listener open, and accept retry guest2.
        for (int mode = 0; mode < 2; mode++)
        {
            int currentMode = mode;
            long hostNow = 1000;
            using (var host = new PrivateLobby(true, "127.0.0.1", "", map, 0, 5, 20, 500, 3000))
            {
                host.ClockProvider = delegate { return Interlocked.Read(ref hostNow); };
                host.Begin();
                Require(host.WaitUntilListening(3000), "invalid-frame host did not bind (mode=" + currentMode + ")");

                var proxy = new TcpListener(IPAddress.Loopback, 0);
                proxy.Start(1);
                int proxyPort = ((IPEndPoint)proxy.LocalEndpoint).Port;
                var proxyThread = new Thread((ThreadStart)delegate
                {
                    TcpClient inbound = null, outbound = null;
                    try
                    {
                        inbound = proxy.AcceptTcpClient();
                        outbound = new TcpClient();
                        outbound.Connect(IPAddress.Loopback, host.BoundPort);
                        var sIn = inbound.GetStream();
                        var sOut = outbound.GetStream();
                        Action<Stream, Stream, byte[], int> copyExact = delegate(Stream src, Stream dst, byte[] buf, int count)
                        {
                            int off = 0;
                            while (off < count)
                            {
                                int n = src.Read(buf, off, count - off);
                                if (n <= 0) throw new EndOfStreamException();
                                off += n;
                            }
                            if (dst != null) { dst.Write(buf, 0, count); dst.Flush(); }
                        };

                        // Forward Challenge (37B H->G), ClientAuth (69B G->H), ServerAck (33B H->G).
                        copyExact(sOut, sIn, new byte[37], 37);
                        copyExact(sIn, sOut, new byte[69], 69);
                        copyExact(sOut, sIn, new byte[33], 33);

                        // Read GuestReadyToken authenticated frame: [4B len][payload][32B MAC].
                        var lenBytes = new byte[4];
                        copyExact(sIn, null, lenBytes, 4);
                        int frameLen = BitConverter.ToInt32(lenBytes, 0);
                        var bodyAndTag = new byte[frameLen + DuelWire.MacSize];
                        copyExact(sIn, null, bodyAndTag, bodyAndTag.Length);

                        if (currentMode == 0)
                        {
                            byte[] badLen = BitConverter.GetBytes(DuelWire.MaxFramePayload + 1);
                            sOut.Write(badLen, 0, 4);
                            sOut.Flush();
                        }
                        else
                        {
                            bodyAndTag[bodyAndTag.Length - 1] ^= 0x01; // Corrupt HMAC tag byte.
                            sOut.Write(lenBytes, 0, 4);
                            sOut.Write(bodyAndTag, 0, bodyAndTag.Length);
                            sOut.Flush();
                        }

                        // Wait for host to close its side after rejecting the invalid frame, then close guest side.
                        var drain = new byte[64];
                        try { while (sOut.Read(drain, 0, drain.Length) > 0) { } } catch { }
                    }
                    catch { }
                    finally
                    {
                        proxy.Stop();
                        if (inbound != null) try { inbound.Close(); } catch { }
                        if (outbound != null) try { outbound.Close(); } catch { }
                    }
                }) { IsBackground = true };
                proxyThread.Start();

                using (var guest1 = new PrivateLobby(false, "127.0.0.1", host.Code, map, proxyPort, 5, 20, 500, 3000))
                {
                    guest1.Begin();
                    WaitUntil(delegate { return host.FailedHandshakes == 1 && host.ActiveHandshakes == 0 && guest1.Closed; }, 3000,
                        "host did not contain InvalidDataException and unwind cleanly (mode=" + currentMode + ")");
                    Require(!host.Ready && !host.Closed && !host.HasReservedClient && !host.HasConnectedWire,
                        "invalid GuestReady frame must release reservation and keep host open (mode=" + currentMode + ")");
                    Require(host.Status.IndexOf("did not complete", StringComparison.OrdinalIgnoreCase) >= 0,
                        "host must report incomplete handshake after invalid frame (mode=" + currentMode + ", status='" + host.Status + "')");
                    Require(!guest1.Ready && !guest1.HasConnectedWire && guest1.Take() == null,
                        "guest1 must not expose a match wire after invalid frame rejection (mode=" + currentMode + ")");
                }
                proxyThread.Join(2000);

                // Advance past per-IP backoff and verify retry guest2 completes a full bidirectional match.
                Interlocked.Exchange(ref hostNow, 2000);
                using (var guest2 = new PrivateLobby(false, "127.0.0.1", host.Code, map, host.BoundPort, 5, 20, 500, 3000))
                {
                    guest2.Begin();
                    WaitUntil(delegate { return host.Ready && guest2.Ready; }, 3000,
                        "host did not recover for retry guest2 after InvalidDataException (mode=" + currentMode + ")");
                    using (var hw = host.Take())
                    using (var gw = guest2.Take())
                    {
                        Require(hw != null && gw != null && hw.IsAuthenticated && gw.IsAuthenticated,
                            "retry guest2 after InvalidDataException must obtain authenticated wires (mode=" + currentMode + ")");
                        byte[] ping = Encoding.ASCII.GetBytes("invalid-frame-recovery-h2g-" + currentMode);
                        hw.WriteBlock(ping);
                        hw.Output.Flush();
                        Require(BytesEqual(gw.ReadBlock(), ping), "host->guest2 payload failed after invalid-frame recovery");
                        byte[] pong = Encoding.ASCII.GetBytes("invalid-frame-recovery-g2h-" + currentMode);
                        gw.WriteBlock(pong);
                        gw.Output.Flush();
                        Require(BytesEqual(hw.ReadBlock(), pong), "guest2->host payload failed after invalid-frame recovery");
                    }
                }
            }
        }
    }

    private static void TestOverallHandshakeDeadlineThroughCompletion()
    {
        byte[] map = MakeMapHash(139);

        // 1a. Every serialized handshake message issues a single bounded write using the exact shrinking remaining budget,
        //     recomputed AFTER acquiring/releasing gate right at EmitFrame's inner.Write boundary (no monitor contention
        //     for timeout bookkeeping):
        //     host writes Challenge (2000ms), ServerAck (800ms), HostAccept (150ms);
        //     guest writes ClientAuth (700ms), GuestReady (180ms).
        long hostNow1 = 1000, guestNow1 = 5000;
        var hostTimeouts1 = new List<int>();
        var guestTimeouts1 = new List<int>();
        using (var host = new PrivateLobby(true, "127.0.0.1", "", map, 0, 5, 20, 500, 2000))
        {
            host.ClockProvider = delegate { return Interlocked.Read(ref hostNow1); };
            host.OnHandshakeSendTimeout = delegate(int ms) { lock (hostTimeouts1) hostTimeouts1.Add(ms); };
            host.BeforeSendServerAck = delegate
            {
                Interlocked.Exchange(ref hostNow1, 2200); // 1200ms elapsed -> 800ms remaining for ServerAck.
            };
            host.BeforeFinalHandoff = delegate
            {
                Interlocked.Exchange(ref hostNow1, 2600); // 1600ms elapsed before HostAccept frame prep.
            };
            host.BeforeSendHostAccept = delegate(DuelWire wire)
            {
                // Runs strictly AFTER ownership lock(gate) exits, right before RemainingDeadlineMs -> SetSendTimeout -> inner.Write.
                Interlocked.Exchange(ref hostNow1, 2850); // 1850ms elapsed -> 150ms remaining for HostAccept.
            };
            host.Begin();
            Require(host.WaitUntilListening(3000), "send-budget host did not bind");

            using (var guest = new PrivateLobby(false, "127.0.0.1", host.Code, map, host.BoundPort, 5, 20, 500, 2000))
            {
                guest.ClockProvider = delegate { return Interlocked.Read(ref guestNow1); };
                guest.OnHandshakeSendTimeout = delegate(int ms) { lock (guestTimeouts1) guestTimeouts1.Add(ms); };
                guest.BeforeSendClientAuth = delegate
                {
                    Interlocked.Exchange(ref guestNow1, 6300); // 1300ms elapsed -> 700ms remaining for ClientAuth.
                };
                guest.BeforeFinalHandoff = delegate
                {
                    Interlocked.Exchange(ref guestNow1, 6600); // 1600ms elapsed before GuestReady frame prep.
                };
                guest.BeforeSendGuestReady = delegate(DuelWire wire)
                {
                    // Runs strictly AFTER ownership lock(gate) exits, right before RemainingDeadlineMs -> SetSendTimeout -> inner.Write.
                    Interlocked.Exchange(ref guestNow1, 6820); // 1820ms elapsed -> 180ms remaining for GuestReady.
                };
                guest.Begin();
                WaitUntil(delegate { return host.Ready && guest.Ready; }, 3000,
                    "send-budget host/guest did not complete within remaining budgets");

                int[] hostTimeouts;
                int[] guestTimeouts;
                lock (hostTimeouts1) hostTimeouts = hostTimeouts1.ToArray();
                lock (guestTimeouts1) guestTimeouts = guestTimeouts1.ToArray();
                Require(hostTimeouts.Length == 3 && hostTimeouts[0] == 2000 && hostTimeouts[1] == 800 && hostTimeouts[2] == 150,
                    "host must emit 3 single-buffer handshake writes with shrinking budgets [2000,800,150], got [" +
                    string.Join(",", Array.ConvertAll(hostTimeouts, delegate(int v) { return v.ToString(); })) + "]");
                Require(guestTimeouts.Length == 2 && guestTimeouts[0] == 700 && guestTimeouts[1] == 180,
                    "guest must emit 2 single-buffer handshake writes with shrinking budgets [700,180], got [" +
                    string.Join(",", Array.ConvertAll(guestTimeouts, delegate(int v) { return v.ToString(); })) + "]");

                using (var hw = host.Take())
                using (var gw = guest.Take())
                {
                    Require(hw != null && gw != null && hw.IsAuthenticated && gw.IsAuthenticated,
                        "remaining-budget handshake must yield authenticated wires");
                    byte[] ping = Encoding.ASCII.GetBytes("all-writes-bounded-h2g");
                    hw.WriteBlock(ping);
                    hw.Output.Flush();
                    Require(BytesEqual(gw.ReadBlock(), ping), "host->guest wire exchange after bounded handshake failed");
                    byte[] pong = Encoding.ASCII.GetBytes("all-writes-bounded-g2h");
                    gw.WriteBlock(pong);
                    gw.Output.Flush();
                    Require(BytesEqual(hw.ReadBlock(), pong), "guest->host wire exchange after bounded handshake failed");
                }
            }
        }

        // 1b. Guest expiring before ClientAuth must fail closed BEFORE issuing any socket write.
        long guestExpireNow = 5000;
        var guestExpireTimeouts = new List<int>();
        using (var host = new PrivateLobby(true, "127.0.0.1", "", map, 0, 5, 20, 500, 3000))
        {
            host.Begin();
            Require(host.WaitUntilListening(3000), "guest-prewrite-expiry host did not bind");

            using (var guest = new PrivateLobby(false, "127.0.0.1", host.Code, map, host.BoundPort, 5, 20, 500, 500))
            {
                guest.ClockProvider = delegate { return Interlocked.Read(ref guestExpireNow); };
                guest.OnHandshakeSendTimeout = delegate(int ms) { lock (guestExpireTimeouts) guestExpireTimeouts.Add(ms); };
                guest.BeforeSendClientAuth = delegate
                {
                    Interlocked.Exchange(ref guestExpireNow, 5500); // Expired before ClientAuth send!
                };
                guest.Begin();
                WaitUntil(delegate { return guest.Closed; }, 3000,
                    "guest did not close when deadline expired before ClientAuth write");
                int writeCount;
                lock (guestExpireTimeouts) writeCount = guestExpireTimeouts.Count;
                Require(!guest.Ready && writeCount == 0,
                    "expired guest must NOT publish Ready or emit ClientAuth write (writes=" + writeCount + ")");
                Require(guest.Status.IndexOf("deadline", StringComparison.OrdinalIgnoreCase) >= 0,
                    "expired pre-write guest should report deadline status (got '" + guest.Status + "')");
            }
        }

        // 2. Host deadline expiring before server ack must reject BEFORE sending true + serverProof
        //    and release the reservation so a later valid guest succeeds.
        long now2 = 1000;
        using (var host = new PrivateLobby(true, "127.0.0.1", "", map, 0, 5, 20, 500, 500))
        {
            int ackAttempts = 0;
            host.ClockProvider = delegate { return Interlocked.Read(ref now2); };
            host.BeforeSendServerAck = delegate
            {
                if (Interlocked.Increment(ref ackAttempts) == 1)
                {
                    Interlocked.Exchange(ref now2, 1500); // Exactly at 500ms deadline -> expired!
                }
            };
            host.Begin();
            Require(host.WaitUntilListening(3000), "pre-ack-expiry host did not bind");

            using (var expiredGuest = new PrivateLobby(false, "127.0.0.1", host.Code, map, host.BoundPort, 5, 20, 500, 2000))
            {
                expiredGuest.Begin();
                WaitUntil(delegate { return expiredGuest.Closed && host.FailedHandshakes >= 1 && host.ActiveHandshakes == 0; }, 3000,
                    "pre-ack deadline expiry did not fail cleanly");
                Require(!expiredGuest.Ready && !expiredGuest.HasConnectedWire && !host.Ready && !host.Closed && !host.HasReservedClient,
                    "expired pre-ack handshake must NOT publish Ready or expose a wire on host or guest");
                Require(host.Status.IndexOf("did not complete", StringComparison.OrdinalIgnoreCase) >= 0,
                    "host should report incomplete reserved handshake in Status (got '" + host.Status + "')");
            }

            // Advance past per-IP backoff so a clean valid guest succeeds.
            Interlocked.Exchange(ref now2, 2000);
            using (var goodGuest = new PrivateLobby(false, "127.0.0.1", host.Code, map, host.BoundPort, 5, 20, 500, 2000))
            {
                goodGuest.Begin();
                WaitUntil(delegate { return host.Ready && goodGuest.Ready; }, 3000,
                    "host did not recover reservation after pre-ack deadline expiry");
                using (var hw = host.Take())
                using (var gw = goodGuest.Take())
                {
                    Require(hw != null && gw != null && hw.IsAuthenticated && gw.IsAuthenticated,
                        "subsequent guest after pre-ack deadline expiry must obtain authenticated wire");
                }
            }
        }

        // 3a. Host deadline expiring at BeforeFinalHandoff (AFTER receiving GuestReadyToken, BEFORE HostAcceptToken):
        //     guest1 stays provisional, neither endpoint publishes Ready or exposes a match wire,
        //     and retry guest2 recovers and exchanges bidirectional authenticated frames with host.
        long now3 = 1000;
        using (var host = new PrivateLobby(true, "127.0.0.1", "", map, 0, 5, 20, 500, 500))
        {
            int handoffAttempts = 0;
            host.ClockProvider = delegate { return Interlocked.Read(ref now3); };
            host.BeforeFinalHandoff = delegate
            {
                if (Interlocked.Increment(ref handoffAttempts) == 1)
                {
                    Interlocked.Exchange(ref now3, 1500); // Expired right after GuestReadyToken, before HostAcceptToken!
                }
            };
            host.Begin();
            Require(host.WaitUntilListening(3000), "host-handoff-expiry host did not bind");

            using (var guest1 = new PrivateLobby(false, "127.0.0.1", host.Code, map, host.BoundPort, 5, 20, 500, 2000))
            {
                guest1.Begin();
                WaitUntil(delegate { return host.FailedHandshakes >= 1 && host.ActiveHandshakes == 0 && guest1.Closed; }, 3000,
                    "host pre-accept deadline expiry did not fail both host and guest1 cleanly");
                Require(!host.Ready && !host.Closed && !host.HasReservedClient && !host.HasConnectedWire,
                    "host must NOT publish Ready when deadline expires before authoritative acceptance");
                Require(!guest1.Ready && !guest1.HasConnectedWire && guest1.Closed && guest1.Take() == null,
                    "provisional guest1 must NOT publish Ready or expose a wire when host expires before HostAcceptToken");
            }

            Interlocked.Exchange(ref now3, 2000);
            using (var guest2 = new PrivateLobby(false, "127.0.0.1", host.Code, map, host.BoundPort, 5, 20, 500, 2000))
            {
                guest2.Begin();
                WaitUntil(delegate { return host.Ready && guest2.Ready; }, 3000,
                    "host did not recover after pre-accept deadline expiry");
                using (var hw = host.Take())
                using (var gw = guest2.Take())
                {
                    Require(hw != null && gw != null && hw.IsAuthenticated && gw.IsAuthenticated,
                        "retry guest2 after host pre-accept expiry must obtain authenticated wire");
                    byte[] ping = Encoding.ASCII.GetBytes("retry-after-host-accept-expiry");
                    hw.WriteBlock(ping);
                    hw.Output.Flush();
                    Require(BytesEqual(gw.ReadBlock(), ping), "host->guest2 payload failed after pre-accept recovery");
                    byte[] pong = Encoding.ASCII.GetBytes("retry-guest2-ack");
                    gw.WriteBlock(pong);
                    gw.Output.Flush();
                    Require(BytesEqual(hw.ReadBlock(), pong), "guest2->host payload failed after pre-accept recovery");
                }
            }
        }

        // 3b. Real underlying NetworkStream.Write (inner.Write) failure during authoritative HostAcceptToken:
        //     BeforeSendHostAccept shuts down socket send (WSAESHUTDOWN) and returns normally so
        //     SetWriteGuard completes and DuelFrameStream.EmitFrame() enters real inner.Write, which
        //     throws IOException before AfterSendHostAccept runs. Neither side exposes a wire, host
        //     releases reservedClient, keeps listener open, reports incomplete handshake, and recovers on guest2.
        long now3b = 1000;
        var host3bTimeouts = new List<int>();
        using (var host = new PrivateLobby(true, "127.0.0.1", "", map, 0, 5, 20, 500, 2000))
        {
            int acceptSendAttempts = 0;
            bool observedReservedBeforeSend = false;
            bool reachedAfterAcceptAttempt1 = false;
            host.ClockProvider = delegate { return Interlocked.Read(ref now3b); };
            host.OnHandshakeSendTimeout = delegate(int ms) { lock (host3bTimeouts) host3bTimeouts.Add(ms); };
            host.BeforeSendHostAccept = delegate(DuelWire wire)
            {
                if (Interlocked.Increment(ref acceptSendAttempts) == 1)
                {
                    observedReservedBeforeSend = host.HasReservedClient && !host.Ready && !host.HasConnectedWire;
                    wire.ShutdownSend(); // Return normally so real inner.Write (NetworkStream.Write) fails with IOException!
                }
            };
            host.AfterSendHostAccept = delegate
            {
                if (Thread.VolatileRead(ref acceptSendAttempts) == 1)
                {
                    reachedAfterAcceptAttempt1 = true;
                }
            };
            host.Begin();
            Require(host.WaitUntilListening(3000), "accept-send-failure host did not bind");

            using (var guest1 = new PrivateLobby(false, "127.0.0.1", host.Code, map, host.BoundPort, 5, 20, 500, 2000))
            {
                guest1.Begin();
                WaitUntil(delegate { return host.FailedHandshakes == 1 && host.ActiveHandshakes == 0 && guest1.Closed; }, 3000,
                    "final HostAccept inner.Write failure did not unwind host and guest1 cleanly");
                int attempt1Writes;
                lock (host3bTimeouts) attempt1Writes = host3bTimeouts.Count;
                Require(observedReservedBeforeSend,
                    "host must hold reservedClient and keep Ready/connected unpublished until HostAccept send succeeds");
                Require(attempt1Writes == 3 && !reachedAfterAcceptAttempt1,
                    "HostAccept must complete SetWriteGuard (3 timeouts recorded, got " + attempt1Writes +
                    ") and fail inside real inner.Write before AfterSendHostAccept (reached=" + reachedAfterAcceptAttempt1 + ")");
                Require(!host.Ready && !host.Closed && !host.HasReservedClient && !host.HasConnectedWire,
                    "failed HostAccept inner.Write must release reservation, leave connected null, and keep listener open");
                Require(host.Status.IndexOf("did not complete", StringComparison.OrdinalIgnoreCase) >= 0,
                    "host must report incomplete handshake in Status after inner.Write failure (got '" + host.Status + "')");
                Require(!guest1.Ready && !guest1.HasConnectedWire && guest1.Closed && guest1.Take() == null,
                    "provisional guest1 must NOT publish Ready or expose a wire when HostAccept inner.Write fails");
            }

            Interlocked.Exchange(ref now3b, 2000);
            using (var guest2 = new PrivateLobby(false, "127.0.0.1", host.Code, map, host.BoundPort, 5, 20, 500, 2000))
            {
                guest2.Begin();
                WaitUntil(delegate { return host.Ready && guest2.Ready; }, 3000,
                    "retry guest2 did not succeed after HostAccept inner.Write failure");
                Require(host.HasConnectedWire && !host.HasReservedClient,
                    "host must hold published connected wire with cleared reservation on successful retry");
                using (var hw = host.Take())
                using (var gw = guest2.Take())
                {
                    Require(hw != null && gw != null && hw.IsAuthenticated && gw.IsAuthenticated,
                        "retry guest2 after HostAccept inner.Write failure must get authenticated wire");
                    byte[] ping = Encoding.ASCII.GetBytes("retry-after-accept-io-failure");
                    hw.WriteBlock(ping);
                    hw.Output.Flush();
                    Require(BytesEqual(gw.ReadBlock(), ping), "host->guest2 payload failed after accept send recovery");
                    byte[] pong = Encoding.ASCII.GetBytes("retry-accept-io-ack");
                    gw.WriteBlock(pong);
                    gw.Output.Flush();
                    Require(BytesEqual(hw.ReadBlock(), pong), "guest2->host payload failed after accept send recovery");
                }
            }
        }

        // 3c. Controlled deadline expiry AFTER ownership lock right at HostAcceptToken inner.Write boundary:
        //     must fail before SetSendTimeout/inner.Write (0 HostAccept writes emitted), leave neither endpoint
        //     with a match wire, and allow bidirectional retry on guest2.
        long now3c = 1000;
        var host3cTimeouts = new List<int>();
        using (var host = new PrivateLobby(true, "127.0.0.1", "", map, 0, 5, 20, 500, 500))
        {
            int acceptBoundaryAttempts = 0;
            host.ClockProvider = delegate { return Interlocked.Read(ref now3c); };
            host.OnHandshakeSendTimeout = delegate(int ms) { lock (host3cTimeouts) host3cTimeouts.Add(ms); };
            host.BeforeSendHostAccept = delegate(DuelWire wire)
            {
                if (Interlocked.Increment(ref acceptBoundaryAttempts) == 1)
                {
                    Interlocked.Exchange(ref now3c, 1500); // Elapsed after lock(gate) right before RemainingDeadlineMs!
                }
            };
            host.Begin();
            Require(host.WaitUntilListening(3000), "accept-boundary-expiry host did not bind");

            using (var guest1 = new PrivateLobby(false, "127.0.0.1", host.Code, map, host.BoundPort, 5, 20, 500, 2000))
            {
                guest1.Begin();
                WaitUntil(delegate { return host.FailedHandshakes == 1 && host.ActiveHandshakes == 0 && guest1.Closed; }, 3000,
                    "HostAccept send-boundary expiry did not fail both endpoints");
                Require(!host.Ready && !host.Closed && !host.HasReservedClient && !host.HasConnectedWire,
                    "send-boundary expiry must release reservation and keep host open for retry");
                Require(!guest1.Ready && !guest1.HasConnectedWire && guest1.Closed && guest1.Take() == null,
                    "provisional guest1 must NOT publish Ready or expose a wire when HostAccept expires before inner.Write");
                int attempt1Writes;
                lock (host3cTimeouts) attempt1Writes = host3cTimeouts.Count;
                Require(attempt1Writes == 2,
                    "send-boundary expiry must abort before issuing HostAccept write (writes=" + attempt1Writes + ")");
            }

            Interlocked.Exchange(ref now3c, 2000);
            using (var guest2 = new PrivateLobby(false, "127.0.0.1", host.Code, map, host.BoundPort, 5, 20, 500, 2000))
            {
                guest2.Begin();
                WaitUntil(delegate { return host.Ready && guest2.Ready; }, 3000,
                    "retry guest2 did not recover after send-boundary expiry");
                using (var hw = host.Take())
                using (var gw = guest2.Take())
                {
                    Require(hw != null && gw != null && hw.IsAuthenticated && gw.IsAuthenticated,
                        "retry guest2 after send-boundary expiry must get authenticated wire");
                    byte[] ping = Encoding.ASCII.GetBytes("retry-boundary-h2g");
                    hw.WriteBlock(ping);
                    hw.Output.Flush();
                    Require(BytesEqual(gw.ReadBlock(), ping), "host->guest2 payload failed after boundary expiry recovery");
                    byte[] pong = Encoding.ASCII.GetBytes("retry-boundary-g2h");
                    gw.WriteBlock(pong);
                    gw.Output.Flush();
                    Require(BytesEqual(hw.ReadBlock(), pong), "guest2->host payload failed after boundary expiry recovery");
                }
            }
        }

        // 3d. Defined consistent terminal outcome on Host post-authoritative-acceptance overrun:
        //     once Host's inner.Write(HostAcceptToken) succeeds within its bounded SendTimeout,
        //     advancing host's clock past deadline before handoff lock completes handoff consistently
        //     on BOTH host and guest with FULL bidirectional authenticated roundtrip.
        long hostNow3d = 1000;
        using (var host = new PrivateLobby(true, "127.0.0.1", "", map, 0, 5, 20, 500, 500))
        {
            host.ClockProvider = delegate { return Interlocked.Read(ref hostNow3d); };
            host.AfterSendHostAccept = delegate
            {
                Interlocked.Exchange(ref hostNow3d, 1500); // Overrun strictly AFTER inner.Write(HostAcceptToken) returned!
            };
            host.Begin();
            Require(host.WaitUntilListening(3000), "post-send-overrun host did not bind");

            using (var guest = new PrivateLobby(false, "127.0.0.1", host.Code, map, host.BoundPort, 5, 20, 500, 2000))
            {
                guest.Begin();
                WaitUntil(delegate { return host.Ready && guest.Ready; }, 3000,
                    "host post-accept overrun must resolve consistently with both host and guest Ready");
                Require(host.Ready && !host.Closed && host.HasConnectedWire && !host.HasReservedClient,
                    "host must finish committed handoff after authoritative HostAcceptToken was emitted on wire");
                Require(guest.Ready && !guest.Closed && guest.HasConnectedWire,
                    "guest must finish committed handoff after authenticating HostAcceptToken");
                using (var hw = host.Take())
                using (var gw = guest.Take())
                {
                    Require(hw != null && gw != null && hw.IsAuthenticated && gw.IsAuthenticated,
                        "post-send overrun committed handoff must yield live authenticated wires");
                    byte[] h2g = Encoding.ASCII.GetBytes("post-send-overrun-host-to-guest");
                    hw.WriteBlock(h2g);
                    hw.Output.Flush();
                    Require(BytesEqual(gw.ReadBlock(), h2g), "post-send overrun host->guest roundtrip failed");
                    byte[] g2h = Encoding.ASCII.GetBytes("post-send-overrun-guest-to-host");
                    gw.WriteBlock(g2h);
                    gw.Output.Flush();
                    Require(BytesEqual(hw.ReadBlock(), g2h), "post-send overrun guest->host roundtrip failed");
                }
            }
        }

        // 4a. Independent clocks — Guest expires AFTER ServerAck before GuestReadyToken (at BeforeFinalHandoff):
        //     guest1 must NOT send GuestReadyToken or publish Ready, host must NEVER publish Ready or
        //     retire its listener, host must release reservedClient and report incomplete handshake in Status,
        //     and retry guest2 must connect and complete bidirectional authenticated roundtrip.
        long hostNow4a = 1000, guestNow4a = 5000;
        var guest4aTimeouts = new List<int>();
        using (var host = new PrivateLobby(true, "127.0.0.1", "", map, 0, 5, 20, 500, 3000))
        {
            host.ClockProvider = delegate { return Interlocked.Read(ref hostNow4a); };
            host.Begin();
            Require(host.WaitUntilListening(3000), "guest-handoff-expiry host did not bind");

            using (var guest1 = new PrivateLobby(false, "127.0.0.1", host.Code, map, host.BoundPort, 5, 20, 500, 500))
            {
                guest1.ClockProvider = delegate { return Interlocked.Read(ref guestNow4a); };
                guest1.OnHandshakeSendTimeout = delegate(int ms) { lock (guest4aTimeouts) guest4aTimeouts.Add(ms); };
                guest1.BeforeFinalHandoff = delegate
                {
                    Interlocked.Exchange(ref guestNow4a, 5500); // Guest independent clock expired before GuestReadyToken!
                };
                guest1.Begin();
                WaitUntil(delegate { return guest1.Closed && host.FailedHandshakes == 1 && host.ActiveHandshakes == 0; }, 3000,
                    "guest independent expiry before GuestReadyToken did not fail cleanly on both endpoints");
                int g1Writes;
                lock (guest4aTimeouts) g1Writes = guest4aTimeouts.Count;
                Require(!guest1.Ready && !guest1.HasConnectedWire && guest1.Closed && g1Writes == 1 && guest1.Take() == null,
                    "expired guest1 must NOT publish Ready or emit GuestReadyToken (writes=" + g1Writes + ")");
                Require(guest1.Status.IndexOf("deadline", StringComparison.OrdinalIgnoreCase) >= 0,
                    "guest1 deadline failure should report deadline status (got '" + guest1.Status + "')");
                Require(!host.Ready && !host.Closed && !host.HasReservedClient && !host.HasConnectedWire,
                    "host must NOT publish Ready or retire listener when guest1 expires before GuestReadyToken");
                Require(host.Status.IndexOf("did not complete", StringComparison.OrdinalIgnoreCase) >= 0,
                    "host must report incomplete guest handshake in Status (got '" + host.Status + "')");
            }

            Interlocked.Exchange(ref hostNow4a, 2000);
            using (var guest2 = new PrivateLobby(false, "127.0.0.1", host.Code, map, host.BoundPort, 5, 20, 500, 2000))
            {
                guest2.Begin();
                WaitUntil(delegate { return host.Ready && guest2.Ready; }, 3000,
                    "host did not recover for retry guest2 after guest1 expired before GuestReadyToken");
                using (var hw = host.Take())
                using (var gw = guest2.Take())
                {
                    Require(hw != null && gw != null && hw.IsAuthenticated && gw.IsAuthenticated,
                        "retry guest2 after guest1 pre-ready expiry must get authenticated wire");
                    byte[] ping = Encoding.ASCII.GetBytes("guest-expiry-recovery-h2g");
                    hw.WriteBlock(ping);
                    hw.Output.Flush();
                    Require(BytesEqual(gw.ReadBlock(), ping), "host->guest2 payload failed after guest expiry recovery");
                    byte[] pong = Encoding.ASCII.GetBytes("guest-expiry-recovery-g2h");
                    gw.WriteBlock(pong);
                    gw.Output.Flush();
                    Require(BytesEqual(hw.ReadBlock(), pong), "guest2->host payload failed after guest expiry recovery");
                }
            }
        }

        // 4b. Independent clocks — Guest expires strictly AFTER ownership lock at BeforeSendGuestReady
        //     right before inner.Write(GuestReadyToken): both endpoints fail cleanly and host recovers on guest2.
        long hostNow4b = 1000, guestNow4b = 5000;
        var guest4bTimeouts = new List<int>();
        using (var host = new PrivateLobby(true, "127.0.0.1", "", map, 0, 5, 20, 500, 3000))
        {
            host.ClockProvider = delegate { return Interlocked.Read(ref hostNow4b); };
            host.Begin();
            Require(host.WaitUntilListening(3000), "guest-ready-boundary-expiry host did not bind");

            using (var guest1 = new PrivateLobby(false, "127.0.0.1", host.Code, map, host.BoundPort, 5, 20, 500, 500))
            {
                guest1.ClockProvider = delegate { return Interlocked.Read(ref guestNow4b); };
                guest1.OnHandshakeSendTimeout = delegate(int ms) { lock (guest4bTimeouts) guest4bTimeouts.Add(ms); };
                guest1.BeforeSendGuestReady = delegate(DuelWire wire)
                {
                    Interlocked.Exchange(ref guestNow4b, 5500); // Elapsed after lock(gate) right before inner.Write!
                };
                guest1.Begin();
                WaitUntil(delegate { return guest1.Closed && host.FailedHandshakes == 1 && host.ActiveHandshakes == 0; }, 3000,
                    "guest GuestReadyToken send-boundary expiry did not fail both endpoints cleanly");
                int g1Writes;
                lock (guest4bTimeouts) g1Writes = guest4bTimeouts.Count;
                Require(!guest1.Ready && !guest1.HasConnectedWire && guest1.Closed && g1Writes == 1 && guest1.Take() == null,
                    "expired guest1 must abort before writing GuestReadyToken (writes=" + g1Writes + ")");
                Require(!host.Ready && !host.Closed && !host.HasReservedClient && !host.HasConnectedWire,
                    "host must stay open and release reservation when guest1 expires at GuestReadyToken boundary");
                Require(host.Status.IndexOf("did not complete", StringComparison.OrdinalIgnoreCase) >= 0,
                    "host must report incomplete guest handshake in Status (got '" + host.Status + "')");
            }

            Interlocked.Exchange(ref hostNow4b, 2000);
            using (var guest2 = new PrivateLobby(false, "127.0.0.1", host.Code, map, host.BoundPort, 5, 20, 500, 2000))
            {
                guest2.Begin();
                WaitUntil(delegate { return host.Ready && guest2.Ready; }, 3000,
                    "host did not recover for retry guest2 after guest1 GuestReadyToken boundary expiry");
                using (var hw = host.Take())
                using (var gw = guest2.Take())
                {
                    Require(hw != null && gw != null && hw.IsAuthenticated && gw.IsAuthenticated,
                        "retry guest2 after guest1 GuestReadyToken boundary expiry must get authenticated wire");
                    byte[] ping = Encoding.ASCII.GetBytes("guest-boundary-recovery-h2g");
                    hw.WriteBlock(ping);
                    hw.Output.Flush();
                    Require(BytesEqual(gw.ReadBlock(), ping), "host->guest2 payload failed after guest boundary recovery");
                    byte[] pong = Encoding.ASCII.GetBytes("guest-boundary-recovery-g2h");
                    gw.WriteBlock(pong);
                    gw.Output.Flush();
                    Require(BytesEqual(hw.ReadBlock(), pong), "guest2->host payload failed after guest boundary recovery");
                }
            }
        }

        // 4c. Independent clocks — Guest remains PROVISIONAL after sending GuestReadyToken until authoritative
        //     host acceptance: pause host after it authenticates GuestReadyToken, observe guest1 has sent
        //     GuestReadyToken (2 writes) yet stays !Ready and !HasConnectedWire, then expire host's clock and
        //     assert NEITHER side exposes a match wire while the listener still accepts retry guest2.
        long hostNow4c = 1000;
        var guest4cTimeouts = new List<int>();
        using (var host = new PrivateLobby(true, "127.0.0.1", "", map, 0, 5, 20, 500, 500))
        using (var hostPausedAfterGuestReady = new ManualResetEvent(false))
        using (var releaseHostDecision = new ManualResetEvent(false))
        {
            int decisionAttempts = 0;
            host.ClockProvider = delegate { return Interlocked.Read(ref hostNow4c); };
            host.BeforeFinalHandoff = delegate
            {
                if (Interlocked.Increment(ref decisionAttempts) == 1)
                {
                    hostPausedAfterGuestReady.Set();
                    releaseHostDecision.WaitOne(4000);
                }
            };
            host.Begin();
            Require(host.WaitUntilListening(3000), "provisional-guest-expiry host did not bind");

            using (var guest1 = new PrivateLobby(false, "127.0.0.1", host.Code, map, host.BoundPort, 5, 20, 500, 4000))
            {
                guest1.OnHandshakeSendTimeout = delegate(int ms) { lock (guest4cTimeouts) guest4cTimeouts.Add(ms); };
                try
                {
                    guest1.Begin();
                    Require(hostPausedAfterGuestReady.WaitOne(3000),
                        "host did not authenticate GuestReadyToken and pause before authoritative acceptance");
                    WaitUntil(delegate { lock (guest4cTimeouts) return guest4cTimeouts.Count == 2; }, 2000,
                        "guest1 did not finish writing GuestReadyToken before provisional check");

                    // Guest1 has sent GuestReadyToken, yet MUST remain provisional until Host sends HostAcceptToken!
                    Require(!guest1.Ready && !guest1.HasConnectedWire && !guest1.Closed,
                        "guest1 must remain provisional (!Ready && !HasConnectedWire) after sending GuestReadyToken");
                    Require(!host.Ready && !host.HasConnectedWire && host.HasReservedClient,
                        "host must still hold reservation without publishing Ready before HostAcceptToken");

                    // Expire host's independent clock before authoritative acceptance and release host.
                    Interlocked.Exchange(ref hostNow4c, 1500);
                    releaseHostDecision.Set();

                    WaitUntil(delegate { return host.FailedHandshakes == 1 && host.ActiveHandshakes == 0 && guest1.Closed; },
                        3000, "expired host before HostAcceptToken did not reject both endpoints cleanly");
                    Require(!host.Ready && !host.Closed && !host.HasReservedClient && !host.HasConnectedWire,
                        "expired host must NOT publish Ready, expose a wire, or retire its listener");
                    Require(host.Status.IndexOf("did not complete", StringComparison.OrdinalIgnoreCase) >= 0,
                        "expired host must report incomplete handshake in Status (got '" + host.Status + "')");
                    Require(!guest1.Ready && !guest1.HasConnectedWire && guest1.Closed && guest1.Take() == null,
                        "provisional guest1 must leave NO match wire available when host expires before acceptance");
                }
                finally
                {
                    releaseHostDecision.Set();
                }
            }

            Interlocked.Exchange(ref hostNow4c, 2000);
            using (var guest2 = new PrivateLobby(false, "127.0.0.1", host.Code, map, host.BoundPort, 5, 20, 500, 2000))
            {
                guest2.Begin();
                WaitUntil(delegate { return host.Ready && guest2.Ready; }, 3000,
                    "host did not recover for retry guest2 after rejecting provisional guest1 on expiry");
                using (var hw = host.Take())
                using (var gw = guest2.Take())
                {
                    Require(hw != null && gw != null && hw.IsAuthenticated && gw.IsAuthenticated,
                        "retry guest2 after host expiry must get authenticated wire");
                    byte[] ping = Encoding.ASCII.GetBytes("provisional-recovery-h2g");
                    hw.WriteBlock(ping);
                    hw.Output.Flush();
                    Require(BytesEqual(gw.ReadBlock(), ping), "host->guest2 payload failed after provisional recovery");
                    byte[] pong = Encoding.ASCII.GetBytes("provisional-recovery-g2h");
                    gw.WriteBlock(pong);
                    gw.Output.Flush();
                    Require(BytesEqual(hw.ReadBlock(), pong), "guest2->host payload failed after provisional recovery");
                }
            }
        }
    }

    private static void TestGlobalBurstWindowSpacedVsBurstAndRecovery()
    {
        byte[] map = MakeMapHash(127);

        // 1. Spaced failures across distinct IPs must expire from the sliding window and NEVER trigger global cooldown.
        //    Then a true burst within globalBurstWindowMs triggers cooldown, and a valid guest arriving during cooldown recovers cleanly.
        using (var host = new PrivateLobby(true, "127.0.0.1", "", map, 0, 5, 20, 180, 2000, 3, 140))
        {
            host.Begin();
            Require(host.WaitUntilListening(3000), "burst-window host did not bind");
            int port = host.BoundPort;

            for (int i = 0; i < 4; i++)
            {
                var ip = IPAddress.Parse("127.0.0." + (20 + i));
                using (var bad = new TcpClient(new IPEndPoint(ip, 0)))
                {
                    bad.Connect(IPAddress.Loopback, port);
                    bad.Close();
                }
                int expected = i + 1;
                WaitUntil(delegate { return host.FailedHandshakes >= expected; }, 2000, "spaced failure " + expected);
                if (i < 3) Thread.Sleep(85); // At most 2 failures inside any 140ms window (< limit 3).
            }
            Require(host.GlobalCooldownTriggers == 0,
                "spaced failures must NOT trigger global burst cooldown (triggers=" + host.GlobalCooldownTriggers + ")");

            // Wait for window to clear, then send a true burst of 3 rapid failures from distinct IPs.
            Thread.Sleep(170);
            for (int i = 0; i < 3; i++)
            {
                var ip = IPAddress.Parse("127.0.0." + (30 + i));
                using (var bad = new TcpClient(new IPEndPoint(ip, 0)))
                {
                    bad.Connect(IPAddress.Loopback, port);
                    bad.Close();
                }
            }
            WaitUntil(delegate { return host.GlobalCooldownTriggers >= 1; }, 2000, "true burst triggers global cooldown");
            Require(host.IsGlobalCooldownActive, "global cooldown should be active immediately after burst");

            // Valid invited guest arriving DURING the active global cooldown recovers cleanly without being rejected.
            using (var guest = new PrivateLobby(false, "127.0.0.1", host.Code, map, port, 5, 20, 180, 2000, 3, 140))
            {
                guest.Begin();
                WaitUntil(delegate { return host.Ready && guest.Ready; }, 3000, "valid guest joins through burst cooldown recovery");
                using (var hw = host.Take())
                using (var gw = guest.Take())
                {
                    Require(hw != null && gw != null && hw.IsAuthenticated && gw.IsAuthenticated,
                        "valid guest recovering through global cooldown must get authenticated wire");
                    hw.Output.Write(424242);
                    hw.Output.Flush();
                    Require(gw.Input.ReadInt32() == 424242, "recovered guest wire exchange failed");
                }
            }
        }

        // 2. Controlled cooldown boundary (clean peer):
        //    prove the clean peer enters WaitAndAdmitHostClient while cooldown is active at frozen t=1000,
        //    STAYS waiting (ActiveHandshakes==0, !Ready) both at t=1000 and after waking at t=1449 (1ms before expiry),
        //    and completes handshake cleanly with RejectedByRateLimit==0 once time reaches expiry at t=1450.
        using (var harness = new ControlledCooldownHarness(map, 5, 450, "127.0.0.40", "127.0.0.41"))
        {
            Require(harness.Host.GlobalCooldownDurationMs == 450, "expected 450ms bounded cooldown");
            Require(harness.Host.AdmissionsDuringGlobalCooldown == 0,
                "no peer should have entered in-cooldown admission before clean guest arrives");

            using (var guest = new PrivateLobby(false, "127.0.0.1", harness.Host.Code, map, harness.Host.BoundPort, 5, 20, 450, 2000, 2, 2000))
            {
                guest.Begin();
                harness.ReleaseThirdAccept.Set();

                // Observe clean peer parked inside Monitor.Wait at frozen t=1000.
                WaitUntil(delegate { return harness.Host.GlobalCooldownWaitChecks >= 1; }, 2000,
                    "clean guest did not enter global cooldown wait at t=1000");
                Require(harness.Host.ActiveHandshakes == 0,
                    "clean guest must NOT start handshake while global cooldown is active at t=1000");
                Require(harness.Host.AdmissionsDuringGlobalCooldown == 1 && harness.Host.IsWaitingInAdmissionCooldown,
                    "clean guest must be waiting in cooldown admission branch at t=1000");
                Require(!harness.Host.Ready && !guest.Ready && harness.Host.RejectedByRateLimit == 0,
                    "neither host nor guest may be Ready before cooldown expires at t=1000");

                // Advance to 1ms before expiry (t=1449), pulse gate, verify loop re-checks and STILL waits!
                int checksAt1000 = harness.Host.GlobalCooldownWaitChecks;
                harness.AdvanceTo(1449);
                WaitUntil(delegate { return harness.Host.GlobalCooldownWaitChecks > checksAt1000; }, 2000,
                    "cooldown wait loop did not re-evaluate at t=1449");
                Require(harness.Host.ActiveHandshakes == 0,
                    "clean guest must STILL be waiting (not admitted) at t=1449 (1ms before expiry)");
                Require(harness.Host.IsWaitingInAdmissionCooldown && harness.Host.IsGlobalCooldownActive && harness.Host.GlobalCooldownRemainingMs == 1,
                    "cooldown must remain active with 1ms remaining at t=1449");
                Require(!harness.Host.Ready && !guest.Ready && harness.Host.RejectedByRateLimit == 0,
                    "clean guest must NOT become Ready at t=1449 before cooldown expires");

                // Advance to exact expiry (t=1450) -> clean guest immediately recovers and completes handshake.
                harness.AdvanceTo(1450);
                WaitUntil(delegate { return harness.Host.Ready && guest.Ready; }, 3000,
                    "clean guest did not recover after cooldown expired at t=1450");
                Require(!harness.Host.IsWaitingInAdmissionCooldown,
                    "cooldown wait flag must clear after recovery");
                Require(harness.Host.AdmissionsDuringGlobalCooldown == 1 && harness.Host.RejectedByRateLimit == 0,
                    "clean guest must recover with exactly 1 in-cooldown admission and 0 rate-limit rejections");
                using (var hw = harness.Host.Take())
                using (var gw = guest.Take())
                {
                    Require(hw != null && gw != null && hw.IsAuthenticated && gw.IsAuthenticated,
                        "in-cooldown recovered guest must get authenticated wire");
                    byte[] payload = Encoding.ASCII.GetBytes("in-cooldown-admitted-ok");
                    hw.WriteBlock(payload);
                    hw.Output.Flush();
                    Require(BytesEqual(gw.ReadBlock(), payload), "in-cooldown recovered guest wire roundtrip failed");
                }
            }
        }

        // 3. Controlled cooldown boundary (already-throttled peer against the exact same frozen state):
        //    must be rejected immediately at t=1000 without entering the clean-peer cooldown wait path.
        using (var harness = new ControlledCooldownHarness(map, 1, 600, "127.0.0.44", "127.0.0.45"))
        {
            using (var throttled = new TcpClient(new IPEndPoint(IPAddress.Parse("127.0.0.44"), 0)))
            {
                throttled.Connect(IPAddress.Loopback, harness.Host.BoundPort);
                harness.ReleaseThirdAccept.Set();
                WaitUntil(delegate { return harness.Host.RejectedByRateLimit == 1; }, 2000,
                    "already-throttled peer accepted during controlled active cooldown was not rejected");
                Require(harness.Host.AdmissionsDuringGlobalCooldown == 0 && !harness.Host.IsWaitingInAdmissionCooldown,
                    "throttled peer must be rejected before entering clean-peer cooldown wait");
                Require(harness.Host.IsGlobalCooldownActive && harness.Host.GlobalCooldownRemainingMs == 600,
                    "rejection must occur immediately while controlled cooldown is still frozen at 600ms remaining");
            }
        }
    }

    public static int Main()
    {
        TestConstantTimeEquals();
        TestInviteCodeAndBindAddress();
        TestIndependentFrameHmacFormatAndTamper();
        TestHandshakeOrderBatchAndNoPlaintextSecret();
        TestMutualAuthRejectsSpoofedHost();
        TestOverallHandshakeDeadlineBlocksTrickleAttacker();
        TestHostContainsInvalidFrameAndRecovers();
        TestOverallHandshakeDeadlineThroughCompletion();
        TestListenerShutdownAtomicWithHandoff();
        TestPendingWorkerTeardownSynchronization();
        TestConcurrentStallingPeerDoesNotBlockInvitedPeer();
        TestPerIpQuarantinePreservesInvitedPeerAndRecovers();
        TestConcurrentValidJoinsSelectExactlyOne();
        TestGlobalCooldownCeilingAndBoundaries();
        TestGlobalBurstWindowSpacedVsBurstAndRecovery();
        Console.WriteLine("PASS: PrivateLobby constant-time check, CSPRNG secret, bind address, overall deadline through completion, atomic listener shutdown, concurrent reservation/availability, cooldown ceiling/boundaries, controlled burst recovery, per-IP quarantine/recovery, mutual auth, and HMAC OrderBatch framing verified.");
        return 0;
    }
}
#endif
