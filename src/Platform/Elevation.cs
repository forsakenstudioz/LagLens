using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace LagLens;

internal sealed class Options
{
    public bool Tray, Show, Uninstall, Portable, Limited, SelfTest, SelfTestGame, SelfTestInput, Demo, NoMonitor;
    public string? DataDir, Screenshot, Page, MakeReport, Range, DebugJs, PhonePin, FramesExe;
    public int Seconds = 20, Scroll;
    public long SessionId;
    public string[] Raw = Array.Empty<string>();

    public static Options Parse(string[] a)
    {
        var o = new Options { Raw = a };
        for (int i = 0; i < a.Length; i++)
        {
            string Next() => i + 1 < a.Length ? a[++i] : "";
            switch (a[i].ToLowerInvariant())
            {
                case "--tray": o.Tray = true; break;
                case "--show": o.Show = true; break;
                case "--uninstall": o.Uninstall = true; break;
                case "--portable": o.Portable = true; break;
                case "--limited": o.Limited = true; break;
                case "--selftest": o.SelfTest = true; break;
                case "--selftest-game": o.SelfTestGame = true; break;
                case "--selftest-input": o.SelfTestInput = true; break;
                case "--demo": o.Demo = true; break;
                case "--no-monitor": o.NoMonitor = true; break;
                case "--data": o.DataDir = Next(); break;
                case "--screenshot": o.Screenshot = Next(); break;
                case "--page": o.Page = Next(); break;
                case "--seconds": int.TryParse(Next(), out o.Seconds); break;
                case "--scroll": int.TryParse(Next(), out o.Scroll); break;
                case "--js": o.DebugJs = Next(); break;
                case "--phone-pin": o.PhonePin = Next(); break;
                case "--frames-exe": o.FramesExe = Next(); break;
                case "--make-report": o.MakeReport = Next(); break;
                case "--range": o.Range = Next(); break;
                case "--session": long.TryParse(Next(), out o.SessionId); break;
            }
        }
        if (Environment.GetEnvironmentVariable("LAGLENS_PORTABLE") == "1") o.Portable = true;
        try { if (File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.txt"))) o.Portable = true; } catch { }
        return o;
    }
}

internal static class Elevation
{
    public static readonly bool IsElevated = Check();

    static bool Check()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    public enum Result { Started, Cancelled, Failed }

    public static Result Relaunch(IEnumerable<string> args, string? exe = null)
    {
        try
        {
            var psi = new ProcessStartInfo(exe ?? Environment.ProcessPath!)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = JoinArgs(args),
                WorkingDirectory = AppContext.BaseDirectory,
            };
            Process.Start(psi);
            return Result.Started;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return Result.Cancelled; }
        catch (Exception e) { Log.Error("elevated relaunch failed", e); return Result.Failed; }
    }

    public static string JoinArgs(IEnumerable<string> args) => string.Join(" ", args.Select(Quote));

    static string Quote(string a) =>
        a.Length > 0 && a.IndexOfAny(new[] { ' ', '"', '\t' }) < 0 ? a : "\"" + a.Replace("\"", "\\\"") + "\"";

    /// <summary>Opens a URL in the user's normal (non-elevated) browser, even from an elevated process.</summary>
    public static void OpenUrl(string url)
    {
        try
        {
            if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + url + "\"") { UseShellExecute = false });
        }
        catch (Exception e) { Log.Warn("open url failed: " + e.Message); }
    }

    public static void OpenFolder(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = false }); }
        catch (Exception e) { Log.Warn("open folder failed: " + e.Message); }
    }

    public static void SelectFile(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = false }); }
        catch (Exception e) { Log.Warn("select file failed: " + e.Message); }
    }
}

/// <summary>
/// One running LagLens per user session. Named events carry "show the window" and "quit" requests.
/// They get an explicit security descriptor so a normal (non-admin) LagLens can signal the
/// elevated one: Authenticated Users may signal, and the integrity label is lowered to Medium.
/// </summary>
internal static unsafe class SingleInstance
{
    static string ShowName => @"Local\LagLens.Show.v1" + AppPaths.InstanceSuffix;
    static string QuitName => @"Local\LagLens.Quit.v1" + AppPaths.InstanceSuffix;
    const string Sddl = "D:(A;;0x1F0003;;;AU)(A;;0x1F0003;;;SY)(A;;0x1F0003;;;BA)S:(ML;;NW;;;ME)";

    public static bool IsRunning()
    {
        var h = Native.OpenEventW(Native.SYNCHRONIZE, false, ShowName);
        if (h != IntPtr.Zero) { Native.CloseHandle(h); return true; }
        return Marshal.GetLastPInvokeError() == Native.ERROR_ACCESS_DENIED;
    }

    public static bool SignalShow() => Signal(ShowName);
    public static bool SignalQuit() => Signal(QuitName);

    static bool Signal(string name)
    {
        var h = Native.OpenEventW(Native.EVENT_MODIFY_STATE | Native.SYNCHRONIZE, false, name);
        if (h == IntPtr.Zero) return false;
        try { return Native.SetEvent(h); } finally { Native.CloseHandle(h); }
    }

    public static bool WaitForExit(TimeSpan max)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < max) { if (!IsRunning()) return true; Thread.Sleep(200); }
        return !IsRunning();
    }

    public static bool WaitAndSignalShow(TimeSpan max)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < max)
        {
            if (IsRunning()) { Thread.Sleep(300); return SignalShow(); }
            Thread.Sleep(250);
        }
        return false;
    }

    public static Instance? Create()
    {
        IntPtr sd = IntPtr.Zero;
        try
        {
            Native.ConvertStringSecurityDescriptorToSecurityDescriptorW(Sddl, 1, out sd, IntPtr.Zero);
            var sa = new SECURITY_ATTRIBUTES { nLength = sizeof(SECURITY_ATTRIBUTES), lpSecurityDescriptor = sd };
            var show = Native.CreateEventW(sd == IntPtr.Zero ? null : &sa, false, false, ShowName);
            int err = Marshal.GetLastPInvokeError();
            if (show == IntPtr.Zero || err == Native.ERROR_ALREADY_EXISTS)
            {
                if (show != IntPtr.Zero) Native.CloseHandle(show);
                return null;
            }
            var quit = Native.CreateEventW(sd == IntPtr.Zero ? null : &sa, false, false, QuitName);
            return new Instance(show, quit);
        }
        finally { if (sd != IntPtr.Zero) Native.LocalFree(sd); }
    }

    internal sealed class Instance : IDisposable
    {
        readonly EventWaitHandle _show, _quit;
        readonly RegisteredWaitHandle _w1, _w2;
        public event Action? ShowRequested;
        public event Action? QuitRequested;

        public Instance(IntPtr show, IntPtr quit)
        {
            _show = Wrap(show);
            _quit = Wrap(quit);
            _w1 = ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => ShowRequested?.Invoke(), null, -1, false);
            _w2 = ThreadPool.RegisterWaitForSingleObject(_quit, (_, _) => QuitRequested?.Invoke(), null, -1, false);
        }

        static EventWaitHandle Wrap(IntPtr h)
        {
            var e = new EventWaitHandle(false, EventResetMode.AutoReset);
            e.SafeWaitHandle = new Microsoft.Win32.SafeHandles.SafeWaitHandle(h, true);
            return e;
        }

        public void Dispose()
        {
            _w1.Unregister(null);
            _w2.Unregister(null);
            _show.Dispose();
            _quit.Dispose();
        }
    }
}
