// v0.5.1 prototype: global Alt+left / Alt+right drag for text selection on any desktop.
// Low-level hook only suppresses mouse events DURING this explicitly requested gesture.
// No input injection, administrator privileges, cloud OCR, telemetry or clipboard use.
// Japanese Windows.Media.Ocr runs in a separate Windows PowerShell 5.1 process so
// the magnifier UI remains responsive and Windows OCR failures stay isolated.
using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Globalization;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Threading.Tasks;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using System.Windows.Forms;

namespace Win11Magnifier
{
    internal sealed class GlobalOcrSelection : IDisposable
    {
        private const int WH_MOUSE_LL = 14;
        private const int WM_MOUSEMOVE = 0x0200;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_RBUTTONUP = 0x0205;
        private const int VK_MENU = 0x12;
        private const int VK_CONTROL = 0x11;
        private const int VK_LWIN = 0x5B;
        private const int VK_RWIN = 0x5C;
        private const int VK_LBUTTON = 0x01;
        private const int VK_RBUTTON = 0x02;
        private const int VK_ESCAPE = 0x1B;
        private const int MIN_DRAG = 14;
        private readonly DedicatedViewer owner;
        private readonly System.Windows.Forms.Timer refreshTimer;
        private readonly SelectionOutline outline;
        private MouseHookProc callback; // pinned for lifetime of native hook
        private IntPtr hook = IntPtr.Zero;
        private volatile bool disposed;
        private readonly object workerLock = new object();
        private readonly HashSet<Process> workers = new HashSet<Process>();
        private readonly object mangaWorkerGate=new object();
        private Process mangaWorker;
        private bool enabled = true;
        private bool allowAltLeft;
        private bool hoverEnabled;
        private readonly System.Windows.Forms.Timer hoverTimer;
        private readonly HoverGate hover = new HoverGate();
        private bool hoverBusy;
        private int hoverGeneration;
        private int pendingButtonKey;
        private bool selecting;
        private int selectionButtonKey;
        private int selectionButtonUpMessage;
        private bool busy;
        private volatile int mangaGeneration;
        private Point? mangaDown;
        private Point lastMangaTap;
        private int lastMangaTapTicks;
        private bool hasMangaTap;
        internal void QueueMangaTap(Point at)
        {
            if(disposed || !owner.MangaMode || busy) return;
            Point source; if(!owner.TryMangaSource(at,out source))return;
            int now=Environment.TickCount;
            if(hasMangaTap && unchecked((uint)(now-lastMangaTapTicks))<350 && Math.Abs(at.X-lastMangaTap.X)<=28 && Math.Abs(at.Y-lastMangaTap.Y)<=28) return;
            hasMangaTap=true; lastMangaTap=at; lastMangaTapTicks=now;
            owner.BeginInvoke((MethodInvoker)delegate { StartManga(source); });
        }
        internal void CancelManga() { mangaGeneration++; mangaDown = null; SuspendHover(); }
        private bool outlineVisible;
        private Point from;
        private Point to;
        private bool completedSelection;
        private Rectangle pendingRectangle;
        private Point pendingClick;
        private System.Windows.Forms.Timer captureDelay;
        private int selectionStartedAt;

        [StructLayout(LayoutKind.Sequential)]
        private struct LowLevelPoint { public int x; public int y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct LowLevelMouseInfo
        {
            public LowLevelPoint pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        private delegate IntPtr MouseHookProc(int code, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string name);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, MouseHookProc fn, IntPtr hmod, uint threadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hook);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr info);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int key);

        internal bool AllowAltLeft
        {
            get { return allowAltLeft; }
            set { allowAltLeft = value; if (!value && ((selecting && selectionButtonKey == VK_LBUTTON) || (completedSelection && pendingButtonKey == VK_LBUTTON))) CancelSelection(); }
        }

        internal static bool ShouldBeginAltSelection(int message, bool alt, bool control,
            bool windows, bool allowLeft)
        {
            return alt && !control && !windows &&
                (message == WM_RBUTTONDOWN || (allowLeft && message == WM_LBUTTONDOWN));
        }

        internal bool Enabled
        {
            get { return enabled; }
            set
            {
                enabled = value;
                if (!enabled && ((selecting && selectionButtonKey == VK_RBUTTON) || (completedSelection && pendingButtonKey == VK_RBUTTON))) CancelSelection();
            }
        }

        internal static bool ShouldBeginManualSelection(int message, bool alt, bool control,
            bool windows, bool right, bool left)
        {
            return alt && !control && !windows &&
                ((right && message == WM_RBUTTONDOWN) || (left && message == WM_LBUTTONDOWN));
        }

        internal bool HoverEnabled
        {
            get { return hoverEnabled; }
            set {
                if (hoverEnabled == value) return;
                hoverEnabled = value;
                SuspendHover();
                if (value) { hover.Reset(Cursor.Position, Environment.TickCount, false); hoverTimer.Start(); } else hoverTimer.Stop();
            }
        }

        internal void SuspendHover()
        {
            hoverGeneration++;
            hover.Reset(Cursor.Position, Environment.TickCount, true);
            owner.StopHoverSpeech();
        }

        private bool HoverBlocked()
        {
            return selecting || completedSelection || captureDelay != null || busy ||
                Pressed(VK_MENU) || Pressed(VK_CONTROL) || Pressed(VK_LWIN) ||
                Pressed(VK_RWIN) || Pressed(VK_LBUTTON) || Pressed(VK_RBUTTON) ||
                Pressed(0x04) || !owner.CanHoverRead(Cursor.Position);
        }

