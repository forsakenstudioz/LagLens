using System.Diagnostics;

namespace LagLens;

/// <summary>The tray icon (colour = current verdict), its menu, notifications and the dashboard window.</summary>
internal sealed class TrayApp : ApplicationContext, IUiHost
{
    readonly Options _opts;
    readonly Monitor _mon;
    readonly SingleInstance.Instance? _inst;
    readonly NotifyIcon _icon;
    readonly ContextMenuStrip _menu;
    readonly ToolStripMenuItem _status, _autostart, _usage;
    readonly ToolStripMenuItem[] _modes;
    readonly System.Windows.Forms.Timer _timer;
    readonly Control _invoker;
    DashboardForm? _dash;
    int _shownGrade = -100;
    string _shownTip = "";
    bool _exiting;

    public TrayApp(Options opts, Monitor mon, SingleInstance.Instance? inst)
    {
        _opts = opts;
        _mon = mon;
        _inst = inst;
        _invoker = new Control();
        _invoker.CreateControl();

        _menu = new ContextMenuStrip { ShowImageMargin = false };
        var open = new ToolStripMenuItem("Open LagLens", null, (_, _) => ShowDashboard(null)) { Font = new Font(SystemFonts.MenuFont ?? Control.DefaultFont, FontStyle.Bold) };
        _status = new ToolStripMenuItem("Starting…") { Enabled = false };
        _usage = new ToolStripMenuItem("") { Enabled = false };
        var modeMenu = new ToolStripMenuItem("Mode");
        _modes = new[]
        {
            new ToolStripMenuItem("Light: network only, lowest use", null, (_, _) => SetMode("light")) { Tag = "light" },
            new ToolStripMenuItem("Standard: network + PC + FPS while gaming", null, (_, _) => SetMode("standard")) { Tag = "standard" },
            new ToolStripMenuItem("Detailed: everything, every second", null, (_, _) => SetMode("detailed")) { Tag = "detailed" },
        };
        modeMenu.DropDownItems.AddRange(_modes);
        var repDay = new ToolStripMenuItem("Make AI report: last 24 hours", null, (_, _) => QuickReport(false));
        var repGame = new ToolStripMenuItem("Make AI report: last game", null, (_, _) => QuickReport(true));
        _autostart = new ToolStripMenuItem("Start with Windows", null, (_, _) => ToggleAutostart()) { CheckOnClick = false };
        var exit = new ToolStripMenuItem("Exit LagLens", null, (_, _) => ExitApp());
        _menu.Items.AddRange(new ToolStripItem[] { open, _status, _usage, new ToolStripSeparator(), repGame, repDay, new ToolStripSeparator(), modeMenu, _autostart, exit });
        _menu.Opening += (_, _) =>
        {
            foreach (var m in _modes) m.Checked = (string)m.Tag! == Settings.Current.Mode;
            var hw = _mon.LastHw;
            _usage.Text = hw == null || float.IsNaN(hw.OwnRamMb) ? "" : $"LagLens uses {hw.OwnRamMb:0} MB RAM" +
                (float.IsNaN(hw.OwnCpu) ? "" : $", {hw.OwnCpu:0.0}% CPU") + (float.IsNaN(hw.DashRamMb) ? "" : $" (+{hw.DashRamMb:0} MB window)");
            _usage.Visible = _usage.Text.Length > 0;
            bool installed = Installer.IsInstalledCopy(Environment.ProcessPath ?? "");
            _autostart.Checked = installed && Settings.Current.StartWithWindows;
            _autostart.Enabled = installed && Elevation.IsElevated;
        };

        _icon = new NotifyIcon
        {
            Icon = Icons.Status(-1, false),
            Text = "LagLens: starting…",
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowDashboard(null); };
        _icon.BalloonTipClicked += (_, _) => ShowDashboard(null);

        _mon.Notify += (title, text, warn) => Ui(() => _icon.ShowBalloonTip(6000, title, text, warn ? ToolTipIcon.Warning : ToolTipIcon.Info));
        _mon.GameStarted += name => Ui(() =>
        {
            if (Settings.Current.CloseDashboardInGame && _dash != null && !_dash.IsDisposed)
            {
                _dash.Close();
                _icon.ShowBalloonTip(4000, $"{name} started", "LagLens closed its window to free memory. It keeps recording; click the tray icon to open it again.", ToolTipIcon.Info);
            }
        });
        if (_inst != null)
        {
            _inst.ShowRequested += () => Ui(() => ShowDashboard(null));
            _inst.QuitRequested += () => Ui(ExitApp);
        }

        _timer = new System.Windows.Forms.Timer { Interval = 1000 };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();

        bool firstRun = !Settings.Current.WelcomeShown;
        if (opts.Screenshot != null) ShowDashboard(opts.Page, opts.Screenshot);
        else if (opts.Show || !opts.Tray || firstRun) ShowDashboard(null);
    }

    void Ui(Action a)
    {
        try { if (!_invoker.IsDisposed) _invoker.BeginInvoke(a); } catch { }
    }

