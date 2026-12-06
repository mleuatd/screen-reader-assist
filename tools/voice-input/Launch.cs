using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
namespace ScreenReaderAssist {
    internal static class VoiceLauncher {
        [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [STAThread] static void Main() {
            SetProcessDpiAwarenessContext(new IntPtr(-4));
            Application.EnableVisualStyles();
            bool first;
            using (var lockFile = new Mutex(true, @"Local\ScreenReaderAssist-VoiceStandalone", out first)) {
                if (!first) return;
                using (var dictation = new HoldDictation())
                using (var tray = new NotifyIcon { Icon = System.Drawing.SystemIcons.Application, Text = "日本語音声入力", Visible = true })
                using (var menu = new ContextMenuStrip()) {
                    menu.Items.Add("音声入力を終了", null, delegate { Application.Exit(); });
                    tray.ContextMenuStrip = menu;
                    Application.Run();
                }
            }
        }
    }
}
