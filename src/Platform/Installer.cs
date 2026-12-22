using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace LagLens;

/// <summary>Start at logon, elevated, through a Task Scheduler task (no UAC prompt at each logon).</summary>
internal static class Autostart
{
    public const string TaskName = "LagLens";
    static string Schtasks => Path.Combine(Environment.SystemDirectory, "schtasks.exe");

    static (int code, string output) Run(string args)
    {
        try
        {
            var psi = new ProcessStartInfo(Schtasks, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            var o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(20000);
            return (p.HasExited ? p.ExitCode : -1, o);
        }
        catch (Exception e) { return (-1, e.Message); }
    }

    public static bool IsRegistered() => Run($"/Query /TN \"{TaskName}\"").code == 0;
    public static bool RunNow() => Run($"/Run /TN \"{TaskName}\"").code == 0;
    public static bool Unregister() => Run($"/Delete /TN \"{TaskName}\" /F").code == 0;

    public static bool Register(string exe)
    {
        string sid;
        using (var id = WindowsIdentity.GetCurrent()) sid = id.User!.Value;
        var xml = $"""
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo>
    <Description>Starts the LagLens network monitor when you sign in.</Description>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{sid}</UserId>
      <Delay>PT5S</Delay>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author">
      <UserId>{sid}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>false</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <IdleSettings>
      <StopOnIdleEnd>false</StopOnIdleEnd>
      <RestartOnIdle>false</RestartOnIdle>
    </IdleSettings>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <WakeToRun>false</WakeToRun>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>6</Priority>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>"{SecurityElement.Escape(exe)}"</Command>
      <Arguments>--tray</Arguments>
    </Exec>
  </Actions>
</Task>
""";
        var tmp = Path.Combine(Path.GetTempPath(), $"laglens-task-{Environment.ProcessId}.xml");
        try
        {
            File.WriteAllText(tmp, xml, Encoding.Unicode);
            var r = Run($"/Create /TN \"{TaskName}\" /XML \"{tmp}\" /F");
            if (r.code != 0) Log.Warn("schtasks create failed: " + r.output.Trim());
            return r.code == 0;
        }
        finally { try { File.Delete(tmp); } catch { } }
    }
}

internal static class Installer
{
    const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\LagLens";

    public static bool IsInstalledCopy(string exe) => AppPaths.SamePath(exe, AppPaths.InstalledExe);

    static bool SameContent(string a, string b)
    {
        try
        {
            if (!File.Exists(b) || new FileInfo(a).Length != new FileInfo(b).Length) return false;
            using var fa = File.OpenRead(a);
            using var fb = File.OpenRead(b);
            return System.Security.Cryptography.SHA256.HashData(fa).AsSpan().SequenceEqual(System.Security.Cryptography.SHA256.HashData(fb));
        }
        catch (Exception e) { Log.Warn("compare with installed copy: " + e.Message); return false; }
    }

    public static bool SameAsInstalled(string exe)
    {
        // Two builds can carry the same version number, so the contents decide too.
        if (!SameContent(exe, AppPaths.InstalledExe)) return false;
        try
        {
            if (!File.Exists(AppPaths.InstalledExe)) return false;
            var a = FileVersionInfo.GetVersionInfo(exe);
            var b = FileVersionInfo.GetVersionInfo(AppPaths.InstalledExe);
            return a.FileVersion == b.FileVersion &&
                   new FileInfo(exe).Length == new FileInfo(AppPaths.InstalledExe).Length;
        }
        catch { return false; }
    }

