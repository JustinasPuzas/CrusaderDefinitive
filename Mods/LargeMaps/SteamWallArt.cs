using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

// The game owns the art. Read the top of each wall-face sprite on the Unity
// main thread and give the separate tactical process one small local sheet.
internal static class SteamWallArt
{
    internal const string FileName="wall-art-282.png";
    private const int Size=64;

    internal static void Prepare(string session)
    {
        string cache=Path.Combine(Path.GetDirectoryName(session),FileName);
        if(!File.Exists(cache)) {
            Sprite[] sprites=Resources.LoadAll<Sprite>("Sprites/AllTiles/AllTileSprites");
            var sheet=new Texture2D(Size*8,Size*8,TextureFormat.RGBA32,false);
            var target=RenderTexture.GetTemporary(Size,Size,0,RenderTextureFormat.ARGB32);
            RenderTexture previous=RenderTexture.active;
            try {
                var frames=new HashSet<int>();
                foreach(var sprite in sprites) {
                    if(!sprite.name.StartsWith("tile_walls ",StringComparison.Ordinal)) continue;
                    int frame;
                    if(!int.TryParse(sprite.name.Substring(11),out frame) || frame<1 || frame>64) continue;
                    Rect rect=sprite.textureRect;
                    var texture=sprite.texture;
                    Vector2 scale=new Vector2(Size/(float)texture.width,Size/(float)texture.height);
                    Vector2 offset=new Vector2(rect.x/texture.width,(rect.yMax-Size)/texture.height);
                    Graphics.Blit(texture,target,scale,offset);
                    RenderTexture.active=target;
                    int i=frame-1;
                    sheet.ReadPixels(new Rect(0,0,Size,Size),(i%8)*Size,(7-i/8)*Size,false);
                    frames.Add(frame);
                }
                for(int n=1;n<=33;n++) if(!frames.Contains(n)) throw new IOException("Missing wall frame "+n);
                if(!frames.Contains(48) || !frames.Contains(63)) throw new IOException("Missing wall end frames.");
                sheet.Apply(false);
                byte[] png=ImageConversion.EncodeToPNG(sheet);
                string temporary=cache+"."+Guid.NewGuid().ToString("N")+".tmp";
                try {
                    File.WriteAllBytes(temporary,png);
                    if(!File.Exists(cache)) File.Move(temporary,cache);
                } finally { if(File.Exists(temporary)) File.Delete(temporary); }
            } finally {
                RenderTexture.active=previous;
                RenderTexture.ReleaseTemporary(target);
                UnityEngine.Object.Destroy(sheet);
            }
        }
        File.Copy(cache,Path.Combine(session,FileName),true);
    }
}
