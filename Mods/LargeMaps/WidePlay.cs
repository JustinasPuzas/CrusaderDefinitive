using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Crusader.Game;
using E = EngineInterface;

// This window owns a single native simulation from startup until it closes.
internal sealed class WidePlay : Form
{
    private readonly WideMatchProbe game;
    private readonly Battlefield world = new Battlefield();
    private readonly string[] names = new string[7];
    private readonly Timer clock = new Timer { Interval=40 };
    private readonly Board board = new Board();
    private readonly Label status = new Label { AutoSize=true, Padding=new Padding(8,9,0,0) };
    private readonly ToolStripLabel economy = new ToolStripLabel();
    private readonly ToolStripButton pause = new ToolStripButton("Pause");
    private readonly Dictionary<int,uint> selected = new Dictionary<int,uint>();
    private List<Soldier> soldiers;
    private List<Building> buildings;
    private struct WallTile { internal int X,Y,Owner,Frame; }
    private readonly List<WallTile> castleWalls = new List<WallTile>();
    private int nextWallSurvey;
    private readonly bool showCastleWalls;
    private Bitmap terrain, wallArt;
    private float cx=831, cy=800, scale=3;
    private int speed=3;
    private Point down;
    private PointF origin;
    private bool selecting, panning;
    private readonly bool editing;
    private bool painting, dirty;
    private bool waitingForSave;
    private int brush=19, brushSize=3;
    private Point lastPaint;
    private Point? target;
    private BuildOption build;
    private readonly string saveFile;
    private static readonly Color[] Colors = { Color.Gray,Color.RoyalBlue,Color.CadetBlue,
        Color.Firebrick,Color.DarkOrange,Color.Maroon,Color.DarkViolet };
    private const int MapSize=WideRuntime.Width, Center=MapSize/2;

