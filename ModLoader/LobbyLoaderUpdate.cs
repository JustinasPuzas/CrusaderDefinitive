using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using UnityEngine;

// A click starts the local updater. A verified archive is required before Unity
// exits, and the helper waits for this process to release its plugin assemblies.
internal sealed class LobbyLoaderUpdate
{
    readonly string folder;
    string request;
    DateTime requested;
    internal string Note { get; private set; }
    internal bool Pending { get { return request != null; } }
    internal LobbyLoaderUpdate(string folder) { this.folder = folder; }

    internal void Begin(string game, ulong lobby, LoaderHello peer)
    {
        if (Pending) return;
        string[] helper = File.ReadAllLines(Path.Combine(folder, "helper.txt"));
        string path = Path.Combine(Path.GetDirectoryName(helper[1]), "loader_update.py");
        string token = Guid.NewGuid().ToString("N");
        string args = String.Format(CultureInfo.InvariantCulture,
            "-B \"{0}\" --game \"{1}\" --pid {2} --lobby {3} --request {4} --minimum {5} --maximum {6}",
            path, game, Process.GetCurrentProcess().Id, lobby, token, peer.Min, peer.Max);
        Process.Start(new ProcessStartInfo(helper[0], args) { UseShellExecute = false, CreateNoWindow = true });
        request = Path.Combine(folder, "update-" + token);
        requested = DateTime.UtcNow;
        Note = "Checking the official release catalog and verifying the download…";
    }

    internal bool ReadyToRestart()
    {
        if (!Pending) return false;
        string status = request + ".status";
        if (!File.Exists(status)) {
            if (DateTime.UtcNow - requested > TimeSpan.FromMinutes(3)) {
                Cancel();
                Note = "The loader update timed out. You can try again.";
            }
            return false;
        }
        string[] lines = File.ReadAllLines(status);
        if (lines.Length < 2) return false;
        if (lines[0] == "ready") {
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(status) > TimeSpan.FromSeconds(30)) {
                Cancel();
                Note = "The verified update timed out before restart. You can try again.";
                return false;
            }
            File.WriteAllText(request + ".commit", "");
            return true;
        }
        File.Delete(status);
        request = null;
        Note = lines[1];
        return false;
    }

    internal void Cancel()
    {
        if (Pending) File.WriteAllText(request + ".cancel", "");
        request = null;
        Note = null;
    }
}
