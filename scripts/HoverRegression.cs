using System;
using System.Drawing;
namespace Win11Magnifier {
    public static class DrawerRegression {
        private static int checks;
        private static void Check(bool ok, string label) {
            if (!ok) throw new Exception("Drawer test failed: " + label);
            checks++;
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
            return checks;
        }
    }
}
