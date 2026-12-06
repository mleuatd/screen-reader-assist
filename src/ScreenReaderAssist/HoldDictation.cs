using System;
using System.Drawing;
using System.Linq;
using System.Windows.Automation;
using System.Runtime.InteropServices;
using System.Speech.Recognition;
using System.Text;
using System.Windows.Forms;

namespace ScreenReaderAssist
{
    // Owned by the application's STA message loop.
    internal sealed class HoldDictation : IDisposable
    {
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
        delegate IntPtr MouseProc(int code, IntPtr message, IntPtr data);
        [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, MouseProc proc, IntPtr module, uint thread);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
        readonly MouseProc mouseProc;
        readonly IntPtr hook;
        readonly System.Threading.Mutex instance;
        readonly bool ownsInstance;
        readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer { Interval = 35 };
        readonly System.Diagnostics.Stopwatch hold = new System.Diagnostics.Stopwatch();
        Point origin;
        bool down, blocked, finishing;
        AutomationElement target;
        IntPtr window;
        Form panel;
        Button done;
        SpeechRecognitionEngine engine;
        readonly StringBuilder words = new StringBuilder();

        public HoldDictation()
        {
            instance = new System.Threading.Mutex(true, @"Local\ScreenReaderAssist-Dictation", out ownsInstance);
            if (!ownsInstance) return;
            mouseProc = OnMouse;
            hook = SetWindowsHookEx(14, mouseProc, GetModuleHandle(null), 0);
            if (hook == IntPtr.Zero) return;
            poll.Tick += Tick;
            poll.Start();
        }


        IntPtr OnMouse(int code, IntPtr message, IntPtr data)
        {
            if (code >= 0) {
                int msg = message.ToInt32();
                if (msg == 0x201) {
                    origin = new Point(Marshal.ReadInt32(data), Marshal.ReadInt32(data,4));
                    down = true;
                    blocked = panel != null;
                    hold.Restart();
                } else if (msg == 0x202) {
                    down = false;
                    hold.Reset();
                } else if (msg == 0x200 && down && !blocked) {
                    blocked = Marshal.ReadInt32(data) != origin.X || Marshal.ReadInt32(data,4) != origin.Y;
                }
            }
            return CallNextHookEx(hook, code, message, data);
        }

        void Tick(object sender, EventArgs args)
        {
            if (!down || panel != null || GetAsyncKeyState(1) >= 0) return;
            Point pos = Cursor.Position;
            if (blocked || hold.ElapsedMilliseconds < 2000) return;
            blocked = true;
            try {
                window = GetForegroundWindow();
                var focus = AutomationElement.FocusedElement;
                var hit = AutomationElement.FromPoint(new System.Windows.Point(pos.X, pos.Y));
                if (!Editable(focus) || !Automation.Compare(focus, hit)) return;
                target = focus;
                Start();
            } catch (Exception e) {
                if (target != null) {
                    Cleanup();
                    MessageBox.Show(e.Message, "音声入力を開始できません");
                }
            }
        }

        static bool Editable(AutomationElement e)
        {
            if (e == null || e.Current.IsPassword || !e.Current.IsEnabled) return false;
            var kind = e.Current.ControlType;
            if (kind != ControlType.Edit && kind != ControlType.Document) return false;
            object pattern;
            if (e.TryGetCurrentPattern(ValuePattern.Pattern, out pattern))
                return !((ValuePattern)pattern).Current.IsReadOnly;
            if (e.TryGetCurrentPattern(TextPattern.Pattern, out pattern))
                return object.Equals(((TextPattern)pattern).DocumentRange.GetAttributeValue(TextPattern.IsReadOnlyAttribute), false);
            return false;
        }

