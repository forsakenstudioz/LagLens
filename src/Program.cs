namespace LagLens;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        var o = Options.Parse(args);
        AppPaths.Init(o.DataDir);
        Log.Init();
        Log.Info($"LagLens {AppInfo.Version} start: args=[{string.Join(' ', args)}] elevated={Elevation.IsElevated} exe={Environment.ProcessPath}");
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Error("UI exception", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("fatal", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Error("background task", e.Exception); e.SetObserved(); };

        try
        {
            if (o.SelfTest) return SelfTest.Run(o);
            if (o.SelfTestGame) return GameSim.Run();
            if (o.SelfTestInput) return InputSim.Run();
            if (o.MakeReport != null) return MakeReport(o);
            if (o.Uninstall) return Installer.UninstallFlow(o);
            if (o.Demo)
            {
                Demo.Seed();
                if (o.Screenshot == null) return 0;
            }

            var exe = Environment.ProcessPath!;
            bool installed = Installer.IsInstalledCopy(exe);
            bool dev = o.Screenshot != null;

            // A downloaded LagLens.exe installs (or updates) itself into Program Files.
            if (!o.Portable && !installed && !dev)
            {
                int r = Installer.InstallFlow(o);
                if (r != -1) return r;
                o.Portable = true;
                o.Limited = true;
            }

            if (SingleInstance.IsRunning())
            {
                if (!o.Tray) SingleInstance.SignalShow();
                return 0;
            }

            if (!Elevation.IsElevated && !o.Limited && !dev)
            {
                // The logon task starts LagLens elevated without a UAC prompt.
                if (installed && Autostart.IsRegistered() && Autostart.RunNow())
                {
                    SingleInstance.WaitAndSignalShow(TimeSpan.FromSeconds(20));
                    return 0;
                }
                var res = Elevation.Relaunch(o.Raw);
                if (res == Elevation.Result.Started) return 0;
                if (res == Elevation.Result.Cancelled &&
                    MessageBox.Show(
                        "Without administrator rights LagLens can't see which game server you're connected to, game freezes, or which apps use your internet.\n\n" +
                        "Run in limited mode anyway? (Ping, packet loss, router and DNS checks still work.)",
                        "LagLens", MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes)
                    return 0;
                o.Limited = true;
            }

            using var inst = SingleInstance.Create();
            if (inst == null)
            {
                if (!o.Tray) SingleInstance.SignalShow();
                return 0;
            }

            Settings.Load();
            using var store = new Store(AppPaths.DbPath);
            using var mon = new Monitor(store, Settings.Current, useEtw: Elevation.IsElevated && !o.Limited);
            if (!o.NoMonitor) mon.Start();
            if (!o.NoMonitor && o.Screenshot == null) PhoneLink.Init(mon, o.PhonePin);
            Application.Run(new TrayApp(o, mon, inst));
            PhoneLink.Stop();
            Log.Info("exiting");
            return 0;
        }
        catch (Exception e)
        {
            Log.Error("fatal", e);
            MessageBox.Show("LagLens hit an error and has to close:\n\n" + e.Message, "LagLens", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    /// <summary>"--make-report FILE [--range 24h|7d|…] [--session ID]": writes an AI report without opening the app.</summary>
    static int MakeReport(Options o)
    {
        Settings.Load();
        using var store = new Store(AppPaths.DbPath);
        using var mon = new Monitor(store, Settings.Current, useEtw: false);
        string text;
        if (o.Range != null)
        {
            long to = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            long span = o.Range switch { "1h" => 3600, "6h" => 6 * 3600, "7d" => 7 * 86400, "30d" => 30 * 86400, _ => 86400 };
            string label = o.Range switch { "1h" => "last hour", "6h" => "last 6 hours", "7d" => "last 7 days", "30d" => "last 30 days", _ => "last 24 hours" };
            text = AiReport.ForRange(mon, to - span, to, label);
        }
        else
        {
            long id = o.SessionId > 0 ? o.SessionId : store.GetSessions(1).FirstOrDefault()?.Id ?? 0;
            text = AiReport.ForSession(mon, id);
        }
        File.WriteAllText(o.MakeReport!, text);
        return 0;
    }
}
