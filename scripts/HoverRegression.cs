using System;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
namespace Win11Magnifier {
    public static class DrawerRegression {
        private static int checks;
        private static void Check(bool ok, string label) {
            if (!ok) throw new Exception("Drawer test failed: " + label);
            checks++;
        }
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wp, IntPtr lp);
        private static FieldInfo Field(string name) {
            return typeof(DedicatedViewer).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        }
        private static bool mangaTileFits(TableLayoutPanel grid) {
            foreach(Control c in grid.Controls) if(!grid.ClientRectangle.Contains(c.Bounds)) return false;
            return grid.Controls.Count==23 && grid.GetControlFromPosition(0,0).Text.StartsWith("漫画") && grid.GetColumnSpan(grid.GetControlFromPosition(0,0))==2;
        }
        private static void TestWindow() {
            using (DedicatedViewer viewer = new DedicatedViewer(true)) {
                viewer.Location = new Point(25,25);
                viewer.Show();
                Application.DoEvents();
                Panel view = (Panel)Field("viewSpace").GetValue(viewer);
                Panel controls = (Panel)Field("controlDrawer").GetValue(viewer);
                DrawerWindow drawer = (DrawerWindow)Field("drawerWindow").GetValue(viewer);
                Check(!drawer.Visible, "real drawer initially hidden");
                Rectangle client = viewer.RectangleToScreen(viewer.ClientRectangle);
                Point top = new Point(client.Left + client.Width/2, client.Top+1);
                MethodInfo update = typeof(DedicatedViewer).GetMethod("UpdateDrawer", BindingFlags.Instance|BindingFlags.NonPublic);
                for (int i=0; i<120; i++) update.Invoke(viewer, new object[]{top});
                Application.DoEvents();
                Check(drawer.Visible && drawer.Owner==viewer, "actual edge opens owned window");
                Check(WinMagApi.GetAncestor(drawer.Handle,2)==drawer.Handle, "drawer is independent top-level HWND");
                Check(drawer.Contains(controls) && controls.Visible, "drawer contains visible controls");
                Check(client.Contains(drawer.Bounds), "drawer stays within viewer");
                PreviewDragInput input = new PreviewDragInput(viewer, view.Handle);
                Field("previewInput").SetValue(viewer,input);
                try {
                    SendMessage(view.Handle,0x0104,new IntPtr((int)Keys.F10),IntPtr.Zero);
                    Check(((bool)Field("drawerPinned").GetValue(viewer)), "F10 native preview route pins menu");
                    SendMessage(view.Handle,0x0104,new IntPtr((int)Keys.F10),IntPtr.Zero);
                    Check(!drawer.Visible, "second F10 hides");
                    SendMessage(view.Handle,0x0104,new IntPtr((int)Keys.F10),IntPtr.Zero);
                    Check(drawer.Visible, "native F10 reopens from hidden");
                    Button plus = (Button)Field("plusButton").GetValue(viewer);
                    Check(plus.Font.Size >= 9f,"adaptive menu font");
                    var grid=(TableLayoutPanel)controls.Controls[0];
                    Check(!grid.AutoScroll && grid.ColumnCount==4,"non-scrolling four column menu");
                    Size savedGrid=controls.Size; controls.Size=new Size(1920,1040); controls.PerformLayout(); grid.PerformLayout();
                    Check(mangaTileFits(grid),"Full HD manga tile and all controls fit");
                    controls.Size=savedGrid; controls.PerformLayout(); grid.PerformLayout();
                    foreach(Control c in grid.Controls) Check(grid.ClientRectangle.Contains(c.Bounds),"menu tile inside grid: "+c.Name);
                    CheckBox manga = (CheckBox)Field("mangaToggle").GetValue(viewer);
                    manga.Checked=true;
                    Check(viewer.MangaMode && manga.BackColor==Color.Yellow && manga.FlatAppearance.CheckedBackColor==Color.Yellow && manga.FlatAppearance.MouseOverBackColor==Color.Yellow,"persistent yellow manga mode");
                    manga.Checked=false;
                    Check(!viewer.MangaMode && manga.BackColor!=Color.Yellow && manga.FlatAppearance.CheckedBackColor!=Color.Yellow,"manga mode off");
                    plus.PerformClick();
                    Check(Math.Abs(viewer.DragStartZoom-3.0f)<0.001f,"real menu plus button changes zoom");
                    SendMessage(view.Handle,0x0104,new IntPtr((int)Keys.F10),IntPtr.Zero);
                    Point p = new Point(client.Left + 70, client.Bottom - 100);
                    // Real hook dispatcher and queued UI work; no physical mouse injection.
                    Check(viewer.ForwardPreviewMouse(0x0201,p), "preview down accepted");
                    Check(viewer.ForwardPreviewMouse(0x0200,new Point(p.X+48,p.Y)), "preview move accepted");
                    Check(viewer.ForwardPreviewMouse(0x0202,new Point(p.X+48,p.Y)), "preview release accepted");
                    Application.DoEvents();
                    Check(Math.Abs(viewer.DragStartZoom-3.2f)<0.001f && !input.IsDragging, "queued gesture updates zoom and releases");
                    Check(input.StartFromHook(p,1000) && input.EndFromHook(p), "first click");
                    Check(input.StartFromHook(p,1400), "second press");
                    Check((bool)Field("voicePreviewActive").GetValue(viewer), "voice sample mode begins");
                    Check(input.MoveFromHook(new Point(p.X+48,p.Y)), "voice drag");
                    Check(viewer.DragStartVoiceRate==2 && Math.Abs(viewer.DragStartZoom-3.2f)<0.001f, "voice +2 independent of zoom");
                    input.MoveFromHook(new Point(p.X-48,p.Y));
                    Check(viewer.DragStartVoiceRate==-2, "voice negative direction");
                    input.EndFromHook(new Point(p.X-48,p.Y));
                    Check(!(bool)Field("voicePreviewActive").GetValue(viewer) && !input.IsDragging, "voice mode ends on release");
                    ((CheckBox)Field("dragToggle").GetValue(viewer)).Checked=false;
                    input.StartFromHook(p,3000); input.EndFromHook(new Point(p.X+72,p.Y));
                    Check(Math.Abs(viewer.DragStartZoom-3.2f)<0.001f,"disabled zoom gesture unchanged");
                    ((CheckBox)Field("dragVoiceToggle").GetValue(viewer)).Checked=false;
                    input.StartFromHook(p,4000); input.EndFromHook(p);
                    input.StartFromHook(p,4200); input.EndFromHook(new Point(p.X+72,p.Y));
                    Check(viewer.DragStartVoiceRate==-2,"disabled voice gesture unchanged");
                } finally { input.Detach(); Field("previewInput").SetValue(viewer,null); }
                viewer.Close(); Application.DoEvents();
                Check(drawer.IsDisposed,"drawer closes with owner");
            }
        }
        public static int Run() {
            checks=0;
            Rectangle desktop=new Rectangle(-1920,0,5760,1080);
            Rectangle left=new Rectangle(-1920,0,1920,1080);
            Rectangle middle=new Rectangle(0,0,1920,1080);
            Rectangle right=new Rectangle(1920,0,1920,1080);
            Rectangle lc=new Rectangle(-1912,31,1904,1009);
            Rectangle mc=new Rectangle(8,31,1904,1009);
            Rectangle rc=new Rectangle(1928,31,1904,1009);
            Check(DrawerMath.RevealSideForWindow(new Point(-1920,500),lc,left,desktop,false,true)==DrawerSide.Left,"left physical frame");
            Check(DrawerMath.RevealSideForWindow(new Point(-1919,60),lc,left,desktop,false,true)==DrawerSide.Left,"negative coordinate");
            Check(DrawerMath.RevealSideForWindow(new Point(-1920,5),lc,left,desktop,false,true)==DrawerSide.Left,"left corner");
            Check(DrawerMath.RevealSideForWindow(new Point(-1920,500),lc,left,desktop,false,false)==DrawerSide.None,"normal window excludes frame");
            Check(DrawerMath.RevealSideForWindow(new Point(-1920,500),lc,left,desktop,true,true)==DrawerSide.None,"drag cannot open");
            Check(DrawerMath.RevealSideForWindow(new Point(-1800,500),lc,left,desktop,false,true)==DrawerSide.None,"interior");
            Check(DrawerMath.RevealSideForWindow(new Point(-1000,0),lc,left,desktop,false,true)==DrawerSide.Top,"physical top");
            Check(DrawerMath.RevealSideForWindow(new Point(0,500),mc,middle,desktop,false,true)==DrawerSide.None,"middle left seam");
            Check(DrawerMath.RevealSideForWindow(new Point(1919,500),mc,middle,desktop,false,true)==DrawerSide.None,"middle right seam");
            Check(DrawerMath.RevealSideForWindow(new Point(3839,500),rc,right,desktop,false,true)==DrawerSide.Right,"physical right");
            Check(DrawerMath.RevealSideForWindow(new Point(-1920,1070),lc,left,desktop,false,true)==DrawerSide.None,"bottom taskbar excluded");
            Check(DrawerMath.RevealSideForWindow(new Point(0,500),lc,left,desktop,false,true)==DrawerSide.None,"other display");
            Check(DrawerMath.RevealSide(new Point(-1912,500),lc,left,desktop,false)==DrawerSide.Left,"legacy inside client");
            Size client=new Size(1200,900), drawer=new Size(900,250);
            Check(DrawerMath.Target(client,drawer,DrawerSide.Left,450,true)==new Point(0,325),"left open");
            Check(DrawerMath.Target(client,drawer,DrawerSide.Left,450,false)==new Point(-900,325),"left closed");
            Check(DrawerMath.Target(client,drawer,DrawerSide.Right,450,true)==new Point(300,325),"right open");
            Check(DrawerMath.Target(client,drawer,DrawerSide.Top,600,true)==new Point(150,0),"top open");
            int pos=-900;for(int i=0;i<100 && pos!=0;i++)pos=DrawerMath.Approach(pos,0);
            Check(pos==0,"animation reaches target");
            Check(DrawerMath.RetainForInteraction(true,false,false,false,false,false),"mouse interaction retained");
            Check(DrawerMath.RetainForInteraction(false,true,false,false,false,false),"dropdown retained");
            Check(DrawerMath.RetainForInteraction(false,false,true,false,false,false),"editor retained");
            Check(!DrawerMath.ShouldClose(499,0,false,false),"grace");
            Check(DrawerMath.ShouldClose(500,0,false,false),"close");
            HoverGate h=new HoverGate();
            Check(!h.Observe(new Point(-100,10),0),"hover dwell begins");
            Check(!h.Observe(new Point(-98,12),299),"hover under 300ms");
            Check(h.Observe(new Point(-98,12),300),"hover reaches dwell");
            h.MarkRequested();
            Check(!h.Observe(new Point(-98,12),1000),"stationary no repeat");
            Check(h.AcceptText("日本語の文章"),"Japanese first result");
            Check(!h.AcceptText("日本語の文章"),"duplicate suppressed");
            Check(!h.AcceptText(" "), "empty suppressed");
            int version=h.Version;
            Check(!h.Observe(new Point(-80,10),1001),"movement restarts dwell");
            Check(h.Version!=version,"stale result invalidated");
            Check(h.Observe(new Point(-80,10),1301),"new dwell");
            h.Reset(new Point(-80,10),1301,true);
            Check(!h.Observe(new Point(-80,10),2000),"manual action suppresses hover");
            Check(!h.Observe(new Point(-60,10),2001),"move after manual");
            Check(h.Observe(new Point(-60,10),2301),"new hover after manual");
            Check(GlobalOcrSelection.ShouldBeginManualSelection(0x0201,true,false,false,false,true),"left independent");
            Check(!GlobalOcrSelection.ShouldBeginManualSelection(0x0204,true,false,false,false,true),"right off");
            Check(GlobalOcrSelection.ShouldBeginManualSelection(0x0204,true,false,false,true,false),"right independent");
            Check(!GlobalOcrSelection.ShouldBeginManualSelection(0x0201,true,false,false,true,false),"left off");
            Check(!GlobalOcrSelection.ShouldBeginManualSelection(0x0204,true,true,false,true,true),"Ctrl conflict");
            Check(!GlobalOcrSelection.ShouldBeginManualSelection(0x0201,false,false,false,true,true),"no alt");
            ResumeRecoveryGate recovery = new ResumeRecoveryGate();
            Check(!recovery.TryAutomatic(5000,25),"no recovery outside resume");
            recovery.Resume(1000);
            Check(!recovery.TryAutomatic(2999,25),"resume grace");
            Check(!recovery.TryAutomatic(3000,24),"transient failure");
            Check(recovery.TryAutomatic(3000,25),"confirmed API failure");
            Check(!recovery.TryAutomatic(5000,25),"single recovery per resume");
            recovery.Resume(6000);
            Check(!recovery.TryAutomatic(8000,0),"successful frame never forces reset");
            recovery.Disarm();
            Check(!recovery.TryAutomatic(9000,25),"suspend or manual reset disarms");
            recovery.Resume(10000);
            Check(!recovery.TryAutomatic(25001,25),"recovery window expires");
            Check(!recovery.TryAutomatic(25002,25),"expired recovery stays disarmed");
            recovery.Resume(int.MaxValue-1000);
            Check(recovery.TryAutomatic(unchecked(int.MaxValue+1001),25),"timer wrap");
            using (Bitmap bmp = new Bitmap(800,600,System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(bmp)) {
                g.Clear(Color.Gray);
                Random rng = new Random(42);
                for(int i=0;i<12;i++){
                    g.Clear(Color.Gray);
                    int x=rng.Next(30,350),y=rng.Next(30,250),w=rng.Next(100,230),height=rng.Next(100,230);
                    Rectangle expected=new Rectangle(x,y,w,height);
                    if(i%2==0) g.FillEllipse(Brushes.White,expected); else g.FillRectangle(Brushes.White,expected);
                    g.FillRectangle(Brushes.Black,x+w/2-3,y+height/2-3,6,6);
                    Rectangle actual=GlobalOcrSelection.FindMangaBubble(bmp,new Point(x+w/2,y+height/2));
                    Check(Math.Abs(actual.X-x)<=3 && Math.Abs(actual.Y-y)<=3 && Math.Abs(actual.Width-w)<=4 && Math.Abs(actual.Height-height)<=4,"random bubble geometry "+i);
                }
                g.Clear(Color.Gray);
                g.FillEllipse(Brushes.White,530,90,130,120);
                g.FillEllipse(Brushes.White,520,330,130,120);
                g.FillEllipse(Brushes.White,90,100,130,120);
                var page=GlobalOcrSelection.FindPageBubbles(bmp);
                Check(page.Count==3 && page[0].X>400 && page[0].Y<200 && page[1].Y>200 && page[2].X<400,"page reading order");
                g.Clear(Color.Gray);
                g.FillPolygon(Brushes.White,new Point[]{new Point(200,100),new Point(330,110),new Point(360,180),new Point(310,260),new Point(210,250),new Point(170,180)});
                g.FillRectangle(Brushes.Black,250,170,12,18);
                Rectangle polygon=GlobalOcrSelection.FindMangaBubble(bmp,new Point(255,175));
                Check(polygon.Contains(new Point(250,175))&&polygon.Width>=185&&polygon.Height>=150,"irregular polygon balloon");
                g.Clear(Color.White);
                for(int i=0;i<5;i++){g.FillRectangle(Brushes.Black,350,160+i*22,13,16);g.FillRectangle(Brushes.Black,375,160+i*22,13,16);}
                for(int i=0;i<5;i++)g.FillRectangle(Brushes.Black,500,160+i*22,13,16);
                Rectangle cluster=GlobalOcrSelection.FindMangaTextCluster(bmp,new Point(375,205));
                Check(cluster.Contains(new Point(350,160))&&cluster.Contains(new Point(387,263))&&!cluster.Contains(new Point(500,205)),"borderless vertical text only");
                g.Clear(Color.White);
                Check(GlobalOcrSelection.FindMangaTextCluster(bmp,new Point(400,300)).IsEmpty,"blank no text");
                Check(GlobalOcrSelection.FindMangaBubble(bmp,new Point(400,300)).IsEmpty,"reject white page background");
            }
            TestWindow();
            return checks;
        }
    }
}