    void Refresh()
    {
        var s = _mon.Status;
        int key = s.Online ? s.Grade : 99;
        if (key != _shownGrade)
        {
            _shownGrade = key;
            _icon.Icon = Icons.Status(s.Grade, !s.Online);
        }
        if (s.Tooltip != _shownTip)
        {
            _shownTip = s.Tooltip;
            try { _icon.Text = s.Tooltip.Length > 127 ? s.Tooltip[..127] : s.Tooltip; } catch { }
            _status.Text = s.Tooltip.Replace("\n", " · ").Replace("LagLens: ", "");
        }
    }

    public void ShowDashboard(string? page, string? screenshot = null)
    {
        if (_exiting) return;
        if (_dash == null || _dash.IsDisposed)
        {
            _dash = new DashboardForm(_mon, this, page)
            {
                ScreenshotPath = screenshot, ScrollTo = _opts.Scroll, DebugJs = _opts.DebugJs,
                ScreenshotDelayMs = _opts.Seconds > 0 && screenshot != null ? _opts.Seconds * 1000 : 3000,
            };
            _dash.FormClosed += (_, _) =>
            {
                _dash = null;
                Task.Delay(2000).ContinueWith(_ => Native.TrimMemory());
            };
            _dash.Show();
        }
        else
        {
            if (_dash.WindowState == FormWindowState.Minimized) _dash.WindowState = FormWindowState.Normal;
            if (page != null) _dash.ShowPage(page);
        }
        _dash.Activate();
        Native.SetForegroundWindow(_dash.Handle);
    }

    void QuickReport(bool game)
    {
        Task.Run(() =>
        {
            try
            {
                string text, name;
                if (game)
                {
                    var last = _mon.Store.GetSessions(1).FirstOrDefault();
                    if (last == null)
                    {
                        Ui(() => _icon.ShowBalloonTip(5000, "No game sessions yet", "Play a game with LagLens running, then try again.", ToolTipIcon.Info));
                        return;
                    }
                    text = AiReport.ForSession(_mon, last.Id);
                    name = AiReport.FileName(last.Game + " session");
                }
                else
                {
                    long to = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    text = AiReport.ForRange(_mon, to - 86400, to, "last 24 hours");
                    name = AiReport.FileName("last 24 hours");
                }
                Directory.CreateDirectory(AppPaths.ReportsDir);
                var path = Path.Combine(AppPaths.ReportsDir, name);
                File.WriteAllText(path, text);
                Elevation.SelectFile(path);
                Ui(() => _icon.ShowBalloonTip(6000, "AI report saved", "Upload this file to ChatGPT, Claude or Gemini and ask what's wrong with your connection.", ToolTipIcon.Info));
            }
            catch (Exception e)
            {
                Log.Error("quick report", e);
                Ui(() => _icon.ShowBalloonTip(5000, "Report failed", e.Message, ToolTipIcon.Error));
            }
        });
    }

    void SetMode(string mode)
    {
        Settings.Current.Mode = mode;
        Settings.Current.Save();
    }

    void ToggleAutostart()
    {
        bool on = !Settings.Current.StartWithWindows;
        bool ok = on ? Autostart.Register(Environment.ProcessPath!) : Autostart.Unregister();
        if (ok) { Settings.Current.StartWithWindows = on; Settings.Current.Save(); }
        else MessageBox.Show("Windows Task Scheduler refused the change.", "LagLens", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    // ------------------------------------------------------------------ IUiHost

    public T Invoke<T>(Func<T> f) => _invoker.InvokeRequired ? (T)_invoker.Invoke(f) : f();

    public void FocusNative() => _dash?.FocusNative();

    public string? SaveFileDialog(string name, string folder)
    {
        Directory.CreateDirectory(folder);
        using var d = new SaveFileDialog
        {
            FileName = name, InitialDirectory = folder, Filter = "Markdown report (*.md)|*.md|Text file (*.txt)|*.txt",
            Title = "Save the LagLens report", OverwritePrompt = true,
        };
        return d.ShowDialog(_dash != null && !_dash.IsDisposed ? _dash : null) == DialogResult.OK ? d.FileName : null;
    }

    public void RestartElevated()
    {
        var args = new List<string>(_opts.Raw.Where(a => a != "--limited" && a != "--tray")) { "--show" };
        if (Installer.IsInstalledCopy(Environment.ProcessPath ?? "") && Autostart.IsRegistered())
        {
            ExitApp();
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--show") { UseShellExecute = true });
            return;
        }
        _inst?.Dispose();
        if (Elevation.Relaunch(args) == Elevation.Result.Started) ExitApp();
    }

    public void Uninstall()
    {
        var exe = Installer.IsInstalledCopy(Environment.ProcessPath ?? "") ? AppPaths.InstalledExe : Environment.ProcessPath!;
        Process.Start(new ProcessStartInfo(exe, "--uninstall") { UseShellExecute = true });
    }

    public void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        _timer.Stop();
        try { _dash?.Close(); } catch { }
        _icon.Visible = false;
        _icon.Dispose();
        _inst?.Dispose();
        ExitThread();
    }
}