    /// <summary>The user started a LagLens.exe that is not the installed copy: install / update / just open.</summary>
    public static int InstallFlow(Options o)
    {
        var exe = Environment.ProcessPath!;
        if (SameAsInstalled(exe))
        {
            if (SingleInstance.IsRunning()) { SingleInstance.SignalShow(); return 0; }
            if (Autostart.IsRegistered() && Autostart.RunNow()) { SingleInstance.WaitAndSignalShow(TimeSpan.FromSeconds(20)); return 0; }
            Process.Start(new ProcessStartInfo(AppPaths.InstalledExe, "--show") { UseShellExecute = true });
            return 0;
        }

        if (!Elevation.IsElevated)
        {
            var r = Elevation.Relaunch(o.Raw);
            if (r == Elevation.Result.Started) return 0;
            if (r == Elevation.Result.Cancelled)
            {
                var ans = MessageBox.Show(
                    "LagLens needs administrator rights once, to install itself and to see which game server " +
                    "your games talk to.\n\nRun it without installing, in limited mode? (Ping, packet loss, router " +
                    "and DNS checks still work, but game servers and per-app traffic are not visible.)",
                    "LagLens", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                if (ans == DialogResult.Yes) return -1; // caller runs in place, limited
            }
            return 0;
        }

        try
        {
            Install(exe);
            Process.Start(new ProcessStartInfo(AppPaths.InstalledExe, "--show") { UseShellExecute = false, WorkingDirectory = AppPaths.InstallDir });
        }
        catch (Exception e)
        {
            Log.Error("install failed", e);
            MessageBox.Show("LagLens could not be installed:\n\n" + e.Message, "LagLens", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        return 0;
    }

    public static void Install(string src)
    {
        Log.Info($"installing from {src} to {AppPaths.InstalledExe}");
        if (SingleInstance.IsRunning())
        {
            SingleInstance.SignalQuit();
            if (!SingleInstance.WaitForExit(TimeSpan.FromSeconds(15))) Log.Warn("running instance did not quit in time");
        }
        Directory.CreateDirectory(AppPaths.InstallDir);
        for (int i = 0; ; i++)
        {
            try { File.Copy(src, AppPaths.InstalledExe, true); break; }
            catch (IOException) when (i < 30) { Thread.Sleep(500); }
        }
        WriteUninstallEntry();
        try { CreateShortcut(AppPaths.StartMenuShortcut, AppPaths.InstalledExe); }
        catch (Exception e) { Log.Warn("shortcut failed: " + e.Message); }
        var s = Settings.Load();
        if (s.StartWithWindows && !Autostart.Register(AppPaths.InstalledExe)) Log.Warn("autostart registration failed");
    }

    static void WriteUninstallEntry()
    {
        try
        {
            using var k = Registry.LocalMachine.CreateSubKey(UninstallKey);
            k.SetValue("DisplayName", "LagLens");
            k.SetValue("DisplayVersion", AppInfo.Version);
            k.SetValue("Publisher", "LagLens");
            k.SetValue("DisplayIcon", AppPaths.InstalledExe + ",0");
            k.SetValue("InstallLocation", AppPaths.InstallDir);
            k.SetValue("UninstallString", $"\"{AppPaths.InstalledExe}\" --uninstall");
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            k.SetValue("EstimatedSize", (int)(new FileInfo(AppPaths.InstalledExe).Length / 1024), RegistryValueKind.DWord);
        }
        catch (Exception e) { Log.Warn("uninstall entry failed: " + e.Message); }
    }

    static void CreateShortcut(string lnk, string target)
    {
        var t = Type.GetTypeFromProgID("WScript.Shell");
        if (t == null) return;
        dynamic shell = Activator.CreateInstance(t)!;
        try
        {
            dynamic sc = shell.CreateShortcut(lnk);
            sc.TargetPath = target;
            sc.WorkingDirectory = Path.GetDirectoryName(target);
            sc.Description = "LagLens network monitor";
            sc.IconLocation = target + ",0";
            sc.Save();
            Marshal.FinalReleaseComObject(sc);
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    public static int UninstallFlow(Options o)
    {
        if (!Elevation.IsElevated)
        {
            Elevation.Relaunch(o.Raw);
            return 0;
        }
        if (MessageBox.Show("Remove LagLens from this PC?", "Uninstall LagLens",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return 0;
        bool deleteData = MessageBox.Show(
            "Also delete your saved network history?\n\n" + AppPaths.DataDir +
            "\n\n(Reports you saved in Documents\\LagLens Reports are kept.)",
            "Uninstall LagLens", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes;

        if (SingleInstance.IsRunning())
        {
            SingleInstance.SignalQuit();
            SingleInstance.WaitForExit(TimeSpan.FromSeconds(15));
        }
        Autostart.Unregister();
        PhoneLink.RemoveFirewallRule();
        try { if (File.Exists(AppPaths.StartMenuShortcut)) File.Delete(AppPaths.StartMenuShortcut); } catch { }
        try { Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, false); } catch { }
        if (deleteData)
        {
            for (int i = 0; i < 10; i++)
            {
                try { if (Directory.Exists(AppPaths.DataDir)) Directory.Delete(AppPaths.DataDir, true); break; }
                catch { Thread.Sleep(500); }
            }
        }
        var dir = AppPaths.InstallDir;
        if (Directory.Exists(dir))
        {
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping 127.0.0.1 -n 4 > nul & rmdir /s /q \"{dir}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            });
        }
        MessageBox.Show("LagLens has been removed.", "LagLens", MessageBoxButtons.OK, MessageBoxIcon.Information);
        return 0;
    }
}
