using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace LagLens;

/// <summary>
/// Measures keyboards, mice and controllers with Windows' Raw Input API, only while the "Keyboard and mouse" page is open
/// and never while a game runs. Nothing is injected, no hook and no driver is used, and which keys are pressed is not kept.
/// </summary>
internal sealed unsafe class InputMonitor : IDisposable
{
    const uint WM_INPUT = 0x00FF, WM_INPUT_DEVICE_CHANGE = 0x00FE, WM_QUIT = 0x0012;
    [StructLayout(LayoutKind.Sequential)] struct RAWINPUTDEVICE { public ushort page, usage; public uint flags; public IntPtr hwnd; }
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint msg; public IntPtr w, l; public uint time; public int x, y; public uint priv; }
    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterRawInputDevices(RAWINPUTDEVICE* d, uint n, uint size);
    [DllImport("user32.dll")] static extern uint GetRawInputData(IntPtr h, uint cmd, byte* data, ref uint size, uint header);
    [DllImport("user32.dll")] static extern int GetMessageW(out MSG m, IntPtr hwnd, uint a, uint b);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref MSG m);
    [DllImport("user32.dll")] static extern bool PostThreadMessageW(uint tid, uint msg, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

    sealed class Dev { public required InputDevice Info; public InputStats Stats = new(); public double LastSeen = -1; }

    readonly Monitor _mon;
    readonly object _g = new();
    readonly Dictionary<string, Dev> _devs = new();
    readonly Dictionary<IntPtr, Dev> _byHandle = new();
    CompareTest? _compare;
    Thread? _thread;
    uint _tid;
    string? _error;
    long _lease;
    System.Threading.Timer? _watch;
    readonly double _clock0 = Now();
    readonly long _unix0 = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    (long at, double fps, string? game) _fps;

    public InputMonitor(Monitor mon) { _mon = mon; }

    static double Now() => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;

    // ------------------------------------------------------------------ lifetime

    /// <summary>The page calls this twice a second; 3 s without a call (page closed or minimized) stops listening.</summary>
    public object Live()
    {
        bool game = _mon.Games.Current != null;
        lock (_g)
        {
            _lease = Environment.TickCount64;
            if (!game && _thread == null) Start();
        }
        return Snapshot(game);
    }

    void Start()
    {
        _error = null;
        _devs.Clear();
        _byHandle.Clear();
        _compare = null;
        Refresh();
        _thread = new Thread(Loop) { IsBackground = true, Name = "LagLens input", Priority = ThreadPriority.Highest };
        _thread.Start();
        _watch = new System.Threading.Timer(_ =>
        {
            if (Environment.TickCount64 - _lease > 3000 || _mon.Games.Current != null) Stop();
        }, null, 500, 500);
    }

    public void Stop()
    {
        Thread? t;
        lock (_g)
        {
            t = _thread;
            if (t == null) return;
            _thread = null;
            _watch?.Dispose();
            _watch = null;
            if (_tid != 0) PostThreadMessageW(_tid, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            Save();
        }
    }

    public void Dispose() => Stop();

    public void Reset() { lock (_g) { foreach (var d in _devs.Values) d.Stats = new InputStats(); } }

    public void Compare(bool on)
    {
        lock (_g)
        {
            if (!on) SaveCompare();
            _compare = on ? new CompareTest() : null;
        }
    }

    double _pageOffset = double.NaN;

    /// <summary>Mouse movement seen by the page's test area: <paramref name="t"/> = the page's own event times (ms), <paramref name="mag"/> = distance moved.</summary>
    public void Motion(double[] t, int[] mag)
    {
        if (t.Length == 0 || t.Length != mag.Length) return;
        lock (_g)
        {
            if (_thread == null) return;
            var d = _devs.Values.Where(x => x.Info.Kind is "mouse" or "touchpad" && x.LastSeen >= 0).MaxBy(x => x.LastSeen)
                    ?? _devs.Values.FirstOrDefault(x => x.Info.Kind == "mouse" && x.Info.Main);
            if (d == null) return;
            // One fixed offset between the two clocks keeps the gaps exact; it only changes when the page was reloaded.
            double now = Now() - _clock0;
            if (double.IsNaN(_pageOffset) || Math.Abs(t[^1] + _pageOffset - now) > 2000) { _pageOffset = now - t[^1]; d.Stats.Break(); }
            for (int i = 0; i < t.Length; i++) d.Stats.Motion(t[i] + _pageOffset, mag[i]);
        }
    }

    void Refresh()
    {
        _byHandle.Clear();
        foreach (var i in InputDevices.List())
        {
            if (!_devs.TryGetValue(i.Key, out var d)) _devs[i.Key] = d = new Dev { Info = i };
            else { i.Kind = d.Stats.Reports + d.Stats.Presses > 0 ? d.Info.Kind : i.Kind; d.Info = i; }
            foreach (var h in i.Handles) _byHandle[h] = d;
        }
    }

    // ------------------------------------------------------------------ listening thread

    void Loop()
    {
        var self = Thread.CurrentThread;
        var win = new NativeWindow();
        try
        {
            win.CreateHandle(new CreateParams { Parent = new IntPtr(-3), Caption = "LagLens input" }); // message-only window
            lock (_g)
            {
                if (_thread != self) return;
                _tid = GetCurrentThreadId();
            }
            ushort[] usages = { 2, 6, 4, 5, 8 }; // mouse, keyboard, joystick, gamepad, multi-axis
            var reg = stackalloc RAWINPUTDEVICE[usages.Length];
            for (int i = 0; i < usages.Length; i++)
                reg[i] = new RAWINPUTDEVICE { page = 1, usage = usages[i], flags = 0x100 | 0x2000, hwnd = win.Handle }; // INPUTSINK | DEVNOTIFY
            if (!RegisterRawInputDevices(reg, (uint)usages.Length, (uint)sizeof(RAWINPUTDEVICE)))
                throw new InvalidOperationException("Windows refused raw input (error " + Marshal.GetLastWin32Error() + ")");
            var buf = stackalloc byte[4096];
            while (GetMessageW(out var m, IntPtr.Zero, 0, 0) > 0)
            {
                double now = Now();
                if (m.msg == WM_INPUT)
                {
                    uint size = 4096;
                    uint got = GetRawInputData(m.l, 0x10000003, buf, ref size, 24);
                    if (got != uint.MaxValue && got >= 24) OnInput(buf, now - _clock0);
                }
                else if (m.msg == WM_INPUT_DEVICE_CHANGE) lock (_g) Refresh();
                DispatchMessageW(ref m);
            }
            for (int i = 0; i < usages.Length; i++) { reg[i].flags = 1; reg[i].hwnd = IntPtr.Zero; } // REMOVE
            RegisterRawInputDevices(reg, (uint)usages.Length, (uint)sizeof(RAWINPUTDEVICE));
        }
        catch (Exception e)
        {
            Log.Error("input monitor", e);
            _error = e.Message;
        }
        finally
        {
            try { win.DestroyHandle(); } catch { }
            lock (_g) if (_thread == null || _thread == self) _tid = 0;
        }
    }

    void OnInput(byte* b, double ms)
    {
        uint type = *(uint*)b;
        var h = *(IntPtr*)(b + 8);
        byte* p = b + 24;
        lock (_g)
        {
            if (!_byHandle.TryGetValue(h, out var d))
            {
                // No device handle: input made by software (macros, remote control) or by touchpad gestures.
                if (h != IntPtr.Zero) return;
                if (!_devs.TryGetValue("software", out d))
                    _devs["software"] = d = new Dev { Info = new InputDevice { Key = "software", Name = "Software or touchpad gestures", Kind = "other", Link = "Software" } };
                _byHandle[h] = d;
            }
            d.LastSeen = ms;
            if (type == 0)
            {
                ushort bf = *(ushort*)(p + 4);
                // Movement is timed by the page's test area (see Motion): Windows 11 passes real mice on to us at only 125 reports per second
                // because the focus belongs to the WebView2 process. Here it only tells which mouse is in use.
                for (int i = 0; i < 5; i++)
                {
                    if ((bf & (1 << (2 * i))) != 0 && d.Stats.Key(ms, i, true) && i < 2 && d.Info.Kind != "other") _compare?.Button(ms);
                    if ((bf & (2 << (2 * i))) != 0) d.Stats.Key(ms, i, false);
                }
            }
            else if (type == 1)
            {
                int code = *(ushort*)p, fl = *(ushort*)(p + 2);
                if (code is 0 or 0xFF || ((fl & 2) != 0 && code is 0x2A or 0x36)) return; // overrun, fake shifts
                code |= (fl & 6) << 8;
                if (d.Stats.Key(ms, 1000 + code, (fl & 1) == 0) && d.Info.Kind != "other") _compare?.Key(ms);
            }
            else if (type == 2) d.Stats.Motion(ms, 100);
        }
    }

    // ------------------------------------------------------------------ results

    static string C(double v, string f = "0.##") => v.ToString(f, System.Globalization.CultureInfo.InvariantCulture);
    static double? N(double v, int d = 2) => double.IsNaN(v) ? null : Math.Round(v, d);

    internal static List<MetricResult> Metrics(InputDevice i, InputStats s)
    {
        var l = new List<MetricResult>();
        void Add(string key, string title, string text, int grade, string should, string explain, string sub = "") =>
            l.Add(new MetricResult { Key = i.Key + key, Title = title, Text = text, Unit = "", Value = null, Grade = grade, Should = should, Explain = explain, Sub = sub, Group = "input" });

        bool pointer = i.Kind is "mouse" or "touchpad" or "controller";
        double rate = s.Rate;
        // The measured rate wins over the USB data: a rate set in the mouse's own software (Synapse, G HUB ...) isn't visible in its USB descriptor.
        double poll = double.IsNaN(rate) || i.Kind == "controller" && !double.IsNaN(i.PollMs) ? i.PollMs : 1000 / rate;
        int nom = InputStats.Nominal(rate);
        if (!double.IsNaN(poll))
        {
            int g = i.Kind == "mouse" ? Grades.Lower(poll, 1.2, 2.3, 4.6, 9) : Grades.Lower(poll, 1.2, 4.6, 9, 17);
            bool measured = poll != i.PollMs;
            Add("wait", "Added wait (average)", Fmt.Ms(poll / 2), g, i.Kind == "mouse" ? "1 ms or less" : "2 ms or less",
                "The PC only hears from a device each time it asks (\"polling\"). A press or movement waits for the next question: half the interval on average, the whole interval at worst.",
                $"worst case {C(poll)} ms, {(measured ? "from the measured rate" : "from the device's own USB data")}");
        }
        if (pointer)
        {
            string should = i.Kind == "mouse" ? "500 per second or more (1000 is the gaming standard)" : "125 per second or more";
            if (double.IsNaN(rate))
                Add("rate", "Report rate", "–", -1, should, "How many times per second the device really reports.", i.Kind == "controller" ? "move both sticks in circles" : "move it in quick circles in the test area");
            else
            {
                bool slower = !double.IsNaN(i.PollMs) && rate < 1000 / i.PollMs * 0.8;
                int g = i.Kind == "mouse" ? Grades.Higher(rate, 850, 430, 215, 105) : Grades.Higher(rate, 430, 215, 105, 55);
                Add("rate", "Report rate", $"{nom} per second", g, should,
                    "How many times per second the device really reports, measured while you move it fast. Slow movement sends fewer reports; that is normal.",
                    $"measured {C(rate, "0")} per second" + (slower ? $"; its USB connection allows {C(1000 / i.PollMs, "0")}. Check the polling rate in the mouse's own software, then test again with fast circles" : ""));
            }
            if (i.Kind == "mouse")
            {
                double late = s.LatePct;
                if (!double.IsNaN(late))
                    Add("late", "Late reports", Fmt.Pct(late), Grades.Lower(late, 0.2, 1, 3, 8), "under 1%",
                        "Reports that came at least three times later than normal while you moved fast. Causes: a busy PC, a USB hub, or weak wireless signal. You feel it as a skipping cursor.",
                        $"99% arrive within {C(s.Gap99)} ms");
            }
        }
        if (i.Kind is "keyboard" or "mouse")
        {
            string what = i.Kind == "keyboard" ? "key" : "click";
            if (s.Presses > 0)
                Add("chatter", $"Accidental double {(i.Kind == "keyboard" ? "key presses" : "clicks")}", s.Chatter == 0 ? "None" : s.Chatter.ToString(),
                    s.Chatter == 0 ? (s.Presses >= 20 ? 0 : 5) : Grades.Lower(100.0 * s.Chatter / s.Presses, 0.01, 0.5, 2, 5), "none",
                    $"A second {what} less than {InputStats.ChatterMs:0} ms after letting go. No finger is that fast: it is a worn or dirty switch.",
                    $"in {s.Presses} {(i.Kind == "keyboard" ? "key presses" : "clicks")}" + (double.IsNaN(s.ShortestHold) ? "" : $"; shortest {C(s.ShortestHold, "0")} ms"));
            if (i.Kind == "keyboard" && s.MaxHeld >= 2)
                Add("held", "Keys held together", s.MaxHeld.ToString(), s.MaxHeld >= 6 ? 0 : s.MaxHeld >= 4 ? 1 : 5, "4 or more (hold as many as you can)",
                    "How many keys the keyboard can report at once. If W + Shift + Space + another key doesn't register, the keyboard drops keys.", "highest so far");
        }
        return l;
    }

    object Snapshot(bool game)
    {
        // Slow lookups happen before taking the lock, so they can't hold up the listening thread.
        ReadGameFps();
        var (accel, speed) = InputSettings.Mouse();
        var (fkOn, fkMs) = InputSettings.FilterKeys();
        var audio = AudioCached();
        lock (_g)
        {
            double now = Now() - _clock0;
            bool on = _thread != null && _error == null;
            var shown = _devs.Values.Where(d => d.Info.Main || d.LastSeen >= 0)
                .OrderBy(d => d.Info.Kind switch { "keyboard" => 0, "mouse" => 1, "controller" => 2, "touchpad" => 3, _ => 4 })
                .ThenBy(d => d.Info.Link == "Built-in" ? 1 : 0).ThenBy(d => d.Info.Name).ToList();
            var mouse = shown.Where(d => d.Stats.HasRate).MaxBy(d => d.LastSeen);
            object? cmp = null;
            if (_compare != null)
            {
                var (med, margin) = _compare.Result();
                cmp = new { n = _compare.Diffs.Count, need = CompareTest.Enough, median = N(med, 1), margin = N(margin, 1), text = CompareText(_compare) };
            }
            return new
            {
                listening = on, game, error = _error,
                devices = shown.Select(d => new
                {
                    key = d.Info.Key, name = d.Info.Name, kind = d.Info.Kind, link = d.Info.Link, active = d.LastSeen >= 0 && now - d.LastSeen < 700,
                    presses = d.Stats.Presses, reports = d.Stats.Reports, metrics = Metrics(d.Info, d.Stats).Select(Bridge.Metric).ToList(),
                }).ToList(),
                chart = mouse == null ? null : new
                {
                    name = mouse.Info.Name, t = mouse.Stats.History.Select(x => _unix0 + x.sec).ToList(), rate = mouse.Stats.History.Select(x => Math.Round(x.rate)).ToList(),
                },
                compare = cmp,
                chain = ChainDto(shown),
                accel, speed, filterKeys = fkOn, filterMs = fkMs,
                audio = audio == null ? null : new { audio.Value.name, audio.Value.bluetooth },
            };
        }
    }

    (long at, (string name, bool bluetooth)? v) _audio = (-100000, null);
    (string name, bool bluetooth)? AudioCached()
    {
        if (Environment.TickCount64 - _audio.at > 5000) _audio = (Environment.TickCount64, InputSettings.Audio());
        return _audio.v;
    }

    static string CompareText(CompareTest t)
    {
        if (t.Diffs.Count < CompareTest.Enough) return $"{t.Diffs.Count} of {CompareTest.Enough} presses";
        var (med, margin) = t.Result();
        if (Math.Abs(med) <= Math.Max(margin, 1)) return $"No clear difference (within ±{C(Math.Max(margin, 1), "0.#")} ms)";
        return $"The keyboard is about {C(Math.Abs(med), "0.#")} ms {(med > 0 ? "slower" : "faster")} than the mouse (±{C(margin, "0.#")} ms)";
    }

    /// <summary>Average FPS of the last game session that has FPS data.</summary>
    void ReadGameFps()
    {
        if (Environment.TickCount64 - _fps.at > 30000 || _fps.at == 0)
        {
            _fps = (Environment.TickCount64, double.NaN, null);
            foreach (var s in _mon.Store.GetSessions(10))
            {
                var f = _mon.Store.GetSessionSamples(s.Id).Where(x => x.Fps > 0).Select(x => (double)x.Fps).ToList();
                if (f.Count < 60) continue;
                _fps = (_fps.at, f.Average(), s.Game);
                break;
            }
        }
    }

    /// <summary>Estimated press-to-screen time in the last game: wait for the PC to ask + the game's frames + the screen.</summary>
    object? ChainDto(List<Dev> devs)
    {
        if (double.IsNaN(_fps.fps)) return null;
        double frame = 1000 / _fps.fps;
        int hz = _mon.LastHw?.RefreshHz ?? 0;
        double scan = 1000.0 / (hz > 0 ? hz : 60);
        double Poll(string kind)
        {
            var d = devs.Where(x => x.Info.Kind == kind).OrderByDescending(x => x.LastSeen).ThenBy(x => x.Info.Link == "Built-in").FirstOrDefault();
            if (d == null) return double.NaN;
            return kind == "mouse" && d.Stats.HasRate ? 1000 / d.Stats.Rate : d.Info.PollMs;
        }
        return new
        {
            game = _fps.game, fps = Math.Round(_fps.fps), hz,
            rows = new[] { ("Keyboard", Poll("keyboard")), ("Mouse", Poll("mouse")) }.Where(x => !double.IsNaN(x.Item2)).Select(x => new
            {
                name = x.Item1, wait = N(x.Item2 / 2), frames = N(frame * 1.5, 1), screen = N(scan / 2, 1),
                low = N(frame, 0), high = N(x.Item2 + frame * 2.5 + scan, 0), typical = N(x.Item2 / 2 + frame * 1.5 + scan / 2, 0),
            }).ToList(),
        };
    }

    // ------------------------------------------------------------------ saved results

    void Save()
    {
        try
        {
            long ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach (var d in _devs.Values)
            {
                if (d.Info.Key == "software" || !d.Stats.HasRate && d.Stats.Presses < 20) continue;
                var m = Metrics(d.Info, d.Stats).Where(x => x.Grade >= 0).Select(x => new { title = x.Title, text = x.Text, grade = x.Grade, should = x.Should, sub = x.Sub, explain = x.Explain });
                _mon.Store.AddInputTest(ts, d.Info.Key, d.Info.Name, d.Info.Kind, JsonSerializer.Serialize(m, Bridge.Json));
            }
            SaveCompare();
        }
        catch (Exception e) { Log.Error("save input test", e); }
    }

    void SaveCompare()
    {
        if (_compare == null || _compare.Diffs.Count < CompareTest.Enough) return;
        var m = new[] { new { title = "Keyboard compared with mouse", text = CompareText(_compare), grade = 5, should = "", sub = $"{_compare.Diffs.Count} presses", explain = "One push triggered both a key and a mouse button; this is how much later the keyboard reported it." } };
        try { _mon.Store.AddInputTest(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), "compare", "Keyboard vs mouse", "compare", JsonSerializer.Serialize(m, Bridge.Json)); }
        catch (Exception e) { Log.Error("save compare test", e); }
        _compare = null;
    }
}
