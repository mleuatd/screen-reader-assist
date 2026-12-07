// Dedicated Magnifier proof of concept for Windows 11 (C# 5 / .NET Framework 4.x).
// Hosted by Windows PowerShell 5.1. No mouse hooks, key injection, admin or drivers.
// Uses the documented Microsoft Magnification API. Windows 11 physical-machine test pending.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Speech.Synthesis;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Win11Magnifier
{
    // Same location and file format as ScreenReaderAssist.SharedSpeechRate.
    // Data is shared through a user-local file only; no network communication.
    internal static class SharedVoiceRate
    {
        internal static string PathName
        {
            get {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "ScreenReaderAssist", "voice-rate.shared");
            }
        }
        internal static bool TryRead(out int rate)
        {
            rate=0;
            try
            {
                int value;
                if(!int.TryParse(File.ReadAllText(PathName,Encoding.ASCII).Trim(),
                    NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out value)
                   || value < -10 || value > 10)return false;
                rate=value;
                return true;
            }
            catch(IOException) {return false;}
            catch(UnauthorizedAccessException) {return false;}
        }
        internal static bool Publish(int value)
        {
            string destination=PathName;
            string temp=null;
            try
            {
                string folder=Path.GetDirectoryName(destination);
                if(!Directory.Exists(folder))Directory.CreateDirectory(folder);
                temp=destination+"."+Guid.NewGuid().ToString("N")+".tmp";
                File.WriteAllText(temp,Math.Max(-10,Math.Min(10,value)).ToString(CultureInfo.InvariantCulture),Encoding.ASCII);
                if(File.Exists(destination))
                    File.Replace(temp,destination,null);
                else File.Move(temp,destination);
                return true;
            }
            catch(IOException) {return false;}
            catch(UnauthorizedAccessException) {return false;}
            finally {if(temp!=null){try{File.Delete(temp);}catch(IOException){}}}
        }
    }

    internal static class WinMagApi
    {
        internal const int WS_EX_LAYERED = 0x00080000;
        internal const int LWA_ALPHA = 0x00000002;
        internal const int WS_CHILD = 0x40000000;
        internal const int WS_VISIBLE = 0x10000000;
        internal const int MS_SHOWMAGNIFIEDCURSOR = 0x0001;
        internal const int MW_FILTERMODE_EXCLUDE = 0;

        [DllImport("Magnification.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool MagSetWindowFilterList(IntPtr hwnd, int mode, int count, IntPtr[] windows);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int w, int h, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool InvalidateRect(IntPtr hwnd, IntPtr rect, bool erase);

        [DllImport("user32.dll")]
        internal static extern IntPtr WindowFromPoint(Point point);

        [DllImport("user32.dll")]
        internal static extern short GetAsyncKeyState(int key);

        [DllImport("user32.dll")]
        internal static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern int GetClassName(IntPtr hwnd, StringBuilder name, int maxCount);

        [StructLayout(LayoutKind.Sequential)]
        internal struct MagRect
        {
            public int left, top, right, bottom;
            public MagRect(int l, int t, int r, int b)
            { left = l; top = t; right = r; bottom = b; }
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct MagTransform
        {
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 9)]
            public float[] matrix;
            public static MagTransform Scale(float z)
            {
                return new MagTransform { matrix = new float[] {
                    z, 0f, 0f,
                    0f, z, 0f,
                    0f, 0f, 1f
                } };
            }
        }

        [DllImport("Magnification.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool MagInitialize();

        [DllImport("Magnification.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool MagUninitialize();

        [DllImport("Magnification.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool MagSetWindowTransform(IntPtr hwnd, ref MagTransform transform);

        [DllImport("Magnification.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool MagSetWindowSource(IntPtr hwnd, MagRect rect);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern IntPtr CreateWindowEx(
            int exStyle, string className, string windowName, int style,
            int x, int y, int width, int height,
            IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint colorKey, byte alpha, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool MoveWindow(IntPtr hwnd, int x, int y, int w, int h, bool repaint);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool DestroyWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        internal static extern bool ShowWindow(IntPtr hwnd, int command);

        // Captures input on our magnifier child only while the left button is held.
        // There is no system-wide mouse hook or input injection.
        [DllImport("user32.dll", SetLastError = true)]
        internal static extern IntPtr SetCapture(IntPtr hwnd);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        internal static extern IntPtr GetCapture();

        [DllImport("user32.dll")]
        internal static extern IntPtr SetCursor(IntPtr cursorHandle);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetProcessDpiAwarenessContext(IntPtr context);

        internal static string LastErrorMessage(string operation)
        {
            return operation + " (Win32 error: " + Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture) + ")";
        }
    }

    internal static class MagnifierFrameMath
    {
        internal static bool CanFollow(bool frozen, bool dragging, bool sameMonitor, bool taskbar, bool hostExcluded)
        {
            return !frozen && !dragging && (!sameMonitor || (taskbar && hostExcluded));
        }

        internal static WinMagApi.MagRect SourceRect(Point point, Rectangle bounds, Size view, float scale)
        {
            int w = Math.Min(bounds.Width, Math.Max(1, (int)Math.Round(view.Width / scale)));
            int h = Math.Min(bounds.Height, Math.Max(1, (int)Math.Round(view.Height / scale)));
            int x = w >= bounds.Width ? bounds.Left : Math.Max(bounds.Left, Math.Min(point.X - w / 2, bounds.Right - w));
            int y = h >= bounds.Height ? bounds.Top : Math.Max(bounds.Top, Math.Min(point.Y - h / 2, bounds.Bottom - h));
            return new WinMagApi.MagRect(x, y, x + w, y + h);
        }

        // Position and pixels are independent: even an unchanged/clamped
        // rectangle must be submitted and invalidated on every visible tick.
        internal static bool Refresh(IntPtr hwnd, WinMagApi.MagRect rect,
            Func<IntPtr, WinMagApi.MagRect, bool> setSource, Func<IntPtr, IntPtr, bool, bool> invalidate)
        {
            return setSource(hwnd, rect) && invalidate(hwnd, IntPtr.Zero, true);
        }
    }

    public static class DedicatedMagnifierEntry
    {
        public static void Start()
        {
            // Must be called before creating any WinForms windows. It can fail if the
            // PowerShell host already set the process DPI mode; carry on in that case.
            try { WinMagApi.SetProcessDpiAwarenessContext(new IntPtr(-4)); }
            catch (EntryPointNotFoundException) { }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (!WinMagApi.MagInitialize())
                throw new InvalidOperationException(WinMagApi.LastErrorMessage("Windowsの拡大APIの初期化に失敗しました"));

            try
            {
                using (DedicatedViewer window = new DedicatedViewer())
                    Application.Run(window);
            }
            finally
            {
                WinMagApi.MagUninitialize();
            }
        }
    }

    // A successful API call does not prove that particular video pixels
    // are available. Recover only from a genuine renderer API failure.
    internal sealed class ResumeRecoveryGate
    {
        private bool armed;
        private int resumedAt;
        internal void Resume(int now) { armed = true; resumedAt = now; }
        internal bool TryAutomatic(int now, int failures)
        {
            if (!armed) return false;
            int elapsed = unchecked(now - resumedAt);
            if (elapsed > 15000) { armed = false; return false; }
            if (failures < 25 || elapsed < 2000) return false;
            armed = false;
            return true;
        }
        internal void Disarm() { armed = false; }
    }

    internal sealed class DisplayChoice
    {
        public Screen Screen;
        public string Label;
        public override string ToString() { return Label; }
    }

    // Non-activating, mouse-click-through visual indicator shown over the
    // magnified content. It never changes the Windows desktop zoom.
    internal sealed class GestureHud : Form
    {
        private string title = "";
        private string details = "";
        private double ratio;
        private readonly DedicatedViewer viewer;

        internal GestureHud(DedicatedViewer owner)
        {
            viewer = owner;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(12, 21, 38);
            ForeColor = Color.White;
            Opacity = 0.95;
            Width = 550;
            Height = 162;
            DoubleBuffered = true;
            AccessibleName = "拡大倍率または読み上げ速度を確認する中央表示";
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                // No activation, click-through and no entry in Alt+Tab.
                cp.ExStyle |= 0x08000000 | 0x00000020 | 0x00000080;
                return cp;
            }
        }

        internal void Display(string caption, string value, double fraction, Rectangle screenArea)
        {
            title = caption;
            details = value;
            ratio = Math.Max(0, Math.Min(1, fraction));
            int w = Math.Min(550, Math.Max(280, screenArea.Width - 32));
            int h = Math.Min(162, Math.Max(120, screenArea.Height - 20));
            Bounds = new Rectangle(
                screenArea.Left + (screenArea.Width - w) / 2,
                screenArea.Top + (screenArea.Height - h) / 2, w, h);
            if (!Visible) Show(viewer);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.Clear(Color.FromArgb(12, 21, 38));
            using (Pen edge = new Pen(Color.FromArgb(119, 241, 164), 3))
                g.DrawRectangle(edge, 2, 2, Width - 5, Height - 5);
            using (Font headingFont = new Font("Yu Gothic UI", 15f, FontStyle.Bold))
                TextRenderer.DrawText(g, title, headingFont,
                    new Rectangle(18, 12, Width - 36, 36), Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            using (Font numberFont = new Font("Yu Gothic UI", 18f, FontStyle.Bold))
                TextRenderer.DrawText(g, details, numberFont,
                    new Rectangle(18, 52, Width - 36, 38), Color.FromArgb(180, 255, 192),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            int left = 32, barWidth = Math.Max(80, Width - 64), top = Height - 39;
            using (Brush bg = new SolidBrush(Color.FromArgb(66, 85, 106)))
                g.FillRectangle(bg, left, top, barWidth, 15);
            using (Brush active = new SolidBrush(Color.FromArgb(80, 232, 143)))
                g.FillRectangle(active, left, top, Math.Max(1, (int)(ratio * barWidth)), 15);
            int knob = left + (int)(ratio * barWidth);
            using (Brush indicator = new SolidBrush(Color.White))
                g.FillEllipse(indicator, knob - 10, top - 5, 20, 25);
        }
    }

    // Native magnifier windows may not deliver ordinary mouse messages.
    // The already-installed WH_MOUSE_LL listener forwards clicks inside the
    // preview to this controller. Native-window messages remain as a fallback.
    internal sealed class PreviewDragInput : NativeWindow
    {
        private const int WM_MOUSEMOVE = 0x0200;
        private const int WM_NCHITTEST = 0x0084;
        private const int WM_SETCURSOR = 0x0020;
        private const int HTCLIENT = 1;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_LBUTTONDBLCLK = 0x0203;
        private const int WM_CAPTURECHANGED = 0x0215;
        private const int WM_CANCELMODE = 0x001F;
        private const int MK_LBUTTON = 0x0001;
        private const int PIXELS_PER_STEP = 24;
        private const float ZOOM_PER_STEP = 0.10f;
        private const int MAX_CLICK_MOVEMENT = 16;

        private enum Gesture { None, Zoom, VoiceRate }
        private readonly DedicatedViewer viewer;
        private Gesture currentGesture = Gesture.None;
        private bool dragging;
        private Point? touchStart;
        private uint touchId;
        private bool multiTouch;
        [StructLayout(LayoutKind.Sequential)]
        private struct TouchContact { public int x,y; public IntPtr source; public uint id,flags,mask,time; public UIntPtr extra; public uint width,height; }
        [DllImport("user32.dll", SetLastError=true)] private static extern bool RegisterTouchWindow(IntPtr hwnd,uint flags);
        [DllImport("user32.dll")] private static extern bool UnregisterTouchWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool GetTouchInputInfo(IntPtr handle,int count,[Out] TouchContact[] contacts,int size);
        [DllImport("user32.dll")] private static extern bool CloseTouchInputHandle(IntPtr handle);
        internal void SetMangaTouch(bool enabled) { touchStart=null; multiTouch=false; if(Handle!=IntPtr.Zero){if(enabled)RegisterTouchWindow(Handle,0);else UnregisterTouchWindow(Handle);} }
        internal static bool IsTouchTap(Point start,Point end) { return Math.Abs(start.X-end.X)<=40 && Math.Abs(start.Y-end.Y)<=40; }
        [DllImport("user32.dll")]
        private static extern bool GetPointerType(uint pointerId, out uint pointerType);
        private bool hookOwned;
        private bool changed;
        private Point pressPoint;
        private Point lastPosition;
        private float startZoom;
        private int startVoiceRate;
        private int appliedSteps;
        private bool firstClickCandidate;
        private Point firstClickPoint;
        private int pressTicks;
        private int firstClickPressedTicks;

        internal PreviewDragInput(DedicatedViewer owner, IntPtr childHwnd)
        {
            viewer = owner;
            AssignHandle(childHwnd);
            SetMangaTouch(viewer.MangaMode);
        }

        private bool IsSecondClick(Point position, int ticks)
        {
            if (!firstClickCandidate) return false;
            int elapsed = unchecked(ticks - firstClickPressedTicks);
            return MagnifierGestureMath.IsSecondClick(elapsed,
                position.X - firstClickPoint.X, position.Y - firstClickPoint.Y,
                Math.Max(700, SystemInformation.DoubleClickTime), SystemInformation.DoubleClickSize);
        }

        internal bool IsHookGestureActive { get { return dragging && hookOwned; } }

        // Called only after a left down inside the native magnifier preview.
        internal bool StartFromHook(Point at) { return StartFromHook(at, Environment.TickCount); }
        internal bool StartFromHook(Point at, int ticks)
        {
            if (dragging) return false;
            BeginGesture(at, true, ticks);
            return true;
        }

        internal bool MoveFromHook(Point at)
        {
            if (!IsHookGestureActive) return false;
            ApplyDragPosition(at);
            return true;
        }

        internal bool EndFromHook(Point at)
        {
            if (!IsHookGestureActive) return false;
            ApplyDragPosition(at);
            FinishGesture(true);
            return true;
        }

        private void BeginGesture(Point at, bool fromHook, int ticks)
        {
            viewer.ActivateViewerFromPreview();
            bool second = IsSecondClick(at, ticks);
            firstClickCandidate = false;
            currentGesture = second && viewer.DragVoiceEnabled
                ? Gesture.VoiceRate
                : (viewer.DragZoomEnabled ? Gesture.Zoom : Gesture.None);
            pressPoint = at;
            lastPosition = at;
            pressTicks = ticks;
            appliedSteps = 0;
            changed = false;
            startZoom = viewer.DragStartZoom;
            startVoiceRate = viewer.DragStartVoiceRate;
            hookOwned = fromHook;
            dragging = true;
            if (!fromHook) WinMagApi.SetCapture(Handle);
            if (currentGesture == Gesture.VoiceRate)
                viewer.BeginGestureVoicePreview();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg==0x0240 && viewer.MangaMode) // WM_TOUCH
            {
                try {
                    int count=(int)(m.WParam.ToInt64() & 0xffff);
                    if(count>0 && count<=64){
                        var contacts=new TouchContact[count];
                        if(GetTouchInputInfo(m.LParam,count,contacts,Marshal.SizeOf(typeof(TouchContact)))){
                            foreach(var c in contacts){
                                Point at=new Point(c.x/100,c.y/100);
                                if((c.flags&2)!=0){if(touchStart.HasValue && touchId!=c.id){multiTouch=true;}else if(!multiTouch){touchStart=at;touchId=c.id;}}
                                if(touchStart.HasValue && touchId==c.id){
                                    if(!IsTouchTap(touchStart.Value,at))multiTouch=true;
                                    if((c.flags&4)!=0){bool read=!multiTouch;touchStart=null;multiTouch=false;if(read)viewer.ReadMangaTouch(at);}
                                }
                            }
                        }
                    }
                } finally { CloseTouchInputHandle(m.LParam); }
                m.Result=IntPtr.Zero;return;
            }
            // Native touch pointer messages need not be promoted to mouse clicks.
            if (viewer.MangaMode && (m.Msg == 0x0246 || m.Msg == 0x0247 || m.Msg == 0x0245))
            {
                uint id=(uint)(m.WParam.ToInt64() & 0xffff); uint type;
                if(GetPointerType(id,out type) && type==2)
                {
                    Point at=new Point(unchecked((short)(m.LParam.ToInt64() & 0xffff)),unchecked((short)((m.LParam.ToInt64() >> 16) & 0xffff)));
                    if(m.Msg==0x0246){touchStart=at;touchId=id;}
                    else if(touchStart.HasValue && touchId==id){
                        Point start=touchStart.Value;
                        if(Math.Abs(start.X-at.X)>28 || Math.Abs(start.Y-at.Y)>28)touchStart=null;
                        else if(m.Msg==0x0247){touchStart=null;viewer.ReadMangaTouch(at);}
                    }
                    m.Result=IntPtr.Zero;return;
                }
            }
            // If the low-level hook owns a gesture, these messages are duplicates.
            if ((hookOwned || viewer.IsPreviewHookGestureActive) && (m.Msg == WM_MOUSEMOVE || m.Msg == WM_LBUTTONUP
                           || m.Msg == WM_LBUTTONDOWN || m.Msg == WM_LBUTTONDBLCLK))
            {
                m.Result = IntPtr.Zero;
                return;
            }
            switch (m.Msg)
            {
                case 0x0100: // WM_KEYDOWN
                case 0x0104: // WM_SYSKEYDOWN (F10)
                    if (m.WParam.ToInt64() == (int)Keys.F10)
                    {
                        if ((m.LParam.ToInt64() & (1L << 30)) == 0) viewer.ToggleDrawer();
                        m.Result = IntPtr.Zero;
                        return;
                    }
                    break;
                case WM_NCHITTEST:
                    m.Result = new IntPtr(HTCLIENT);
                    return;
                case WM_SETCURSOR:
                    if (viewer.DragZoomEnabled || viewer.DragVoiceEnabled)
                    {
                        WinMagApi.SetCursor(Cursors.SizeWE.Handle);
                        m.Result = new IntPtr(1);
                        return;
                    }
                    break;
                case WM_LBUTTONDOWN:
                case WM_LBUTTONDBLCLK:
                    if (!dragging && viewer.CanStartPreviewGesture(Cursor.Position))
                        BeginGesture(Cursor.Position, false, Environment.TickCount);
                    m.Result = IntPtr.Zero;
                    return;
                case WM_MOUSEMOVE:
                    if (dragging)
                    {
                        if ((m.WParam.ToInt64() & MK_LBUTTON) == 0)
                            FinishGesture(false);
                        else
                            ApplyDragPosition(Cursor.Position);
                        m.Result = IntPtr.Zero;
                        return;
                    }
                    break;
                case WM_LBUTTONUP:
                    if (dragging)
                    {
                        ApplyDragPosition(Cursor.Position);
                        FinishGesture(true);
                    }
                    m.Result = IntPtr.Zero;
                    return;
                case WM_CAPTURECHANGED:
                case WM_CANCELMODE:
                    if (dragging && !hookOwned) FinishGesture(false);
                    m.Result = IntPtr.Zero;
                    return;
            }
            base.WndProc(ref m);
        }

        private void ApplyDragPosition(Point at)
        {
            lastPosition = at;
            int steps = MagnifierGestureMath.HorizontalSteps(at.X - pressPoint.X);
            if (steps == appliedSteps) return;
            appliedSteps = steps;
            if (currentGesture == Gesture.Zoom)
            {
                if (viewer.ApplyPreviewDragZoom(startZoom + ZOOM_PER_STEP * steps))
                    changed = true;
            }
            else if (currentGesture == Gesture.VoiceRate)
            {
                if (viewer.ApplyPreviewDragVoiceRate(startVoiceRate + steps))
                    changed = true;
            }
        }

        private void FinishGesture(bool releasedNormally)
        {
            if (!dragging) return;
            Point at = lastPosition;
            bool clean = releasedNormally &&
                Math.Abs(at.X - pressPoint.X) <= MAX_CLICK_MOVEMENT &&
                Math.Abs(at.Y - pressPoint.Y) <= MAX_CLICK_MOVEMENT &&
                appliedSteps == 0 && !changed;
            Gesture finished = currentGesture;
            bool save = changed;
            dragging = false;
            changed = false;
            hookOwned = false;
            currentGesture = Gesture.None;
            if (WinMagApi.GetCapture() == Handle)
                WinMagApi.ReleaseCapture();
            firstClickCandidate = clean && finished != Gesture.VoiceRate;
            if (firstClickCandidate)
            {
                firstClickPoint = pressPoint;
                firstClickPressedTicks = pressTicks;
            }
            viewer.EndGesturePreview(finished == Gesture.VoiceRate);
            if (save) viewer.CommitPreviewDragGesture();
        }

        internal bool IsDragging { get { return dragging; } }
        internal void RecoverNativeInput(Point at, bool down)
        {
            if (!dragging || hookOwned) return;
            ApplyDragPosition(at);
            if (!down) FinishGesture(true);
        }

        internal void Detach()
        {
            FinishGesture(false);
            if (Handle != IntPtr.Zero) { UnregisterTouchWindow(Handle); ReleaseHandle(); }
        }
    }

    internal static class MagnifierGestureMath
    {
        internal static int HorizontalSteps(int deltaPixels) { return deltaPixels / 24; }

        internal static bool IsSecondClick(int elapsedMs,int deltaX,int deltaY,int maxMilliseconds,Size doubleClickSize)
        {
            // A 3px system default is too strict for users with severely reduced
            // vision. Keep time bounded and allow modest positional uncertainty.
            int tolerance = Math.Max(18, Math.Max(doubleClickSize.Width,doubleClickSize.Height) / 2);
            return elapsedMs >= 0 && elapsedMs <= maxMilliseconds &&
                Math.Abs((long)deltaX) <= tolerance &&
                Math.Abs((long)deltaY) <= tolerance;
        }
    }

    internal enum DrawerSide { None, Top, Left, Right }

    // Pure coordinate policy that is independent of WinForms controls and
    // can be regression-tested in Windows PowerShell 5.1 without a GUI.
    internal static class DrawerMath
    {
        internal static DrawerSide RevealSide(Point pointer, Rectangle client,
            Rectangle screen, Rectangle virtualDesktop, bool buttonHeld)
        {
            return RevealSideForWindow(pointer, client, screen, virtualDesktop, buttonHeld, false);
        }

        internal static DrawerSide RevealSideForWindow(Point pointer, Rectangle client,
            Rectangle screen, Rectangle virtualDesktop, bool buttonHeld, bool maximized)
        {
            if (buttonHeld || !screen.Contains(pointer)) return DrawerSide.None;
            const int edge = 16;
            // Maximized WinForms client bounds can exclude the outer frame or
            // be inset by DPI/non-client borders. The physical outer edge is
            // still a valid gesture, even if the pointer is outside the client.
            if (maximized)
            {
                if (screen.Left <= virtualDesktop.Left && pointer.X - screen.Left <= edge &&
                    pointer.Y >= screen.Top && pointer.Y < client.Bottom) return DrawerSide.Left;
                if (screen.Right >= virtualDesktop.Right && screen.Right - 1 - pointer.X <= edge &&
                    pointer.Y >= screen.Top && pointer.Y < client.Bottom) return DrawerSide.Right;
                if (pointer.Y - screen.Top <= edge &&
                    pointer.X >= client.Left && pointer.X < client.Right) return DrawerSide.Top;
            }
            if (!client.Contains(pointer)) return DrawerSide.None;
            if (pointer.Y - client.Top <= edge) return DrawerSide.Top;
            // An interior monitor is not a physical desktop edge.
            // Do not capture gestures on a middle display's left/right edge.
            if (screen.Left <= virtualDesktop.Left &&
                pointer.X - client.Left <= edge) return DrawerSide.Left;
            if (screen.Right >= virtualDesktop.Right &&
                client.Right - 1 - pointer.X <= edge) return DrawerSide.Right;
            return DrawerSide.None;
        }

        internal static Point Target(Size client, Size drawer,
            DrawerSide side, int anchor, bool open)
        {
            int maxX = Math.Max(0, client.Width - drawer.Width);
            int maxY = Math.Max(0, client.Height - drawer.Height);
            if (side == DrawerSide.Left)
            {
                int y = Math.Max(0, Math.Min(maxY, anchor - drawer.Height / 2));
                return new Point(open ? 0 : -drawer.Width, y);
            }
            if (side == DrawerSide.Right)
            {
                int y = Math.Max(0, Math.Min(maxY, anchor - drawer.Height / 2));
                return new Point(open ? maxX : client.Width, y);
            }
            int x = Math.Max(0, Math.Min(maxX, anchor - drawer.Width / 2));
            return new Point(x, open ? 0 : -drawer.Height);
        }

        internal static bool RetainForInteraction(bool mouseButtonHeld,
            bool dropdownOpen, bool textFocused, bool keyboardMode,
            bool drawerHasFocus, bool largeControlsOpen)
        {
            return mouseButtonHeld || dropdownOpen || textFocused ||
                (keyboardMode && drawerHasFocus) || largeControlsOpen;
        }

        internal static bool ShouldClose(int now, int lastInteraction,
            bool mouseButtonHeld, bool menuOpen)
        {
            return !mouseButtonHeld && !menuOpen &&
                unchecked(now - lastInteraction) >= 500;
        }

        internal static int Approach(int at, int target)
        {
            long delta = (long)target - at;
            if (delta == 0) return target;
            long step = Math.Min(Math.Abs(delta), Math.Max(18, Math.Abs(delta) / 3));
            return (int)(at + (delta < 0 ? -step : step));
        }
    }

    // Separate owned top-level HWND: never hidden under the native layered magnifier.
    internal sealed class DrawerWindow : Form
    {
        private readonly Panel panel;
        private readonly Action toggle;
        internal DrawerWindow(Panel controls, Action toggleMenu)
        {
            panel = controls; toggle = toggleMenu;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = panel.BackColor;
            Controls.Add(panel);
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x80; return cp; }
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.F10) { toggle(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }
        internal static Rectangle Clip(Rectangle client, Point offset, Size size)
        {
            return Rectangle.Intersect(client, new Rectangle(client.Left + offset.X, client.Top + offset.Y, size.Width, size.Height));
        }
        internal void Present(Form owner, Rectangle client, Point offset)
        {
            Rectangle visible = Clip(client, offset, panel.Size);
            if (visible.Width <= 0 || visible.Height <= 0 || owner.WindowState == FormWindowState.Minimized)
            { if (Visible) Hide(); return; }
            if (Bounds != visible) Bounds = visible;
            panel.Location = new Point(client.Left + offset.X - visible.Left, client.Top + offset.Y - visible.Top);
            if (!Visible) Show(owner);
        }
    }

    internal sealed class DedicatedViewer : Form
    {
        private readonly Panel viewSpace;
        private readonly Panel controlDrawer;
        private readonly DrawerWindow drawerWindow;
        private Point drawerPosition;
        private readonly CheckBox pinDrawer;
        private readonly CheckBox mangaToggle;
        private Form mangaHighlight;
        private Timer mangaHighlightTimer;
        private Timer mangaSequenceTimer;
        private Queue<KeyValuePair<Rectangle,string>> mangaQueue;
        internal bool MangaMode { get { return mangaToggle != null && mangaToggle.Checked; } }
        private bool drawerPinned;
        private bool drawerOpen;
        private DrawerSide drawerSide = DrawerSide.Top;
        private int drawerAnchor;
        private int lastDrawerInteraction;
        private bool drawerMoving;
        private bool drawerKeyboardMode;
        private Point lastDrawerPointer = new Point(int.MinValue, int.MinValue);
        private readonly FlowLayoutPanel bar;
        private readonly ComboBox displaySelector;
        private readonly Button plusButton;
        private readonly Button minusButton;
        private readonly Button holdButton;
        private readonly Button maximizeButton;
        private readonly CheckBox dragToggle;
        private readonly CheckBox dragVoiceToggle;
        private readonly CheckBox globalOcrToggle;
        private readonly CheckBox altLeftToggle;
        private readonly CheckBox hoverToggle;
        private readonly FlowLayoutPanel readingBar;
        private readonly FlowLayoutPanel speechBar;
        private readonly Panel speechInputBar;
        private readonly Label voiceRateLabel;
        private readonly Label voiceStatusLabel;
        private readonly TextBox speechText;
        private readonly Button speakButton;
        private readonly Button stopSpeakButton;
        private readonly Label zoomLabel;
        private readonly Label stateLabel;
        private readonly Timer followTimer;
        private readonly Timer drawerTimer;
        private readonly Timer voiceSyncTimer;
        private readonly Timer voicePreviewTimer;
        private readonly Timer hudHideTimer;
        private readonly GestureHud gestureHud;
        private Form largeControlsWindow;
        private bool voicePreviewActive;
        private const string VoicePreviewPhrase = "テスト再生";

        private IntPtr magHandle = IntPtr.Zero;
        private PreviewDragInput previewInput;
        private bool previewHookClaimed;
        private int previewHookPending;
        private bool previousLeftDown;
        private bool pollGesture;
        private int hookReleaseObservedAt;
        private float zoom = 2.5f;
        private float appliedZoom = -1f;
        private bool frozen;
        private bool dragZoomEnabled = true;
        private bool dragVoiceEnabled = true;
        private int voiceRate = 0; // System.Speech: -10 (slow) .. +10 (fast).
        private SpeechSynthesizer speechSynth;
        private GlobalOcrSelection globalOcr;
        private bool globalOcrEnabled = true;
        private bool hoverEnabled = true;
        private bool hoverSpeaking;
        private bool altLeftEnabled = false; // Alt+left often belongs to other apps
        private bool updatingDisplays;
        private bool closing;
        private readonly bool uiTest;
        private string savedDevice = "";
        private bool hostExcluded;
        private bool trackingViewerTaskbar;
        private int consecutiveRefreshFailures;
        private readonly ResumeRecoveryGate resumeRecovery = new ResumeRecoveryGate();
        private bool rebuildingRenderer;
        private bool powerEventsRegistered;
        private bool logNextFrame;
        private bool logFailureEpisode;
        private static readonly Func<IntPtr, WinMagApi.MagRect, bool> SetSourceFrame = WinMagApi.MagSetWindowSource;
        private static readonly Func<IntPtr, IntPtr, bool, bool> InvalidateFrame = WinMagApi.InvalidateRect;
        private Point? trackedPoint;
        private Rectangle trackedBounds = Rectangle.Empty;
        private string trackedDevice = "";
        private Rectangle lastView = Rectangle.Empty;
        private string lastState = "";
        private readonly string settingsPath;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WinMagApi.WS_EX_LAYERED;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Required for Microsoft's native magnifier child window.
            if (!WinMagApi.SetLayeredWindowAttributes(Handle, 0, 255, WinMagApi.LWA_ALPHA))
                throw new InvalidOperationException(WinMagApi.LastErrorMessage("拡大用ウィンドウの作成に失敗しました"));
        }

        public DedicatedViewer() : this(false) { }

        internal DedicatedViewer(bool testMode)
        {
            uiTest = testMode;
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            settingsPath = Path.Combine(appData, "Win11MagnifierBase", "third-monitor-settings.txt");
            if (!uiTest) {
                LoadSettings();
                int syncedRate;
                if(SharedVoiceRate.TryRead(out syncedRate))voiceRate=syncedRate;
                else SharedVoiceRate.Publish(voiceRate);
            }

            Text = "3画面専用拡大鏡 v0.5.3 — F10：操作メニュー／1回ドラッグ：拡大／2回目ドラッグ：読み上げ速度";
            Font = new Font("Yu Gothic UI", 12f);
            BackColor = Color.FromArgb(17, 23, 35);
            ForeColor = Color.White;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.Dpi;
            // Keep a real, resizable Windows caption/frame. Do not consume
            // Win+Arrow or Win+Z: Windows Snap handles these globally.
            FormBorderStyle = FormBorderStyle.Sizable;
            ControlBox = true;
            MinimizeBox = true;
            MaximizeBox = true;
            // Narrow enough for quarter layouts even at 1280x720, while allowing
            // the toolbars to scroll in a compact window.
            MinimumSize = new Size(400, 320);
            Size = new Size(1050, 750);
            KeyPreview = true;
            ShowInTaskbar = true;
            TopMost = false;

            bar = new FlowLayoutPanel();
            bar.Dock = DockStyle.Top;
            bar.Height = 72;
            bar.Padding = new Padding(7, 7, 7, 7);
            bar.BackColor = Color.FromArgb(30, 42, 60);
            bar.AutoScroll = true;
            bar.WrapContents = false;

            displaySelector = new ComboBox();
            displaySelector.DropDownStyle = ComboBoxStyle.DropDownList;
            displaySelector.AccessibleName = "拡大映像を表示するモニター";
            displaySelector.Width = 220;
            displaySelector.Font = new Font("Yu Gothic UI", 11.5f);
            displaySelector.Margin = new Padding(3, 7, 8, 3);
            displaySelector.SelectedIndexChanged += delegate {
                if (updatingDisplays || !Visible) return;
                DisplayChoice choice = displaySelector.SelectedItem as DisplayChoice;
                if (choice == null) return;
                savedDevice = choice.Screen.DeviceName;
                SaveSettings();
                PutOnScreen(choice.Screen, true);
            };
            bar.Controls.Add(displaySelector);

            minusButton = MakeButton("－", "倍率を下げる", 56);
            minusButton.Click += delegate { SetZoom(zoom >= 2f ? zoom - 0.5f : zoom - 0.25f); };
            bar.Controls.Add(minusButton);

            zoomLabel = new Label();
            zoomLabel.AutoSize = false;
            zoomLabel.Size = new Size(105, 46);
            zoomLabel.TextAlign = ContentAlignment.MiddleCenter;
            zoomLabel.Font = new Font("Yu Gothic UI", 14f, FontStyle.Bold);
            zoomLabel.AccessibleName = "現在の拡大倍率";
            bar.Controls.Add(zoomLabel);

            plusButton = MakeButton("＋", "倍率を上げる", 56);
            plusButton.Click += delegate { SetZoom(zoom < 2f ? zoom + 0.25f : zoom + 0.5f); };
            bar.Controls.Add(plusButton);

            holdButton = MakeButton("追従を停止", "マウス追従の一時停止と再開", 144);
            holdButton.Click += delegate { frozen = !frozen; holdButton.Text = frozen ? "追従を再開" : "追従を停止"; UpdateState(frozen ? "追従を停止中。表示位置は変わりません。" : "追従を再開しました。"); };
            bar.Controls.Add(holdButton);

            maximizeButton = MakeButton("最大化／復元", "現在のモニターで最大化または復元", 152);
            maximizeButton.Click += delegate {
                WindowState = WindowState == FormWindowState.Maximized
                    ? FormWindowState.Normal : FormWindowState.Maximized;
            };
            bar.Controls.Add(maximizeButton);

            Button largeControlsButton = MakeButton("操作を大きく表示", "倍率と音声速度の大きい操作ボタンを開く", 196);
            largeControlsButton.Click += delegate { OpenLargeControlPanel(); };
            bar.Controls.Add(largeControlsButton);
            Button redrawButton = MakeButton("描画を再初期化", "F8と同じ。拡大鏡の描画領域だけを作り直します", 184);
            redrawButton.Click += delegate { RebuildRenderer("manual"); };
            bar.Controls.Add(redrawButton);

            dragToggle = new CheckBox();
            dragToggle.Text = "1回ドラッグ：拡大";
            dragToggle.AccessibleName = "拡大映像上の左右ドラッグで倍率変更を有効にする";
            dragToggle.Checked = dragZoomEnabled;
            dragToggle.AutoSize = true;
            dragToggle.Font = new Font("Yu Gothic UI", 11.5f);
            dragToggle.ForeColor = Color.White;
            dragToggle.Margin = new Padding(12, 15, 4, 0);
            dragToggle.CheckedChanged += delegate {
                dragZoomEnabled = dragToggle.Checked;
                SaveSettings();
            };
            bar.Controls.Add(dragToggle);

            dragVoiceToggle = new CheckBox();
            dragVoiceToggle.Text = "2回目ドラッグ：音声";
            dragVoiceToggle.AccessibleName = "ダブルクリックの2回目を押し続けたまま左右にドラッグして読み上げ速度を調整";
            dragVoiceToggle.Checked = dragVoiceEnabled;
            dragVoiceToggle.AutoSize = true;
            dragVoiceToggle.Font = new Font("Yu Gothic UI", 11.5f);
            dragVoiceToggle.ForeColor = Color.White;
            dragVoiceToggle.Margin = new Padding(12, 15, 4, 0);
            dragVoiceToggle.CheckedChanged += delegate {
                dragVoiceEnabled = dragVoiceToggle.Checked;
                SaveSettings();
            };
            bar.Controls.Add(dragVoiceToggle);

            globalOcrToggle = new CheckBox();
            globalOcrToggle.Text = "Alt＋右ドラッグ：範囲読み上げ";
            globalOcrToggle.AccessibleName = "必要な時だけAltと右ドラッグによる範囲OCRを有効にします。他のアプリと競合する場合はオフにできます";
            globalOcrToggle.Checked = globalOcrEnabled;
            globalOcrToggle.AutoSize = true;
            globalOcrToggle.Font = new Font("Yu Gothic UI", 11.5f);
            globalOcrToggle.ForeColor = Color.White;
            globalOcrToggle.Margin = new Padding(12, 15, 4, 0);
            globalOcrToggle.CheckedChanged += delegate {
                globalOcrEnabled = globalOcrToggle.Checked;
                if (globalOcr != null) globalOcr.Enabled = globalOcrEnabled;
                SaveSettings();
            };
            

            altLeftToggle = new CheckBox();
            altLeftToggle.Text = "Alt＋左クリック・ドラッグ（既定OFF）";
            altLeftToggle.AccessibleName = "他のアプリのAltと左クリック操作を妨げる恐れがあるため通常は無効。必要時だけ有効化";
            altLeftToggle.Checked = altLeftEnabled;
            altLeftToggle.AutoSize = true;
            altLeftToggle.Font = new Font("Meiryo", 11.5f, FontStyle.Bold);
            altLeftToggle.ForeColor = Color.White;
            altLeftToggle.Margin = new Padding(12, 15, 4, 0);
            altLeftToggle.CheckedChanged += delegate {
                altLeftEnabled = altLeftToggle.Checked;
                if (globalOcr != null) globalOcr.AllowAltLeft = altLeftEnabled;
                SaveSettings();
            };
            readingBar = new FlowLayoutPanel();
            readingBar.Dock = DockStyle.Top;
            readingBar.Height = 100;
            readingBar.BackColor = Color.FromArgb(30, 42, 60);
            readingBar.AutoScroll = true;
            readingBar.WrapContents = true;
            hoverToggle = new CheckBox();
            hoverToggle.Text = "カーソルで自動読み上げ（OCR）";
            hoverToggle.AccessibleName = "カーソルを文字の上で少し止めると読み上げます。チェックでオン・オフ";
            hoverToggle.AutoSize = true;
            hoverToggle.Font = new Font("Meiryo", 12f, FontStyle.Bold);
            hoverToggle.ForeColor = Color.White;
            hoverToggle.Margin = new Padding(12, 12, 4, 0);
            hoverToggle.Checked = hoverEnabled;
            hoverToggle.CheckedChanged += delegate {
                hoverEnabled = hoverToggle.Checked;
                if (globalOcr != null) globalOcr.HoverEnabled = hoverEnabled;
                ReportOcrStatus(hoverEnabled ? "カーソル自動読み上げ：オン" : "カーソル自動読み上げ：オフ");
                if (!hoverEnabled) StopHoverSpeech();
                SaveSettings();
            };
            readingBar.Controls.Add(hoverToggle);
            readingBar.Controls.Add(globalOcrToggle);
            readingBar.Controls.Add(altLeftToggle);

            speechBar = new FlowLayoutPanel();
            speechBar.Dock = DockStyle.Bottom;
            speechBar.Height = 68;
            speechBar.Padding = new Padding(9, 7, 7, 4);
            speechBar.BackColor = Color.FromArgb(32, 49, 70);
            speechBar.WrapContents = false;
            speechBar.AutoScroll = true;

            Label voiceCaption = new Label();
            voiceCaption.Text = "読み上げ速度";
            voiceCaption.AccessibleName = "アプリ内読み上げ速度";
            voiceCaption.TextAlign = ContentAlignment.MiddleLeft;
            voiceCaption.Size = new Size(130, 45);
            voiceCaption.Font = new Font("Yu Gothic UI", 11.5f);
            speechBar.Controls.Add(voiceCaption);

            Button voiceMinus = MakeButton("遅く", "読み上げを1段階遅くする", 76);
            voiceMinus.Click += delegate { SetVoiceRate(voiceRate - 1); };
            speechBar.Controls.Add(voiceMinus);

            voiceRateLabel = new Label();
            voiceRateLabel.Size = new Size(108, 45);
            voiceRateLabel.TextAlign = ContentAlignment.MiddleCenter;
            voiceRateLabel.Font = new Font("Yu Gothic UI", 13f, FontStyle.Bold);
            voiceRateLabel.AccessibleName = "現在の読み上げ速度、マイナス10からプラス10";
            speechBar.Controls.Add(voiceRateLabel);

            Button voicePlus = MakeButton("速く", "読み上げを1段階速くする", 76);
            voicePlus.Click += delegate { SetVoiceRate(voiceRate + 1); };
            speechBar.Controls.Add(voicePlus);

            voiceStatusLabel = new Label();
            voiceStatusLabel.Size = new Size(385, 45);
            voiceStatusLabel.TextAlign = ContentAlignment.MiddleLeft;
            voiceStatusLabel.Font = new Font("Yu Gothic UI", 10.5f);
            voiceStatusLabel.Text = "日本語読み上げ機能を確認しています…";
            voiceStatusLabel.AccessibleName = "日本語音声の利用可否";
            speechBar.Controls.Add(voiceStatusLabel);

            speechInputBar = new Panel();
            speechInputBar.Dock = DockStyle.Bottom;
            speechInputBar.Height = 58;
            speechInputBar.Padding = new Padding(11, 6, 11, 6);
            speechInputBar.BackColor = Color.FromArgb(32, 49, 70);
            speechText = new TextBox();
            speechText.Dock = DockStyle.Fill;
            speechText.Font = new Font("Yu Gothic UI", 12f);
            speechText.Text = "読み上げの速度を確認します。左右に動かして速さを調整できます。";
            speechText.MaxLength = 400;
            speechText.AccessibleName = "読み上げ確認用の文章。自由に変更できます";
            stopSpeakButton = MakeButton("停止", "音声読み上げを停止", 90);
            stopSpeakButton.Dock = DockStyle.Right;
            stopSpeakButton.Click += delegate { StopSpeaking(); };
            speakButton = MakeButton("文章を読む", "入力欄の文章を日本語で読み上げる", 145);
            speakButton.Dock = DockStyle.Right;
            speakButton.Click += delegate { SpeakInputText(); };
            speechInputBar.Controls.Add(speechText);
            speechInputBar.Controls.Add(stopSpeakButton);
            speechInputBar.Controls.Add(speakButton);
            speakButton.Enabled = false;
            stopSpeakButton.Enabled = false;

            stateLabel = new Label();
            stateLabel.Dock = DockStyle.Bottom;
            stateLabel.Height = 51;
            stateLabel.Padding = new Padding(14, 10, 10, 8);
            stateLabel.Font = new Font("Yu Gothic UI", 11.5f);
            stateLabel.ForeColor = Color.FromArgb(217, 235, 255);
            stateLabel.BackColor = Color.FromArgb(25, 34, 48);
            stateLabel.Text = "準備中…";
            stateLabel.AccessibleName = "拡大鏡の状態";

            viewSpace = new Panel();
            viewSpace.Dock = DockStyle.Fill;
            viewSpace.BackColor = Color.Black;
            viewSpace.AccessibleName = "拡大画面。1回押したまま左右へドラッグで倍率変更。素早く2回クリックし2回目を押し続けて左右へドラッグで読み上げ速度変更。元画面は操作されません";
            viewSpace.Resize += delegate { ResizeMagnifier(); };

            Controls.Add(viewSpace);

            // Keep the native magnifier at full size. Toolbars slide over the
            // magnified image rather than resizing its source or changing zoom.
            controlDrawer = new Panel();
            controlDrawer.AccessibleName = "画面端から出てくる拡大鏡の操作バー";
            controlDrawer.BackColor = Color.FromArgb(17, 23, 35);
            controlDrawer.Width = Math.Min(1020, Math.Max(350, ClientSize.Width));
            controlDrawer.Height = bar.Height + readingBar.Height + speechBar.Height + speechInputBar.Height + stateLabel.Height;
            drawerPosition = new Point(0, -controlDrawer.Height);
            controlDrawer.Visible = true;
            controlDrawer.Controls.Add(stateLabel);
            controlDrawer.Controls.Add(speechBar);
            controlDrawer.Controls.Add(speechInputBar);
            controlDrawer.Controls.Add(readingBar);
            controlDrawer.Controls.Add(bar);
            drawerWindow = new DrawerWindow(controlDrawer, ToggleDrawer);

            pinDrawer = new CheckBox();
            pinDrawer.Text = "操作バーを固定";
            pinDrawer.AccessibleName = "チェックすると画面端から出てきた操作バーを固定して表示します";
            pinDrawer.Font = new Font("Meiryo", 11f, FontStyle.Bold);
            pinDrawer.AutoSize = true;
            pinDrawer.ForeColor = Color.White;
            pinDrawer.Margin = new Padding(12, 15, 4, 0);
            pinDrawer.CheckedChanged += delegate {
                drawerPinned = pinDrawer.Checked;
                if (drawerPinned) { drawerOpen = true; lastDrawerInteraction = Environment.TickCount; }
            };
            bar.Controls.Add(pinDrawer);
            bar.Controls.SetChildIndex(pinDrawer, 0);
            mangaToggle = new CheckBox();
            mangaToggle.Appearance = Appearance.Button;
            mangaToggle.Text = "漫画モード OFF";
            mangaToggle.AccessibleName = "漫画モード。クリックした吹き出しまたは文字のまとまりを一つ読む";
            mangaToggle.AutoSize = true;
            mangaToggle.FlatStyle = FlatStyle.Flat;
            mangaToggle.ForeColor = Color.White;
            mangaToggle.BackColor = Color.FromArgb(42,64,91);
            mangaToggle.UseVisualStyleBackColor = false;
            mangaToggle.CheckedChanged += delegate {
                mangaToggle.Text = mangaToggle.Checked ? "漫画モード ON" : "漫画モード OFF";
                mangaToggle.BackColor = mangaToggle.Checked ? Color.Yellow : Color.FromArgb(42,64,91);
                mangaToggle.ForeColor = mangaToggle.Checked ? Color.Black : Color.White;
                if (globalOcr != null) globalOcr.CancelManga();
                if (previewInput != null) previewInput.SetMangaTouch(MangaMode);
                StopSpeaking();
            };
            readingBar.Controls.Add(mangaToggle);
            readingBar.Controls.SetChildIndex(mangaToggle, 0);
            EnlargeDrawer();


            // A focused mouse-clicked button should NOT keep the drawer open
            // forever. Only intentional keyboard navigation retains focus.
            drawerWindow.KeyPreview = true;
            drawerWindow.KeyDown += delegate {
                if (controlDrawer.ContainsFocus)
                {
                    drawerKeyboardMode = true;
                    lastDrawerInteraction = Environment.TickCount;
                }
            };

            gestureHud = new GestureHud(this);
            voicePreviewTimer = new Timer();
            voicePreviewTimer.Interval = 200;
            voicePreviewTimer.Tick += delegate { ContinueVoicePreview(); };
            hudHideTimer = new Timer();
            hudHideTimer.Interval = 650;
            hudHideTimer.Tick += delegate {
                hudHideTimer.Stop();
                if (!gestureHud.IsDisposed) gestureHud.Hide();
            };

            zoomLabel.Text = zoom.ToString("0.00", CultureInfo.InvariantCulture) + "倍";
            UpdateVoiceRateLabel();

            followTimer = new Timer();
            followTimer.Interval = 40; // 25 live frame requests/sec, even without mouse movement.
            followTimer.Tick += delegate { TickFollow(); };
            drawerTimer = new Timer();
            drawerTimer.Interval = 40;
            drawerTimer.Tick += delegate { PollPreviewInput(); UpdateDrawer(Cursor.Position); };
            voiceSyncTimer = new Timer();
            voiceSyncTimer.Interval = 350;
            voiceSyncTimer.Tick += delegate {
                int incoming;
                if(!voicePreviewActive && SharedVoiceRate.TryRead(out incoming) && incoming != voiceRate)
                    SetVoiceRate(incoming,false);
            };

            Shown += delegate { LayoutDrawer(); if (!uiTest) { drawerTimer.Start(); StartViewer(); } };
            FormClosing += delegate { ShutdownViewer(); };
            SizeChanged += delegate { ResizeMagnifier(); };
            if (!uiTest) {
                SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
                try { SystemEvents.PowerModeChanged += OnPowerModeChanged; powerEventsRegistered = true; }
                catch (Exception) { WriteRenderDiagnostic("power-notification-unavailable"); }
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.F8 && !closing)
            {
                RebuildRenderer("manual");
                return true;
            }
            if (keyData == Keys.F7 && !closing)
            {
                WriteRenderDiagnostic("user-display-visible");
                ReportOcrStatus("表示結果を記録しました：映像が見える");
                return true;
            }
            if (keyData == Keys.F6 && !closing)
            {
                WriteRenderDiagnostic("user-display-black");
                ReportOcrStatus("表示結果を記録しました：黒画面");
                return true;
            }
            if (keyData == Keys.F9 && hoverToggle != null && !closing)
            {
                hoverToggle.Checked = !hoverToggle.Checked;
                return true;
            }
            if (keyData == Keys.F10 && controlDrawer != null && !closing)
            {
                ToggleDrawer();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        internal void ToggleDrawer()
        {
            if (closing || IsDisposed) return;
            if (drawerOpen && drawerPinned)
            { pinDrawer.Checked = false; drawerOpen = false; }
            else
            {
                if (!drawerOpen) { drawerSide = DrawerSide.Top; drawerAnchor = ClientSize.Width / 2; }
                drawerOpen = true;
                pinDrawer.Checked = true;
                lastDrawerInteraction = Environment.TickCount;
            }
            drawerPosition = DrawerMath.Target(ClientSize, controlDrawer.Size, drawerSide, drawerAnchor, drawerOpen);
            drawerMoving = false;
            RaiseDrawer();
        }

        private void RaiseDrawer()
        {
            if (drawerWindow == null || drawerWindow.IsDisposed) return;
            drawerWindow.Present(this, RectangleToScreen(ClientRectangle), drawerPosition);
        }

        private Button MakeButton(string caption, string accessibleName, int width)
        {
            Button b = new Button();
            b.Text = caption;
            b.AccessibleName = accessibleName;
            b.Font = new Font("Meiryo", 11.5f, FontStyle.Bold);
            b.Size = new Size(width, 47);
            b.Margin = new Padding(4, 3, 4, 3);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = Color.FromArgb(150, 185, 225);
            StyleAccessibleButton(b);
            return b;
        }

        // Pressed = vivid yellow/black; keyboard focus = thick yellow outline.
        // Use a Japanese bold face rather than artificially thick strokes that close kanji.
        private static void StyleAccessibleButton(Button button)
        {
            Color normal = Color.FromArgb(42, 64, 91);
            Color bright = Color.FromArgb(255, 224, 47);
            button.UseVisualStyleBackColor = false;
            button.BackColor = normal;
            button.ForeColor = Color.White;
            button.FlatAppearance.BorderColor = Color.FromArgb(180, 207, 242);
            button.FlatAppearance.BorderSize = 2;
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(70, 99, 136);
            button.FlatAppearance.MouseDownBackColor = bright;
            Action<bool> paint = delegate(bool pressed) {
                if (button.IsDisposed) return;
                button.BackColor = pressed ? bright : normal;
                button.ForeColor = pressed ? Color.Black : Color.White;
                button.FlatAppearance.BorderColor = pressed || button.Focused
                    ? bright : Color.FromArgb(180, 207, 242);
                button.FlatAppearance.BorderSize = pressed || button.Focused ? 4 : 2;
            };
            button.MouseDown += delegate(object sender, MouseEventArgs e) {
                if (e.Button == MouseButtons.Left) paint(true);
            };
            button.MouseUp += delegate { paint(false); };
            button.MouseLeave += delegate { paint(false); };
            button.GotFocus += delegate { paint(false); };
            button.LostFocus += delegate { paint(false); };
            button.KeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) paint(true);
            };
            button.KeyUp += delegate { paint(false); };
        }

        private void StartViewer()
        {
            try
            {
                InitializeJapaneseSpeech(); // Speech failure must not disable magnification.
                ReloadDisplays();
                if (displaySelector.SelectedItem == null)
                    throw new InvalidOperationException("利用できるモニターがありません。");

                // The native Magnifier child is placed directly in the layered Form,
                // NOT inside the unlayered placeholder Panel.
                Rectangle r = ViewRectangleInForm();
                magHandle = WinMagApi.CreateWindowEx(
                    0, "Magnifier", "MagnifierContent",
                    WinMagApi.WS_CHILD | WinMagApi.WS_VISIBLE | WinMagApi.MS_SHOWMAGNIFIEDCURSOR,
                    r.Left, r.Top, Math.Max(1, r.Width), Math.Max(1, r.Height),
                    Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                if (magHandle == IntPtr.Zero)
                    throw new InvalidOperationException(WinMagApi.LastErrorMessage("拡大描画領域を作成できませんでした"));

                // Exclude our top-level host before allowing the taskbar on
                // the viewer monitor to be followed. If unsupported, retain
                // the original separate-monitor safety rule.
                hostExcluded = WinMagApi.MagSetWindowFilterList(magHandle,
                    WinMagApi.MW_FILTERMODE_EXCLUDE, 1, new IntPtr[] { Handle });

                // Native Magnifier is a separate child HWND, so ordinary Panel
                // MouseDown/MouseMove handlers would never receive its input.
                previewInput = new PreviewDragInput(this, magHandle);
                RaiseDrawer();
                ApplyZoom(zoom);
                ResizeMagnifier();
                TickFollow();
                followTimer.Start();
                WriteRenderDiagnostic("viewer-started");
                voiceSyncTimer.Start();
                // The optional global listener is independent of focus. A failure
                // to install it must never stop the magnifier or speech test UI.
                try
                {
                    globalOcr = new GlobalOcrSelection(this);
                    globalOcr.AllowAltLeft = altLeftEnabled;
                    globalOcr.Enabled = globalOcrEnabled;
                    globalOcr.HoverEnabled = hoverEnabled;
                    globalOcr.Start();
                }
                catch (Exception ocrEx)
                {
                    ReportOcrStatus("画面範囲読み上げを開始できません: " + ocrEx.Message);
                    if (globalOcr != null) { globalOcr.Dispose(); globalOcr = null; }
                }
            }
            catch (Exception ex) { FailAndStop(ex); }
        }

        private void ReloadDisplays()
        {
            updatingDisplays = true;
            try
            {
                Screen[] screens = Screen.AllScreens;
                List<DisplayChoice> choices = new List<DisplayChoice>();
                foreach (Screen s in screens)
                {
                    Rectangle b = s.Bounds;
                    choices.Add(new DisplayChoice {
                        Screen = s,
                        Label = s.DeviceName.Replace("\\\\.\\", "") +
                            " (" + b.Width + "×" + b.Height + ")"
                    });
                }

                displaySelector.Items.Clear();
                foreach (DisplayChoice c in choices) displaySelector.Items.Add(c);
                if (choices.Count == 0) return;

                DisplayChoice target = null;
                if (!String.IsNullOrEmpty(savedDevice))
                    target = choices.Find(delegate(DisplayChoice c) { return c.Screen.DeviceName == savedDevice; });
                if (target == null)
                    target = choices.Find(delegate(DisplayChoice c) { return c.Screen.DeviceName.EndsWith("DISPLAY3", StringComparison.OrdinalIgnoreCase); });
                if (target == null)
                    target = choices[choices.Count >= 3 ? 2 : choices.Count - 1];
                displaySelector.SelectedItem = target;
                savedDevice = target.Screen.DeviceName;
                PutOnScreen(target.Screen, true);
                if (choices.Count < 3)
                    UpdateState("現在" + choices.Count + "画面を検出。3画面接続後に表示先を選び直してください。");
            }
            finally { updatingDisplays = false; }
        }

        private void PutOnScreen(Screen selected, bool maximize)
        {
            if (selected == null) return;
            // Windows maximizes on the monitor that contains the largest portion
            // of the window. First MOVE in normal state, then maximize.
            if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
            Rectangle w = selected.WorkingArea;
            int marginX = Math.Min(38, Math.Max(8, w.Width / 20));
            int marginY = Math.Min(35, Math.Max(8, w.Height / 20));
            Bounds = new Rectangle(w.Left + marginX, w.Top + marginY,
                Math.Max(MinimumSize.Width, w.Width - 2 * marginX),
                Math.Max(MinimumSize.Height, w.Height - 2 * marginY));
            if (maximize) WindowState = FormWindowState.Maximized;
        }

        private void EnlargeDrawer()
        {
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, AutoScroll = false,
                ColumnCount = 4, RowCount = 7, Padding = new Padding(8), BackColor = controlDrawer.BackColor };
            for (int i=0;i<4;i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,25));
            for (int i=0;i<7;i++) grid.RowStyles.Add(new RowStyle(SizeType.Percent,100f/7));
            Control[] top = new Control[bar.Controls.Count]; bar.Controls.CopyTo(top,0);
            Control[] voice = new Control[speechBar.Controls.Count]; speechBar.Controls.CopyTo(voice,0);
            // Explicit placement: manga is always the first large tile.
            mangaToggle.Text = "漫画モード OFF";
            pinDrawer.Text = "メニュー固定";
            dragToggle.Text = "ドラッグ拡大";
            dragVoiceToggle.Text = "2回目：速度";
            globalOcrToggle.Text = "Alt右：範囲読上";
            altLeftToggle.Text = "Alt左：範囲読上";
            hoverToggle.Text = "自動読み上げ";
            Action<Control,int,int,int> put = delegate(Control c,int x,int y,int span) {
                c.Dock=DockStyle.Fill; c.AutoSize=false; c.Margin=new Padding(5);
                c.MinimumSize=Size.Empty; c.MaximumSize=Size.Empty; c.ForeColor=Color.White;
                if(c is Label) { ((Label)c).TextAlign=ContentAlignment.MiddleCenter; ((Label)c).AutoEllipsis=true; }
                if(c is CheckBox) {
                    var toggle=(CheckBox)c; toggle.Appearance=Appearance.Button;
                    toggle.TextAlign=ContentAlignment.MiddleCenter; toggle.FlatStyle=FlatStyle.Flat;
                    toggle.UseVisualStyleBackColor=false;
                    Action paint=delegate{
                        Color bg=toggle.Checked?Color.Yellow:Color.FromArgb(42,64,91);
                        toggle.BackColor=bg; toggle.ForeColor=toggle.Checked?Color.Black:Color.White;
                        toggle.FlatAppearance.CheckedBackColor=bg;
                        toggle.FlatAppearance.MouseOverBackColor=bg;
                        toggle.FlatAppearance.MouseDownBackColor=bg;
                    };
                    toggle.CheckedChanged+=delegate{paint();}; paint();
                }
                grid.Controls.Add(c,x,y); if(span>1)grid.SetColumnSpan(c,span);
            };
            put(mangaToggle,0,0,2); put(hoverToggle,2,0,1); put(pinDrawer,3,0,1);
            put(minusButton,0,1,1); put(zoomLabel,1,1,1); put(plusButton,2,1,1); put(holdButton,3,1,1);
            put(voice[1],0,2,1); put(voiceRateLabel,1,2,1); put(voice[3],2,2,1); put(stopSpeakButton,3,2,1);
            put(globalOcrToggle,0,3,1); put(altLeftToggle,1,3,1); put(dragToggle,2,3,1); put(dragVoiceToggle,3,3,1);
            put(displaySelector,0,4,1); put(maximizeButton,1,4,1);
            foreach(Control c in top) {
                if(c.Text=="操作を大きく表示"){c.Text="詳細操作";put(c,2,4,1);}
                else if(c.Text=="描画を再初期化"){c.Text="描画を再初期化";put(c,3,4,1);}
            }
            speechText.Multiline=true; speechText.BackColor=Color.White;
            put(speechText,0,5,3); speechText.ForeColor=Color.Black; put(speakButton,3,5,1);
            put(voiceStatusLabel,0,6,2); put(stateLabel,2,6,2);
            controlDrawer.Controls.Clear(); controlDrawer.Controls.Add(grid);
            Action resize=delegate {
                float size=Math.Max(7f,Math.Min(36f,Math.Min(grid.ClientSize.Width/60f,grid.ClientSize.Height/25f)));
                foreach(Control c in grid.Controls) {
                    float pt=(c==stateLabel||c==voiceStatusLabel)?size*0.55f:size;
                    if(c.Font.Size!=pt){c.Font=new Font("Meiryo",pt,FontStyle.Bold);}
                }
            };
            grid.SizeChanged+=delegate{resize();}; resize();
        }

        private WinMagApi.MagRect mangaSourceFrame;
        private bool mangaSourceValid;
        internal void ReadMangaTouch(Point at) { if(globalOcr!=null)globalOcr.QueueMangaTap(at); }
        internal bool TryMangaSource(Point at, out Point source)
        {
            source=at;
            if(!CanMangaRead(at))return false;
            if(WinMagApi.GetAncestor(WinMagApi.WindowFromPoint(at),2)!=Handle)return true;
            Rectangle view=viewSpace.RectangleToScreen(viewSpace.ClientRectangle);
            if(!mangaSourceValid||!view.Contains(at)||view.Width<1||view.Height<1)return false;
            source=new Point(mangaSourceFrame.left+(int)((long)(at.X-view.Left)*(mangaSourceFrame.right-mangaSourceFrame.left)/view.Width),mangaSourceFrame.top+(int)((long)(at.Y-view.Top)*(mangaSourceFrame.bottom-mangaSourceFrame.top)/view.Height));
            return true;
        }
        internal bool CanMangaRead(Point at)
        {
            if (!MangaMode || closing || IsDisposed) return false;
            IntPtr hit = WinMagApi.WindowFromPoint(at);
            if (hit == IntPtr.Zero) return false;
            IntPtr root = WinMagApi.GetAncestor(hit, 2);
            return (root != Handle || (mangaSourceValid && viewSpace.RectangleToScreen(viewSpace.ClientRectangle).Contains(at))) && (!drawerWindow.IsHandleCreated || root != drawerWindow.Handle)
                && (largeControlsWindow == null || !largeControlsWindow.IsHandleCreated || root != largeControlsWindow.Handle);
        }

        internal void StopMangaSequence()
        {
            if (mangaSequenceTimer != null) { mangaSequenceTimer.Stop(); mangaSequenceTimer.Dispose(); mangaSequenceTimer=null; }
            mangaQueue=null;
            ClearMangaHighlight();
            if (speechSynth != null) try { speechSynth.SpeakAsyncCancelAll(); } catch { }
        }

        internal void SpeakMangaPage(List<KeyValuePair<Rectangle,string>> items)
        {
            StopMangaSequence();
            if (!MangaMode || speechSynth==null || items.Count==0) return;
            mangaQueue=new Queue<KeyValuePair<Rectangle,string>>(items);
            mangaSequenceTimer=new Timer { Interval=100 };
            int readyAt=0; bool waiting=false;
            mangaSequenceTimer.Tick += delegate {
                if (!MangaMode || speechSynth==null || mangaQueue==null) { StopMangaSequence(); return; }
                if (speechSynth.State!=SynthesizerState.Ready) { waiting=false; return; }
                if(!waiting){readyAt=Environment.TickCount;waiting=true;return;}
                if(unchecked(Environment.TickCount-readyAt)<450)return;
                if(mangaQueue.Count==0){StopMangaSequence();return;}
                var item=mangaQueue.Dequeue();waiting=false;
                SpeakManga(item.Value,item.Key);
            };
            mangaSequenceTimer.Start();
        }

        internal void ClearMangaHighlight()
        {
            if (mangaHighlightTimer != null) { mangaHighlightTimer.Stop(); mangaHighlightTimer.Dispose(); mangaHighlightTimer = null; }
            if (mangaHighlight != null) { mangaHighlight.Close(); mangaHighlight.Dispose(); mangaHighlight = null; }
        }

        internal void SpeakManga(string text, Rectangle region)
        {
            ClearMangaHighlight();
            if (!MangaMode || String.IsNullOrWhiteSpace(text)) { ReportOcrStatus("吹き出しの文字を認識できませんでした。"); return; }
            SpeakRecognizedText(text);
            if (speechSynth == null) return;
            mangaHighlight = new MangaHighlightWindow();
            mangaHighlight.Bounds = region;
            mangaHighlight.Show();
            mangaHighlightTimer = new Timer { Interval = 100 };
            mangaHighlightTimer.Tick += delegate {
                if (!MangaMode || speechSynth == null || speechSynth.State == SynthesizerState.Ready) ClearMangaHighlight();
            };
            mangaHighlightTimer.Start();
        }

        private sealed class MangaHighlightWindow : Form
        {
            public MangaHighlightWindow() { FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual; BackColor = Color.DeepSkyBlue; Opacity = 0.22; TopMost = true; }
            protected override bool ShowWithoutActivation { get { return true; } }
            protected override CreateParams CreateParams { get { var cp=base.CreateParams; cp.ExStyle |= 0x080000A0; return cp; } }
        }

        private void LayoutDrawer()
        {
            if (controlDrawer == null || controlDrawer.IsDisposed) return;
            int width = Math.Max(1, ClientSize.Width);
            controlDrawer.Size = new Size(width, Math.Max(1, ClientSize.Height));
            // Recalculate physical coordinates when DPI, Snap or display bounds change.
            if (!drawerOpen && !drawerMoving)
            {
                Point hidden = DrawerMath.Target(ClientSize, controlDrawer.Size,
                    drawerSide, drawerAnchor, false);
                drawerPosition = hidden;
            }
        }

        private void UpdateDrawer(Point cursor)
        {
            if (controlDrawer == null || controlDrawer.IsDisposed ||
                IsDisposed || closing) return;
            if (WindowState == FormWindowState.Minimized) { drawerWindow.Hide(); return; }
            if (cursor != lastDrawerPointer)
            {
                drawerKeyboardMode = false;
                lastDrawerPointer = cursor;
            }
            Rectangle client = RectangleToScreen(ClientRectangle);
            Screen screen = Screen.FromHandle(Handle);
            DrawerSide side = DrawerMath.RevealSideForWindow(
                cursor, client, screen.Bounds, SystemInformation.VirtualScreen,
                Control.MouseButtons != MouseButtons.None,
                WindowState == FormWindowState.Maximized);
            bool inside = drawerWindow.Visible && drawerWindow.Bounds.Contains(cursor) && drawerOpen;
            int now = Environment.TickCount;
            if (drawerPinned || inside)
            {
                drawerOpen = true;
                lastDrawerInteraction = now;
            }
            else if (side != DrawerSide.None)
            {
                // Never change the slide direction while the user is working.
                if (!drawerOpen)
                {
                    drawerSide = side;
                    Point local = PointToClient(cursor);
                    drawerAnchor = side == DrawerSide.Top ? local.X : local.Y;
                    drawerPosition = DrawerMath.Target(ClientSize,
                        controlDrawer.Size, drawerSide, drawerAnchor, false);
                }
                drawerOpen = true;
                lastDrawerInteraction = now;
            }
            else if (drawerOpen)
            {
                // A button hold, focused editor, keyboard traversal or open
                // combobox is still active usage: never retract beneath it.
                bool interacting = DrawerMath.RetainForInteraction(
                    Control.MouseButtons != MouseButtons.None,
                    displaySelector.DroppedDown, speechText.Focused,
                    drawerKeyboardMode, controlDrawer.ContainsFocus,
                    largeControlsWindow != null && largeControlsWindow.Visible);
                if (interacting)
                    lastDrawerInteraction = now;
                else if (DrawerMath.ShouldClose(now, lastDrawerInteraction,
                             false, false))
                    drawerOpen = false;
            }

            Point target = DrawerMath.Target(ClientSize, controlDrawer.Size,
                drawerSide, drawerAnchor, drawerOpen);
            Point at = drawerPosition;
            int x = DrawerMath.Approach(at.X, target.X);
            int y = DrawerMath.Approach(at.Y, target.Y);
            drawerMoving = x != target.X || y != target.Y;
            drawerPosition = new Point(x, y);
            RaiseDrawer();
        }

        private Rectangle ViewRectangleInForm()
        {
            if (!viewSpace.IsHandleCreated) return Rectangle.Empty;
            Rectangle screenRect = viewSpace.RectangleToScreen(viewSpace.ClientRectangle);
            return RectangleToClient(screenRect);
        }

        private void ResizeMagnifier()
        {
            if (magHandle == IntPtr.Zero || closing || IsDisposed || rebuildingRenderer) return;
            LayoutDrawer();
            Rectangle r = ViewRectangleInForm();
            if (r.Width < 1 || r.Height < 1) return;
            if (r == lastView) return;
            lastView = r;
            if (!WinMagApi.MoveWindow(magHandle, r.X, r.Y, r.Width, r.Height, true))
            {
                FailAndStop(new InvalidOperationException(WinMagApi.LastErrorMessage("拡大画面のサイズを変更できませんでした")));
                return;
            }
            TickFollow();
        }

        // Clicking the image (a native child HWND rather than a WinForms Panel)
        // must activate the real top-level window so Win+Left/Right/Up/Down and
        // Win+Z affect this viewer. Never synthesize Windows-key shortcuts.
        internal void ActivateViewerFromPreview()
        {
            if (!closing && !IsDisposed && !ContainsFocus)
                Activate();
        }
        internal bool CanStartPreviewGesture(Point screenPoint)
        {
            if (closing || IsDisposed || (!uiTest && magHandle == IntPtr.Zero) ||
                WindowState == FormWindowState.Minimized || !Visible ||
                !(dragZoomEnabled || dragVoiceEnabled)) return false;
            if (largeControlsWindow != null && largeControlsWindow.Visible &&
                largeControlsWindow.Bounds.Contains(screenPoint)) return false;
            // The low-level preview hook must not swallow clicks on the
            // overlaid drawer, including while it is animating closed.
            if (drawerWindow.Visible && drawerWindow.Bounds.Contains(screenPoint)) return false;
            IntPtr hit = WinMagApi.WindowFromPoint(screenPoint);
            if (hit == IntPtr.Zero || WinMagApi.GetAncestor(hit, 2) != Handle) return false;
            return RectangleToScreen(ViewRectangleInForm()).Contains(screenPoint);
        }

        internal bool IsPreviewHookGestureActive { get { return previewHookClaimed; } }

        // Do not call rendering, disk I/O or SAPI from the low-level hook.
        // Windows can silently remove a slow hook. Queue the accepted events
        // on the UI thread in their original order.
        internal bool ForwardPreviewMouse(int msg, Point screenPoint)
        {
            if (previewInput == null || closing || !IsHandleCreated) return false;
            if (msg == 0x0201)
            {
                if (previewHookClaimed || pollGesture || (previewHookPending == 0 && previewInput.IsDragging) || !CanStartPreviewGesture(screenPoint)) return false;
                previewHookClaimed = true;
            }
            else if (!previewHookClaimed || (msg != 0x0200 && msg != 0x0202)) return false;
            if (msg == 0x0200) return true; // coalesced by PollPreviewInput; release carries final position
            if (msg == 0x0202) { previewHookClaimed = false; hookReleaseObservedAt = 0; }
            int eventTicks = Environment.TickCount;
            previewHookPending++;
            try
            {
                BeginInvoke((MethodInvoker)delegate {
                    try {
                        if (closing || previewInput == null) return;
                        if (msg == 0x0201) previewInput.StartFromHook(screenPoint, eventTicks);
                        else if (msg == 0x0200) previewInput.MoveFromHook(screenPoint);
                        else previewInput.EndFromHook(screenPoint);
                    }
                    finally { previewHookPending--; }
                });
            }
            catch (InvalidOperationException) { previewHookPending--; previewHookClaimed = false; return false; }
            return true;
        }

        private static bool KeyHeld(int key) { return (WinMagApi.GetAsyncKeyState(key) & 0x8000) != 0; }

        // Fallback when the native child or global hook loses input. Never
        // begin a gesture outside this viewer or interfere with other apps.
        private void PollPreviewInput()
        {
            bool down = KeyHeld(1);
            bool newPress = down && !previousLeftDown;
            previousLeftDown = down;
            if (previewInput == null || closing || previewHookPending != 0) return;
            Point at = Cursor.Position;
            if (previewHookClaimed)
            {
                if (down) { hookReleaseObservedAt = 0; previewInput.MoveFromHook(at); return; }
                if (hookReleaseObservedAt == 0) { hookReleaseObservedAt = Environment.TickCount; return; }
                if (unchecked(Environment.TickCount - hookReleaseObservedAt) < 120) return;
                previewHookClaimed = false;
                hookReleaseObservedAt = 0;
                previewInput.EndFromHook(at);
            }
            if (pollGesture)
            {
                if (down) previewInput.MoveFromHook(at);
                else { pollGesture = false; previewInput.EndFromHook(at); }
                return;
            }
            if (previewInput.IsDragging) { previewInput.RecoverNativeInput(at, down); return; }
            if (newPress && !previewInput.IsDragging && !KeyHeld(0x12) &&
                !KeyHeld(0x11) && !KeyHeld(0x5b) && !KeyHeld(0x5c) &&
                CanStartPreviewGesture(at))
                pollGesture = previewInput.StartFromHook(at);
        }

        // Gesture settings are persisted once on mouse release to avoid disk churn.
        internal float DragStartZoom { get { return zoom; } }
        internal int DragStartVoiceRate { get { return voiceRate; } }
        internal bool DragZoomEnabled { get { return dragZoomEnabled; } }
        internal bool DragVoiceEnabled { get { return dragVoiceEnabled; } }

        internal bool ApplyPreviewDragZoom(float next)
        {
            bool updated = SetZoom(next, false);
            if (updated) ShowGestureHud(false);
            return updated;
        }
        internal bool ApplyPreviewDragVoiceRate(int next)
        {
            bool updated = SetVoiceRate(next, false);
            if (updated)
            {
                ShowGestureHud(true);
                StartVoicePreviewSample();
            }
            return updated;
        }

        // The displayed image is not a recursive magnifier of its own toolbar.
        // Offer large real WinForms controls rather than magnifying pixels of
        // controls displayed on the same screen.
        private void OpenLargeControlPanel()
        {
            if (largeControlsWindow != null && !largeControlsWindow.IsDisposed)
            {
                largeControlsWindow.Activate();
                return;
            }
            Form dialog = new Form();
            largeControlsWindow = dialog;
            dialog.Text = "拡大鏡の大きい操作画面";
            dialog.StartPosition = FormStartPosition.CenterParent;
            dialog.Size = new Size(900, 525);
            dialog.MinimumSize = new Size(675, 420);
            dialog.BackColor = Color.FromArgb(17, 23, 35);
            dialog.ForeColor = Color.White;
            dialog.Font = new Font("Yu Gothic UI", 19f, FontStyle.Bold);
            dialog.AutoScaleMode = AutoScaleMode.Font;

            TableLayoutPanel layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill;
            layout.Padding = new Padding(16);
            layout.ColumnCount = 3;
            layout.RowCount = 4;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.4f));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 20f));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 31f));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 31f));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 18f));
            dialog.Controls.Add(layout);

            Label help = new Label();
            help.Text = "倍率と日本語音声の速度を調整できます";
            help.TextAlign = ContentAlignment.MiddleCenter;
            help.Dock = DockStyle.Fill;
            help.AutoSize = false;
            layout.Controls.Add(help, 0, 0);
            layout.SetColumnSpan(help, 3);

            Label zoomValue = new Label();
            zoomValue.TextAlign = ContentAlignment.MiddleCenter;
            zoomValue.Dock = DockStyle.Fill;
            zoomValue.AccessibleName = "現在の拡大倍率";
            layout.Controls.Add(zoomValue, 1, 1);
            Label rateValue = new Label();
            rateValue.TextAlign = ContentAlignment.MiddleCenter;
            rateValue.Dock = DockStyle.Fill;
            rateValue.AccessibleName = "現在の読み上げ速度";
            layout.Controls.Add(rateValue, 1, 2);
            Action updateLabels = delegate {
                zoomValue.Text = zoom.ToString("0.00", CultureInfo.InvariantCulture) + " 倍";
                rateValue.Text = "速度 " + (voiceRate >= 0 ? "+" : "") +
                    voiceRate.ToString(CultureInfo.InvariantCulture);
            };
            Action<string, string, int, int, Action> addButton =
                delegate(string caption, string accessibility, int column, int row, Action action) {
                    Button button = new Button();
                    button.Text = caption;
                    button.AccessibleName = accessibility;
                    button.Dock = DockStyle.Fill;
                    button.Margin = new Padding(7);
                    button.FlatStyle = FlatStyle.Flat;
                    button.Font = new Font("Meiryo", 21f, FontStyle.Bold);
                    StyleAccessibleButton(button);
                    button.Click += delegate { action(); updateLabels(); };
                    layout.Controls.Add(button, column, row);
                };
            addButton("倍率 −", "拡大倍率を下げる", 0, 1,
                delegate { SetZoom(Math.Max(1f, zoom - 0.5f)); });
            addButton("倍率 ＋", "拡大倍率を上げる", 2, 1,
                delegate { SetZoom(Math.Min(16f, zoom + 0.5f)); });
            addButton("遅く", "音声を遅くする", 0, 2,
                delegate { SetVoiceRate(voiceRate - 1); });
            addButton("速く", "音声を速くする", 2, 2,
                delegate { SetVoiceRate(voiceRate + 1); });
            addButton("閉じる", "大きい操作画面を閉じる", 1, 3, delegate { dialog.Close(); });
            updateLabels();
            Timer refresh = new Timer();
            refresh.Interval = 350;
            refresh.Tick += delegate {
                if (!dialog.IsDisposed) updateLabels();
            };
            dialog.FormClosed += delegate {
                refresh.Stop();
                refresh.Dispose();
                if (largeControlsWindow == dialog) largeControlsWindow = null;
                dialog.Dispose();
            };
            refresh.Start();
            dialog.Show(this);
        }

        private void ShowGestureHud(bool voice)
        {
            if (closing || IsDisposed) return;
            hudHideTimer.Stop();
            Rectangle screen = viewSpace.RectangleToScreen(viewSpace.ClientRectangle);
            if (voice)
                gestureHud.Display("読み上げ速度", "速度 " + (voiceRate >= 0 ? "+" : "") +
                    voiceRate.ToString(CultureInfo.InvariantCulture) + "　（調整中：テスト再生）",
                    (voiceRate + 10.0) / 20.0, screen);
            else
                gestureHud.Display("拡大倍率", zoom.ToString("0.00", CultureInfo.InvariantCulture) + "倍",
                    (zoom - 1.0) / 15.0, screen);
        }

        internal void BeginGestureVoicePreview()
        {
            if (closing || IsDisposed) return;
            if (globalOcr != null) globalOcr.SuspendHover();
            hoverSpeaking = false;
            voicePreviewActive = true;
            ShowGestureHud(true);
            StartVoicePreviewSample();
            voicePreviewTimer.Start();
        }

        private void StartVoicePreviewSample()
        {
            if (!voicePreviewActive || speechSynth == null) return;
            try
            {
                speechSynth.SpeakAsyncCancelAll();
                speechSynth.Rate = voiceRate;
                speechSynth.SpeakAsync(VoicePreviewPhrase);
            }
            catch (InvalidOperationException) { /* Retry on next timer tick. */ }
        }

        private void ContinueVoicePreview()
        {
            if (!voicePreviewActive || speechSynth == null || closing)
            {
                voicePreviewTimer.Stop();
                return;
            }
            try
            {
                if (speechSynth.State == SynthesizerState.Ready)
                    StartVoicePreviewSample();
            }
            catch (InvalidOperationException) { voicePreviewTimer.Stop(); }
        }

        internal void EndGesturePreview(bool wasVoice)
        {
            if (wasVoice || voicePreviewActive)
            {
                voicePreviewActive = false;
                voicePreviewTimer.Stop();
                if (speechSynth != null)
                {
                    try { speechSynth.SpeakAsyncCancelAll(); }
                    catch (InvalidOperationException) { }
                }
            }
            if (!closing && !IsDisposed)
            {
                hudHideTimer.Stop();
                hudHideTimer.Start();
            }
        }
        internal void CommitPreviewDragGesture() {
            SaveSettings();
            if (!uiTest) SharedVoiceRate.Publish(voiceRate);
        }

        internal void ReportOcrStatus(string message)
        {
            if (closing || IsDisposed) return;
            voiceStatusLabel.Text = message.Length > 120 ? message.Substring(0, 120) : message;
        }

        internal bool CanHoverRead(Point at)
        {
            if (MangaMode || closing || IsDisposed || voicePreviewActive || IsPreviewHookGestureActive) return false;
            if (speechSynth == null || (!hoverSpeaking && speechSynth.State != SynthesizerState.Ready)) return false;
            IntPtr hit = WinMagApi.WindowFromPoint(at);
            if (hit == IntPtr.Zero) return false;
            IntPtr root = WinMagApi.GetAncestor(hit, 2);
            if (root == Handle || (drawerWindow.IsHandleCreated && root == drawerWindow.Handle)) return false;
            if (largeControlsWindow != null && largeControlsWindow.IsHandleCreated &&
                root == largeControlsWindow.Handle) return false;
            return true;
        }

        internal void StopHoverSpeech()
        {
            if (!hoverSpeaking) return;
            hoverSpeaking = false;
            if (speechSynth != null) try { speechSynth.SpeakAsyncCancelAll(); } catch { }
        }

        internal void SpeakHoverText(string text)
        {
            if (String.IsNullOrWhiteSpace(text) || !hoverEnabled || voicePreviewActive) return;
            SpeakRecognizedText(text);
            hoverSpeaking = true;
            ReportOcrStatus("カーソル位置の文字を読み上げています。");
        }

        internal void SpeakRecognizedText(string recognized)
        {
            hoverSpeaking = false;
            if (closing || IsDisposed) return;
            string text = (recognized ?? "").Trim();
            if (text.Length == 0)
            {
                ReportOcrStatus("文字を認識できませんでした。範囲を広げてお試しください。");
                return;
            }
            if (text.Length > 2000) text = text.Substring(0, 2000);
            speechText.Text = text.Length > 400 ? text.Substring(0, 400) : text;
            if (speechSynth == null)
            {
                ReportOcrStatus("文字は認識しましたが、日本語SAPI音声が見つかりません。認識結果は入力欄に表示しました。");
                return;
            }
            try
            {
                speechSynth.SpeakAsyncCancelAll();
                speechSynth.Rate = voiceRate;
                speechSynth.SpeakAsync(text);
                ReportOcrStatus("選択範囲の文字を読み上げています。停止ボタンで中断できます。");
            }
            catch (Exception ex)
            {
                ReportOcrStatus("読み上げに失敗しました: " + ex.Message);
            }
        }

        private void UpdateVoiceRateLabel()
        {
            voiceRateLabel.Text = "速度 " + (voiceRate > 0 ? "+" : "") +
                voiceRate.ToString(CultureInfo.InvariantCulture);
        }

        private bool SetVoiceRate(int requested, bool persist = true)
        {
            int next = Math.Max(-10, Math.Min(10, requested));
            if (voiceRate == next) return false;
            voiceRate = next;
            UpdateVoiceRateLabel();
            // A voice engine may not change the pace of an already spoken
            // sentence. Rate is always explicitly applied before the next reading.
            if (speechSynth != null)
            {
                try { speechSynth.Rate = voiceRate; }
                catch (Exception e) { voiceStatusLabel.Text = "速度の適用に失敗: " + e.Message; }
            }
            if (persist)
            {
                SaveSettings();
                if (!uiTest) SharedVoiceRate.Publish(voiceRate);
            }
            return true;
        }

        private void InitializeJapaneseSpeech()
        {
            SpeechSynthesizer candidate = null;
            try
            {
                candidate = new SpeechSynthesizer();
                InstalledVoice japanese = null;
                foreach (InstalledVoice v in candidate.GetInstalledVoices())
                {
                    if (v.Enabled && v.VoiceInfo != null && v.VoiceInfo.Culture != null &&
                        String.Equals(v.VoiceInfo.Culture.Name, "ja-JP", StringComparison.OrdinalIgnoreCase))
                    {
                        japanese = v;
                        break;
                    }
                }
                if (japanese == null)
                {
                    voiceStatusLabel.Text = "日本語SAPI音声がありません（拡大機能は使用可）";
                    return;
                }
                candidate.SelectVoice(japanese.VoiceInfo.Name);
                candidate.SetOutputToDefaultAudioDevice();
                candidate.Rate = voiceRate;
                speechSynth = candidate;
                candidate = null; // The form now owns this synthesizer.
                speakButton.Enabled = true;
                stopSpeakButton.Enabled = true;
                voiceStatusLabel.Text = "日本語音声: " + japanese.VoiceInfo.Name + "（速度変更は次回読上げで確実に反映）";
            }
            catch (Exception e)
            {
                voiceStatusLabel.Text = "日本語音声を初期化できません: " + e.Message;
            }
            finally
            {
                if (candidate != null)
                {
                    try { candidate.Dispose(); } catch { }
                }
            }
        }

        private void SpeakInputText()
        {
            StopMangaSequence();
            if (speechSynth == null) return;
            string sample = speechText.Text.Trim();
            if (sample.Length == 0) return;
            if (globalOcr != null) globalOcr.SuspendHover();
            hoverSpeaking = false;
            try
            {
                speechSynth.SpeakAsyncCancelAll();
                speechSynth.Rate = voiceRate;
                speechSynth.SpeakAsync(sample);
            }
            catch (Exception e)
            {
                MessageBox.Show(this, "読み上げを開始できませんでした: " + e.Message,
                    "日本語読み上げ", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void StopSpeaking()
        {
            if (globalOcr != null) globalOcr.CancelManga();
            StopMangaSequence();
            if (globalOcr != null) globalOcr.SuspendHover();
            hoverSpeaking = false;
            if (speechSynth == null) return;
            try { speechSynth.SpeakAsyncCancelAll(); }
            catch (Exception e) { voiceStatusLabel.Text = "音声停止エラー: " + e.Message; }
        }

        private bool SetZoom(float next, bool persist = true)
        {
            float requested = (float)Math.Round(Math.Max(1f, Math.Min(16f, next)), 2);
            if (Math.Abs(zoom - requested) < 0.0001f) return false;
            float previous = zoom;
            zoom = requested;
            zoomLabel.Text = zoom.ToString("0.00", CultureInfo.InvariantCulture) + "倍";
            if (magHandle != IntPtr.Zero)
            {
                try { ApplyZoom(zoom); }
                catch (Exception e)
                {
                    zoom = previous;
                    zoomLabel.Text = zoom.ToString("0.00", CultureInfo.InvariantCulture) + "倍";
                    FailAndStop(e);
                    return false;
                }
            }
            if (persist) SaveSettings();
            TickFollow();
            return true;
        }

        private void ApplyZoom(float scale)
        {
            if (Math.Abs(appliedZoom - scale) < 0.0001f) return;
            WinMagApi.MagTransform transform = WinMagApi.MagTransform.Scale(scale);
            if (!WinMagApi.MagSetWindowTransform(magHandle, ref transform))
                throw new InvalidOperationException(WinMagApi.LastErrorMessage("倍率を変更できませんでした"));
            appliedZoom = scale;
        }

        private static bool IsTaskbarPoint(Point point)
        {
            IntPtr hit = WinMagApi.WindowFromPoint(point);
            if (hit == IntPtr.Zero) return false;
            IntPtr root = WinMagApi.GetAncestor(hit, 2); // GA_ROOT
            if (root == IntPtr.Zero) root = hit;
            StringBuilder name = new StringBuilder(128);
            if (WinMagApi.GetClassName(root, name, name.Capacity) == 0) return false;
            string windowClass = name.ToString();
            return windowClass == "Shell_TrayWnd" || windowClass == "Shell_SecondaryTrayWnd";
        }

        private void TickFollow()
        {
            if (closing || rebuildingRenderer || magHandle == IntPtr.Zero || WindowState == FormWindowState.Minimized) return;
            try
            {
                Point mouse = Cursor.Position;
                Screen sourceScreen = Screen.FromPoint(mouse);
                Screen viewingScreen = Screen.FromHandle(Handle);
                bool inViewerScreen = sourceScreen.DeviceName == viewingScreen.DeviceName;
                bool dragging = previewInput != null && previewInput.IsDragging;
                bool taskbar = inViewerScreen && hostExcluded && !Bounds.Contains(mouse) && IsTaskbarPoint(mouse);
                // A window moved onto its previously tracked monitor cannot
                // retain a normal source there (prevents a feedback loop).
                if (trackedPoint.HasValue && trackedDevice == viewingScreen.DeviceName && !trackingViewerTaskbar)
                    trackedPoint = null;
                if (MagnifierFrameMath.CanFollow(frozen, dragging, inViewerScreen, taskbar, hostExcluded))
                {
                    trackedPoint = mouse;
                    trackedBounds = sourceScreen.Bounds;
                    trackedDevice = sourceScreen.DeviceName;
                    trackingViewerTaskbar = inViewerScreen && taskbar;
                }
                if (!trackedPoint.HasValue)
                {
                    // If launched while the pointer is on the viewer display,
                    // use the first other monitor as a safe default source.
                    foreach (Screen s in Screen.AllScreens)
                    {
                        if (s.DeviceName == viewingScreen.DeviceName) continue;
                        trackedBounds = s.Bounds;
                        trackedPoint = new Point(s.Bounds.Left + s.Bounds.Width / 2,
                                                 s.Bounds.Top + s.Bounds.Height / 2);
                        trackedDevice = s.DeviceName;
                        trackingViewerTaskbar = false;
                        break;
                    }
                }
                if (!trackedPoint.HasValue)
                {
                    UpdateState("別の作業画面がありません。Windowsの『拡張』ディスプレイ設定と接続数を確認してください。");
                    return;
                }

                Rectangle view = ViewRectangleInForm();
                if (view.Width < 1 || view.Height < 1) return;
                Rectangle bounds = trackedBounds;
                // Prevent capture from crossing into the viewer monitor when
                // the output is physically larger than the source monitor.
                // A minimum effective zoom is needed in that case.
                float minimumToFit = Math.Max((float)view.Width / Math.Max(1, bounds.Width),
                                              (float)view.Height / Math.Max(1, bounds.Height));
                float effectiveZoom = Math.Max(zoom, minimumToFit);
                ApplyZoom(effectiveZoom);
                WinMagApi.MagRect rect = MagnifierFrameMath.SourceRect(trackedPoint.Value, bounds, view.Size, effectiveZoom);
                // Never skip a frame merely because its rectangle is the same.
                // At the bottom/right edges many pointer positions clamp to the
                // same rectangle. A paused pointer still needs fresh pixels.
                if (!MagnifierFrameMath.Refresh(magHandle, rect, SetSourceFrame, InvalidateFrame))
                {
                    // The compositor can briefly reject a frame (e.g. shell
                    // transitions). Do not permanently stop or show a modal
                    // dialog. Retry on the next timer tick.
                    if (consecutiveRefreshFailures < 25) consecutiveRefreshFailures++;
                    if (!logFailureEpisode)
                    {
                        logFailureEpisode = true;
                        WriteRenderDiagnostic("frame-api-failure");
                    }
                    if (consecutiveRefreshFailures == 25)
                    {
                        UpdateState("拡大映像の更新を再試行しています。");
                        if (resumeRecovery.TryAutomatic(Environment.TickCount, consecutiveRefreshFailures))
                        {
                            BeginInvoke((MethodInvoker)delegate { RebuildRenderer("resume-api-failure"); });
                        }
                    }
                    return;
                }
                mangaSourceFrame=rect; mangaSourceValid=true;
                consecutiveRefreshFailures = 0;
                if (logNextFrame || logFailureEpisode)
                {
                    WriteRenderDiagnostic("frame-api-success");
                    logNextFrame = false;
                    logFailureEpisode = false;
                }
                string status = frozen ? "追従停止中・映像更新中" : (taskbar ? "タスクバー追従中" :
                    (inViewerScreen ? "表示位置保持・映像更新中" : "マウス追従中"));
                UpdateState(trackedDevice.Replace("\\\\.\\", "") +
                    " を" + effectiveZoom.ToString("0.##", CultureInfo.InvariantCulture) +
                    "倍で表示・" + status +
                    (effectiveZoom > zoom + 0.01f ? "（画面サイズに合わせ倍率自動補正）" : "") +
                    "。1回ドラッグ＝拡大±10％ポイント／24px。2回目を押し続けてドラッグ＝音声速度±1段階／24px。元画面へのクリック送信なし。");
            }
            catch (Exception e) { FailAndStop(e); }
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs args)
        {
            if (closing || !IsHandleCreated || IsDisposed) return;
            PowerModes mode = args.Mode;
            if (mode != PowerModes.Suspend && mode != PowerModes.Resume) return;
            try
            {
                BeginInvoke((MethodInvoker)delegate {
                    if (closing || IsDisposed) return;
                    if (mode == PowerModes.Suspend)
                    {
                        resumeRecovery.Disarm();
                        WriteRenderDiagnostic("suspend");
                    }
                    else
                    {
                        WriteRenderDiagnostic("resume");
                        resumeRecovery.Resume(Environment.TickCount);
                        consecutiveRefreshFailures = 0;
                        logNextFrame = true;
                        // Do not destroy a working native control on resume.
                        // Resume observing and rebuild only for an API failure.
                        if (magHandle != IntPtr.Zero) followTimer.Start();
                    }
                });
            }
            catch (InvalidOperationException) { }
        }

        private void WriteRenderDiagnostic(string name)
        {
            if (uiTest) return;
            // No pixel data, URLs, titles, recognized text or pointer positions.
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "日本語拡大鏡");
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, "描画復帰ログ.txt");
                if (File.Exists(file) && new FileInfo(file).Length >= 65536)
                    File.WriteAllText(file, "", Encoding.UTF8);
                File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) +
                    " " + name + " monitors=" + Screen.AllScreens.Length.ToString(CultureInfo.InvariantCulture) +
                    " handle=" + (magHandle != IntPtr.Zero ? "yes" : "no") +
                    " failures=" + consecutiveRefreshFailures.ToString(CultureInfo.InvariantCulture) +
                    Environment.NewLine, Encoding.UTF8);
            }
            catch (Exception) { }
        }

        private void RebuildRenderer(string reason)
        {
            if (closing || IsDisposed || rebuildingRenderer || !IsHandleCreated ||
                WindowState == FormWindowState.Minimized) return;
            Rectangle r = ViewRectangleInForm();
            if (r.Width < 1 || r.Height < 1) return;
            rebuildingRenderer = true;
            resumeRecovery.Disarm();
            followTimer.Stop();
            IntPtr candidate = IntPtr.Zero;
            PreviewDragInput candidateInput = null;
            WriteRenderDiagnostic("rebuild-start-" + reason);
            try
            {
                // Prepare a hidden replacement so a failed attempt leaves the
                // prior control in place. Do not alter DWM, drivers, playback,
                // global screen settings, or protected-content policy.
                candidate = WinMagApi.CreateWindowEx(0, "Magnifier", "MagnifierContent",
                    WinMagApi.WS_CHILD | WinMagApi.MS_SHOWMAGNIFIEDCURSOR,
                    r.Left, r.Top, r.Width, r.Height, Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                if (candidate == IntPtr.Zero)
                    throw new InvalidOperationException("拡大描画領域の再作成に失敗しました。");
                bool excluded = WinMagApi.MagSetWindowFilterList(candidate,
                    WinMagApi.MW_FILTERMODE_EXCLUDE, 1, new IntPtr[] { Handle });
                float scale = appliedZoom > 0f ? appliedZoom : zoom;
                WinMagApi.MagTransform transform = WinMagApi.MagTransform.Scale(scale);
                if (!WinMagApi.MagSetWindowTransform(candidate, ref transform))
                    throw new InvalidOperationException("拡大倍率の再設定に失敗しました。");
                if (trackedPoint.HasValue && !trackedBounds.IsEmpty)
                {
                    WinMagApi.MagRect source = MagnifierFrameMath.SourceRect(trackedPoint.Value, trackedBounds, r.Size, scale);
                    if (!WinMagApi.MagSetWindowSource(candidate, source))
                        throw new InvalidOperationException("拡大元の再設定に失敗しました。");
                }
                candidateInput = new PreviewDragInput(this, candidate);
                IntPtr old = magHandle;
                if (previewInput != null) previewInput.Detach();
                previewInput = candidateInput;
                candidateInput = null;
                magHandle = candidate;
                candidate = IntPtr.Zero;
                hostExcluded = excluded;
                appliedZoom = scale;
                lastView = r;
                consecutiveRefreshFailures = 0;
                WinMagApi.ShowWindow(magHandle, 4); // SW_SHOWNOACTIVATE
                if (old != IntPtr.Zero) WinMagApi.DestroyWindow(old);
                RaiseDrawer();
                WriteRenderDiagnostic("rebuild-api-success");
                ReportOcrStatus("拡大描画領域を再初期化しました。");
                logNextFrame = true;
            }
            catch (Exception)
            {
                WriteRenderDiagnostic("rebuild-api-failure");
                ReportOcrStatus("描画の再初期化に失敗しました。従来の描画領域で再試行します。");
            }
            finally
            {
                if (candidateInput != null) candidateInput.Detach();
                if (candidate != IntPtr.Zero) WinMagApi.DestroyWindow(candidate);
                rebuildingRenderer = false;
                if (!closing && magHandle != IntPtr.Zero) followTimer.Start();
            }
        }

        private void UpdateState(string message)
        {
            if (lastState == message) return;
            lastState = message;
            stateLabel.Text = message;
        }

        private void FailAndStop(Exception error)
        {
            if (closing || IsDisposed) return;
            followTimer.Stop();
            UpdateState("拡大鏡の処理を停止しました：" + error.Message);
            MessageBox.Show(this,
                error.Message + "\r\n\r\n通常の画面操作は変更されていません。アプリを閉じ、必要なら再起動してください。",
                "専用拡大鏡：動作を停止", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void OnDisplaySettingsChanged(object sender, EventArgs args)
        {
            if (closing || !IsHandleCreated || IsDisposed) return;
            try
            {
                BeginInvoke((MethodInvoker)delegate {
                    if (closing || IsDisposed) return;
                    trackedPoint = null;
                    trackingViewerTaskbar = false;
                    trackedBounds = Rectangle.Empty;
                    trackedDevice = "";
                    try { ReloadDisplays(); ResizeMagnifier(); }
                    catch (Exception e) { FailAndStop(e); }
                });
            }
            catch (InvalidOperationException) { }
        }

        private void LoadSettings()
        {
            try
            {
                if (!File.Exists(settingsPath)) return;
                foreach (string line in File.ReadAllLines(settingsPath, Encoding.UTF8))
                {
                    if (line.StartsWith("device=")) savedDevice = line.Substring(7).Trim();
                    if (line.StartsWith("hoverOcr="))
                        hoverEnabled = line.Substring(9).Trim() != "false";
                    if (line.StartsWith("globalOcr="))
                        globalOcrEnabled = line.Substring(10).Trim() != "false";
                    if (line.StartsWith("altLeft="))
                        altLeftEnabled = line.Substring(8).Trim() == "true";
                    if (line.StartsWith("dragZoom="))
                        dragZoomEnabled = line.Substring(9).Trim() != "false";
                    if (line.StartsWith("dragVoice="))
                        dragVoiceEnabled = line.Substring(10).Trim() != "false";
                    if (line.StartsWith("voiceRate="))
                    {
                        int r;
                        if (int.TryParse(line.Substring(10), NumberStyles.Integer, CultureInfo.InvariantCulture, out r))
                            voiceRate = Math.Max(-10, Math.Min(10, r));
                    }
                    if (line.StartsWith("zoom="))
                    {
                        float v;
                        if (float.TryParse(line.Substring(5), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v >= 1f && v <= 16f)
                            zoom = v;
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private void SaveSettings()
        {
            if (uiTest) return;
            try
            {
                string folder = Path.GetDirectoryName(settingsPath);
                if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);
                File.WriteAllLines(settingsPath, new string[] {
                    "device=" + savedDevice,
                    "zoom=" + zoom.ToString("0.00", CultureInfo.InvariantCulture),
                    "dragZoom=" + (dragZoomEnabled ? "true" : "false"),
                    "dragVoice=" + (dragVoiceEnabled ? "true" : "false"),
                    "globalOcr=" + (globalOcrEnabled ? "true" : "false"),
                    "hoverOcr=" + (hoverEnabled ? "true" : "false"),
                    "altLeft=" + (altLeftEnabled ? "true" : "false"),
                    "voiceRate=" + voiceRate.ToString(CultureInfo.InvariantCulture)
                }, Encoding.UTF8);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private void ShutdownViewer()
        {
            if (closing) return;
            // The window may have moved with Win+Shift+Left/Right. Remember
            // its actual monitor without interfering with normal Snap moves.
            try
            {
                if (IsHandleCreated)
                    savedDevice = Screen.FromHandle(Handle).DeviceName;
                SaveSettings();
            }
            catch (Exception) { } // Shutdown must remain failure-safe.
            closing = true;
            StopMangaSequence();
            if (globalOcr != null)
            {
                globalOcr.Dispose();
                globalOcr = null;
            }
            if (previewInput != null) { previewInput.Detach(); previewInput = null; }
            if (!uiTest) SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            if (powerEventsRegistered) SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            WriteRenderDiagnostic("viewer-close");
            followTimer.Stop();
            followTimer.Dispose();
            drawerTimer.Stop();
            drawerTimer.Dispose();
            if (!drawerWindow.IsDisposed) { drawerWindow.Close(); drawerWindow.Dispose(); }
            voiceSyncTimer.Stop();
            voiceSyncTimer.Dispose();
            voicePreviewActive = false;
            voicePreviewTimer.Stop();
            voicePreviewTimer.Dispose();
            hudHideTimer.Stop();
            hudHideTimer.Dispose();
            gestureHud.Close();
            gestureHud.Dispose();
            if (largeControlsWindow != null && !largeControlsWindow.IsDisposed)
                largeControlsWindow.Close();
            if (speechSynth != null)
            {
                try { speechSynth.SpeakAsyncCancelAll(); } catch { }
                try { speechSynth.Dispose(); } catch { }
                speechSynth = null;
            }
            if (magHandle != IntPtr.Zero)
            {
                WinMagApi.DestroyWindow(magHandle);
                magHandle = IntPtr.Zero;
            }
        }
    }
}
