using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using UnityEngine;

internal static class WideDefences
{
    // These files are gameplay inputs. Store them under a content-addressed
    // save folder so a different roster or newly selected plan cannot overwrite a checkpoint.
    internal static string Prepare(string work,string assets,bool solo)
    {
        string id=Path.Combine(work,"frontier-roster");
        if(!File.Exists(id))return "";
        if(solo)File.WriteAllText(Path.Combine(work,"solo-frontier"),"1");
        string wings=Path.Combine(work,"frontier-wings"), contours=Path.Combine(work,"courtyards");
        var starts=File.ReadAllLines(Path.Combine(work,"keeps.txt")).Skip(2)
            .Select(s=>s.Split(' ').Select(int.Parse).ToArray()).ToArray();
        bool nearby=starts.Any(a=>starts.Any(b=>a!=b && Math.Max(Math.Abs(a[0]-b[0]),Math.Abs(a[1]-b[1]))<=72));
        if(nearby){
            string map=Path.Combine(work,"six-keeps.map");
            File.Copy(Path.Combine(work,"coop.map"),map,true);
            try {
                Trial(work,assets,"survey");
                File.Copy(Path.Combine(work,"wings"),wings,true);
                if(new FileInfo(wings).Length>0){
                    Trial(work,assets,"verify");
                    File.Copy(Path.Combine(work,"accepted"),wings,true);
                    if(new FileInfo(wings).Length==0)File.WriteAllBytes(contours,new byte[0]);
                }
            } finally {File.Delete(map);}
        }else {
            File.WriteAllBytes(wings,new byte[0]);File.WriteAllBytes(contours,new byte[0]);
        }
        using(var sha=System.Security.Cryptography.SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(wings).Concat(File.ReadAllBytes(contours)).ToArray())).Replace("-","");
    }
    private static void Trial(string work,string assets,string phase)
    {
        var info=new ProcessStartInfo(Path.Combine(assets,"SixKeeps.exe"),"\""+Application.dataPath+"\" \""+work+"\" match-1600-frontier-"+phase){
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=work};
        info.EnvironmentVariables["COMPLUS_ZapDisable"]="1";
        using(var child=Process.Start(info)){
            if(!child.WaitForExit(45000)){child.Kill();child.WaitForExit();throw new IOException("Frontier castle survey timed out.");}
            if(child.ExitCode!=0)throw new IOException("The Frontier castle "+phase+" failed. Start the lobby again.");
        }
    }
}
