using System.Text.Json;
using System.Text.Json.Serialization;

namespace LagLens;

/// <summary>Answers requests from the dashboard page: {id, m: method, p: params} → {id, ok, r | e}.</summary>
internal sealed class Bridge
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    readonly Monitor _mon;
    readonly IUiHost _ui;
    string _lastReport = "", _lastReportName = "";

    public Bridge(Monitor mon, IUiHost ui) { _mon = mon; _ui = ui; }

    public async Task<string> HandleAsync(string json)
    {
        long id = 0;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            id = root.TryGetProperty("id", out var idv) && idv.ValueKind == JsonValueKind.Number ? idv.GetInt64() : 0;
            string m = root.GetProperty("m").GetString() ?? "";
            var p = root.TryGetProperty("p", out var pv) ? pv.Clone() : default;
            object? r = await Task.Run(() => Dispatch(m, p)).ConfigureAwait(false);
            if (r is Task<object?> t) r = await t.ConfigureAwait(false);
            return JsonSerializer.Serialize(new { id, ok = true, r }, Json);
        }
        catch (Exception e)
        {
            Log.Warn($"bridge error: {e.Message}");
            return JsonSerializer.Serialize(new { id, ok = false, e = e.Message }, Json);
        }
    }

    static string S(JsonElement p, string name, string def = "") =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? def : def;
    static long L(JsonElement p, string name, long def = 0) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : def;
    static bool B(JsonElement p, string name) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    static long Span(string range) => range switch
    {
        "15m" => 900, "1h" => 3600, "6h" => 6 * 3600, "24h" => 86400, "7d" => 7 * 86400, "30d" => 30 * 86400, _ => 86400,
    };

    object? Dispatch(string m, JsonElement p)
    {
        switch (m)
        {
            case "init":
                return new
                {
                    version = AppInfo.Version, elevated = Elevation.IsElevated, etw = _mon.EtwState,
                    installed = Installer.IsInstalledCopy(Environment.ProcessPath ?? ""),
                    autostart = Settings.Current.StartWithWindows, dataDir = AppPaths.DataDir, reportsDir = AppPaths.ReportsDir,
                    settings = Settings.Current, welcome = !Settings.Current.WelcomeShown, question = AiReport.Question,
                    span = _mon.Store.SampleSpan(),
                    cpuName = _mon.Hardware?.CpuName, gpuName = _mon.Hardware?.AllGpuNames, ramTotal = _mon.Hardware?.RamTotalGb,
                    phone = PhoneLink.Status(),
                };

            case "live.series":
                return Series(_mon.Ring.Last((int)Math.Clamp(L(p, "seconds", 300), 10, 3600)), 4000);

            case "sessions":
            {
                var cur = _mon.Games.Current;
                return _mon.Store.GetSessions((int)Math.Clamp(L(p, "limit", 200), 1, 2000)).Select(s => new
                {
                    s.Id, s.Game, s.Exe, s.T0, t1 = s.T1 ?? (cur?.Id == s.Id ? Now : s.T0), active = cur?.Id == s.Id, s.How,
                    summary = s.Summary == null ? (JsonElement?)null : JsonSerializer.Deserialize<JsonElement>(s.Summary),
                }).ToList();
            }

            case "session":
            {
                var (a, d) = Insights.Session(_mon, L(p, "id"));
                if (a == null || d == null) throw new InvalidOperationException("Session not found");
                var matches = d.Matches.Select(mt =>
                {
                    var ms = d.Samples.Where(x => x.Match == mt.Id).ToList();
                    var st = WindowStats.Of(ms);
                    var info = _mon.Ip.Get(mt.Ip);
                    return new
                    {
                        mt.Id, ip = mt.Ip, mt.Port, mt.Proto, mt.T0, t1 = mt.T1 ?? d.T1, pingMode = mt.PingMode ?? "server", pingTarget = mt.PingTarget,
                        tick = N(mt.Tick ?? double.NaN), place = info?.Place, owner = AppNames.Hosting(info?.Org), org = info?.Org, host = info?.Host,
                        ping = N(st.Game.Avg), p95 = N(st.Game.P95), max = N(st.Game.Max), loss = N(st.Game.LossPct),
                        freezes = d.Stalls.Count(x => x.Match == mt.Id && x.Kind == "net"), hitches = d.Stalls.Count(x => x.Match == mt.Id && x.Kind == "pc"),
                    };
                }).ToList();
                var lastMatch = d.Matches.LastOrDefault();
                object? route = null;
                if (d.Active && _mon.Games.Current?.Match?.Route is { Rounds: > 0 } lr) route = lr.Snapshot();
                else if (lastMatch != null) route = Hops(_mon.Store.GetRoute(lastMatch.Id)?.HopsJson);
                return new
                {
                    session = new { d.Row.Id, d.Row.Game, d.Row.Exe, d.Row.How, t0 = d.T0, t1 = d.T1, d.Active },
                    assessment = Dto(a),
                    series = Series(d.Samples, 4000),
                    matches,
                    stalls = d.Stalls.Select(x => new { t = x.TsMs, dur = x.DurMs, kind = x.Kind }).ToList(),
                    apps = d.AppRows.Select(x => new { app = x.App, label = AppNames.Label(x.App), x.Bin, x.Bout, isGame = x.App.Equals(d.Row.Exe, StringComparison.OrdinalIgnoreCase) }).ToList(),
                    route,
                    outages = d.Outages.Select(Ev).ToList(),
                };
            }

            case "history":
            {
                long to = Now, from = to - Span(S(p, "range", "24h"));
                var (a, d) = Insights.Range(_mon, from, to);
                object series = d.Samples != null ? Series(d.Samples, 3000) : SeriesMinutes(d.Minutes!, 3000);
                return new
                {
                    from, to, assessment = Dto(a), series,
                    events = _mon.Store.GetEvents(from, to, 300).Select(Ev).ToList(),
                    sessions = _mon.Store.GetSessionsInRange(from, to).Select(s => new { s.Id, s.Game, s.T0, t1 = s.T1 ?? to }).ToList(),
                };
            }

            case "events":
            {
                long to = Now, from = to - Span(S(p, "range", "24h"));
                return _mon.Store.GetEvents(from, to, (int)Math.Clamp(L(p, "limit", 30), 1, 500)).Select(Ev).ToList();
            }

            case "apps":
            {
                long to = Now, from = to - Span(S(p, "range", "24h"));
                return _mon.Store.GetApps(from, to, 80).Select(x => new { app = x.App, label = AppNames.Label(x.App), x.Bin, x.Bout, x.Pin, x.Pout }).ToList();
            }

            case "app.flows":
            {
                long to = Now, from = to - Span(S(p, "range", "24h"));
                return _mon.Store.GetFlows(S(p, "app"), from, to, 40).Select(f =>
                {
                    var info = _mon.Ip.Get(f.Ip);
                    return new { f.Proto, f.Ip, f.Port, f.Bin, f.Bout, place = info?.Place, owner = AppNames.Hosting(info?.Org), host = info?.Host };
                }).ToList();
            }

            case "lookup":
            {
                var ip = S(p, "ip");
                return LookupAsync(ip);
            }

            case "report.create":
            {
                string kind = S(p, "kind", "range");
                string text, name;
                if (kind == "session")
                {
                    long sid = L(p, "id");
                    if (sid == 0) sid = _mon.Store.GetSessions(1).FirstOrDefault()?.Id ?? throw new InvalidOperationException("No game sessions yet. Play a game with LagLens running first.");
                    var row = _mon.Store.GetSession(sid);
                    text = AiReport.ForSession(_mon, sid);
                    name = AiReport.FileName((row?.Game ?? "game") + " session");
                }
                else
                {
                    string range = S(p, "range", "24h");
                    long to = Now, from = to - Span(range);
                    string label = range switch { "1h" => "last hour", "6h" => "last 6 hours", "7d" => "last 7 days", "30d" => "last 30 days", _ => "last 24 hours" };
                    text = AiReport.ForRange(_mon, from, to, label);
                    name = AiReport.FileName(label);
                }
                _lastReport = text; _lastReportName = name;
                return new { name, text, size = System.Text.Encoding.UTF8.GetByteCount(text) };
            }

            case "report.save":
            {
                if (_lastReport.Length == 0) throw new InvalidOperationException("Create a report first.");
                if (B(p, "dialog"))
                {
                    var path = _ui.Invoke(() => _ui.SaveFileDialog(_lastReportName, AppPaths.ReportsDir));
                    if (path == null) return new { path = (string?)null };
                    File.WriteAllText(path, _lastReport);
                    return new { path };
                }
                Directory.CreateDirectory(AppPaths.ReportsDir);
                var target = Path.Combine(AppPaths.ReportsDir, _lastReportName);
                File.WriteAllText(target, _lastReport);
                Elevation.SelectFile(target);
                return new { path = target };
            }

            case "report.copy":
                if (_lastReport.Length == 0) throw new InvalidOperationException("Create a report first.");
                _ui.Invoke(() => { Clipboard.SetText(_lastReport); return 0; });
                return true;

            case "copy":
            {
                var text = S(p, "text");
                _ui.Invoke(() => { Clipboard.SetText(text.Length == 0 ? " " : text); return 0; });
                return true;
            }

            case "open.reports":
                Directory.CreateDirectory(AppPaths.ReportsDir);
                Elevation.OpenFolder(AppPaths.ReportsDir);
                return true;

            case "open.data":
                Elevation.OpenFolder(AppPaths.DataDir);
                return true;

            case "open.url":
                Elevation.OpenUrl(S(p, "url"));
                return true;

            case "route.anchor":
            {
                var r = _mon.AnchorRoute;
                if (r != null && r.Rounds > 0) return new { target = r.Target.ToString(), hops = r.Snapshot() };
                var row = _mon.Store.GetRoute(null);
                return row == null ? null : new { target = row.Target, hops = Hops(row.HopsJson) };
            }

            case "route.refresh":
                _mon.TraceNow();
                return true;

            case "games.list":
                return CustomGames.List();
            case "games.add":
                CustomGames.Add(S(p, "exe"), S(p, "name"));
                return CustomGames.List();
            case "games.remove":
                CustomGames.Remove(S(p, "exe"));
                return CustomGames.List();

            case "settings.set":
                return SetSetting(S(p, "key"), p);

            case "input.live":
                return _mon.Input.Live();
            case "input.motion":
                _mon.Input.Motion(p.GetProperty("t").EnumerateArray().Select(x => x.GetDouble()).ToArray(), p.GetProperty("m").EnumerateArray().Select(x => (int)x.GetDouble()).ToArray());
                return true;
            case "input.reset":
                _mon.Input.Reset();
                return true;
            case "input.compare":
                _mon.Input.Compare(B(p, "value"));
                return true;
            case "input.tests":
                return _mon.Store.GetInputTests(60).Select(x => new { x.ts, x.dev, x.name, x.kind, results = Hops(x.json) }).ToList();

            case "phone.status":
                return PhoneLink.Status();
            case "phone.enable":
                PhoneLink.Enable(B(p, "value"));
                return PhoneLink.Status();
            case "phone.newPin":
                PhoneLink.NewPin();
                return PhoneLink.Status();
            case "phone.remove":
                PhoneLink.Remove(S(p, "id"));
                return PhoneLink.Status();

            case "welcome.done":
                Settings.Current.WelcomeShown = true;
                Settings.Current.Save();
                return true;

            case "data.delete":
                _mon.Store.DeleteAll();
                return true;

            case "app.restartAdmin":
                _ui.Invoke(() => { _ui.RestartElevated(); return 0; });
                return true;

            case "app.uninstall":
                _ui.Invoke(() => { _ui.Uninstall(); return 0; });
                return true;

            case "app.exit":
                _ui.Invoke(() => { _ui.ExitApp(); return 0; });
                return true;

            default:
                throw new InvalidOperationException("Unknown request: " + m);
        }
    }

    async Task<object?> LookupAsync(string ip)
    {
        if (!System.Net.IPAddress.TryParse(ip, out _)) return null;
        var i = await _mon.Ip.LookupAsync(ip, Settings.Current.OnlineLookups).ConfigureAwait(false);
        return new { i.Ip, i.Host, place = i.Place, owner = AppNames.Hosting(i.Org), i.Org };
    }

    object SetSetting(string key, JsonElement p)
    {
        var s = Settings.Current;
        bool on = B(p, "value");
        switch (key)
        {
            case "startWithWindows":
                if (on && !Installer.IsInstalledCopy(Environment.ProcessPath ?? ""))
                    throw new InvalidOperationException("Start with Windows works for the installed copy of LagLens.");
                if (on && !Elevation.IsElevated) throw new InvalidOperationException("Needs administrator rights.");
                bool ok = on ? Autostart.Register(Environment.ProcessPath!) : Autostart.Unregister() || !Autostart.IsRegistered();
                if (!ok) throw new InvalidOperationException("Windows Task Scheduler refused the change.");
                s.StartWithWindows = on;
                break;
            case "notifications": s.Notifications = on; break;
            case "closeDashboardInGame": s.CloseDashboardInGame = on; break;
            case "mode":
            {
                var m = S(p, "value", "standard");
                if (m is not ("light" or "standard" or "detailed")) throw new InvalidOperationException("Unknown mode");
                s.Mode = m;
                break;
            }
            case "onlineLookups": s.OnlineLookups = on; break;
            case "keepDetailDays":
                s.KeepDetailDays = (int)Math.Clamp(L(p, "value", 14), 2, 60);
                break;
            default: throw new InvalidOperationException("Unknown setting " + key);
        }
        s.Save();
        return s;
    }

    // ------------------------------------------------------------------ DTO helpers

    public static double? N(double v) => double.IsNaN(v) || double.IsInfinity(v) ? null : Math.Round(v, 2);
    static double? Rtt(float v) => v >= 0 ? Math.Round(v, 1) : null;

    public static object Point(in Sample s) => new
    {
        t = s.Ts, gw = Rtt(s.Gw), inet = Rtt(s.Inet), game = Rtt(s.Game),
        lg = float.IsNaN(s.Gw) ? 1 : 0, li = float.IsNaN(s.Inet) ? 1 : 0, lm = float.IsNaN(s.Game) ? 1 : 0,
        rx = s.Rx >= 0 ? s.Rx : (long?)null, tx = s.Tx >= 0 ? s.Tx : (long?)null,
        gin = s.GIn, gout = s.GOut, other = s.Other, st = s.Stalls, hi = s.Hitches, off = s.Has(Sample.FOffline) ? 1 : 0,
        game_on = s.Has(Sample.FGame) ? 1 : 0,
        cpu = F(s.Cpu), core = F(s.CpuCore), ram = F(s.Ram), gpu = F(s.Gpu), gtemp = F(s.GpuTemp), fps = F(s.Fps), ftmax = F(s.FtMax),
        stut = s.Stut,
    };

    static double? F(float v) => float.IsNaN(v) ? null : Math.Round(v, 1);

    public static object Metric(MetricResult m) => new
    {
        key = m.Key, title = m.Title, text = m.Text, unit = m.Unit, value = m.Value, grade = m.Grade, gradeLabel = m.GradeLabel,
        should = m.Should, explain = m.Explain, sub = m.Sub, group = m.Group,
    };

    public static object? CauseDto(LagCause? c) => c == null ? null : new { net = c.Net, pc = c.Pc, both = c.Both, seconds = c.Seconds, verdict = c.Verdict, detail = c.Detail };

    static object Dto(Assessment a) => new
    {
        overall = a.Overall, headline = a.Headline, reason = a.Reason,
        metrics = a.Metrics.Select(Metric).ToList(),
        findings = a.Findings.Select(f => new { sev = f.Sev, title = f.Title, detail = f.Detail, fix = f.Fix, evidence = f.Evidence }).ToList(),
        approx = a.Stats.Approx,
        seconds = a.Stats.Seconds,
        pcOverall = a.PcOverall, pcHeadline = a.PcHeadline, pcReason = a.PcReason,
        pcMetrics = a.PcMetrics.Select(Metric).ToList(),
        cause = CauseDto(a.Cause),
        refresh = a.Stats.Refresh,
    };

    static object Ev(EventRow e) => new { e.Id, e.Ts, end = e.End, e.Kind, e.Sev, e.Title, e.Detail };

    static object? Hops(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<JsonElement>(json); } catch { return null; }
    }

    /// <summary>Chart arrays, averaged into buckets so at most <paramref name="maxPoints"/> points are sent.</summary>
    public static object Series(IReadOnlyList<Sample> s, int maxPoints)
    {
        int n = s.Count;
        int b = Math.Max(1, (int)Math.Ceiling(n / (double)maxPoints));
        var t = new List<long>(); var gw = new List<double?>(); var inet = new List<double?>(); var game = new List<double?>();
        var gwMax = new List<double?>(); var inetMax = new List<double?>(); var gameMax = new List<double?>();
        var lg = new List<int>(); var li = new List<int>(); var lm = new List<int>();
        var rx = new List<double?>(); var tx = new List<double?>(); var gin = new List<double?>(); var gout = new List<double?>();
        var other = new List<double?>(); var st = new List<int>(); var hi = new List<int>(); var off = new List<int>(); var gameOn = new List<int>();
        var cpu = new List<double?>(); var ram = new List<double?>(); var gpu = new List<double?>(); var gtemp = new List<double?>();
        var fps = new List<double?>(); var ftmax = new List<double?>(); var stut = new List<int>();
        long prevTs = long.MinValue;
        for (int i = 0; i < n; i += b)
        {
            int end = Math.Min(n, i + b);
            if (prevTs != long.MinValue && s[i].Ts - prevTs > Math.Max(5, 3 * b))
            {
                t.Add(prevTs + 1); gw.Add(null); inet.Add(null); game.Add(null); gwMax.Add(null); inetMax.Add(null); gameMax.Add(null);
                lg.Add(0); li.Add(0); lm.Add(0); rx.Add(null); tx.Add(null); gin.Add(null); gout.Add(null); other.Add(null);
                st.Add(0); hi.Add(0); off.Add(0); gameOn.Add(0);
                cpu.Add(null); ram.Add(null); gpu.Add(null); gtemp.Add(null); fps.Add(null); ftmax.Add(null); stut.Add(0);
            }
            double hc = 0, hr = 0, hg = 0, ht = 0, hf = 0, hfm = double.NaN; int nc = 0, nr = 0, ng2 = 0, nt = 0, nf = 0, cst2 = 0;
            for (int k = i; k < end; k++)
            {
                var x = s[k];
                if (!float.IsNaN(x.Cpu)) { hc += x.Cpu; nc++; }
                if (!float.IsNaN(x.Ram)) { hr += x.Ram; nr++; }
                if (!float.IsNaN(x.Gpu)) { hg += x.Gpu; ng2++; }
                if (!float.IsNaN(x.GpuTemp)) { ht = Math.Max(ht, x.GpuTemp); nt++; }
                if (!float.IsNaN(x.Fps)) { hf += x.Fps; nf++; }
                if (!float.IsNaN(x.FtMax)) hfm = double.IsNaN(hfm) ? x.FtMax : Math.Max(hfm, x.FtMax);
                cst2 += x.Stut;
            }
            cpu.Add(nc > 0 ? Math.Round(hc / nc, 1) : null); ram.Add(nr > 0 ? Math.Round(hr / nr, 1) : null);
            gpu.Add(ng2 > 0 ? Math.Round(hg / ng2, 1) : null); gtemp.Add(nt > 0 ? Math.Round(ht, 1) : null);
            fps.Add(nf > 0 ? Math.Round(hf / nf, 1) : null); ftmax.Add(N(hfm)); stut.Add(cst2);
            double sg = 0, si = 0, sm = 0, mg = double.NaN, mi = double.NaN, mm = double.NaN, srx = 0, stx = 0, sgi = 0, sgo = 0, sot = 0;
            int ng = 0, ni = 0, nm = 0, nio = 0, ngame = 0, cg = 0, ci = 0, cm = 0, cst = 0, chi = 0, coff = 0;
            for (int k = i; k < end; k++)
            {
                var x = s[k];
                if (x.Gw >= 0) { sg += x.Gw; ng++; mg = double.IsNaN(mg) ? x.Gw : Math.Max(mg, x.Gw); } else if (float.IsNaN(x.Gw)) cg++;
                float iv = x.Inet;
                if (iv >= 0) { si += iv; ni++; mi = double.IsNaN(mi) ? iv : Math.Max(mi, iv); } else if (float.IsNaN(iv)) ci++;
                if (x.Game >= 0) { sm += x.Game; nm++; mm = double.IsNaN(mm) ? x.Game : Math.Max(mm, x.Game); } else if (float.IsNaN(x.Game)) cm++;
                if (x.Rx >= 0) { srx += x.Rx; stx += x.Tx; nio++; }
                if (x.Has(Sample.FGame)) { sgi += x.GIn; sgo += x.GOut; sot += x.Other; ngame++; }
                cst += x.Stalls; chi += x.Hitches;
                if (x.Has(Sample.FOffline)) coff++;
            }
            t.Add(s[i].Ts);
            gw.Add(ng > 0 ? Math.Round(sg / ng, 2) : null); inet.Add(ni > 0 ? Math.Round(si / ni, 1) : null); game.Add(nm > 0 ? Math.Round(sm / nm, 1) : null);
            gwMax.Add(N(mg)); inetMax.Add(N(mi)); gameMax.Add(N(mm));
            lg.Add(cg); li.Add(ci); lm.Add(cm);
            rx.Add(nio > 0 ? Math.Round(srx / nio) : null); tx.Add(nio > 0 ? Math.Round(stx / nio) : null);
            gin.Add(ngame > 0 ? Math.Round(sgi / ngame, 1) : null); gout.Add(ngame > 0 ? Math.Round(sgo / ngame, 1) : null);
            other.Add(ngame > 0 ? Math.Round(sot / ngame) : null);
            st.Add(cst); hi.Add(chi); off.Add(coff > 0 ? 1 : 0); gameOn.Add(ngame > 0 ? 1 : 0);
            prevTs = s[end - 1].Ts;
        }
        return new { bucket = b, t, gw, inet, game, gwMax, inetMax, gameMax, lg, li, lm, rx, tx, gin, gout, other, st, hi, off, gameOn, cpu, ram, gpu, gtemp, fps, ftmax, stut };
    }

    static object SeriesMinutes(List<MinuteRow> m, int maxPoints)
    {
        int n = m.Count;
        int b = Math.Max(1, (int)Math.Ceiling(n / (double)maxPoints));
        var t = new List<long>(); var gw = new List<double?>(); var inet = new List<double?>(); var game = new List<double?>();
        var gwMax = new List<double?>(); var inetMax = new List<double?>(); var gameMax = new List<double?>();
        var lg = new List<int>(); var li = new List<int>(); var lm = new List<int>();
        var rx = new List<double?>(); var tx = new List<double?>(); var st = new List<int>(); var hi = new List<int>(); var off = new List<int>();
        var gameOn = new List<int>();
        var cpu = new List<double?>(); var ram = new List<double?>(); var gpu = new List<double?>(); var gtemp = new List<double?>();
        var fps = new List<double?>(); var stut = new List<int>();
        long prev = long.MinValue;
        for (int i = 0; i < n; i += b)
        {
            int end = Math.Min(n, i + b);
            if (prev != long.MinValue && m[i].M - prev > Math.Max(5, 3 * b))
            {
                t.Add((prev + 1) * 60); gw.Add(null); inet.Add(null); game.Add(null); gwMax.Add(null); inetMax.Add(null); gameMax.Add(null);
                lg.Add(0); li.Add(0); lm.Add(0); rx.Add(null); tx.Add(null); st.Add(0); hi.Add(0); off.Add(0); gameOn.Add(0);
                cpu.Add(null); ram.Add(null); gpu.Add(null); gtemp.Add(null); fps.Add(null); stut.Add(0);
            }
            var part = m.GetRange(i, end - i);
            double? WAvg(Func<MinuteRow, double?> f)
            {
                double sum = 0, wsum = 0;
                foreach (var r in part) if (f(r) is double v) { sum += v * r.N; wsum += r.N; }
                return wsum > 0 ? Math.Round(sum / wsum, 1) : null;
            }
            cpu.Add(WAvg(r => r.CpuAvg)); ram.Add(WAvg(r => r.RamAvg)); gpu.Add(WAvg(r => r.GpuAvg));
            gtemp.Add(part.Where(r => r.GTempMax.HasValue).Select(r => r.GTempMax).DefaultIfEmpty(null).Max());
            fps.Add(WAvg(r => r.FpsAvg)); stut.Add(part.Sum(r => r.Stut));
            var w = WindowStats.OfMinutes(part);
            int secs = Math.Max(1, part.Sum(r => r.N));
            t.Add(m[i].M * 60);
            gw.Add(N(w.Gw.Avg)); inet.Add(N(w.Inet.Avg)); game.Add(N(w.Game.Avg));
            gwMax.Add(N(w.Gw.Max)); inetMax.Add(N(w.Inet.Max)); gameMax.Add(N(w.Game.Max));
            lg.Add(w.Gw.Lost); li.Add(part.Sum(r => Math.Min(r.A1Lost, r.A2Lost))); lm.Add(w.Game.Lost);
            rx.Add(Math.Round((double)w.RxTotal / secs)); tx.Add(Math.Round((double)w.TxTotal / secs));
            st.Add(w.Stalls); hi.Add(w.Hitches); off.Add(w.OfflineSeconds > 0 ? 1 : 0); gameOn.Add(part.Any(r => r.Sess.HasValue) ? 1 : 0);
            prev = m[end - 1].M;
        }
        return new { bucket = b * 60, t, gw, inet, game, gwMax, inetMax, gameMax, lg, li, lm, rx, tx, st, hi, off, gameOn, gin = (object?)null, gout = (object?)null, other = (object?)null, cpu, ram, gpu, gtemp, fps, stut };
    }
}

internal interface IUiHost
{
    T Invoke<T>(Func<T> f);
    string? SaveFileDialog(string name, string folder);
    void RestartElevated();
    void Uninstall();
    void ExitApp();
}
