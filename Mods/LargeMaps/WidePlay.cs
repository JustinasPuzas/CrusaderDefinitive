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
    private readonly PlayerOrders orders = new PlayerOrders(1);
    private readonly Timer clock = new Timer { Interval=40 };
    private readonly Board board = new Board();
    private readonly Label status = new Label { AutoSize=true, Padding=new Padding(8,9,0,0) };
    private readonly ToolStripLabel economy = new ToolStripLabel();
    private readonly ToolStripButton pause = new ToolStripButton("Pause");
    private readonly Dictionary<int,uint> selected = new Dictionary<int,uint>();
    private List<Soldier> soldiers;
    private List<Building> buildings;
    private Bitmap terrain;
    private float cx=831, cy=800, scale=3;
    private int speed=3;
    private Point down;
    private PointF origin;
    private bool selecting, panning;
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
        string saveFile=File.ReadAllText(Path.Combine(work,"save-path.txt")).Trim();
        bool resume=mode=="continue";
        if(mode=="play" && File.Exists(saveFile))
        {
            var choice=MessageBox.Show("Continue your saved "+MapSize+" match? Choose No to start a fresh match.",
                "Six Keeps Crossing",MessageBoxButtons.YesNoCancel);
            if(choice==DialogResult.Cancel) return 0;
            resume=choice==DialogResult.Yes;
        }
        var game=WideMatchProbe.OpenMatch(work,resume?saveFile:null);
        using(var window=new WidePlay(game,saveFile))
        {
            if(mode=="window-check") return window.VerifyWindow();
            Application.Run(window);
        }
        return 0;
    }
    private WidePlay(WideMatchProbe session,string savePath)
    {
        game=session; saveFile=savePath;
        cx=Center+31; cy=Center;
        Text="Six Keeps Crossing   ·   "+MapSize+"   ·   2 vs 4";
        ClientSize=new Size(1080,720); MinimumSize=new Size(740,500);
        StartPosition=FormStartPosition.CenterScreen;
        var tools=new ToolStrip { GripStyle=ToolStripGripStyle.Hidden };
        tools.Items.Add(pause);
        pause.Click+=delegate { clock.Enabled=!clock.Enabled; pause.Text=clock.Enabled?"Pause":"Resume"; };
        var pace=new ToolStripButton("3×");
        pace.Click+=delegate { speed=speed==1?3:speed==3?10:1; pace.Text=speed+"×"; };
        tools.Items.Add(pace);
        tools.Items.Add("Select army",null,delegate { SelectArmy(); });
        tools.Items.Add("Home",null,delegate { cx=Center-5; cy=Center-13; scale=6; board.Invalidate(); });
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
            orders.Recruit(Enums.eChimps.CHIMP_TYPE_ARCHER,1);
            status.Text="Requested an archer at your barracks."; });
        tools.Items.Add("Save",null,delegate {
            try { game.SaveMatch(saveFile); status.Text="Saved at "+DateTime.Now.ToShortTimeString(); }
            catch(IOException ex) { status.Text=ex.Message; } });
        tools.Items.Add(economy);
        var footer=new Panel { Dock=DockStyle.Bottom,Height=34 };
        footer.Controls.Add(status);
        Controls.Add(board); Controls.Add(footer); Controls.Add(tools);
        KeyPreview=true;
        KeyDown+=delegate(object s,KeyEventArgs e) {
            if(e.KeyCode==Keys.Escape) { build=null; selected.Clear(); Message(); board.Invalidate(); }
            if(e.KeyCode==Keys.Space) pause.PerformClick();
        };
        board.Paint+=PaintBoard;
        board.MouseDown+=delegate(object s,MouseEventArgs e) {
            board.Focus(); down=e.Location; origin=new PointF(cx,cy);
            selecting=e.Button==MouseButtons.Left && build==null;
            panning=e.Button==MouseButtons.Middle;
            if(selecting || panning) board.Capture=true;
        };
        board.MouseMove+=delegate(object s,MouseEventArgs e) {
            if(panning) { cx=origin.X-(e.X-down.X)/scale; cy=origin.Y-(e.Y-down.Y)/scale; }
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
        clock.Tick+=delegate {
            for(int i=0;i<speed;i++) game.Advance();
            RefreshWorld(); board.Invalidate();
        };
        Shown+=delegate { clock.Start(); board.Focus(); };
    }
    private void RefreshWorld()
    {
        soldiers=world.Army(); buildings=world.Buildings();
        var hud=game.Economy();
        economy.Text=string.Format("   Gold {0}   Food {1}   People {2}",hud.Gold,hud.Food,hud.Population);
    }
    private void Message()
    {
        status.Text="Drag to select   ·   Right-click to move   ·   Wheel to zoom   ·   Middle-drag to pan";
    }
    private void SelectArmy()
    {
        build=null; selected.Clear();
        foreach(var unit in soldiers.Where(u=>u.Owner==1)) selected[unit.Id]=unit.Serial;
        status.Text=selected.Count+" soldiers selected. Right-click a destination."; board.Invalidate();
    }
    private Point Screen(int x,int y) { return new Point((int)Math.Round((x-cx)*scale+board.Width*.5f),(int)Math.Round((y-cy)*scale+board.Height*.5f)); }
    private Point World(Point p) { return new Point((int)Math.Round(cx+(p.X-board.Width*.5f)/scale),(int)Math.Round(cy+(p.Y-board.Height*.5f)/scale)); }
    private static Rectangle Box(Point a,Point b) { return Rectangle.FromLTRB(Math.Min(a.X,b.X),Math.Min(a.Y,b.Y),Math.Max(a.X,b.X)+1,Math.Max(a.Y,b.Y)+1); }
    private bool Selected(Soldier u) { uint serial; return selected.TryGetValue(u.Id,out serial) && serial==u.Serial; }
    private void Release(MouseButtons button,Point location)
    {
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
            foreach(var u in soldiers.Where(u=>u.Owner==1 && area.Contains(Screen(u.X,u.Y)))) selected[u.Id]=u.Serial;
            status.Text=selected.Count+" soldiers selected.";
        }
        selecting=panning=false; board.Capture=false; board.Invalidate();
    }
    private unsafe Bitmap ReadTerrain()
    {
        const int size=MapSize/2;
        var bitmap=new Bitmap(size,size,PixelFormat.Format32bppRgb);
        var data=bitmap.LockBits(new Rectangle(0,0,size,size),ImageLockMode.WriteOnly,bitmap.PixelFormat);
        try
        {
            for(int y=0;y<size;y++)
            {
                int* row=(int*)((byte*)data.Scan0+data.Stride*y);
                for(int x=0;x<size;x++)
                {
                    int color=0x282e30;
                    if(game.Inside(x*2,y*2))
                    {
                        E.LogicDebugInfo tile=new E.LogicDebugInfo();
                        E.DLL_GetLayerDebug(x*2,y*2,(byte*)&tile);
                        int flags=tile.logic_layer;
                        color=(flags&0x1000)!=0?0x49683e:(flags&0x20000)!=0?0xa19986:
                              (flags&0x80000)!=0?0x715758:(tile.logic2_layer&16)!=0?0x9daa67:0xd9c79e;
                    }
                    row[x]=color;
                }
            }
        }
        finally { bitmap.UnlockBits(data); }
        return bitmap;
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
        foreach(var structure in buildings)
        {
            Point p=Screen(structure.X,structure.Y);
            if(!board.ClientRectangle.Contains(p)) continue;
            bool keep=structure.Type>=40 && structure.Type<=44;
            int r=keep?6:2;
            using(var brush=new SolidBrush(Colors[Math.Min(6,structure.Owner)]))
                g.FillRectangle(brush,p.X-r,p.Y-r,2*r+1,2*r+1);
            if(keep) {
                g.DrawRectangle(Pens.Black,p.X-r,p.Y-r,2*r+1,2*r+1);
                g.DrawString("Keep "+structure.Owner,Font,Brushes.Black,p.X+9,p.Y-8);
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
    protected override void Dispose(bool disposing)
    {
        if(disposing) { clock.Dispose(); if(terrain!=null) terrain.Dispose(); }
        base.Dispose(disposing);
    }
}