        void Start()
        {
            var ja = SpeechRecognitionEngine.InstalledRecognizers().FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName == "ja");
            if (ja == null) throw new InvalidOperationException("Windowsの日本語音声認識エンジンが必要です。設定の「言語と地域」で日本語の音声認識を追加してください。");
            engine = new SpeechRecognitionEngine(ja);
            engine.LoadGrammar(new DictationGrammar());
            engine.SetInputToDefaultAudioDevice();
            words.Clear();
            finishing = false;
            panel = new Form { Text = "日本語音声入力", TopMost = true, StartPosition = FormStartPosition.Manual,
                ClientSize = new Size(420, 150), FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false };
            var area = Screen.FromPoint(origin).WorkingArea;
            panel.Location = new Point(area.Left + (area.Width-panel.Width)/2, area.Top + (area.Height-panel.Height)/2);
            done = new Button { Text = "音声入力完了", Dock = DockStyle.Fill, Font = new Font(SystemFonts.MessageBoxFont.FontFamily, 25) };
            panel.Controls.Add(done);
            panel.AcceptButton = done;
            done.Click += delegate {
                if (finishing) return;
                finishing = true;
                done.Enabled = false;
                done.Text = "認識中…";
                try { engine.RecognizeAsyncStop(); } catch (Exception ex) { Cleanup(); MessageBox.Show(ex.Message, "音声入力"); }
            };
            panel.FormClosed += delegate { Cleanup(); };
            engine.SpeechRecognized += (s,e) => { if (s == engine) words.Append(e.Result.Text); };
            engine.RecognizeCompleted += (s,e) => {
                if (s != engine) return;
                try {
                    if (e.Error != null) throw e.Error;
                    if (!finishing || words.Length == 0) { if (!e.Cancelled) MessageBox.Show("認識できた言葉がありません。","音声入力"); return; }
                    string result = words.ToString();
                    panel.Hide();
                    try {
                        SetForegroundWindow(window);
                        target.SetFocus();
                        if (GetForegroundWindow() != window || !Automation.Compare(target, AutomationElement.FocusedElement) || !Editable(target))
                            throw new InvalidOperationException();
                        // Unicode keyboard events preserve the existing selection/caret and clipboard.
                        Insert(result);
                    } catch { using (var recovery = new Form { Text = "入力先を確認できません。認識結果", TopMost = true })
                        { recovery.Controls.Add(new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, Text = result }); recovery.ShowDialog(); } }
                } catch (Exception ex) { MessageBox.Show(ex.Message, "音声入力"); }
                finally { Cleanup(); }
            };
            panel.Show();
            engine.RecognizeAsync(RecognizeMode.Multiple);
            System.Media.SystemSounds.Asterisk.Play();
        }

        [StructLayout(LayoutKind.Sequential)] struct Input { public uint type; public Payload data; }
        [StructLayout(LayoutKind.Explicit)] struct Payload {
            [FieldOffset(0)] public Keyboard key;
            [FieldOffset(0)] public Mouse mouse;
        }
        [StructLayout(LayoutKind.Sequential)] struct Keyboard { public ushort vk, scan; public uint flags, time; public UIntPtr extra; }
        [StructLayout(LayoutKind.Sequential)] struct Mouse { public int x,y; public uint data,flags,time; public UIntPtr extra; }
        [DllImport("user32.dll")] static extern uint SendInput(uint count, Input[] input, int size);
        static void Insert(string text)
        {
            var batch = new Input[text.Length * 2];
            for (int i=0; i<batch.Length; i++)
                batch[i] = new Input { type=1, data=new Payload { key=new Keyboard { scan=text[i/2], flags=(uint)(4 + 2*(i%2)) } } };
            if (SendInput((uint)batch.Length,batch,Marshal.SizeOf(typeof(Input))) != batch.Length) throw new InvalidOperationException();
        }

        void Cleanup()
        {
            var old = engine; engine = null;
            var form = panel; panel = null;
            target = null;
            if (old != null) { try { old.RecognizeAsyncCancel(); } catch (InvalidOperationException) {} old.Dispose(); }
            if (form != null && !form.IsDisposed) form.Dispose();
            words.Clear();
        }
        public void Dispose() { poll.Dispose(); if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook); Cleanup(); if (ownsInstance) instance.ReleaseMutex(); instance.Dispose(); }
    }
}
