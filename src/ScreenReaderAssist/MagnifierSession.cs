using System.Diagnostics;
using System.Globalization;
namespace ScreenReaderAssist;

// The GUI subsystem executable launches PowerShell without a console.
internal static class MagnifierSession
{
    internal static Process? OpenOwner(string[] args)
    {
        if(args.Length!=3 || !int.TryParse(args[1],out int pid) ||
            !long.TryParse(args[2],NumberStyles.None,CultureInfo.InvariantCulture,out long ticks))
            return null;
        Process? owner=null;
        try
        {
            owner=Process.GetProcessById(pid);
            // Bind to the actual process, not a future reuse of its PID.
            if(owner.StartTime.ToUniversalTime().Ticks==ticks && !owner.HasExited)
                return owner;
        }
        catch(ArgumentException) { }
        catch(InvalidOperationException) { }
        catch(System.ComponentModel.Win32Exception) { }
        owner?.Dispose();
        return null;
    }

    internal static bool OwnerExited(Process owner)
    {
        try { return owner.HasExited; }
        catch(InvalidOperationException) { return true; }
    }

    internal static void Run()
    {
        using var singleton=new Mutex(true,@"Local\ScreenReaderAssist-MagnifierSession",out bool first);
        if(!first) return;
        Process? viewer=null;
        Process? reader=null;
        try
        {
            string root=AppContext.BaseDirectory;
            string script=Path.Combine(root,"magnifier","DedicatedMagnifier.ps1");
            if(!File.Exists(script)) throw new FileNotFoundException("拡大鏡の起動ファイルがありません。",script);
            string powershell=Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe");
            var start=new ProcessStartInfo(powershell)
            {
                UseShellExecute=false,CreateNoWindow=true,
                WorkingDirectory=Path.GetDirectoryName(script)!
            };
            foreach(string arg in new[]{"-NoLogo","-NoProfile","-STA","-ExecutionPolicy","Bypass","-File",script})
                start.ArgumentList.Add(arg);
            viewer=Process.Start(start) ?? throw new InvalidOperationException("拡大鏡を起動できませんでした。");
            var read=new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=root
            };
            read.ArgumentList.Add("--magnifier-owner");
            read.ArgumentList.Add(viewer.Id.ToString(CultureInfo.InvariantCulture));
            read.ArgumentList.Add(viewer.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture));
            if(!viewer.HasExited)
                reader=Process.Start(read);
            viewer.WaitForExit();
        }
        catch(Exception ex)
        {
            if(viewer is not null && !OwnerExited(viewer))
            {
                try { viewer.Kill(); viewer.WaitForExit(5000); } catch { }
            }
            MessageBox.Show("拡大鏡の起動に失敗しました。\n"+ex.Message,"日本語拡大鏡",
                MessageBoxButtons.OK,MessageBoxIcon.Error);
        }
        finally
        {
            // The companion observes the viewer's exit and disposes its UI, hooks
            // and speech first. Only our own child is eligible for a bounded fallback.
            if(reader is not null)
            {
                try
                {
                    if(!reader.WaitForExit(8000))
                    {
                        reader.Kill();
                        reader.WaitForExit(3000);
                    }
                }
                catch(InvalidOperationException) { }
                catch(System.ComponentModel.Win32Exception) { }
                finally { reader.Dispose(); }
            }
            viewer?.Dispose();
        }
    }
}
