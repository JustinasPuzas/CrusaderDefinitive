using System;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

internal enum LoaderCompatibility { Compatible, UpdateLocal, UpdatePeer, Unknown }

internal sealed class LoaderHello
{
    static readonly Regex Format = new Regex(@"\A((?:0|[1-9][0-9]{0,3})(?:\.(?:0|[1-9][0-9]{0,3})){2}):([1-9][0-9]{0,2}):([1-9][0-9]{0,2})\z");
    internal static readonly LoaderHello Legacy = new LoaderHello("legacy", 1, 1);
    internal readonly string Version;
    internal readonly int Min, Max;

    LoaderHello(string version, int min, int max) { Version = version; Min = min; Max = max; }

    internal static LoaderHello Parse(string data)
    {
        if (String.IsNullOrEmpty(data)) return Legacy;
        if (data.Length > 24) return null;
        var match = Format.Match(data);
        if (!match.Success) return null;
        int min = Int32.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        int max = Int32.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
        return min <= max ? new LoaderHello(match.Groups[1].Value, min, max) : null;
    }

    internal LoaderCompatibility Compare(LoaderHello peer)
    {
        if (peer == null) return LoaderCompatibility.Unknown;
        if (Max < peer.Min) return LoaderCompatibility.UpdateLocal;
        if (peer.Max < Min) return LoaderCompatibility.UpdatePeer;
        return LoaderCompatibility.Compatible;
    }
}

internal static class LobbyRestartGuard
{
    internal static string Key(ulong lobby, ulong owner, string offer)
    {
        return lobby.ToString(CultureInfo.InvariantCulture) + ":" +
            owner.ToString(CultureInfo.InvariantCulture) + ":" + offer;
    }

    internal static bool Recent(string file, string key, DateTime now)
    {
        if (!File.Exists(file)) return false;
        var age = now - File.GetLastWriteTimeUtc(file);
        return age >= TimeSpan.Zero && age < TimeSpan.FromMinutes(5) && File.ReadAllText(file) == key;
    }
}
