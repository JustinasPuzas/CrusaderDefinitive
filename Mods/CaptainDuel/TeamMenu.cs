using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using HarmonyLib;
using CrusaderDE;
using UnityEngine;

// Attach after the publisher's startup scenes have created the persistent frontend.
[HarmonyPatch(typeof(FatControler),"Start")]
internal static class InstallTeamMenu
{
    private static void Postfix(FatControler __instance)
    {
        if(__instance==FatControler.instance && __instance.GetComponent<TeamMenu>()==null)
            __instance.gameObject.AddComponent<TeamMenu>();
    }
}

public sealed class TeamMenu : MonoBehaviour
{
    private bool open;
    private string address="", code="", message="";
    private string endpoints="";
    private PrivateLobby lobby;
    private int field;
    private static readonly Rect OpenButton=new Rect(12,12,222,34), HostButton=new Rect(26,49,200,34),
        JoinButton=new Rect(26,134,158,34), CloseButton=new Rect(369,183,88,34),
        CopyButton=new Rect(26,183,135,34), PasteButton=new Rect(195,134,140,34);
    private static bool Front() {
        return FatControler.currentScene==Enums.SceneIDS.FrontEnd && MainViewModel.Instance!=null &&
               MainViewModel.Instance.Show_Frontend_MainMenu;
    }
    private void Begin(bool host)
    {
        if(lobby!=null)return;
        try {
            message="";
            lobby=new PrivateLobby(host,address,code,TeamMatch.MapHash(CaptainDuelPlugin.Data));
            if(host) endpoints=String.Join("  ",Dns.GetHostAddresses(Dns.GetHostName())
                .Where(a=>a.AddressFamily==AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
                .Select(a=>a.ToString()).ToArray());
            lobby.Begin();
        } catch(Exception e){Cancel();message=e.Message;}
    }
    private void Cancel()
    {
        if(lobby!=null)lobby.Dispose();
        lobby=null;
    }
    private void OnDestroy(){Cancel();}
    private void Update()
    {
        SteamCaptain.Update();
        TeamGame.ReturnAfterFailure();
        if(TeamGame.Error.Length>0 && Front()) {
            message=TeamGame.Error; TeamGame.Error=""; open=true;
        }
        if(Front() && Application.isFocused) HandleInput();
        var pending=lobby;
        if(pending==null)return;
        if(!Front()) {Cancel();return;}
        if(pending.Ready) {
            lobby=null;open=false;
            var wire=pending.Take();
            if(wire!=null)TeamGame.Start(pending.IsHost,wire);
        } else if(pending.Closed) {
            message=pending.Status;lobby=null;
        }
    }
    private void HandleInput()
    {
        var mouse=Input.mousePosition;
        var point=new Vector2(mouse.x,Screen.height-mouse.y);
        bool click=Input.GetMouseButtonDown(0);
        if(!open) {
            if(Input.GetKeyDown(KeyCode.F8) || (click && OpenButton.Contains(point))) open=true;
            return;
        }
        if(Input.GetKeyDown(KeyCode.F8) || (click && CloseButton.Contains(point))) {
            Cancel(); open=false; return;
        }
        if(lobby!=null) {
            if(lobby.IsHost && ((click && CopyButton.Contains(point)) || Input.GetKeyDown(KeyCode.F7)))
                GUIUtility.systemCopyBuffer=lobby.Code;
            return;
        }
        if(click && PasteButton.Contains(point)) {PasteField();return;}
        if(click && new Rect(82,94,145,28).Contains(point))field=0;
        if(click && new Rect(281,94,176,28).Contains(point))field=1;
        if(Input.GetKeyDown(KeyCode.Tab)) field=1-field;
        if(Input.GetKeyDown(KeyCode.F9) || (click && HostButton.Contains(point))) Begin(true);
        else if(Input.GetKeyDown(KeyCode.F10) || (click && JoinButton.Contains(point))) Begin(false);
        else {
            string value=field==0?address:code;
            if(Input.GetKeyDown(KeyCode.V) && (Input.GetKey(KeyCode.LeftControl)||Input.GetKey(KeyCode.RightControl))) {
                PasteField();
                return;
            }
            else if(Input.GetKeyDown(KeyCode.Backspace)) {
                if(value.Length>0)value=value.Substring(0,value.Length-1);
            }
            else value+=TypedCharacters();
            if(field==0) address=value.Substring(0,Math.Min(45,value.Length));
            else code=value.Substring(0,Math.Min(12,value.Length));
        }
    }
    private void PasteField()
    {
        string value=Filter(GUIUtility.systemCopyBuffer.Trim());
        if(field==0)address=value.Substring(0,Math.Min(45,value.Length));
        else code=value.Substring(0,Math.Min(12,value.Length));
    }
    private string TypedCharacters()
    {
        // Unity's legacy text buffer drops characters under some keyboard layouts.
        // These fields only accept IPv4 and hexadecimal characters.
        string value="";
        for(int i=0;i<=9;i++) {
            if(Input.GetKeyDown(KeyCode.Alpha0+i) || Input.GetKeyDown(KeyCode.Keypad0+i))value+=(char)('0'+i);
        }
        if(field==0 && (Input.GetKeyDown(KeyCode.Period)||Input.GetKeyDown(KeyCode.KeypadPeriod)))value+=".";
        if(field==1)for(int i=0;i<6;i++)if(Input.GetKeyDown(KeyCode.A+i))value+=(char)('a'+i);
        return value;
    }
    private string Filter(string value)
    {
        return new string(value.Where(c=>field==0 ? (c>='0' && c<='9')||c=='.' : Uri.IsHexDigit(c)).ToArray());
    }
    private void OnGUI()
    {
        if(TeamGame.Active) {
            GUI.Box(new Rect(10,10,238,26),TeamGame.Seat==1?"Captain 2v1 · You are the host":"Captain 2v1 · You are the ally");
            return;
        }
        if(!Front())return;
        if(!open) {
            GUI.Box(OpenButton,"Private Captain 2v1   [F8]");
            return;
        }
        var tint=GUI.color;
        GUI.color=new Color(0.12f,0.1f,0.08f,1f);
        GUI.DrawTexture(new Rect(12,12,480,225),Texture2D.whiteTexture);
        GUI.color=tint;
        GUI.Box(new Rect(12,12,480,225),"Private Captain 2v1 · Border Patrol");
        if(lobby!=null) {
            GUI.Label(new Rect(26,48,448,30),lobby.Status);
            if(lobby.IsHost) {
                GUI.Label(new Rect(26,82,450,24),"Invite code    "+lobby.Code);
                GUI.Label(new Rect(26,112,450,65),"Share your reachable LAN or VPN address with your friend.\n"+endpoints);
                GUI.Box(CopyButton,"Copy code   [F7]");
            }
        } else {
            GUI.Box(HostButton,"Host private match   [F9]");
            GUI.Label(new Rect(26,97,54,24),"Host IP");
            GUI.Box(new Rect(82,94,145,28),address+(field==0?" |":""));
            GUI.Label(new Rect(237,97,45,24),"Code");
            GUI.Box(new Rect(281,94,176,28),code+(field==1?" |":""));
            GUI.Box(JoinButton,"Join as ally   [F10]");
            GUI.Box(PasteButton,"Paste in field");
            GUI.Label(new Rect(26,174,330,53),message);
        }
        GUI.Box(CloseButton,"Close   [F8]");
    }
}
