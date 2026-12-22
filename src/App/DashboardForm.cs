using System.Diagnostics;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LagLens;

/// <summary>
/// The dashboard window: a WebView2 page served from resources inside LagLens.exe (no network, no files).
/// It only exists while open; closing it frees the browser engine and its memory.
/// </summary>
internal sealed class DashboardForm : Form
{
    const string Origin = "https://laglens.local/";
    readonly Monitor _mon;
    readonly WebView2 _web;
    readonly Bridge _bridge;
    readonly string? _page;
    CoreWebView2Environment? _env;
    bool _ready;
    System.Windows.Forms.Timer? _pidTimer;

    void UpdatePids()
    {
        try
        {
            if (_env == null) return;
            var infos = _env.GetProcessInfos();
            _mon.DashPids = infos.Select(i => (uint)i.ProcessId).ToArray();
        }
        catch { }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        try
        {
            if (_web?.CoreWebView2 != null)
                _web.CoreWebView2.MemoryUsageTargetLevel = WindowState == FormWindowState.Minimized
                    ? CoreWebView2MemoryUsageTargetLevel.Low : CoreWebView2MemoryUsageTargetLevel.Normal;
        }
        catch { }
    }

    /// <summary>
    /// Takes the keyboard focus during mouse tests. Windows 11 limits raw mouse input to 125 reports per second for every process
    /// but the focused one, and a focused web page belongs to the WebView2 process, not to LagLens.
    /// </summary>
    sealed class FocusHolder : Control
    {
        public FocusHolder() { SetStyle(ControlStyles.Selectable, true); TabStop = true; Size = new Size(1, 1); AccessibleName = "Mouse test"; }
        protected override bool IsInputKey(Keys k) => (k & Keys.KeyCode) != Keys.Tab;
    }

    readonly FocusHolder _holder = new();

    public void FocusNative() { if (ContainsFocus || Native.GetForegroundWindow() == Handle) _holder.Focus(); }

    public string? ScreenshotPath { get; init; }
    public int ScreenshotDelayMs { get; init; } = 3000;
    public int ScrollTo { get; init; }
    public string? DebugJs { get; init; }

