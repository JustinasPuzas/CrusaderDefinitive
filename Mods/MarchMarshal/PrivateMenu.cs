using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using CrusaderDE;
using UnityEngine;

namespace MarchMarshal
{
    internal sealed class Invite : IDisposable
    {
        internal readonly bool Host;
        internal readonly string Code;
        internal volatile string Error="";
        internal volatile bool Ready;
        private volatile bool closed;
        private readonly object gate=new object();
        private TcpListener listener;
        private Link link;
        private readonly string address;
        private readonly byte[] fingerprint;

        internal Invite(bool host,string address,string code,string data) {
            Host=host;this.address=address.Trim();
            Code=host ? Guid.NewGuid().ToString("N").Substring(0,12) : code.Trim().ToLowerInvariant();
            if(!host && (Code.Length!=12 || !Code.All(Uri.IsHexDigit)))throw new IOException("Enter the 12-character invite code.");
            using(var sha=SHA256.Create())using(var map=File.OpenRead(PrivateRules.PathToMap(data)))fingerprint=sha.ComputeHash(map);
        }
        internal void Begin(){new Thread(Run){IsBackground=true,Name="March Marshal invitation"}.Start();}
        private void Run() {
            try {
                if(Host) {
                    var server=new TcpListener(IPAddress.Any,PrivateRules.Port);
                    lock(gate){if(closed)return;listener=server;server.Start(2);}
                    while(!closed) {
                        var pending=new Link(server.AcceptTcpClient());
                        if(!Track(pending))return;
                        try {
                            bool ok=pending.R.ReadInt32()==PrivateRules.Version &&
                                Encoding.ASCII.GetString(pending.Bytes(12))==Code && pending.Bytes(32).SequenceEqual(fingerprint);
                            pending.W.Write(ok);pending.W.Flush();
                            if(ok){server.Stop();Ready=true;return;}
                        } catch(IOException){} finally {if(!Ready)pending.Dispose();}
                    }
                } else {
                    IPAddress ip;
                    if(!IPAddress.TryParse(address,out ip)||ip.AddressFamily!=AddressFamily.InterNetwork)throw new IOException("Enter the host's LAN or VPN IPv4 address.");
                    var pending=Link.Connect(ip.ToString(),PrivateRules.Port);
                    if(!Track(pending))return;
                    pending.W.Write(PrivateRules.Version);pending.W.Write(Encoding.ASCII.GetBytes(Code));pending.W.Write(fingerprint);pending.W.Flush();
                    if(!pending.R.ReadBoolean())throw new IOException("Invite code, map or mod version differs.");
                    Ready=true;
                }
            } catch(Exception e){if(!closed){Error=e.Message;Dispose();}}
        }
        private bool Track(Link peer){lock(gate){if(closed){peer.Dispose();return false;}link=peer;return true;}}
        internal Link Take(){lock(gate){var result=link;link=null;return result;}}
        public void Dispose(){lock(gate){closed=true;if(listener!=null)listener.Stop();if(link!=null)link.Dispose();link=null;}}
    }

    public sealed class PrivateMenu : MonoBehaviour
    {
        private bool open;
        private string address="",code="",message="";
        private Invite lobby;
        private static bool Front(){return FatControler.currentScene==Enums.SceneIDS.FrontEnd && MainViewModel.Instance!=null && MainViewModel.Instance.Show_Frontend_MainMenu;}
        private void Begin(bool host) {
            if(lobby!=null)return;
            try {lobby=new Invite(host,address,code,Application.dataPath);lobby.Begin();message="";}
            catch(Exception e){message=e.Message;Cancel();}
        }
        private void Cancel(){if(lobby!=null)lobby.Dispose();lobby=null;}
        private void OnDestroy(){Cancel();}
        private void Update() {
            if(!CaptainDuelPlugin.CaptainInstalled) SteamCaptain.Update();
            var failure=PrivateGame.TakeError();
            if(failure!=null){message=failure;open=true;}
            if(!Front()){if(lobby!=null)Cancel();return;}
            if(Input.GetKeyDown(KeyCode.F5)){open=!open;if(!open)Cancel();}
            if(lobby==null)return;
            if(lobby.Error.Length>0){message=lobby.Error;Cancel();}
            else if(lobby.Ready) {
                bool host=lobby.Host;
                var peer=lobby.Take();Cancel();open=false;PrivateGame.Start(host,peer);
            }
        }
        private void OnGUI() {
            if(PrivateGame.Active) {return;}
            if(!Front())return;
            if(!open) {if(GUI.Button(new Rect(12,84,240,34),"Private March Marshal 2v1   [F5]"))open=true;return;}
            var panel=new Rect(12,84,420,255);
            Color tint=GUI.color;
            GUI.color=new Color(0.12f,0.10f,0.08f,1f);
            GUI.DrawTexture(panel,Texture2D.whiteTexture);
            GUI.color=tint;
            GUILayout.BeginArea(panel,GUI.skin.box);
            GUILayout.Label("March Marshal 2v1 · Border Patrol · 10 min peace");
            if(lobby==null) {
                if(GUILayout.Button("Host private match"))Begin(true);
                GUILayout.Label("Host IPv4 address");address=GUILayout.TextField(address,45);
                GUILayout.Label("Invite code");code=GUILayout.TextField(code,12);
                if(GUILayout.Button("Join as ally"))Begin(false);
                if(message.Length>0)GUILayout.Label(message);
            } else if(lobby.Host) {
                GUILayout.Label("Share your LAN or VPN IPv4 address and invite code.");
                GUILayout.Label(lobby.Code);
                if(GUILayout.Button("Copy invite code"))GUIUtility.systemCopyBuffer=lobby.Code;
            } else GUILayout.Label("Connecting to host…");
            if(GUILayout.Button("Close")){Cancel();open=false;}
            GUILayout.EndArea();
        }
    }
}
