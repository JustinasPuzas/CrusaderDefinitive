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

        Console.WriteLine("PASS: Battlefield ReadWorkplace and WorkplaceStaff bounds checks verified.");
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

    public static int Main(string[] args)
    {
        // 1. W^X and .text bounds constants.
        Require(WideRuntime.PatchProtection == 0x04u, "PatchProtection must be PAGE_READWRITE (0x04)");
        Require(WideRuntime.PatchProtection != 0x40u, "PatchProtection must never be PAGE_EXECUTE_READWRITE (0x40)");
        Require(WideRuntime.TextStart == 0x1000, "TextStart mismatch");
        Require(WideRuntime.TextLength == 0x20900c, "TextLength mismatch");
        Require(WideRuntime.MaxSiteRva == 0x1000 + 0x20900c - 4, "MaxSiteRva mismatch");

        int width = WideRuntime.Width;
        int arena = 0x10000000;
        int bytes = width == 3200 ? 0x24000000 : 0x09000000;
        int[][] okLayers = new[] { new[] { 0x48f71b0, arena + 0x200000, 0x10000 } };

        // 2. Boundary sites in ParsePlan must succeed, while VerifyPlanBytes must reject unpinned plans.
        byte[] boundaryPlan = BuildSyntheticPlan(
            width, arena, bytes, arena, arena + 0x100000, okLayers,
            new[] { new[] { 0x1000, 1, 2 }, new[] { 0x1000 + 0x20900c - 4, 3, 4 } }, null);
        var parsed = WideRuntime.ParsePlan(boundaryPlan);
        Require(parsed.Sites.Length == 2 && parsed.Sites[0] == 0x1000 && parsed.Sites[1] == 0x20a008,
            "Boundary .text sites should parse cleanly");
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

        // 5. Real pinned plan files passed on command line: "accept:<path>" or "reject:<path>".
        int acceptedCount = 0, rejectedCount = 0;
        for (int i = 0; i < args.Length; i++)
        {
            string spec = args[i];
            if (spec.StartsWith("accept:", StringComparison.Ordinal))
            {
                string path = spec.Substring("accept:".Length);
                var ok = WideRuntime.LoadVerifiedPlan(path);
                Require(ok.Width == width && ok.Sites.Length > 0, "valid pinned plan did not parse: " + path);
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

        Console.WriteLine("PASS: WideRuntime width={0} integrity, RVA/header bounds, and W^X verified (accepted={1}, rejected={2}).",
            width, acceptedCount, rejectedCount);
        return 0;
    }
}
#elif TEST_PRIVATELOBBY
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
        // seq = 0 (8 zero bytes), len = payload.Length (4 LE bytes)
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
            senderAsReader.EnableAuthentication(sendKey, recvKey); // recvKey != sendKey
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
    }

    private static void TestHandshakeRoundTripAndNoPlaintextSecret()
    {
        byte[] map = MakeMapHash(7);
        using (var host = new PrivateLobby(true, "127.0.0.1", "", map, 0, 3, 20))
        {
            host.Begin();
            Require(host.WaitUntilListening(3000), "host did not bind");

            // Stand up a transparent TCP tap on loopback to capture handshake bytes and optionally tamper post-handshake.
            var proxy = new TcpListener(IPAddress.Loopback, 0);
            proxy.Start(1);
            int proxyPort = ((IPEndPoint)proxy.LocalEndpoint).Port;
            var captured = new MemoryStream();
            var capLock = new object();
            int tamperNextHostFrame = 0;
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
                                if (isHostToGuest && n > 6 && Interlocked.CompareExchange(ref tamperNextHostFrame, 0, 1) == 1)
                                {
                                    buf[5] ^= 0x40; // Flip 1 bit inside the frame payload on the wire.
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

                    // 1. Primitive seed/protocol + flags exchange (like TeamGame).
                    hostWire.Output.Write(12345678);
                    hostWire.Output.Flush();
                    Require(guestWire.Input.ReadInt32() == 12345678, "authenticated seed exchange failed");

                    guestWire.Output.Write(TeamMatch.Protocol);
                    guestWire.Output.Flush();
                    Require(hostWire.Input.ReadInt32() == TeamMatch.Protocol, "authenticated protocol ack failed");

                    // 2. Empty block + two-block single-flush batch (like TeamFrames.Release).
                    byte[] batch1 = new byte[0];
                    byte[] batch2 = Encoding.ASCII.GetBytes("sample-order-batch-bytes");
                    hostWire.WriteBlock(batch1);
                    hostWire.WriteBlock(batch2);
                    hostWire.Output.Flush();
                    Require(BytesEqual(guestWire.ReadBlock(), batch1), "empty WriteBlock roundtrip failed");
                    Require(BytesEqual(guestWire.ReadBlock(), batch2), "second WriteBlock roundtrip failed");

                    // 3. Large multi-chunk block (> 256 KiB MaxFramePayload) in reverse direction.
                    var large = new byte[300 * 1024];
                    for (int i = 0; i < large.Length; i++) large[i] = (byte)((i * 31) & 0xff);
                    guestWire.WriteBlock(large);
                    guestWire.Output.Flush();
                    Require(BytesEqual(hostWire.ReadBlock(), large), "multi-chunk authenticated block roundtrip failed");

                    // 4. Live MITM bit-flip on next host->guest frame must be rejected by guest!
                    Interlocked.Exchange(ref tamperNextHostFrame, 1);
                    hostWire.WriteBlock(Encoding.ASCII.GetBytes("tampered-on-the-wire-order"));
                    hostWire.Output.Flush();
                    bool liveTamperRejected = false;
                    try { guestWire.ReadBlock(); }
                    catch (InvalidDataException) { liveTamperRejected = true; }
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
                    // Read client auth and blindly accept with a forged 32-byte server proof.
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

    private static void TestRateLimitBackoffAndMapMismatch()
    {
        byte[] map = MakeMapHash(33);
        byte[] wrongMap = (byte[])map.Clone();
        wrongMap[0] ^= 0x01;

        // 3 failures max, 40ms base backoff -> delays 40ms + 80ms = 120ms before closing on 3rd failure.
        using (var host = new PrivateLobby(true, "127.0.0.1", "", map, 0, 3, 40))
        {
            host.Begin();
            Require(host.WaitUntilListening(3000), "rate-limit host did not bind");
            int port = host.BoundPort;
            var sw = Stopwatch.StartNew();

            // Failure 1: client connects and drops immediately (EOF/IOException).
            using (var c1 = new TcpClient())
            {
                c1.Connect(IPAddress.Loopback, port);
                c1.Close();
            }
            WaitUntil(delegate { return host.FailedHandshakes >= 1; }, 3000, "failure 1 recorded");

            // Failure 2: client uses wrong invite code.
            char flipped = host.Code[0] == '0' ? '1' : '0';
            string wrongCode = flipped + host.Code.Substring(1);
            using (var g2 = new PrivateLobby(false, "127.0.0.1", wrongCode, map, port, 3, 20))
            {
                g2.Begin();
                WaitUntil(delegate { return g2.Closed; }, 4000, "wrong-code guest closed");
                Require(!g2.Ready, "wrong-code guest must not become ready");
            }
            WaitUntil(delegate { return host.FailedHandshakes >= 2; }, 3000, "failure 2 recorded");

            // Failure 3: client uses right invite code but wrong map hash -> reaches cap of 3 and closes host!
            using (var g3 = new PrivateLobby(false, "127.0.0.1", host.Code, wrongMap, port, 3, 20))
            {
                g3.Begin();
                WaitUntil(delegate { return g3.Closed; }, 4000, "wrong-map guest closed");
                Require(!g3.Ready, "wrong-map guest must not become ready");
            }

            WaitUntil(delegate { return host.Closed; }, 4000, "host closed after hitting failure cap");
            sw.Stop();
            Require(!host.Ready, "host must not become ready after failed attempts");
            Require(host.FailedHandshakes == 3, "expected exactly 3 recorded failures, got " + host.FailedHandshakes);
            Require(sw.ElapsedMilliseconds >= 90,
                "expected exponential backoff (>=90ms for 40+80ms), elapsed=" + sw.ElapsedMilliseconds + "ms");

            // 4th attempt must be refused because the listener was closed.
            bool fourthRefused = false;
            try
            {
                using (var c4 = new TcpClient()) c4.Connect(IPAddress.Loopback, port);
            }
            catch (SocketException) { fourthRefused = true; }
            Require(fourthRefused, "4th connection must be refused after lobby hit failure cap");
        }

        // Verify Dispose() cancels an active long backoff immediately.
        using (var host2 = new PrivateLobby(true, "127.0.0.1", "", map, 0, 5, 3000))
        {
            host2.Begin();
            Require(host2.WaitUntilListening(3000), "backoff-cancel host did not bind");
            using (var c = new TcpClient())
            {
                c.Connect(IPAddress.Loopback, host2.BoundPort);
                c.Close();
            }
            WaitUntil(delegate { return host2.FailedHandshakes >= 1; }, 3000, "backoff-cancel failure 1");
            var sw = Stopwatch.StartNew();
            host2.Dispose();
            sw.Stop();
            Require(sw.ElapsedMilliseconds < 500, "Dispose() should cancel backoff immediately");
        }
    }

    public static int Main()
    {
        TestConstantTimeEquals();
        TestInviteCodeAndBindAddress();
        TestIndependentFrameHmacFormatAndTamper();
        TestHandshakeRoundTripAndNoPlaintextSecret();
        TestMutualAuthRejectsSpoofedHost();
        TestRateLimitBackoffAndMapMismatch();
        Console.WriteLine("PASS: PrivateLobby constant-time check, CSPRNG secret, bind address, rate-limiting, mutual auth, and HMAC framing verified.");
        return 0;
    }
}
#endif