    private sealed class Board : Panel
    {
        internal Board() { DoubleBuffered=true; Dock=DockStyle.Fill; TabStop=true; }
    }
    internal static int Open(string work,string mode)
    {
        Application.EnableVisualStyles();
        string titlePath=Path.Combine(work,"landscape.txt");
        string title=File.Exists(titlePath)?File.ReadAllText(titlePath).Trim():"Classic";
        if(title=="Classic") title="Six Keeps Crossing";
        string saveFile=File.ReadAllText(Path.Combine(work,"save-path.txt")).Trim();
        bool editing=mode.StartsWith("edit",StringComparison.Ordinal);
        bool resume=mode=="continue" || mode=="wall-view-check";
        if(mode=="play" && File.Exists(saveFile))
        {
            var choice=MessageBox.Show("Continue your saved "+MapSize+" match? Choose No to start a fresh match.",
                title,MessageBoxButtons.YesNoCancel);
            if(choice==DialogResult.Cancel) return 0;
            resume=choice==DialogResult.Yes;
        }
        using(var link=mode.StartsWith("coop",StringComparison.Ordinal)?WideCoop.Connect(work):null)
        {
            var game=link!=null?WideMatchProbe.OpenCoop(work,link):
                editing?WideMatchProbe.OpenEditor(work):WideMatchProbe.OpenMatch(work,resume?saveFile:null);
            if(mode=="edit-verify")
            {
                VerifyEditTiles();
                return 0;
            }
            using(var window=new WidePlay(game,saveFile,editing,title))
            {
                if(mode=="coop-check") return window.VerifyCoop(link.Resumed);
                if(mode=="edit-check")
                {
                    int[] tools={19,41,12,16};
                    for(int i=0;i<tools.Length;i++) {
                        window.brush=tools[i]; window.PaintAt(new Point(Center+126+i*15,Center+12));
                    }
                    window.brush=19; window.PaintAt(new Point(Center+16,Center+24));
                    window.PaintLine(new Point(Center+44,Center+24));
                    VerifyEditTiles();
                    window.SaveEdits();
                    return 0;
                }
                if(mode=="wall-view-check") return window.VerifyWallView();
                if(mode=="window-check") return window.VerifyWindow();
                Application.Run(window);
            }
        }
        return 0;
    }
    private static void VerifyEditTiles()
    {
        int[] tools={19,41,12,16};
        for(int i=0;i<tools.Length;i++)
            if(!WideMatchProbe.ResourceTile(Center+126+i*15,Center+12,tools[i]))
                throw new IOException("Editor resource check failed for mapper "+tools[i]);
        for(int x=Center+16;x<=Center+44;x++)
            if(!WideMatchProbe.ResourceTile(x,Center+24,19)) throw new IOException("Gap in the saved brush stroke.");
        Console.WriteLine("Editor grass, tree, quarry and iron present beyond x="+Center);
    }
    private WidePlay(WideMatchProbe session,string savePath,bool editor,string title)
    {
        game=session; saveFile=savePath; editing=editor;
        showCastleWalls=!editor && game.Twinwall;
        string art=Path.Combine(session.WorkDirectory,"wall-art-282.png");
        if(showCastleWalls && File.Exists(art)) {
            using(var sheet=new Bitmap(art))
                if(sheet.Width==512 && sheet.Height==512) wallArt=new Bitmap(sheet);
        }
        for(int seat=1;seat<=6;seat++) names[seat]=game.LordName(seat);
        cx=Center+31; cy=Center;
        Text=title+"   ·   "+MapSize+"   ·   2 vs 4";
        if(game.Cooperative) { Text+="   ·   Player "+game.LocalSeat; Home(); }
        ClientSize=new Size(1080,720); MinimumSize=new Size(740,500);
        StartPosition=FormStartPosition.CenterScreen;
        var tools=new ToolStrip { GripStyle=ToolStripGripStyle.Hidden };
        tools.Items.Add(pause);
        pause.Click+=delegate { clock.Enabled=!clock.Enabled; pause.Text=clock.Enabled?"Pause":"Resume"; };
        var pace=new ToolStripButton("3×");
        pace.Click+=delegate { speed=speed==1?3:speed==3?10:1; pace.Text=speed+"×"; };
        tools.Items.Add(pace);
        if(game.Cooperative) { pause.Visible=false; pace.Visible=false; }
        tools.Items.Add("Select army",null,delegate { SelectArmy(); });
        tools.Items.Add("Home",null,delegate { Home(); board.Invalidate(); });
        tools.Items.Add("Whole map",null,delegate {
            cx=cy=Center-.5f; scale=(float)Math.Min(board.Width,board.Height)/(MapSize+50); board.Invalidate(); });
        var construction=new ToolStripDropDownButton("Build");
        foreach(var option in BuildOption.Catalog)
        {
            BuildOption choice=option;
            construction.DropDownItems.Add(choice.DisplayName,null,delegate {
                build=choice; status.Text="Click a tile to place "+choice.DisplayName+". Esc cancels."; });
        }
        tools.Items.Add(construction);
        tools.Items.Add("Recruit archer",null,delegate {
            game.RecruitArcher();
            status.Text="Requested an archer at your barracks."; });
        tools.Items.Add("Save",null,delegate {
            if(game.Cooperative) { game.Link.WantSave=true; status.Text="Saving both players' checkpoint…"; return; }
            try { game.SaveMatch(saveFile); status.Text="Saved at "+DateTime.Now.ToShortTimeString(); }
            catch(IOException ex) { status.Text=ex.Message; } });
        tools.Items.Add(economy);
        if(editing)
        {
            Text="Edit "+title+"   ·   "+MapSize;
            foreach(ToolStripItem item in tools.Items)
                if(item.Text!="Home" && item.Text!="Whole map") item.Visible=false;
            var brushes=new ToolStripDropDownButton("Oasis");
            var options=new Dictionary<string,int>{{"Oasis",19},{"Tree",41},{"Quarry stone",12},{"Iron",16}};
            foreach(var entry in options) {
                var choice=entry;
                brushes.DropDownItems.Add(choice.Key,null,delegate { brush=choice.Value; brushes.Text=choice.Key; });
            }
            tools.Items.Add(brushes);
            var radius=new ToolStripDropDownButton("Brush 3");
            foreach(int n in new[]{1,3,5,9})
            {
                int size=n;
                radius.DropDownItems.Add(size.ToString(),null,delegate { brushSize=size; radius.Text="Brush "+size; });
            }
            tools.Items.Add(radius);
            tools.Items.Add("Save map",null,delegate {
                try { SaveEdits(); } catch(IOException ex) { status.Text=ex.Message; } });
            FormClosing+=delegate(object sender,FormClosingEventArgs e) {
                if(!dirty) return;
                var answer=MessageBox.Show("Save the changes to this map?","Six Keeps Crossing",
                    MessageBoxButtons.YesNoCancel);
                if(answer==DialogResult.Cancel) e.Cancel=true;
                if(answer==DialogResult.Yes)
                    try { SaveEdits(); } catch(IOException ex) { status.Text=ex.Message; e.Cancel=true; }
            };
        }
        var footer=new Panel { Dock=DockStyle.Bottom,Height=34 };
        footer.Controls.Add(status);
        Controls.Add(board); Controls.Add(footer); Controls.Add(tools);
        KeyPreview=true;
        KeyDown+=delegate(object s,KeyEventArgs e) {
            if(e.KeyCode==Keys.Escape) { build=null; selected.Clear(); Message(); board.Invalidate(); }
            if(e.KeyCode==Keys.Space && !editing && !game.Cooperative) pause.PerformClick();
        };
        board.Paint+=PaintBoard;
        board.MouseDown+=delegate(object s,MouseEventArgs e) {
            board.Focus(); down=e.Location; origin=new PointF(cx,cy);
            painting=editing && e.Button==MouseButtons.Left;
            if(painting) { PaintAt(World(e.Location)); board.Capture=true; }
            selecting=!editing && e.Button==MouseButtons.Left && build==null;
            panning=e.Button==MouseButtons.Middle;
            if(selecting || panning) board.Capture=true;
        };
        board.MouseMove+=delegate(object s,MouseEventArgs e) {
            if(panning) { cx=origin.X-(e.X-down.X)/scale; cy=origin.Y-(e.Y-down.Y)/scale; }
            if(painting) PaintLine(World(e.Location));
            if(selecting || panning) board.Invalidate();
        };
        board.MouseUp+=delegate(object s,MouseEventArgs e) { Release(e.Button,e.Location); };
        board.MouseWheel+=delegate(object s,MouseEventArgs e) {
            Point w=World(e.Location);
            scale=Math.Max(.25f,Math.Min(20f,scale*(e.Delta>0?1.4f:1/1.4f)));
            Point after=World(e.Location); cx+=w.X-after.X; cy+=w.Y-after.Y; board.Invalidate();
        };
        terrain=ReadTerrain();
        RefreshWorld(); Message();
        if(game.Cooperative) game.Link.SaveAt=delegate(int tick) {
            game.SaveCheckpoint(saveFile,tick);
            waitingForSave=true;
        };
        clock.Tick+=delegate {
            try {
                for(int i=0;i<speed;i++) game.Advance();
                if(waitingForSave && game.Link.SavedTogether) {
                    waitingForSave=false;
                    status.Text="Both players saved at "+DateTime.Now.ToShortTimeString();
                }
                RefreshWorld(); board.Invalidate();
            } catch(IOException ex) {
                if(!game.Cooperative) throw;
                clock.Stop(); tools.Enabled=false; board.Enabled=false;
                status.Text="Co-op ended. "+ex.Message;
            }
        };
        Shown+=delegate { if(!editing) clock.Start(); board.Focus(); };
    }
    private void Home() {
        cx=game.StartX(game.LocalSeat)+15; cy=game.StartY(game.LocalSeat)+13; scale=6;
    }
    private void RefreshWorld()
    {
        soldiers=world.Army(); buildings=world.Buildings();
        var hud=game.Economy();
        if(showCastleWalls && hud.Clock>=nextWallSurvey) {
            SurveyWalls();
            nextWallSurvey=hud.Clock+60;
        }
        economy.Text=string.Format("   Gold {0}   Food {1}   People {2}",hud.Gold,hud.Food,hud.Population);
    }
    private unsafe void SurveyWalls()
    {
        castleWalls.Clear();
        // Sample the native display layer in the three castle districts.
        for(int seat=3;seat<=5;seat++) {
            int left=game.StartX(seat)-48,right=game.StartX(seat)+48;
            int bottom=game.StartY(seat==5?6:seat)+48;
            for(int y=game.StartY(seat)-48;y<=bottom;y++) {
                for(int x=left;x<=right;x++) {
                    E.LogicDebugInfo tile=new E.LogicDebugInfo();
                    E.DLL_GetLayerDebug(x,y,(byte*)&tile);
                    if(tile.structure_layer==0 && tile.height_layer>tile.default_height_layer &&
                       (tile.logic_layer&0x100)!=0 && (tile.wall_gfx_layer>>16)==10 &&
                       tile.wall_owner_layer>=0 && tile.wall_owner_layer<6)
                        castleWalls.Add(new WallTile { X=x,Y=y,Owner=tile.wall_owner_layer+1,Frame=tile.wall_gfx_layer&0xffff });
                }
            }
        }
    }
    private void Message()
    {
        status.Text=(editing?"Drag to paint":"Drag to select   ·   Right-click to move")+"   ·   Wheel to zoom   ·   Middle-drag to pan";
    }
    private void PaintAt(Point tile)
    {
        if(!game.Inside(tile.X,tile.Y)) return;
        game.Paint(brush,tile.X,tile.Y,brushSize); lastPaint=tile; dirty=true;
        int reach=brushSize+2;
        for(int y=Math.Max(0,tile.Y-reach);y<=Math.Min(terrain.Height-1,tile.Y+reach);y++)
            for(int x=Math.Max(0,tile.X-reach);x<=Math.Min(terrain.Width-1,tile.X+reach);x++)
                if(game.Inside(x,y)) terrain.SetPixel(x,y,Color.FromArgb(TileColor(x,y)|unchecked((int)0xff000000)));
        status.Text="Painted ("+tile.X+", "+tile.Y+")."; board.Invalidate();
    }
    private void PaintLine(Point end)
    {
        if(!game.Inside(end.X,end.Y)) return;
        Point start=lastPaint;
        int length=Math.Max(Math.Abs(end.X-start.X),Math.Abs(end.Y-start.Y));
        for(int i=1;i<=length;i++)
            PaintAt(new Point(start.X+(int)Math.Round((end.X-start.X)*(double)i/length),
                              start.Y+(int)Math.Round((end.Y-start.Y)*(double)i/length)));
    }
    private void SaveEdits()
    {
        game.SaveEditor(); dirty=false; status.Text="Saved edits. Close the editor to play this map.";
    }
    private void SelectArmy()
    {
        build=null; selected.Clear();
        foreach(var unit in soldiers.Where(u=>u.Owner==game.LocalSeat)) selected[unit.Id]=unit.Serial;
        status.Text=selected.Count+" soldiers selected. Right-click a destination."; board.Invalidate();
    }
    private Point Screen(int x,int y) { return new Point((int)Math.Round((x-cx)*scale+board.Width*.5f),(int)Math.Round((y-cy)*scale+board.Height*.5f)); }
    private Point World(Point p) { return new Point((int)Math.Round(cx+(p.X-board.Width*.5f)/scale),(int)Math.Round(cy+(p.Y-board.Height*.5f)/scale)); }
    private static Rectangle Box(Point a,Point b) { return Rectangle.FromLTRB(Math.Min(a.X,b.X),Math.Min(a.Y,b.Y),Math.Max(a.X,b.X)+1,Math.Max(a.Y,b.Y)+1); }
    private bool Selected(Soldier u) { uint serial; return selected.TryGetValue(u.Id,out serial) && serial==u.Serial; }
    private void Release(MouseButtons button,Point location)
    {
        if(editing) {
            if(painting && button==MouseButtons.Left) PaintLine(World(location));
            painting=panning=false; board.Capture=false; return;
        }
        Point dest=World(location);
        if(button==MouseButtons.Right && game.Inside(dest.X,dest.Y))
        {
            build=null;
            try {
                var group=soldiers.Where(Selected).ToList();
                if(group.Count>0) {
                    game.GroundOrder(group.Select(u=>u.Id).ToArray(),dest.X,dest.Y); target=dest;
                    status.Text=string.Format("Move {0} to ({1}, {2})",group.Count,dest.X,dest.Y);
                }
            } catch(IOException e) { status.Text=e.Message; }
        }
        if(button==MouseButtons.Left && build!=null && game.Inside(dest.X,dest.Y))
        {
            bool placed=game.Build(build,dest.X,dest.Y);
            status.Text=(placed?"Built ":"Could not place ")+build.DisplayName+" at ("+dest.X+", "+dest.Y+").";
            build=null; RefreshWorld();
        }
        else if(button==MouseButtons.Left && selecting)
        {
            var area=Box(down,location);
            if(area.Width<5 && area.Height<5) area.Inflate(6,6);
            selected.Clear();
            foreach(var u in soldiers.Where(u=>u.Owner==game.LocalSeat && area.Contains(Screen(u.X,u.Y)))) selected[u.Id]=u.Serial;
            status.Text=selected.Count+" soldiers selected.";
        }
        selecting=panning=false; board.Capture=false; board.Invalidate();
    }
    private static unsafe int TileColor(int x,int y)
    {
        E.LogicDebugInfo tile=new E.LogicDebugInfo();
        E.DLL_GetLayerDebug(x,y,(byte*)&tile);
        int flags=tile.logic_layer;
        if((flags&0x200000)!=0) return 0x85adaa;
        if((flags&0x100000)!=0) return 0x487d88;
        if((flags&0x20000000)!=0) return 0x798b69;
        if((flags&0x1000)!=0) return (tile.organism_layer%3==0)?0x405e39:0x49683e;
        if(tile.organism_layer>0 && (flags&0xa0000)==0) return 0x82885e;
        if((flags&0x20000)!=0) return 0xa19986;
        if((flags&0x80000)!=0) return 0x715758;
        if((tile.logic2_layer&16)!=0) return 0x9daa67;
        if((tile.logic2_layer&128)!=0) return 0xb7b18a;
        if((tile.logic2_layer&64)!=0) return 0xe6c997;
        if(tile.default_height_layer>0) {
            int h=Math.Min(tile.default_height_layer,24);
            return ((214-h/2)<<16) | ((193-h/2)<<8) | (141-h/3);
        }
        return (tile.logic2_layer&2)!=0?0xb4936f:0xd9c79e;
    }
    private unsafe Bitmap ReadTerrain()
    {
        const int size=MapSize;
        var bitmap=new Bitmap(size,size,PixelFormat.Format32bppRgb);
        var data=bitmap.LockBits(new Rectangle(0,0,size,size),ImageLockMode.WriteOnly,bitmap.PixelFormat);
        try
        {
            for(int y=0;y<size;y++)
            {
                int* row=(int*)((byte*)data.Scan0+data.Stride*y);
                for(int x=0;x<size;x++)
                {
                    row[x]=game.Inside(x,y)?TileColor(x,y):0x282e30;
                }
            }
        }
        finally { bitmap.UnlockBits(data); }
        return bitmap;
    }
    private void DrawCastleWalls(Graphics g)
    {
        using(var stone=new SolidBrush(Color.FromArgb(201,187,157)))
        using(var coping=new SolidBrush(Color.FromArgb(236,224,194)))
        using(var shadow=new SolidBrush(Color.FromArgb(96,81,66)))
        using(var trim=new SolidBrush(Color.Gray)) {
            foreach(var tile in castleWalls) {
                Point p=Screen(tile.X,tile.Y),q=Screen(tile.X+1,tile.Y+1);
                int w=Math.Max(1,q.X-p.X),h=Math.Max(1,q.Y-p.Y);
                if(p.X+w<=0 || p.Y+h<=0 || p.X>=board.Width || p.Y>=board.Height) continue;
                trim.Color=Colors[tile.Owner];
                if(scale<3) { g.FillRectangle(trim,p.X,p.Y,w,h); continue; }
                g.FillRectangle(shadow,p.X,p.Y,w,h);
                g.FillRectangle(stone,p.X,p.Y,w-1,h-1);
                if(wallArt!=null && scale>=5) {
                    int frame=tile.Frame;
                    g.DrawImage(wallArt,new Rectangle(p.X,p.Y,w,h),(frame%8)*64,(frame/8)*64,64,64,GraphicsUnit.Pixel);
                    g.FillRectangle(trim,p.X,p.Y+h-1,w,1);
                    continue;
                }
                if(scale<5) continue;
                // The stock frame identifies straight runs and caps. Accent the
                // parapet along the run, leaving a seat-coloured band at its foot.
                bool horizontal=tile.Frame>=1 && tile.Frame<=16;
                bool vertical=tile.Frame==0 || (tile.Frame>=17 && tile.Frame<=31);
                if(horizontal) g.FillRectangle(coping,p.X,p.Y,w-1,Math.Max(1,h/4));
                else if(vertical) g.FillRectangle(coping,p.X,p.Y,Math.Max(1,w/4),h-1);
                else g.FillRectangle(coping,p.X+1,p.Y+1,Math.Max(1,w/2),Math.Max(1,h/2));
                g.FillRectangle(trim,p.X,p.Y+h-1,w,1);
            }
        }
    }
    private void PaintBoard(object s,PaintEventArgs e)
    {
        Graphics g=e.Graphics; g.Clear(Color.FromArgb(40,46,48));
        Point a=Screen(0,0), b=Screen(MapSize,MapSize);
        g.InterpolationMode=InterpolationMode.NearestNeighbor; g.PixelOffsetMode=PixelOffsetMode.Half;
        g.DrawImage(terrain,new Rectangle(a.X,a.Y,b.X-a.X,b.Y-a.Y));
        int seam=Screen(Center,Center).X;
        using(var line=new Pen(Color.FromArgb(120,100,78,58))) {
            line.DashStyle=DashStyle.Dash; g.DrawLine(line,seam,0,seam,board.Height);
        }
        g.DrawString("x = "+Center,Font,Brushes.DimGray,seam+4,5);
        DrawCastleWalls(g);
        foreach(var structure in buildings)
        {
            Point p=Screen(structure.X,structure.Y);
            if(!board.ClientRectangle.Contains(p)) continue;
            bool keep=structure.Type>=40 && structure.Type<=44;
            bool gate=showCastleWalls && TeamEnclosure.Gate(structure.Type);
            int r=keep?6:gate?4:2;
            using(var brush=new SolidBrush(Colors[Math.Min(6,structure.Owner)]))
                g.FillRectangle(brush,p.X-r,p.Y-r,2*r+1,2*r+1);
            if(gate) g.DrawRectangle(Pens.Wheat,p.X-r,p.Y-r,2*r,2*r);
            if(keep) {
                g.DrawRectangle(Pens.Black,p.X-r,p.Y-r,2*r+1,2*r+1);
                string label=structure.Owner>=1 && structure.Owner<=6?names[structure.Owner]:"Keep";
                g.DrawString(label,Font,Brushes.Black,p.X+9,p.Y-8);
            }
        }
        foreach(var unit in soldiers)
        {
            Point p=Screen(unit.X,unit.Y);
            using(var brush=new SolidBrush(Colors[Math.Min(6,unit.Owner)]))
                g.FillEllipse(brush,p.X-3,p.Y-3,7,7);
            if(Selected(unit)) g.DrawEllipse(Pens.White,p.X-5,p.Y-5,10,10);
        }
        if(target.HasValue) {
            Point p=Screen(target.Value.X,target.Value.Y);
            g.DrawLine(Pens.DarkGreen,p.X-5,p.Y,p.X+5,p.Y); g.DrawLine(Pens.DarkGreen,p.X,p.Y-5,p.X,p.Y+5);
        }
        if(selecting) g.DrawRectangle(Pens.White,Box(down,board.PointToClient(Cursor.Position)));
    }
    private int VerifyWindow()
    {
        // Exercise the window's tile projection, rectangle selection, right-click and save handlers.
        CreateControl(); PerformLayout();
        using(var preview=new Bitmap(1080,720)) DrawToBitmap(preview,new Rectangle(0,0,1080,720));
        down=Screen(Center-27,Center-13); selecting=true; Release(MouseButtons.Left,Screen(Center-20,Center-8));
        if(selected.Count!=4) throw new IOException("Window selection missed the four archers.");
        Release(MouseButtons.Right,Screen(Center+16,Center-6));
        for(int i=0;i<2000;i++)
        {
            game.Advance();
            if(i%10!=0) continue;
            var group=world.Army().Where(Selected).ToList();
            if(group.Count==4 && group.All(u=>u.X>=Center && u.Distance(Center+16,Center-6)<=7))
            {
                game.SaveMatch(saveFile);
                File.WriteAllLines(Path.Combine(Path.GetDirectoryName(saveFile),"window-soldiers.txt"),
                    group.Select(u=>u.Id+" "+u.Serial+" "+u.X+" "+u.Y));
                Console.WriteLine("Window drag selected four, right-click moved all four past "+Center+", and Save wrote the match.");
                return 0;
            }
        }
        throw new IOException("Window march did not arrive.");
    }
    private int VerifyWallView()
    {
        if(!showCastleWalls) throw new IOException("Wall view check requires Twinwall.");
        CreateControl(); PerformLayout();
        VerifyCastles();
        cx=game.StartX(5); cy=(game.StartY(5)+game.StartY(6))/2; scale=6;
        using(var picture=new Bitmap(board.Width,board.Height))
        using(var g=Graphics.FromImage(picture))
        using(var paint=new PaintEventArgs(g,board.ClientRectangle)) {
            PaintBoard(board,paint);
            foreach(int seat in new[]{5,6}) {
                bool visible=castleWalls.Where(t=>t.Owner==seat && t.Frame>=1 && t.Frame<=16).Any(t=>{
                    Point p=Screen(t.X,t.Y);
                    if(!board.ClientRectangle.Contains(p.X+2,p.Y+5)) return false;
                    int stone=picture.GetPixel(p.X+2,p.Y+2).ToArgb();
                    bool textured=stone!=picture.GetPixel(p.X+4,p.Y+3).ToArgb();
                    bool face=wallArt==null ? stone==Color.FromArgb(201,187,157).ToArgb() : textured;
                    return face && picture.GetPixel(p.X+2,p.Y+5).ToArgb()==Colors[seat].ToArgb();
                });
                if(!visible) throw new IOException("Missing visible stone or owner trim for seat "+seat+".");
            }
            picture.Save(Path.Combine(Path.GetDirectoryName(saveFile),"wall-view.png"),ImageFormat.Png);
        }
        Console.WriteLine("Rendered both wings from their wall sprites.");
        return 0;
    }
    private void VerifyCastles()
    {
        game.VerifyCoopKeeps();
        if(!showCastleWalls) return;
        SurveyWalls();
        if(Enumerable.Range(3,4).Any(seat=>castleWalls.Count(w=>w.Owner==seat)<50))
            throw new IOException("A completed castle is missing from the tactical map.");
    }
    private int VerifyCoop(bool resumed)
    {
        CreateControl(); PerformLayout();
        int seat=game.LocalSeat;
        var initial=world.Buildings();
        var army=world.Army();
        var group=army.Where(u=>u.Owner==seat).ToArray();
        string soldiersFile=saveFile+".test-squad";
        if(resumed) {
            VerifyCastles();
            var tracked=new List<Soldier>();
            foreach(string line in File.ReadAllLines(soldiersFile)) {
                string[] fields=line.Split(' ');
                var soldier=group.SingleOrDefault(u=>u.Id==int.Parse(fields[0]) && u.Serial==uint.Parse(fields[1]) &&
                        u.Distance(int.Parse(fields[2]),int.Parse(fields[3]))<=3);
                if(soldier==null)
                    throw new IOException("Co-op resume lost a tracked soldier at seat "+seat);
                tracked.Add(soldier);
            }
            if(!initial.Any(b=>b.Owner==2 && b.Type==(int)BuildOption.Find("hovel").Structure))
                throw new IOException("Co-op resume lost the ally's settlement.");
            int x=tracked[0].X+23, y=tracked[0].Y+8, clockBefore=game.Economy().Clock;
            game.GroundOrder(tracked.Select(u=>u.Id).ToArray(),x,y);
            bool moved=false;
            for(int i=0;i<1400;i++) {
                game.Advance();
                if(i%20==0 && world.Army().Count(u=>tracked.Any(a=>a.Serial==u.Serial && a.Id==u.Id) && u.Distance(x,y)<=7)==4)
                    moved=true;
            }
            if(!moved || game.Economy().Clock<=clockBefore) throw new IOException("The reconnected human seat could not march. Clock "+clockBefore+"/"+game.Economy().Clock+
                " positions "+string.Join(" ",world.Army().Where(u=>tracked.Any(a=>a.Id==u.Id)).Select(u=>u.X+","+u.Y)));
            Console.WriteLine("Seat "+seat+" resumed and marched its same four archers under a new order.");
            return 0;
        }
        if(group.Length!=4) throw new IOException("Expected four human archers at seat "+seat+", found "+group.Length);
        string checkedRoute=Path.Combine(game.WorkDirectory,"test-coop-waypoints.txt");
        if(File.Exists(checkedRoute))
        {
            var paired=army.Where(u=>u.Owner==1 || u.Owner==2).ToArray();
            // The new large estates begin farther from the seam. Check the same
            // native player order in several legs, the way players march a force
            // around a large map's bends and resource fields.
            foreach(string row in File.ReadLines(checkedRoute))
            {
                int[] fields=row.Split(' ').Select(int.Parse).ToArray();
                if(fields.Length!=4) throw new IOException("Invalid co-op route waypoint.");
                int offset=(seat-1)*2;
                var arrived=new bool[2];
                IssueCoopMarch(group,fields[offset],fields[offset+1]);
                if(!WaitForPairedMarch(paired,fields,arrived,450))
                {
                    Console.WriteLine("Repeating the ground order for the leg to "+row+".");
                    IssueCoopMarch(group,fields[offset],fields[offset+1]);
                    if(!WaitForPairedMarch(paired,fields,arrived,650))
                        throw new IOException("Not all original archers reached "+row+". Tracked units: "+
                            string.Join("; ",world.Army().Where(u=>paired.Any(p=>p.Id==u.Id && p.Serial==u.Serial))
                                .Select(u=>u.Owner+"/"+u.Id+"/"+u.Serial+"@"+u.X+","+u.Y)));
                }
            }
            Console.WriteLine("Seat "+seat+" traversed its staged route to the far side.");
        }
        else
        {
            int tx=seat==1?Center+16:game.StartX(2)+38, ty=game.StartY(seat)+20;
            bool hillside=seat==2 && Text.StartsWith("Thornwatch Marches",StringComparison.Ordinal);
            if(hillside) tx=game.StartX(2)+64;
            VerifyCoopMarch(group,tx,ty,2200);
            if(hillside) VerifyHillRoad(game.StartX(2),game.StartY(2),tx,ty);
        }
        build=BuildOption.Find("hovel");
        Release(MouseButtons.Left,Screen(game.StartX(seat)-20,game.StartY(seat)+38));
        for(int i=0;i<10000;i++) game.Advance();
        var final=world.Buildings();
        foreach(int player in new[]{1,2})
            if(!final.Any(b=>b.Owner==player && b.Type==(int)BuildOption.Find("hovel").Structure && !initial.Any(s=>s.Id==b.Id)))
                throw new IOException("Missing player "+player+"'s construction.");
        for(int ai=3;ai<=6;ai++)
            if(final.Count(b=>b.Owner==ai)<=initial.Count(b=>b.Owner==ai))
                throw new IOException("Custom lord "+ai+" failed to expand.");
        VerifyCastles();
        if(seat==1) game.Link.WantSave=true;
        for(int i=0;i<16;i++) game.Advance();
        var surviving=world.Army().Where(u=>group.Any(g=>g.Id==u.Id && g.Serial==u.Serial)).ToArray();
        if(surviving.Length!=4) throw new IOException("The starting squad did not survive to the checkpoint.");
        File.WriteAllLines(soldiersFile,surviving.Select(u=>u.Id+" "+u.Serial+" "+u.X+" "+u.Y));
        Console.WriteLine("Seat "+seat+": both human squads moved, both built, four custom opponents expanded. Checkpoint saved.");
        return 0;
    }
    private void VerifyCoopMarch(Soldier[] group,int tx,int ty,int ticks)
    {
        int seat=game.LocalSeat;
        IssueCoopMarch(group,tx,ty);
        bool arrived=false;
        for(int i=0;i<ticks;i++)
        {
            game.Advance();
            if(i%10!=0) continue;
            var tracked=world.Army().Where(u=>group.Any(a=>a.Id==u.Id && a.Serial==u.Serial)).ToArray();
            if(tracked.Length==4 && tracked.All(u=>u.Distance(tx,ty)<=8)) arrived=true;
        }
        if(!arrived) throw new IOException("Seat "+seat+" did not reach ("+tx+","+ty+") clock "+game.Economy().Clock+
            " positions "+string.Join(" ",world.Army().Where(u=>u.Owner==seat).Select(u=>u.X+","+u.Y)));
    }
    private void IssueCoopMarch(Soldier[] group,int tx,int ty)
    {
        selected.Clear();
        foreach(var unit in group) selected[unit.Id]=unit.Serial;
        // Each player's right-click runs while the other player's window is idle.
        const int delay=30;
        if(game.LocalSeat==2) for(int i=0;i<delay;i++) game.Advance();
        Release(MouseButtons.Right,Screen(tx,ty));
        if(game.LocalSeat==1) for(int i=0;i<delay;i++) game.Advance();
    }
    private bool WaitForPairedMarch(Soldier[] original,int[] targets,bool[] arrived,int ticks)
    {
        for(int i=0;i<=ticks;i++)
        {
            if(i%4==0 || i==ticks)
            {
                var units=world.Army();
                for(int seat=1;seat<=2;seat++)
                {
                    int offset=(seat-1)*2;
                    if(!arrived[seat-1] && units.Count(u=>u.Owner==seat && u.Distance(targets[offset],targets[offset+1])<=8 &&
                            original.Any(p=>p.Owner==seat && p.Id==u.Id && p.Serial==u.Serial))==4)
                        arrived[seat-1]=true;
                }
                // The two peers advance to the same native clock. Both must see
                // all four of both original squads before starting the next leg.
                if(arrived[0] && arrived[1]) return true;
            }
            if(i<ticks) game.Advance();
        }
        return false;
    }
    private static unsafe void VerifyHillRoad(int x,int y,int roadX,int roadY)
    {
        E.LogicDebugInfo summit=new E.LogicDebugInfo(), road=new E.LogicDebugInfo();
        E.DLL_GetLayerDebug(x,y,(byte*)&summit);
        E.DLL_GetLayerDebug(roadX,roadY,(byte*)&road);
        if(summit.default_height_layer!=24 || road.default_height_layer>=summit.default_height_layer)
            throw new IOException("The allied squad's route did not descend from its summit.");
        Console.WriteLine("Allied archers descended from height {0} to the road at {1}.",summit.default_height_layer,road.default_height_layer);
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing) { clock.Dispose(); if(terrain!=null) terrain.Dispose(); if(wallArt!=null) wallArt.Dispose(); }
        base.Dispose(disposing);
    }
}