        private void TickHover()
        {
            if (disposed || !hoverEnabled) return;
            Point point = Cursor.Position;
            int now = Environment.TickCount;
            if (HoverBlocked())
            {
                hover.Reset(point, now, true);
                hoverGeneration++;
                return;
            }
            if (!hover.Observe(point, now) || hoverBusy) return;
            hover.MarkRequested();
            hoverBusy = true;
            int generation = hoverGeneration;
            int positionVersion = hover.Version;
            Rectangle bounds = Screen.FromPoint(point).Bounds;
            Rectangle clip = Rectangle.Intersect(bounds,
                new Rectangle(point.X - 200, point.Y - 36, 480, 82));
            ThreadPool.QueueUserWorkItem(delegate {
                string text = "";
                try
                {
                    // Fast public UI text first, OCR for images/PDF/canvas.
                    text = TryReadAccessibleText(point, true);
                    if (String.IsNullOrWhiteSpace(text) && clip.Width > 0 && clip.Height > 0)
                    {
                        bool unavailable;
                        text = RunLocalOcr(clip, out unavailable, new Point(point.X - clip.X, point.Y - clip.Y));
                    }
                }
                catch (Exception) { } // silent on empty/unavailable hover
                try
                {
                    if (!disposed && owner.IsHandleCreated && !owner.IsDisposed)
                        owner.BeginInvoke((MethodInvoker)delegate {
                            hoverBusy = false;
                            if (disposed || !hoverEnabled || generation != hoverGeneration || positionVersion != hover.Version ||
                                HoverBlocked() || !HoverGate.Near(point, Cursor.Position)) return;
                            if (hover.AcceptText(text)) owner.SpeakHoverText(text);
                        });
                }
                catch (InvalidOperationException) { }
            });
        }

        internal GlobalOcrSelection(DedicatedViewer viewer)
        {
            owner = viewer;
            outline = new SelectionOutline();
            refreshTimer = new System.Windows.Forms.Timer();
            refreshTimer.Interval = 35;
            refreshTimer.Tick += delegate { RefreshOutline(); };
            hoverTimer = new System.Windows.Forms.Timer();
            hoverTimer.Interval = 50;
            hoverTimer.Tick += delegate { TickHover(); };
        }

        internal void Start()
        {
            if (disposed || hook != IntPtr.Zero) return;
            callback = OnMouse;
            // WH_MOUSE_LL is invoked in this process on the installing UI thread;
            // unlike injected global hooks, no DLL is copied into target processes.
            IntPtr module = GetModuleHandle(Process.GetCurrentProcess().MainModule.ModuleName);
            hook = SetWindowsHookEx(WH_MOUSE_LL, callback, module, 0);
            if (hook == IntPtr.Zero)
                throw new InvalidOperationException("Alt＋ドラッグ用の入力監視を開始できません (" +
                    Marshal.GetLastWin32Error().ToString() + ")");
            // Refresh only while actively selecting; idle timer wakeups are unnecessary.
        }

        private static bool Pressed(int key) { return (GetAsyncKeyState(key) & 0x8000) != 0; }

        private IntPtr OnMouse(int code, IntPtr message, IntPtr info)
        {
            if (code < 0 || disposed) return CallNextHookEx(hook, code, message, info);
            try
            {
                int msg = message.ToInt32();
                if (owner.MangaMode && !selecting && !Pressed(VK_MENU) && !Pressed(VK_CONTROL) && !Pressed(VK_LWIN) && !Pressed(VK_RWIN))
                {
                    if (msg == WM_LBUTTONDOWN || msg == WM_LBUTTONUP)
                    {
                        LowLevelMouseInfo m = (LowLevelMouseInfo)Marshal.PtrToStructure(info, typeof(LowLevelMouseInfo));
                        Point at = new Point(m.pt.x,m.pt.y);
                        if (msg == WM_LBUTTONDOWN) { mangaDown = owner.CanMangaRead(at) ? (Point?)at : null; }
                        else {
                            Point? down = mangaDown; mangaDown = null;
                            bool touch=(m.dwExtraInfo.ToUInt64() & 0xFFFFFF80UL)==0xFF515780UL;
                            int tolerance=touch?28:8;
                            if (down.HasValue && Math.Abs(down.Value.X-at.X)<=tolerance && Math.Abs(down.Value.Y-at.Y)<=tolerance && owner.CanMangaRead(at) && !busy)
                                { QueueMangaTap(at); }
                        }
                    }
                }
                // The Windows Magnifier HWND does not reliably dispatch mouse
                // events to its native subclass. Reuse this already-installed
                // low-level listener for gestures that originate in the preview.
                // Never swallow any click outside the magnifier preview.
                if (msg == WM_LBUTTONDOWN &&
                    !selecting && !Pressed(VK_MENU) && !Pressed(VK_CONTROL) &&
                    !Pressed(VK_LWIN) && !Pressed(VK_RWIN))
                {
                    LowLevelMouseInfo preview = (LowLevelMouseInfo)Marshal.PtrToStructure(info,typeof(LowLevelMouseInfo));
                    if(owner.ForwardPreviewMouse(msg,new Point(preview.pt.x,preview.pt.y)))
                        return new IntPtr(1);
                }
                if ((msg == WM_MOUSEMOVE || msg == WM_LBUTTONUP) &&
                    owner.IsPreviewHookGestureActive)
                {
                    LowLevelMouseInfo preview = (LowLevelMouseInfo)Marshal.PtrToStructure(info,typeof(LowLevelMouseInfo));
                    if(owner.ForwardPreviewMouse(msg,new Point(preview.pt.x,preview.pt.y)))
                        return new IntPtr(1);
                }

                if (!selecting && !busy && !completedSelection && captureDelay == null &&
                    ShouldBeginManualSelection(msg, Pressed(VK_MENU), Pressed(VK_CONTROL),
                        Pressed(VK_LWIN) || Pressed(VK_RWIN), enabled, allowAltLeft))
                {
                    LowLevelMouseInfo p = (LowLevelMouseInfo)Marshal.PtrToStructure(info, typeof(LowLevelMouseInfo));
                    SuspendHover();
                    from = new Point(p.pt.x, p.pt.y);
                    to = from;
                    selectionButtonKey = msg == WM_RBUTTONDOWN ? VK_RBUTTON : VK_LBUTTON;
                    selectionButtonUpMessage = msg == WM_RBUTTONDOWN ? WM_RBUTTONUP : WM_LBUTTONUP;
                    selecting = true;
                    selectionStartedAt = Environment.TickCount;
                    refreshTimer.Start();
                    outlineVisible = false;
                    // Suppress only gestures started as Alt+left or Alt+right mouse down.
                    // The target app must not receive a stray click/context menu.
                    return new IntPtr(1);
                }
                if (selecting && (msg == WM_MOUSEMOVE || msg == selectionButtonUpMessage))
                {
                    LowLevelMouseInfo p = (LowLevelMouseInfo)Marshal.PtrToStructure(info, typeof(LowLevelMouseInfo));
                    to = new Point(p.pt.x, p.pt.y);
                    if (msg == selectionButtonUpMessage)
                    {
                        selecting = false;
                        refreshTimer.Stop();
                        pendingButtonKey = selectionButtonKey;
                        selectionButtonKey = 0;
                        selectionButtonUpMessage = 0;
                        completedSelection = true;
                        pendingClick = from;
                        pendingRectangle = MakeRectangle(from, to);
                        // Paint must disappear before screen capture.
                        if (outline.Visible) outline.Hide();
                        outlineVisible = false;
                        if (owner.IsHandleCreated)
                            owner.BeginInvoke((MethodInvoker)delegate { ScheduleCapture(); });
                    }
                    return new IntPtr(1); // avoid dragging objects in the source app
                }
            }
            catch (Exception)
            {
                // Never let a managed exception escape into the Windows mouse hook.
                CancelSelection();
            }
            return CallNextHookEx(hook, code, message, info);
        }