    public DashboardForm(Monitor mon, IUiHost host, string? page)
    {
        _mon = mon;
        _page = page;
        Text = "LagLens";
        Icon = Icons.App;
        BackColor = Color.FromArgb(14, 16, 21);
        MinimumSize = new Size(960, 620);
        AutoScaleMode = AutoScaleMode.Dpi;
        var b = Settings.Current.Window;
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1600, 900);
        if (b is { Length: 5 } && b[2] >= 800 && b[3] >= 500 && Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(new Rectangle(b[0], b[1], b[2], b[3]))))
        {
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(b[0], b[1], b[2], b[3]);
            if (b[4] == 1) WindowState = FormWindowState.Maximized;
        }
        else
        {
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(Math.Min(area.Width - 80, LogicalToDeviceUnits(1280)), Math.Min(area.Height - 60, LogicalToDeviceUnits(860)));
        }
        _web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(14, 16, 21) };
        Controls.Add(_web);
        Controls.Add(_holder);
        _bridge = new Bridge(mon, host);
        Load += async (_, _) => await InitAsync();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int on = 1;
        try { Native.DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int)); } catch { } // dark title bar
    }

    async Task InitAsync()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.WebViewDir);
            // Lean browser engine: no GPU use (the game keeps the graphics card), one renderer, no background services.
            var opts = new CoreWebView2EnvironmentOptions(
                "--disable-gpu --disable-gpu-compositing --renderer-process-limit=1 --disable-background-networking " +
                "--disable-component-update --disable-sync --disable-extensions --no-first-run --disable-features=msSmartScreenProtection");
            _env = await CoreWebView2Environment.CreateAsync(null, AppPaths.WebViewDir, opts);
            await _web.EnsureCoreWebView2Async(_env);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            if (MessageBox.Show(this, "The dashboard needs the Microsoft Edge WebView2 Runtime, which is missing on this PC.\n\nOpen the download page?",
                    "LagLens", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                Elevation.OpenUrl("https://developer.microsoft.com/microsoft-edge/webview2/");
            Close();
            return;
        }
        catch (Exception e)
        {
            Log.Error("WebView2 init failed", e);
            MessageBox.Show(this, "The dashboard could not start:\n\n" + e.Message, "LagLens", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
            return;
        }
        var core = _web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = Environment.GetEnvironmentVariable("LAGLENS_DEVTOOLS") == "1";
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.AddWebResourceRequestedFilter(Origin + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnResource;
        core.WebMessageReceived += OnMessage;
        core.NewWindowRequested += (_, e) => { e.Handled = true; Elevation.OpenUrl(e.Uri); };
        core.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith(Origin, StringComparison.OrdinalIgnoreCase)) { e.Cancel = true; Elevation.OpenUrl(e.Uri); }
        };
        core.NavigationCompleted += async (_, e) =>
        {
            _ready = true;
            if (ScreenshotPath != null) await CaptureAndExit();
        };
        core.ProcessFailed += (_, e) => Log.Warn("WebView2 process failed: " + e.ProcessFailedKind);
        _mon.LiveJson += OnLive;
        _mon.LiveWanted = true;
        _pidTimer = new System.Windows.Forms.Timer { Interval = 5000 };
        _pidTimer.Tick += (_, _) => UpdatePids();
        _pidTimer.Start();
        UpdatePids();
        core.Navigate(Origin + "index.html" + (string.IsNullOrEmpty(_page) ? "" : "#" + _page));
    }

    void OnResource(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        try
        {
            var path = new Uri(e.Request.Uri).AbsolutePath.TrimStart('/');
            if (path.Length == 0) path = "index.html";
            var stream = typeof(DashboardForm).Assembly.GetManifestResourceStream("web/" + path);
            if (stream == null)
            {
                e.Response = _env!.CreateWebResourceResponse(null, 404, "Not Found", "");
                return;
            }
            string mime = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".html" => "text/html; charset=utf-8",
                ".js" => "text/javascript; charset=utf-8",
                ".css" => "text/css; charset=utf-8",
                ".svg" => "image/svg+xml",
                ".png" => "image/png",
                ".txt" => "text/plain; charset=utf-8",
                _ => "application/octet-stream",
            };
            e.Response = _env!.CreateWebResourceResponse(stream, 200, "OK",
                $"Content-Type: {mime}\r\nCache-Control: no-store\r\nContent-Security-Policy: default-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'none'");
        }
        catch (Exception ex) { Log.Warn("resource: " + ex.Message); }
    }

    void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(Origin, StringComparison.OrdinalIgnoreCase)) return;
        string json;
        try { json = e.TryGetWebMessageAsString(); } catch { return; }
        _ = Reply(json);
    }

    async Task Reply(string json)
    {
        var reply = await _bridge.HandleAsync(json).ConfigureAwait(false);
        Post(reply);
    }

    void OnLive(string json)
    {
        if (!_ready) return;
        Post(json, liveOnly: true);
    }

    void Post(string json, bool liveOnly = false)
    {
        try
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() =>
            {
                if (IsDisposed || _web.CoreWebView2 == null) return;
                if (liveOnly && WindowState == FormWindowState.Minimized) return;
                try { _web.CoreWebView2.PostWebMessageAsJson(json); } catch { }
            });
        }
        catch { }
    }

    async Task CaptureAndExit()
    {
        try
        {
            await Task.Delay(ScreenshotDelayMs);
            if (DebugJs != null && File.Exists(DebugJs))
            {
                var res = await _web.CoreWebView2.ExecuteScriptAsync(File.ReadAllText(DebugJs));
                Log.Info("debug js: " + res);
            }
            if (ScrollTo > 0)
            {
                await _web.CoreWebView2.ExecuteScriptAsync($"document.querySelector('main').style.scrollBehavior='auto';document.querySelector('main').scrollTop={ScrollTo};");
                await Task.Delay(800);
            }
            using var fs = File.Create(ScreenshotPath!);
            await _web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
            Log.Info("screenshot saved: " + ScreenshotPath);
        }
        catch (Exception e) { Log.Error("screenshot", e); }
        Application.Exit();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _pidTimer?.Stop();
        _mon.DashPids = Array.Empty<uint>();
        _mon.LiveWanted = false;
        _mon.LiveJson -= OnLive;
        var r = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        Settings.Current.Window = new[] { r.X, r.Y, r.Width, r.Height, WindowState == FormWindowState.Maximized ? 1 : 0 };
        Settings.Current.Save();
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        try { _web.Dispose(); } catch { }
        base.OnFormClosed(e);
    }

    public void ShowPage(string page)
    {
        if (_web.CoreWebView2 == null) return;
        try { _web.CoreWebView2.PostWebMessageAsJson($"{{\"push\":\"nav\",\"page\":\"{page}\"}}"); } catch { }
    }

    public static bool DevToolsOn => Debugger.IsAttached;
}