        private static Rectangle MakeRectangle(Point a, Point b)
        {
            return Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y),
                Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
        }

        private void RefreshOutline()
        {
            if (disposed) return;
            // The original mouse DOWN is intentionally swallowed by the hook,
            // so GetAsyncKeyState(button) cannot reliably indicate that it is
            // still held. Only the matching UP or Esc ends this gesture.
            if (selecting && (Pressed(VK_ESCAPE) ||
                unchecked(Environment.TickCount - selectionStartedAt) > 30000))
            {
                CancelSelection();
                return;
            }
            if (!selecting) return;
            Rectangle selected = MakeRectangle(from, to);
            if (selected.Width < 7 && selected.Height < 7) return;
            outline.Selection = selected;
            if (!outlineVisible)
            {
                outline.Bounds = SystemInformation.VirtualScreen;
                outline.Show();
                outlineVisible = true;
            }
            outline.Invalidate();
        }

        private void CancelSelection()
        {
            refreshTimer.Stop();
            selecting = false;
            selectionButtonKey = 0;
            selectionButtonUpMessage = 0;
            completedSelection = false;
            if (outline.Visible) outline.Hide();
            outlineVisible = false;
        }

        private void ScheduleCapture()
        {
            if (disposed || !completedSelection || busy) return;
            if (!ManualButtonEnabled(pendingButtonKey)) { completedSelection = false; return; }
            completedSelection = false;
            if (captureDelay != null) { captureDelay.Stop(); captureDelay.Dispose(); }
            captureDelay = new System.Windows.Forms.Timer();
            captureDelay.Interval = 90; // Give DWM time to remove selection border.
            captureDelay.Tick += delegate
            {
                captureDelay.Stop(); captureDelay.Dispose(); captureDelay = null;
                if (ManualButtonEnabled(pendingButtonKey)) StartRecognition(pendingRectangle, pendingClick);
            };
            captureDelay.Start();
        }

        private bool ManualButtonEnabled(int key) { return key == VK_LBUTTON ? allowAltLeft : enabled; }

        private void StartRecognition(Rectangle selection, Point point)
        {
            if (disposed || busy) return;
            bool isRegion = selection.Width >= MIN_DRAG || selection.Height >= MIN_DRAG;
            Rectangle clip = isRegion ? selection : ShortClickArea(point);
            clip = Rectangle.Intersect(clip, SystemInformation.VirtualScreen);
            if (clip.Width < 1 || clip.Height < 1) return;
            busy = true;
            SuspendHover();
            owner.ReportOcrStatus(isRegion ? "選択範囲の文字を認識しています…" : "クリック位置の文章を探しています…");
            ThreadPool.QueueUserWorkItem(delegate
            {
                string text = "";
                string error = "";
                bool unavailable = false;
                try
                {
                    if (!isRegion) text = TryReadAccessibleText(point);
                    if (String.IsNullOrWhiteSpace(text))
                    {
                        text = RunLocalOcr(clip, out unavailable);
                        if (isRegion && String.IsNullOrWhiteSpace(text))
                        {
                            // Public accessibility text is independent of image capture.
                            // Never change protected playback or capture restrictions.
                            text = ReadAccessibleRegion(clip, ReadVisibleTextAt);
                            if (!String.IsNullOrWhiteSpace(text)) unavailable = false;
                        }
                        else if (unavailable)
                        {
                            text = TryReadAccessibleText(point);
                            unavailable = String.IsNullOrWhiteSpace(text);
                        }
                    }
                }
                catch (Exception ex) { error = ex.Message; }
                try
                {
                    if (!disposed && owner.IsHandleCreated && !owner.IsDisposed)
                        owner.BeginInvoke((MethodInvoker)delegate
                        {
                            busy = false;
                            if (disposed || owner.IsDisposed) return;
                            if (error.Length > 0) owner.ReportOcrStatus("OCR処理のエラー: " + error);
                            else if (unavailable)
                            {
                                const string message = "選択範囲が黒一色で取得できません。映像保護または画面取得制限の可能性があります。";
                                owner.SpeakRecognizedText(message);
                                owner.ReportOcrStatus(message);
                            }
                            else owner.SpeakRecognizedText(text);
                        });
                }
                catch (InvalidOperationException) { busy = false; }
            });
        }

        private static Rectangle ShortClickArea(Point at)
        {
            Rectangle b = Screen.FromPoint(at).Bounds;
            int w = Math.Min(740, b.Width);
            int h = Math.Min(155, b.Height);
            int x = Math.Max(b.Left, Math.Min(at.X - 180, b.Right - w));
            int y = Math.Max(b.Top, Math.Min(at.Y - h / 2, b.Bottom - h));
            return new Rectangle(x, y, w, h);
        }

        private static string TryReadAccessibleText(Point at, bool hoverMode = false)
        {
            // Read ordinary controls using UI Automation before screen OCR.
            // Many web views, PDF viewers and images expose no text => OCR fallback.
            try
            {
                AutomationElement el = AutomationElement.FromPoint(new System.Windows.Point(at.X, at.Y));
                for (int depth = 0; depth < 3 && el != null; depth++)
                {
                    if (el.Current.IsPassword) return "";
                    object pattern;
                    if (el.TryGetCurrentPattern(TextPattern.Pattern, out pattern))
                    {
                        TextPattern text = pattern as TextPattern;
                        if (text != null)
                        {
                            TextPatternRange range = text.RangeFromPoint(new System.Windows.Point(at.X, at.Y));
                            range.ExpandToEnclosingUnit(TextUnit.Line);
                            string content = range.GetText(320).Trim();
                            if (content.Length > 0) return content;
                        }
                    }
                    if (el.TryGetCurrentPattern(ValuePattern.Pattern, out pattern))
                    {
                        ValuePattern value = pattern as ValuePattern;
                        if (value != null)
                        {
                            string content = (value.Current.Value ?? "").Trim();
                            if (content.Length > 0) return content.Length > 320 ? content.Substring(0, 320) : content;
                        }
                    }
                    if (depth == 0 && (el.Current.ControlType == ControlType.Text || (hoverMode &&
                        (el.Current.ControlType == ControlType.Button || el.Current.ControlType == ControlType.MenuItem ||
                         el.Current.ControlType == ControlType.Hyperlink || el.Current.ControlType == ControlType.ListItem ||
                         el.Current.ControlType == ControlType.CheckBox || el.Current.ControlType == ControlType.TabItem))))
                    {
                        string name = (el.Current.Name ?? "").Trim();
                        if (name.Length > 0) return name.Length > 320 ? name.Substring(0, 320) : name;
                    }
                    el = TreeWalker.ControlViewWalker.GetParent(el);
                }
            }
            catch (Exception) { } // UIA can fail on protected/hung application
            return "";
        }

        // Probe a bounded grid inside the user's selected rectangle. This is
        // ordinary Windows UI Automation, not an alternative video frame source.
        // Row-major order retains top-to-bottom reading of horizontal captions.
        internal static string ReadAccessibleRegion(Rectangle clip, Func<Point, Rectangle, string> reader)
        {
            if (clip.Width <= 0 || clip.Height <= 0 || reader == null) return "";
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var points = new HashSet<Point>();
            var lines = new List<string>();
            var clock = Stopwatch.StartNew();
            for (int y = 0; y < 3; y++)
            {
                for (int x = 0; x < 5; x++)
                {
                    if (clock.ElapsedMilliseconds >= 750 || lines.Count >= 8)
                        return String.Join("\n", lines.ToArray());
                    Point sample = new Point(clip.Left + (int)((long)clip.Width * (2 * x + 1) / 10),
                                             clip.Top + (int)((long)clip.Height * (2 * y + 1) / 6));
                    if (!points.Add(sample)) continue;
                    string value;
                    try { value = reader(sample, clip); }
                    catch (Exception) { continue; }
                    if (String.IsNullOrWhiteSpace(value)) continue;
                    value = value.Trim();
                    if (seen.Add(value)) lines.Add(value);
                }
            }
            return String.Join("\n", lines.ToArray());
        }

        private static string ReadVisibleTextAt(Point at, Rectangle clip)
        {
            System.Windows.Point location = new System.Windows.Point(at.X, at.Y);
            System.Windows.Rect selected = new System.Windows.Rect(clip.X, clip.Y, clip.Width, clip.Height);
            AutomationElement el = AutomationElement.FromPoint(location);
            for (int depth = 0; depth < 3 && el != null; depth++)
            {
                // Only public, onscreen, non-password text; never titles or
                // generic accessible names of playback buttons/containers.
                if (el.Current.IsPassword) return "";
                if (!el.Current.IsOffscreen)
                {
                    object pattern;
                    if (el.TryGetCurrentPattern(TextPattern.Pattern, out pattern))
                    {
                        TextPattern text = pattern as TextPattern;
                        if (text != null)
                        {
                            TextPatternRange range = text.RangeFromPoint(location);
                            range.ExpandToEnclosingUnit(TextUnit.Line);
                            foreach (System.Windows.Rect bounds in range.GetBoundingRectangles())
                            {
                                if (bounds.Contains(location) && selected.IntersectsWith(bounds))
                                {
                                    string value = range.GetText(320).Trim();
                                    if (value.Length > 0) return value;
                                }
                            }
                        }
                    }
                    if (el.Current.ControlType == ControlType.Text &&
                        el.Current.BoundingRectangle.Contains(location) &&
                        selected.IntersectsWith(el.Current.BoundingRectangle))
                    {
                        string value = (el.Current.Name ?? "").Trim();
                        if (value.Length > 0) return value.Length > 320 ? value.Substring(0, 320) : value;
                    }
                }
                el = TreeWalker.ControlViewWalker.GetParent(el);
            }
            return "";
        }

        // Test all pixels, not a handful of sample points: small white text on a
        // genuinely black background must never be mistaken for a masked frame.
        internal static bool IsBlackFrame(Bitmap bmp)
        {
            Rectangle area = new Rectangle(Point.Empty, bmp.Size);
            BitmapData bits = bmp.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                byte[] row = new byte[bmp.Width * 4];
                for (int y = 0; y < bmp.Height; y++)
                {
                    Marshal.Copy(IntPtr.Add(bits.Scan0, y * bits.Stride), row, 0, row.Length);
                    for (int x = 0; x < row.Length; x += 4)
                        if (row[x] > 3 || row[x + 1] > 3 || row[x + 2] > 3) return false;
                }
                return true;
            }
            finally { bmp.UnlockBits(bits); }
        }

        // Standard compositor-aware GDI capture of ordinary layered windows.
        // This does not disable or bypass protected-content masking.
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("gdi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h,
            IntPtr src, int sx, int sy, uint rop);

        private static bool TryCopyLayered(Bitmap bmp, Rectangle clip)
        {
            IntPtr desktop = GetDC(IntPtr.Zero);
            if (desktop == IntPtr.Zero) return false;
            try
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    IntPtr dc = g.GetHdc();
                    try { return BitBlt(dc, 0, 0, clip.Width, clip.Height, desktop, clip.Left, clip.Top, 0x40CC0020u); }
                    finally { g.ReleaseHdc(dc); }
                }
            }
            finally { ReleaseDC(IntPtr.Zero, desktop); }
        }

        private void StartMangaPage(Point at)
        {
            if (disposed || busy || !owner.MangaMode) return;
            busy=true; SuspendHover(); owner.StopMangaSequence();
            int generation=++mangaGeneration;
            owner.ReportOcrStatus("ページの吹き出しを検索しています…");
            ThreadPool.QueueUserWorkItem(delegate {
                var results=new List<KeyValuePair<Rectangle,string>>();
                string error="";
                try {
                    Rectangle clip=Screen.FromPoint(at).Bounds;
                    using(var bmp=new Bitmap(clip.Width,clip.Height,PixelFormat.Format32bppArgb)){
                        using(var g=Graphics.FromImage(bmp)) g.CopyFromScreen(clip.Location,Point.Empty,bmp.Size);
                        if(IsBlackFrame(bmp)) throw new InvalidOperationException("画面を取得できません。");
                        foreach(Rectangle bubble in FindPageBubbles(bmp)){
                            if(disposed || generation!=mangaGeneration || results.Count>=16) break;
                            byte[] encoded;
                            using(var crop=bmp.Clone(bubble,PixelFormat.Format32bppArgb))
                            using(var mem=new MemoryStream()){crop.Save(mem,ImageFormat.Png);encoded=mem.ToArray();}
                            bool unavailable;
                            string text=RunLocalOcr(Rectangle.Empty,out unavailable,null,null,null,encoded);
                            if(!String.IsNullOrWhiteSpace(text))
                                results.Add(new KeyValuePair<Rectangle,string>(new Rectangle(clip.X+bubble.X,clip.Y+bubble.Y,bubble.Width,bubble.Height),text));
                        }
                    }
                } catch(Exception ex){error=ex.Message;}
                try{if(!disposed && owner.IsHandleCreated) owner.BeginInvoke((MethodInvoker)delegate{
                    busy=false;
                    if(disposed || generation!=mangaGeneration || !owner.MangaMode)return;
                    if(results.Count>0)owner.SpeakMangaPage(results);
                    else owner.ReportOcrStatus(error.Length>0?error:"吹き出しを認識できませんでした。");
                });}catch(InvalidOperationException){busy=false;}
            });
        }

        internal static List<Rectangle> FindPageBubbles(Bitmap bmp)
        {
            int w=bmp.Width,h=bmp.Height;
            var light=new bool[w*h]; var q=new int[w*h]; var result=new List<Rectangle>();
            BitmapData bits=bmp.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
            try {
                byte[] row=new byte[w*4];
                for(int y=0;y<h;y++){Marshal.Copy(IntPtr.Add(bits.Scan0,y*bits.Stride),row,0,row.Length);
                    for(int x=0;x<w;x++)light[y*w+x]=(row[x*4]+row[x*4+1]+row[x*4+2])>570;}
            }finally{bmp.UnlockBits(bits);}
            for(int seed=0;seed<light.Length;seed++){
                if(!light[seed])continue;
                int head=0,tail=1;q[0]=seed;light[seed]=false;
                int l=seed%w,r=l,t=seed/w,b=t;bool edge=false;
                while(head<tail){
                    int p=q[head++],x=p%w,y=p/w;
                    l=Math.Min(l,x);r=Math.Max(r,x);t=Math.Min(t,y);b=Math.Max(b,y);
                    if(x==0||y==0||x==w-1||y==h-1)edge=true;
                    if(x>0&&light[p-1]){light[p-1]=false;q[tail++]=p-1;}
                    if(x<w-1&&light[p+1]){light[p+1]=false;q[tail++]=p+1;}
                    if(y>0&&light[p-w]){light[p-w]=false;q[tail++]=p-w;}
                    if(y<h-1&&light[p+w]){light[p+w]=false;q[tail++]=p+w;}
                }
                int bw=r-l+1,bh=b-t+1;
                if(!edge&&bw>=Math.Max(15,w/75)&&bh>=Math.Max(15,h/75)&&bw<=w/2&&bh<=h*2/3&&tail>=bw*bh/3&&tail<=bw*bh*0.995)
                    result.Add(new Rectangle(l,t,bw,bh));
            }
            // Japanese page order: right half first, then approximate rows, right to left.
            result.Sort(delegate(Rectangle a,Rectangle b){
                int ap=a.Left+a.Width/2>=w/2?0:1,bp=b.Left+b.Width/2>=w/2?0:1;
                if(ap!=bp)return ap.CompareTo(bp);
                int ar=a.Top/Math.Max(45,h/12),br=b.Top/Math.Max(45,h/12);
                return ar!=br?ar.CompareTo(br):b.Left.CompareTo(a.Left);
            });
            if(result.Count>20)result.RemoveRange(20,result.Count-20);
            return result;
        }

        private void StartManga(Point at)
        {
            if (disposed || busy || !owner.MangaMode) return;
            busy = true;
            SuspendHover();
            owner.StopMangaSequence();
            int generation = ++mangaGeneration;
            owner.ReportOcrStatus("吹き出しを認識中…");
            ThreadPool.QueueUserWorkItem(delegate {
                string text = ""; Rectangle region = Rectangle.Empty; string error = "";
                try {
                    Rectangle clip = Rectangle.Intersect(Screen.FromPoint(at).Bounds, new Rectangle(at.X-500,at.Y-500,1001,1001));
                    bool unavailable;
                    text = RunLocalOcr(clip, out unavailable, null, at, delegate(Rectangle b) { region = b; });
                    if (unavailable) error = "画面を取得できません。";
                } catch (Exception ex) { error = ex.Message; }
                try {
                    if (!disposed && owner.IsHandleCreated) owner.BeginInvoke((MethodInvoker)delegate {
                        busy = false;
                        if (disposed || generation != mangaGeneration || !owner.MangaMode) return;
                        if (error.Length > 0) owner.ReportOcrStatus(error);
                        else owner.SpeakManga(text, region);
                    });
                } catch (InvalidOperationException) { busy = false; }
            });
        }

        // White connected interior bounded by dark outlines. Reject page background.
        internal static Rectangle FindMangaBubble(Bitmap bmp, Point at)
        { bool[] interior; return FindMangaInterior(bmp,at,out interior); }

        private static Rectangle FindMangaInterior(Bitmap bmp, Point at,out bool[] interior)
        {
            interior=null;
            int w=bmp.Width,h=bmp.Height;
            if (at.X<0 || at.Y<0 || at.X>=w || at.Y>=h) return Rectangle.Empty;
            var light=new bool[w*h];
            var area=new Rectangle(0,0,w,h);
            BitmapData bits=bmp.LockBits(area,ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
            try {
                byte[] row=new byte[w*4];
                for(int y=0;y<h;y++){
                    Marshal.Copy(IntPtr.Add(bits.Scan0,y*bits.Stride),row,0,row.Length);
                    for(int x=0;x<w;x++) light[y*w+x]=(row[x*4]+row[x*4+1]+row[x*4+2])>570;
                }
            } finally { bmp.UnlockBits(bits); }
            int[] q=new int[w*h];
            // A click on a glyph may first find a tiny enclosed white counter.
            // Discard that connected component and continue looking for the balloon.
            for(int attempt=0;attempt<64;attempt++) {
            int seed=-1;
            for(int r=0;r<=25 && seed<0;r++) for(int y=Math.Max(0,at.Y-r);y<=Math.Min(h-1,at.Y+r)&&seed<0;y++)
                for(int x=Math.Max(0,at.X-r);x<=Math.Min(w-1,at.X+r);x++)
                    if(light[y*w+x]){seed=y*w+x;break;}
            if(seed<0)return Rectangle.Empty;
            int head=0,tail=1; q[0]=seed; light[seed]=false;
            int l=seed%w,rgt=l,t=seed/w,b=t;
            while(head<tail){
                int p=q[head++],x=p%w,y=p/w;
                if(x==0||y==0||x==w-1||y==h-1||tail>w*h/2)return Rectangle.Empty;
                l=Math.Min(l,x);rgt=Math.Max(rgt,x);t=Math.Min(t,y);b=Math.Max(b,y);
                int[] n={p-1,p+1,p-w,p+w};
                foreach(int j in n) if(light[j]){light[j]=false;q[tail++]=j;}
            }
            if(rgt-l<20||b-t<20||at.X<l-5||at.X>rgt+5||at.Y<t-5||at.Y>b+5)continue;
            interior=new bool[w*h];
            for(int i=0;i<tail;i++)interior[q[i]]=true;
            return Rectangle.FromLTRB(l,t,rgt+1,b+1);
            }
            return Rectangle.Empty;
        }

        // Preserve the text inside the actual connected white region, rather
        // than copying unrelated art within the bounding rectangle of a step.
        internal static Bitmap CropMangaBubble(Bitmap bmp,Point at,out Rectangle region)
        {
            bool[] inside; region=FindMangaInterior(bmp,at,out inside);
            if(region.IsEmpty)return null;
            int w=bmp.Width;
            int[] left=new int[region.Height],right=new int[region.Height];
            int[] top=new int[region.Width],bottom=new int[region.Width];
            for(int y=0;y<region.Height;y++){left[y]=region.Width;right[y]=-1;}
            for(int x=0;x<region.Width;x++){top[x]=region.Height;bottom[x]=-1;}
            for(int y=0;y<region.Height;y++)for(int x=0;x<region.Width;x++){
                if(!inside[(region.Y+y)*w+region.X+x])continue;
                left[y]=Math.Min(left[y],x);right[y]=Math.Max(right[y],x);
                top[x]=Math.Min(top[x],y);bottom[x]=Math.Max(bottom[x],y);
            }
            var crop=bmp.Clone(region,PixelFormat.Format32bppArgb);
            for(int y=0;y<region.Height;y++)for(int x=0;x<region.Width;x++){
                // Intersect horizontal/vertical interior envelopes to retain
                // opaque glyphs (holes in the white flood) but remove cutouts.
                if(x<left[y]||x>right[y]||y<top[x]||y>bottom[x])crop.SetPixel(x,y,Color.White);
            }
            return crop;
        }

        // When there is no closed balloon, infer a single compact text group from
        // nearby ink components. Never OCR the entire screen as a fallback.
        internal static Rectangle FindMangaTextCluster(Bitmap bmp, Point at)
        {
            int w=bmp.Width,h=bmp.Height;
            var ink=new bool[w*h]; var q=new int[w*h];
            var glyphs=new List<Rectangle>();
            BitmapData bits=bmp.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
            try {
                byte[] row=new byte[w*4];
                for(int y=0;y<h;y++){
                    Marshal.Copy(IntPtr.Add(bits.Scan0,y*bits.Stride),row,0,row.Length);
                    for(int x=0;x<w;x++)ink[y*w+x]=(row[x*4]+row[x*4+1]+row[x*4+2])<330;
                }
            }finally{bmp.UnlockBits(bits);}
            for(int i=0;i<ink.Length;i++){
                if(!ink[i])continue;
                int head=0,tail=1;q[0]=i;ink[i]=false;
                int l=i%w,r=l,t=i/w,b=t;
                while(head<tail){
                    int p=q[head++],x=p%w,y=p/w;
                    l=Math.Min(l,x);r=Math.Max(r,x);t=Math.Min(t,y);b=Math.Max(b,y);
                    for(int dy=-1;dy<=1;dy++)for(int dx=-1;dx<=1;dx++){
                        int nx=x+dx,ny=y+dy;
                        if(nx<0||ny<0||nx>=w||ny>=h)continue;
                        int j=ny*w+nx;if(ink[j]){ink[j]=false;q[tail++]=j;}
                    }
                }
                int gw=r-l+1,gh=b-t+1;
                if(tail>=4 && gw>=2 && gh>=3 && gw<=100 && gh<=100 && Math.Max(gw,gh)<=6*Math.Min(gw,gh))
                    glyphs.Add(Rectangle.FromLTRB(l,t,r+1,b+1));
            }
            if(glyphs.Count==0)return Rectangle.Empty;
            int nearest=-1,best=int.MaxValue;
            for(int i=0;i<glyphs.Count;i++){
                Rectangle a=glyphs[i];int dx=Math.Max(0,Math.Max(a.Left-at.X,at.X-a.Right)),dy=Math.Max(0,Math.Max(a.Top-at.Y,at.Y-a.Bottom));
                int d=dx*dx+dy*dy;if(d<best){best=d;nearest=i;}
            }
            if(best>45*45)return Rectangle.Empty;
            Rectangle seed=glyphs[nearest];var sizes=new List<int>();
            foreach(Rectangle a in glyphs)
                if(Math.Abs(a.Left-seed.Left)<65&&Math.Abs(a.Top-seed.Top)<65)
                    sizes.Add(Math.Max(a.Width,a.Height));
            sizes.Sort();int scale=Math.Max(Math.Max(seed.Width,seed.Height),sizes[sizes.Count*2/3]);
            scale=Math.Max(8,Math.Min(75,scale));
            var selected=new List<Rectangle>();selected.Add(seed);
            var used=new bool[glyphs.Count];used[nearest]=true;
            Rectangle result=seed;
            for(int i=0;i<selected.Count&&selected.Count<250;i++){
                Rectangle a=selected[i];
                for(int j=0;j<glyphs.Count;j++){
                    if(used[j])continue;
                    Rectangle c=glyphs[j];int size=Math.Max(c.Width,c.Height);
                    if(size>scale*2||size<scale/5)continue;
                    int dx=Math.Max(0,Math.Max(a.Left-c.Right,c.Left-a.Right)),dy=Math.Max(0,Math.Max(a.Top-c.Bottom,c.Top-a.Bottom));
                    // Connect adjacent glyphs and closely spaced parallel columns,
                    // not the next distant speech group.
                    if(dx>scale*2||dy>scale|| (dx>scale && dy>scale/3))continue;
                    Rectangle merged=Rectangle.Union(result,c);
                    if(merged.Width>Math.Min(w*2/3,scale*16)||merged.Height>Math.Min(h*2/3,scale*24))continue;
                    used[j]=true;selected.Add(c);result=merged;
                }
            }
            if(selected.Count<2)return Rectangle.Empty;
            result.Inflate(Math.Max(3,scale/3),Math.Max(3,scale/3));
            return Rectangle.Intersect(result,new Rectangle(0,0,w,h));
        }

        private string RunLocalOcr(Rectangle clip, out bool unavailable, Point? hoverPoint = null, Point? mangaPoint = null, Action<Rectangle> mangaRegion = null, byte[] suppliedImage = null)
        {
            unavailable = false;
            Stopwatch timing=Stopwatch.StartNew();
            long screenshotMs=0, pngMs=0, workerMs=0;
            try
            {
                byte[] encoded = suppliedImage;
                if (encoded == null) using (Bitmap bmp = new Bitmap(clip.Width, clip.Height, PixelFormat.Format32bppArgb))
                {
                    using (Graphics graphics = Graphics.FromImage(bmp))
                        graphics.CopyFromScreen(clip.Left, clip.Top, 0, 0, bmp.Size, CopyPixelOperation.SourceCopy);
                    if (IsBlackFrame(bmp))
                    {
                        // Retry ordinary layered composition only; OS restrictions remain in force.
                        if (!TryCopyLayered(bmp, clip) || IsBlackFrame(bmp))
                        {
                            unavailable = true;
                            screenshotMs = timing.ElapsedMilliseconds;
                            return "";
                        }
                    }
                    screenshotMs=timing.ElapsedMilliseconds;
                    using (MemoryStream memory = new MemoryStream())
                    {
                        if (mangaPoint.HasValue)
                        {
                            Point local = new Point(mangaPoint.Value.X-clip.Left,mangaPoint.Value.Y-clip.Top);
                            Rectangle bubble;
                            Bitmap cropped=CropMangaBubble(bmp,local,out bubble);
                            if(cropped==null){
                                bubble=FindMangaTextCluster(bmp,local);
                                if(bubble.IsEmpty)return "";
                                cropped=bmp.Clone(bubble,PixelFormat.Format32bppArgb);
                            }
                            using(cropped){
                                if(mangaRegion!=null)mangaRegion(new Rectangle(clip.Left+bubble.X,clip.Top+bubble.Y,bubble.Width,bubble.Height));
                                cropped.Save(memory,ImageFormat.Png);
                            }
                        }
                        else bmp.Save(memory, ImageFormat.Png);
                        encoded = memory.ToArray();
                    }
                    pngMs=timing.ElapsedMilliseconds-screenshotMs;
                }
                string bundleDirectory = Environment.GetEnvironmentVariable("SRA_MAGNIFIER_DIRECTORY");
                string script = String.IsNullOrEmpty(bundleDirectory) ? "" :
                    Path.Combine(bundleDirectory, "RecognizeSelection.ps1");
                if (!File.Exists(script))
                {
                    string known = Path.Combine(Environment.CurrentDirectory, "RecognizeSelection.ps1");
                    if (File.Exists(known)) script = known;
                }
                if (!File.Exists(script)) throw new IOException("RecognizeSelection.ps1 が見つかりません。");
                string systemFolder = Environment.GetFolderPath(Environment.SpecialFolder.System);
                string powershell = Path.Combine(systemFolder, @"WindowsPowerShell\v1.0\powershell.exe");
                ProcessStartInfo start = new ProcessStartInfo();
                start.FileName = powershell;
                start.Arguments = "-NoLogo -NoProfile -NonInteractive -STA -ExecutionPolicy Bypass -File " + Quote(script);
                if (hoverPoint.HasValue) start.Arguments += " -HoverX " + hoverPoint.Value.X.ToString(CultureInfo.InvariantCulture) + " -HoverY " + hoverPoint.Value.Y.ToString(CultureInfo.InvariantCulture);
                start.WorkingDirectory = Path.GetDirectoryName(script);
                if (mangaPoint.HasValue || suppliedImage != null)
                {
                    string reader=Path.Combine(Path.GetDirectoryName(start.WorkingDirectory),"ScreenReaderAssist.exe");
                    if(File.Exists(reader)){
                        start.FileName=reader; start.Arguments="--manga-ocr-server"; start.WorkingDirectory=Path.GetDirectoryName(reader);
                    }
                }
                start.UseShellExecute = false;
                start.CreateNoWindow = true;
                start.WindowStyle = ProcessWindowStyle.Hidden;
                start.RedirectStandardInput = true;
                start.RedirectStandardOutput = true;
                start.RedirectStandardError = true;
                start.StandardOutputEncoding = Encoding.UTF8;
                start.StandardErrorEncoding = Encoding.UTF8;
                long workerStart=timing.ElapsedMilliseconds;
                if(start.Arguments=="--manga-ocr-server"){
                    try { return RunMangaWorker(start,encoded); }
                    finally { workerMs=timing.ElapsedMilliseconds-workerStart; }
                }
                Process worker;
                lock (workerLock)
                {
                    if (disposed) return "";
                    worker = Process.Start(start);
                    workers.Add(worker);
                }
                try
                {
                    Process p = worker;
                    // Drain both streams concurrently; worker input is ASCII Base64.
                    // The image and transcription stay in process memory and anonymous pipes.
                    Task<string> output = p.StandardOutput.ReadToEndAsync();
                    Task<string> errors = p.StandardError.ReadToEndAsync();
                    Task input = Task.Factory.StartNew(delegate
                    {
                        try { p.StandardInput.Write(Convert.ToBase64String(encoded)); }
                        finally { p.StandardInput.Close(); }
                    });
                    if (!p.WaitForExit(18000))
                    {
                        try { p.Kill(); } catch { }
                        throw new TimeoutException("OCRが18秒以内に完了しなかったため停止しました。");
                    }
                    if (!Task.WaitAll(new Task[] { input, output, errors }, 2000))
                        throw new TimeoutException("OCRの入出力が完了しませんでした。");
                    workerMs=timing.ElapsedMilliseconds-workerStart;
                    if (p.ExitCode != 0)
                    {
                        string message = errors.Result.Trim();
                        throw new InvalidOperationException(message.Length == 0 ? "OCRの実行に失敗しました。" : message);
                    }
                    return output.Result.Trim();
                }
                finally
                {
                    lock (workerLock) { workers.Remove(worker); worker.Dispose(); }
                }
            }
            finally { RecordOcrPerformance(screenshotMs,pngMs,workerMs,timing.ElapsedMilliseconds); }
        }

        // One local process owns the model and handles one image at a time.
        // Anonymous pipes carry only in-memory images and text; a failed worker
        // is discarded so the next tap can recover.
        private string RunMangaWorker(ProcessStartInfo start,byte[] image)
        {
            lock(mangaWorkerGate){
                Process p=null;
                try {
                    lock(workerLock){
                        if(disposed)return "";
                        if(mangaWorker!=null && mangaWorker.HasExited){workers.Remove(mangaWorker);mangaWorker.Dispose();mangaWorker=null;}
                        if(mangaWorker==null){
                            mangaWorker=Process.Start(start);
                            workers.Add(mangaWorker);
                            mangaWorker.ErrorDataReceived += delegate {};
                            mangaWorker.BeginErrorReadLine();
                        }
                        p=mangaWorker;
                    }
                    var response=p.StandardOutput.ReadLineAsync();
                    var send=Task.Factory.StartNew(delegate {p.StandardInput.WriteLine(Convert.ToBase64String(image));p.StandardInput.Flush();});
                    if(!Task.WaitAll(new Task[]{send,response},18000))throw new TimeoutException("漫画OCRが18秒以内に完了しませんでした。");
                    string line=response.Result;
                    if(line==null||!line.StartsWith("OK:",StringComparison.Ordinal))throw new InvalidOperationException("漫画OCRを実行できませんでした。");
                    return Encoding.UTF8.GetString(Convert.FromBase64String(line.Substring(3))).Trim();
                }catch{
                    lock(workerLock){
                        if(p!=null){try{if(!p.HasExited)p.Kill();}catch{}workers.Remove(p);p.Dispose();}
                        mangaWorker=null;
                    }
                    throw;
                }
            }
        }

        private static void RecordOcrPerformance(long capture,long encode,long worker,long total)
        {
            // Deliberately log timings only. Do not save screen contents,
            // recognized text, cursor coordinates, or image paths.
            try
            {
                string directory=Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "日本語拡大鏡");
                Directory.CreateDirectory(directory);
                string report=Path.Combine(directory,"ocr-performance.log");
                string line=DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture) +
                    " 日本語OCR: capture=" + capture.ToString(CultureInfo.InvariantCulture) +
                    "ms png=" + encode.ToString(CultureInfo.InvariantCulture) +
                    "ms powershell+recognition=" + worker.ToString(CultureInfo.InvariantCulture) +
                    "ms total=" + total.ToString(CultureInfo.InvariantCulture) + "ms" +
                    Environment.NewLine;
                File.AppendAllText(report,line,Encoding.UTF8);
            }
            catch(IOException) { }
            catch(UnauthorizedAccessException) { }
        }

        private static string Quote(string value) { return "\"" + value.Replace("\"", "\\\"") + "\""; }

        public void Dispose()
        {
            if (disposed) return;
            lock (workerLock)
            {
                disposed = true;
                foreach (Process worker in workers)
                {
                    try { if (!worker.HasExited) { worker.Kill(); worker.WaitForExit(1000); } } catch { }
                }
                if(mangaWorker!=null){workers.Remove(mangaWorker);mangaWorker.Dispose();mangaWorker=null;}
            }
            if (hook != IntPtr.Zero) { UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
            if (captureDelay != null) { captureDelay.Stop(); captureDelay.Dispose(); captureDelay = null; }
            refreshTimer.Stop();
            refreshTimer.Dispose();
            hoverTimer.Stop();
            hoverTimer.Dispose();
            outline.Dispose();
            callback = null;
        }
    }

    internal sealed class HoverGate
    {
        private Point anchor;
        private int since;
        private bool initialized;
        private bool requested;
        private string lastText = "";
        internal int Version { get; private set; }
        internal static bool Near(Point a, Point b)
        { return Math.Abs((long)a.X - b.X) <= 5 && Math.Abs((long)a.Y - b.Y) <= 5; }
        internal void Reset(Point at, int now, bool suppress)
        { Version++; anchor = at; since = now; initialized = true; requested = suppress; lastText = ""; }
        internal bool Observe(Point at, int now)
        {
            if (!initialized || !Near(at, anchor))
            { Version++; anchor = at; since = now; initialized = true; requested = false; }
            return !requested && unchecked(now - since) >= 300;
        }
        internal void MarkRequested() { requested = true; }
        internal bool AcceptText(string text)
        {
            string normalized = (text ?? "").Trim();
            if (normalized.Length == 0 || String.Equals(lastText, normalized, StringComparison.Ordinal)) return false;
            lastText = normalized;
            return true;
        }
    }

    // Transparent, non-activating, click-through outline across the virtual desktop.
    // It never takes focus from the underlying app or the dedicated magnifier.
    internal sealed class SelectionOutline : Form
    {
        internal Rectangle Selection = Rectangle.Empty;
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams p = base.CreateParams;
                p.ExStyle |= 0x20 /*WS_EX_TRANSPARENT*/ | 0x08000000 /*NOACTIVATE*/ | 0x80 /*TOOLWINDOW*/;
                return p;
            }
        }
        internal SelectionOutline()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.Magenta;
            TransparencyKey = Color.Magenta;
            Bounds = SystemInformation.VirtualScreen;
            DoubleBuffered = true;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Selection.IsEmpty) return;
            Rectangle r = Selection;
            r.Offset(-Left, -Top);
            if (r.Width <= 1 || r.Height <= 1) return;
            e.Graphics.SmoothingMode = SmoothingMode.None;
            using (Pen p = new Pen(Color.LimeGreen, 5))
            {
                p.Alignment = PenAlignment.Inset;
                e.Graphics.DrawRectangle(p, r.X, r.Y, r.Width, r.Height);
            }
        }
    }
}
