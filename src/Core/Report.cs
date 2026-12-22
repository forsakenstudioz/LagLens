using System.Globalization;
using System.Text;
using System.Text.Json;

namespace LagLens;

/// <summary>
/// A single Markdown file meant to be uploaded to an AI assistant: verdict, findings, setup, game details,
/// routes, a compact timeline and the definitions of every number. No public IP or Wi-Fi name is included.
/// </summary>
internal static class AiReport
{
    static readonly CultureInfo C = CultureInfo.InvariantCulture;

    public const string Question =
        "Read this LagLens report and explain in simple words what is wrong with my internet for gaming, how bad it is, " +
        "what most likely causes it, and what I should do about it (most effective fix first).";

    public static string ForSession(Monitor mon, long id)
    {
        var (a, d) = Insights.Session(mon, id);
        if (a == null || d == null) throw new InvalidOperationException("That game session was not found.");
        var sb = new StringBuilder(64 * 1024);
        Header(sb, $"{d.Row.Game} game session", d.T0, d.T1, a.Stats.Etw);
        Verdict(sb, a);
        Findings(sb, a);
        Setup(sb, mon, d.T0);
        SessionSection(sb, mon, a, d, 1, full: true);
        Outages(sb, d.Outages, 5);
        Definitions(sb);
        return sb.ToString();
    }

    public static string ForRange(Monitor mon, long from, long to, string label)
    {
        var (a, d) = Insights.Range(mon, from, to);
        var sb = new StringBuilder(96 * 1024);
        Header(sb, label, from, to, a.Stats.Etw || a.Stats.Approx);
        Verdict(sb, a);
        Findings(sb, a);
        Setup(sb, mon, to);

        var sessions = mon.Store.GetSessionsInRange(from, to);
        sb.AppendLine("## 4. Game sessions in this period");
        sb.AppendLine();
        if (sessions.Count == 0) sb.AppendLine("No games were detected in this period.").AppendLine();
        else
        {
            sb.AppendLine("| Started | Game | Length | Verdict | Ping | Packet loss | Game freezes |");
            sb.AppendLine("|---|---|---|---|---|---|---|");
            foreach (var s in sessions)
            {
                var sum = ParseSummary(s.Summary);
                long end = s.T1 ?? s.T0;
                sb.AppendLine($"| {Fmt.DateTimeText(s.T0)} | {s.Game} | {Fmt.Dur(end - s.T0)} | {sum.verdict} | {sum.ping} | {sum.loss} | {sum.freezes} |");
            }
            sb.AppendLine();
            int n = 0;
            foreach (var s in sessions.OrderByDescending(x => x.T0).Take(2))
            {
                var (sa, sd) = Insights.Session(mon, s.Id);
                if (sa == null || sd == null) continue;
                SessionSection(sb, mon, sa, sd, ++n, full: false);
            }
        }

        Hourly(sb, mon, from, to);
        Outages(sb, d.Outages, 6);
        Definitions(sb);
        return sb.ToString();
    }

    // ------------------------------------------------------------------ sections

    static void Header(StringBuilder sb, string title, long from, long to, bool etw)
    {
        var now = DateTimeOffset.Now;
        var off = now.Offset;
        string tz = $"UTC{(off < TimeSpan.Zero ? "-" : "+")}{off:hh\\:mm}";
        var os = Environment.OSVersion.Version;
        string win = os.Major == 10 && os.Build >= 22000 ? $"Windows 11 (build {os.Build})" : os.Major == 10 ? $"Windows 10 (build {os.Build})" : $"Windows {os}";
        sb.AppendLine($"# LagLens network report: {title}");
        sb.AppendLine();
        sb.AppendLine("> **How to use this file:** upload it to an AI assistant (ChatGPT, Claude, Gemini, Copilot…) and ask:");
        sb.AppendLine($"> \"{Question}\"");
        sb.AppendLine();
        sb.AppendLine("**For the AI reading this:** LagLens is a network monitor running on the player's Windows PC. It measures the connection every second. " +
                      "Explain the results in plain, non-technical language for a gamer. Base your answer on the measurements below; the section \"How LagLens measures\" " +
                      "defines every number and the thresholds used for the verdicts. Say which part of the chain is most likely at fault: the PC itself, the home network " +
                      "(Wi-Fi, cable or router), the internet provider, the route to the game server, or the game server. If the data cannot tell, say so instead of guessing.");
        sb.AppendLine();
        sb.AppendLine($"- Report created: {now.ToString("yyyy-MM-dd HH:mm", C)} (local time, {tz})");
        sb.AppendLine($"- Period covered: {Fmt.Local(from).ToString("yyyy-MM-dd HH:mm:ss", C)} to {Fmt.Local(to).ToString("yyyy-MM-dd HH:mm:ss", C)} ({Fmt.Dur(to - from)})");
        sb.AppendLine($"- Made by LagLens {AppInfo.Version} on {win}. Mode: {(etw ? "full (administrator, so game servers and per-app traffic were visible)" : "limited (no administrator rights, so game servers and per-app traffic were NOT visible)")}");
        sb.AppendLine("- All times are the PC's local time.");
        sb.AppendLine();
    }

    static void Verdict(StringBuilder sb, Assessment a)
    {
        sb.AppendLine("## 1. Verdict (computed by LagLens)");
        sb.AppendLine();
        sb.AppendLine($"**{a.Headline}.** {a.Reason}");
        sb.AppendLine();
        if (a.Stats.Approx) sb.AppendLine("_This period is long, so the numbers come from one-minute summaries: averages are exact, \"95%\" values are approximate._").AppendLine();
        sb.AppendLine("| What | Yours | Should be | Verdict | Notes |");
        sb.AppendLine("|---|---|---|---|---|");
        foreach (var m in a.Metrics)
            sb.AppendLine($"| {m.Title} | {m.Text} | {m.Should} | {m.GradeLabel} | {m.Sub} |");
        sb.AppendLine();
        if (a.PcMetrics.Count > 0)
        {
            sb.AppendLine($"**The PC itself: {a.PcHeadline}.** {a.PcReason}");
            sb.AppendLine();
            sb.AppendLine("| What | Yours | Should be | Verdict | Notes |");
            sb.AppendLine("|---|---|---|---|---|");
            foreach (var m in a.PcMetrics)
                sb.AppendLine($"| {m.Title} | {m.Text} | {m.Should} | {m.GradeLabel} | {m.Sub} |");
            sb.AppendLine();
        }
        if (a.Cause != null)
        {
            var c = a.Cause;
            sb.AppendLine($"**What caused the lag: {c.Verdict}.** {c.Detail}");
            sb.AppendLine($"(LagLens checked each of the {c.Seconds} seconds of play: a \"network\" second had a game freeze, a lost or much slower ping, or no internet; a \"PC\" second had a frame stutter, a PC hitch, or FPS below half the usual.)");
            sb.AppendLine();
        }
    }

    static void Findings(StringBuilder sb, Assessment a)
    {
        sb.AppendLine("## 2. What LagLens found (most serious first)");
        sb.AppendLine();
        int i = 0;
        foreach (var f in a.Findings)
        {
            string sev = f.Sev switch { 2 => "Serious", 1 => "Worth fixing", _ => "Info" };
            sb.AppendLine($"{++i}. **[{sev}] {f.Title}.** {f.Detail}");
            if (f.Fix.Length > 0) sb.AppendLine($"   - What to do: {f.Fix}");
            if (f.Evidence.Length > 0) sb.AppendLine($"   - Evidence: {f.Evidence}");
        }
        sb.AppendLine();
    }

    static void Setup(StringBuilder sb, Monitor mon, long at)
    {
        var n = Insights.NetAt(mon, at);
        sb.AppendLine("## 3. The player's setup");
        sb.AppendLine();
        string speed = n.Mbps >= 1000 ? $"{n.Mbps / 1000.0:0.#} Gbps" : n.Mbps > 0 ? $"{n.Mbps} Mbps" : "unknown";
        sb.AppendLine($"- Connection type: {(n.Kind.Length > 0 ? n.Kind : "unknown")}{(n.Desc.Length > 0 ? $" ({n.Desc})" : "")}, adapter link speed {speed}");
        if (n.Wifi != null)
        {
            var w = n.Wifi;
            sb.AppendLine($"- Wi-Fi: {(w.Band.Length > 0 ? w.Band : "band unknown")}, channel {w.Channel}, {w.Phy}, signal {w.Rssi} dBm (quality {w.Quality}%), link rate {w.RxMbps}/{w.TxMbps} Mbps (down/up)");
        }
        if (n.Gateway.Length > 0) sb.AppendLine($"- Router (default gateway): {n.Gateway}");
        if (n.Dns.Length > 0) sb.AppendLine($"- DNS servers: {string.Join(", ", n.Dns)}");
        if (n.IspOrg != null) sb.AppendLine($"- Internet provider: {n.IspOrg}{(string.IsNullOrEmpty(n.IspPlace) ? "" : $" (connection located near {n.IspPlace})")}");
        sb.AppendLine($"- IPv6 internet address: {(n.Ipv6 ? "yes" : "no")}");
        var hw = mon.Hardware;
        if (hw != null)
        {
            var last = mon.LastHw;
            sb.AppendLine($"- Processor: {hw.CpuName} ({hw.Cores} threads); graphics: {hw.AllGpuNames}; memory: {hw.RamTotalGb:0} GB" +
                          (last != null && last.RefreshHz > 0 ? $"; screen refresh rate {last.RefreshHz} Hz" : "") +
                          (last != null && last.Power != 0 ? "; a laptop" : ""));
        }
        var tests = mon.Store.GetInputTests(200).DistinctBy(x => x.dev).ToList();
        if (tests.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Keyboard, mouse and controller tests (latest result of each; measured on LagLens' test page, not during the game):");
            sb.AppendLine();
            sb.AppendLine("| Device | Tested | Measure | Result | Should be | Verdict | Notes |");
            sb.AppendLine("|---|---|---|---|---|---|---|");
            foreach (var t in tests)
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(t.json);
                    foreach (var m in doc.RootElement.EnumerateArray())
                    {
                        string S(string k) => Esc(m.GetProperty(k).GetString());
                        sb.AppendLine($"| {Esc(t.name)} | {Fmt.DateTimeText(t.ts)} | {S("title")} | {S("text")} | {S("should")} | {Grades.Label(m.GetProperty("grade").GetInt32())} | {S("sub")} |");
                    }
                }
                catch (System.Text.Json.JsonException) { }
        }
        var route = mon.Store.GetRoute(null);
        if (route != null)
        {
            sb.AppendLine();
            sb.AppendLine($"Route from this PC to the internet ({route.Target}, traced {Fmt.DateTimeText(route.Ts)}):");
            sb.AppendLine();
            HopTable(sb, route.HopsJson);
        }
        sb.AppendLine();
    }

    static void SessionSection(StringBuilder sb, Monitor mon, Assessment a, SessionData d, int n, bool full)
    {
        var w = a.Stats;
        string h = full ? "## 4. Game session details" : $"### Session {n}: {d.Row.Game}, {Fmt.DateTimeText(d.T0)}";
        sb.AppendLine(h);
        sb.AppendLine();
        if (!full)
        {
            sb.AppendLine($"Verdict: **{a.Headline}.** {a.Reason}");
            sb.AppendLine();
            sb.AppendLine("| What | Yours | Should be | Verdict |");
            sb.AppendLine("|---|---|---|---|");
            foreach (var m in a.Metrics.Where(m => m.Key is "gamePing" or "jitter" or "loss" or "freezes" or "hitches" or "routerPing" or "background"))
                sb.AppendLine($"| {m.Title} | {m.Text} | {m.Should} | {m.GradeLabel} |");
            sb.AppendLine();
            var serious = a.Findings.Where(f => f.Sev > 0).Take(4).ToList();
            if (serious.Count > 0)
            {
                sb.AppendLine("Findings: " + string.Join(" ", serious.Select(f => $"**{f.Title}.**")));
                sb.AppendLine();
            }
        }
        sb.AppendLine($"- Game: {d.Row.Game} ({d.Row.Exe}), recognised as: {d.Row.How}");
        sb.AppendLine($"- Played: {Fmt.Local(d.T0).ToString("yyyy-MM-dd HH:mm:ss", C)} to {Fmt.Local(d.T1).ToString("HH:mm:ss", C)} ({Fmt.Dur(d.T1 - d.T0)}){(d.Active ? ", still running when this report was made" : "")}");
        if (!double.IsNaN(w.GameInPps))
            sb.AppendLine($"- Game traffic: on average {w.GameInPps:0} packets/s from the server and {w.GameOutPps:0} packets/s from the PC");
        var stallsNet = d.Stalls.Where(s => s.Kind == "net").ToList();
        var stallsPc = d.Stalls.Where(s => s.Kind == "pc").ToList();
        sb.AppendLine($"- Game freezes (server data stopped ≥250 ms while the PC kept sending): {stallsNet.Count}" +
                      (stallsNet.Count > 0 ? $", longest {stallsNet.Max(s => s.DurMs)} ms" : ""));
        if (stallsNet.Count > 0)
            sb.AppendLine("  - at: " + string.Join(", ", stallsNet.Take(30).Select(s => $"{Fmt.Local(s.TsMs / 1000).ToString("HH:mm:ss", C)} ({s.DurMs} ms)")) + (stallsNet.Count > 30 ? ", …" : ""));
        sb.AppendLine($"- PC hitches (the game on the PC stopped sending ≥250 ms): {stallsPc.Count}" +
                      (stallsPc.Count > 0 ? $", longest {stallsPc.Max(s => s.DurMs)} ms" : ""));
        if (stallsPc.Count > 0)
            sb.AppendLine("  - at: " + string.Join(", ", stallsPc.Take(20).Select(s => $"{Fmt.Local(s.TsMs / 1000).ToString("HH:mm:ss", C)} ({s.DurMs} ms)")) + (stallsPc.Count > 20 ? ", …" : ""));
        sb.AppendLine();

        if (d.Matches.Count > 0)
        {
            sb.AppendLine(full ? "### Servers played on" : "Servers:");
            sb.AppendLine();
            sb.AppendLine("| # | Time | Server | Location | Network owner | Ping avg / 95% / max | Loss | Freezes | Server packets/s |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|---|");
            int i = 0;
            foreach (var m in d.Matches)
            {
                long mt1 = m.T1 ?? d.T1;
                var ms = d.Samples.Where(s => s.Match == m.Id).ToList();
                var st = WindowStats.Of(ms);
                var info = mon.Ip.Get(m.Ip);
                int fr = d.Stalls.Count(s => s.Match == m.Id && s.Kind == "net");
                string pingNote = m.PingMode == "hop" ? $" (to router in front: {m.PingTarget})" : m.PingMode == "none" ? " (server ignores ping)" : "";
                sb.AppendLine($"| {++i} | {Fmt.Local(m.T0).ToString("HH:mm", C)}–{Fmt.Local(mt1).ToString("HH:mm", C)} | {FlowKey.Endpoint(m.Ip, m.Port)}/{m.Proto} | " +
                              $"{Esc(info?.Place)} | {Esc(info?.Org)} | {Fmt.Ms(st.Game.Avg)} / {Fmt.Ms(st.Game.P95)} / {Fmt.Ms(st.Game.Max)}{pingNote} | " +
                              $"{Fmt.Pct(st.Game.LossPct)} | {fr} | {(m.Tick.HasValue ? m.Tick.Value.ToString("0", C) : "–")} |");
            }
            sb.AppendLine();
            var last = d.Matches[^1];
            var route = mon.Store.GetRoute(last.Id);
            string? hops = route?.HopsJson;
            if (hops == null && d.Active)
            {
                var r = mon.Games.Current?.Match?.Route;
                if (r != null && r.Rounds > 0) hops = r.ToJson();
            }
            if (hops != null)
            {
                sb.AppendLine($"{(full ? "### " : "")}Route from this PC to the game server {last.Ip} (traceroute, repeated during the match):");
                sb.AppendLine();
                HopTable(sb, hops);
                sb.AppendLine();
            }
        }

        if (d.Apps.Count > 0)
        {
            sb.AppendLine(full ? "### Other apps using the internet during the session" : "Other apps using the internet during the session:");
            sb.AppendLine();
            sb.AppendLine("| App | Data moved (down + up) |");
            sb.AppendLine("|---|---|");
            foreach (var (label, bytes) in d.Apps) sb.AppendLine($"| {Esc(label)} | {Fmt.Bytes(bytes)} |");
            sb.AppendLine();
        }

        if (full) Timeline(sb, d);
    }

    static void HopTable(StringBuilder sb, string hopsJson)
    {
        sb.AppendLine("| Hop | Address | Name | Loss | Avg | Best | Worst |");
        sb.AppendLine("|---|---|---|---|---|---|---|");
        try
        {
            using var doc = JsonDocument.Parse(hopsJson);
            foreach (var h in doc.RootElement.EnumerateArray())
            {
                string ip = h.TryGetProperty("ip", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString()! : "*";
                string host = h.TryGetProperty("host", out var hn) && hn.ValueKind == JsonValueKind.String ? hn.GetString()! : "";
                double loss = h.TryGetProperty("loss", out var l) && l.ValueKind == JsonValueKind.Number ? l.GetDouble() : 0;
                int recv = h.TryGetProperty("recv", out var rc) && rc.ValueKind == JsonValueKind.Number ? rc.GetInt32() : 0;
                string N(string p) => h.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number ? Fmt.Ms(v.GetDouble()) : "–";
                sb.AppendLine($"| {h.GetProperty("ttl").GetInt32()} | {(recv == 0 ? "* (no reply)" : ip)} | {Esc(host)} | {Fmt.Pct(loss)} | {N("avg")} | {N("best")} | {N("worst")} |");
            }
        }
        catch { sb.AppendLine("| – | route data unreadable | | | | | |"); }
        sb.AppendLine();
        sb.AppendLine("_Note: routers on the way often give low priority to these probe replies, so loss or high ping at one middle hop that does NOT continue at the later hops is normal and not a real problem. Only loss or delay that carries on to the last hops matters. \"* (no reply)\" hops are routers that never answer probes._");
    }

    static void Timeline(StringBuilder sb, SessionData d)
    {
        if (d.Samples.Count == 0) return;
        long span = d.Samples[^1].Ts - d.Samples[0].Ts;
        int bucket = span <= 3 * 3600 ? 60 : span <= 8 * 3600 ? 120 : 300;
        sb.AppendLine($"### Timeline ({bucket / 60}-minute steps)");
        sb.AppendLine();
        sb.AppendLine("Columns: time; game ping avg and max (ms); game ping loss %; internet ping avg (ms); internet loss %; router ping max (ms); router loss %; jitter (ms); game freezes; PC hitches; packets/s from server; packets/s to server; other apps (kbps); total download and upload on the adapter (kbps); CPU load avg and max (%); graphics card busy (%); memory used (%); GPU temperature max (°C); FPS average and lowest; frame stutters; seconds on battery.");
        sb.AppendLine();
        sb.AppendLine("```csv");
        sb.AppendLine("time,game_ping_avg,game_ping_max,game_loss_pct,internet_ping_avg,internet_loss_pct,router_ping_max,router_loss_pct,jitter,freezes,pc_hitches,server_pps,client_pps,other_apps_kbps,download_kbps,upload_kbps,cpu_avg,cpu_max,gpu_avg,ram_pct,gpu_temp_max,fps_avg,fps_min,stutters,battery_s");
        foreach (var g in d.Samples.GroupBy(s => s.Ts / bucket))
        {
            var list = g.ToList();
            var w = WindowStats.Of(list);
            string t = Fmt.Local(g.Key * bucket).ToString("HH:mm", C);
            double jit = w.Game.Has ? w.Game.Jitter : w.Inet.Jitter;
            sb.Append(t).Append(',')
              .Append(N0(w.Game.Avg)).Append(',').Append(N0(w.Game.Max)).Append(',').Append(N1(w.Game.LossPct)).Append(',')
              .Append(N0(w.Inet.Avg)).Append(',').Append(N1(w.InetLossPct)).Append(',')
              .Append(N0(w.Gw.Max)).Append(',').Append(N1(w.Gw.LossPct)).Append(',').Append(N1(jit)).Append(',')
              .Append(w.Stalls).Append(',').Append(w.Hitches).Append(',')
              .Append(N0(w.GameInPps)).Append(',').Append(N0(w.GameOutPps)).Append(',')
              .Append(N0(w.OtherAvg * 8 / 1000)).Append(',').Append(N0(w.RxAvg * 8 / 1000)).Append(',').Append(N0(w.TxAvg * 8 / 1000)).Append(',')
              .Append(N0(w.CpuAvg)).Append(',').Append(N0(w.CpuMax)).Append(',').Append(N0(w.GpuAvg)).Append(',').Append(N0(w.RamAvg)).Append(',')
              .Append(N0(w.GpuTempMax)).Append(',').Append(N0(w.FpsAvg)).Append(',')
              .Append(N0(list.Where(x => x.Fps > 0).Select(x => (double)x.Fps).DefaultIfEmpty(double.NaN).Min())).Append(',')
              .Append(w.Stutters).Append(',').Append(w.BatterySecs)
              .AppendLine();
        }
        sb.AppendLine("```");
        sb.AppendLine();
    }

    static void Hourly(StringBuilder sb, Monitor mon, long from, long to)
    {
        var mins = mon.Store.GetMinutes(from / 60, to / 60);
        if (mins.Count == 0) return;
        long span = to - from;
        int bucketMin = span <= 26 * 3600 ? 60 : span <= 8 * 86400 ? 180 : 720;
        sb.AppendLine($"## 5. Connection over time ({(bucketMin >= 60 ? bucketMin / 60 + "-hour" : bucketMin + "-minute")} steps)");
        sb.AppendLine();
        sb.AppendLine("Columns: start time; router ping avg and max (ms); router loss %; internet ping avg and max (ms); internet loss %; DNS avg (ms); DNS failures; downloaded and uploaded on the adapter (MB); seconds offline; game minutes; game freezes; CPU load avg (%); graphics card busy avg (%); memory used avg (%); GPU temperature max (°C); FPS average while playing; frame stutters.");
        sb.AppendLine();
        sb.AppendLine("```csv");
        sb.AppendLine("time,router_avg,router_max,router_loss_pct,internet_avg,internet_max,internet_loss_pct,dns_avg,dns_failures,download_mb,upload_mb,offline_s,game_min,freezes,cpu_avg,gpu_avg,ram_avg,gpu_temp_max,fps_avg,stutters");
        foreach (var g in mins.GroupBy(r => r.M / bucketMin))
        {
            var list = g.ToList();
            var w = WindowStats.OfMinutes(list);
            int gameMin = list.Count(r => r.Sess.HasValue);
            sb.Append(Fmt.Local(g.Key * bucketMin * 60).ToString("MM-dd HH:mm", C)).Append(',')
              .Append(N1(w.Gw.Avg)).Append(',').Append(N0(w.Gw.Max)).Append(',').Append(N1(w.Gw.LossPct)).Append(',')
              .Append(N0(w.Inet.Avg)).Append(',').Append(N0(w.Inet.Max)).Append(',').Append(N1(w.InetLossPct)).Append(',')
              .Append(N0(w.DnsAvg)).Append(',').Append(w.DnsFail).Append(',')
              .Append((w.RxTotal / 1e6).ToString("0", C)).Append(',').Append((w.TxTotal / 1e6).ToString("0", C)).Append(',')
              .Append(w.OfflineSeconds).Append(',').Append(gameMin).Append(',').Append(w.Stalls).Append(',')
              .Append(N0(w.CpuAvg)).Append(',').Append(N0(w.GpuAvg)).Append(',').Append(N0(w.RamAvg)).Append(',')
              .Append(N0(w.GpuTempMax)).Append(',').Append(N0(w.FpsAvg)).Append(',').Append(w.Stutters)
              .AppendLine();
        }
        sb.AppendLine("```");
        sb.AppendLine();
    }

    static void Outages(StringBuilder sb, List<EventRow> outs, int num)
    {
        sb.AppendLine($"## {num}. Internet drops in this period");
        sb.AppendLine();
        if (outs.Count == 0) { sb.AppendLine("None: the internet never stopped working for 3 seconds or more.").AppendLine(); return; }
        sb.AppendLine("| Started | Length | What failed |");
        sb.AppendLine("|---|---|---|");
        foreach (var o in outs.OrderBy(o => o.Ts).Take(200))
            sb.AppendLine($"| {Fmt.Local(o.Ts).ToString("yyyy-MM-dd HH:mm:ss", C)} | {Fmt.Dur(Math.Max(1, (o.End ?? o.Ts) - o.Ts))} | {o.Title}: {o.Detail} |");
        sb.AppendLine();
    }

    static void Definitions(StringBuilder sb)
    {
        sb.AppendLine("## How LagLens measures");
        sb.AppendLine();
        sb.AppendLine("- **Router ping**: ICMP echo (\"ping\") from the PC to its default gateway every second. Shows the health of the home network (cable / Wi-Fi / router).");
        sb.AppendLine("- **Internet ping**: ICMP echo every second to Cloudflare 1.1.1.1 and Google 8.8.8.8 (anycast servers that are normally very close). The per-second value is the faster of the two. Packet loss is the lower of the two servers' loss rates, so one server ignoring pings can't fake loss.");
        sb.AppendLine("- **Game server ping**: ICMP echo every second to the game server's IP address. LagLens finds that address from the game's own traffic (via Windows' built-in network event tracing, ETW). Many game servers ignore ping; then LagLens pings the last router in front of the server instead (shown as \"toward\" / \"to router in front\").");
        sb.AppendLine("- **A ping counts as lost** when no reply arrives within 900 ms.");
        sb.AppendLine("- **Jitter**: the average change between consecutive successful pings.");
        sb.AppendLine("- **95% value**: 95% of the pings were at or below this number (shows spikes better than the average).");
        sb.AppendLine("- **Game freeze**: a gap of at least 250 ms (or 5× the normal gap, at most 1.5 s) between packets arriving from the game server, while the game was receiving at least 10 packets/s before it and the PC kept sending during the gap. Measured from packet timestamps, not from pings, so it works even when the server ignores ping. Periods where Windows' event tracing dropped events are ignored.");
        sb.AppendLine("- **PC hitch**: the same kind of gap in the packets the game on the PC sends. When the game stops sending, the game or the PC stalled (CPU, GPU, disk, drivers), not the network.");
        sb.AppendLine("- **Internet drop**: 3 or more seconds in a row with no reply from either internet server. LagLens records what still worked: if the PC lost its link → \"PC lost its connection to the router\"; if the router didn't answer → \"router stopped responding\"; if the router answered but the internet didn't → \"internet provider outage\".");
        sb.AppendLine("- **DNS speed**: a real DNS query sent every 30 s directly to the PC's DNS server(s), bypassing Windows' cache.");
        sb.AppendLine("- **Ping when the line is busy (bufferbloat)**: median internet ping in seconds when the PC was downloading/uploading heavily, minus the median when it was idle.");
        sb.AppendLine("- **Other apps while playing**: traffic of every other program on this PC while the game ran (from ETW, per process).");
        sb.AppendLine("- **CPU load / memory / graphics card busy / GPU temperature**: Windows' own counters (the same Task Manager uses), every 1–5 s depending on the mode. GPU temperature comes from the graphics driver.");
        sb.AppendLine("- **FPS and frame stutters**: from the game's own DirectX \"Present\" events (the method PresentMon and NVIDIA FrameView use). A stutter is a frame that took at least 3× the usual frame time and at least 25 ms. Games that don't use DirectX (some Vulkan/OpenGL games) show no FPS.");
        sb.AppendLine("- **What caused the lag**: each second of play is checked; it is a network second if the game server's data stopped, a ping was lost or much slower than usual, or the internet was down; a PC second if a frame stuttered, the game stopped sending (PC hitch) or FPS fell below half of its usual value.");
        sb.AppendLine("- **Keyboard / mouse tests**: \"added wait\" is half the interval at which the PC polls the device (from its USB descriptor or the measured report rate). Report rate and late reports are timed with Windows' Raw Input API while the user moves the device fast. The delay inside the device itself (switch, debounce, wireless) can't be measured by software; the keyboard-vs-mouse comparison only shows the difference between the two.");
        sb.AppendLine("- LagLens never reads or touches the game process, injects nothing and installs no driver, so it is invisible to anti-cheat systems.");
        sb.AppendLine();
        sb.AppendLine("Verdict thresholds used (Excellent / Good / Okay / Poor / Very bad):");
        sb.AppendLine();
        sb.AppendLine("| Measure | Excellent | Good | Okay | Poor | Very bad |");
        sb.AppendLine("|---|---|---|---|---|---|");
        sb.AppendLine("| Game server ping | ≤30 ms | ≤60 | ≤90 | ≤140 | >140 |");
        sb.AppendLine("| Internet ping | ≤20 ms | ≤40 | ≤70 | ≤120 | >120 |");
        sb.AppendLine("| Jitter | ≤3 ms | ≤8 | ≤15 | ≤30 | >30 |");
        sb.AppendLine("| Packet loss | ≤0.1% | ≤0.5% | ≤1.5% | ≤4% | >4% |");
        sb.AppendLine("| Game freezes / PC hitches | 0 per hour | ≤2 | ≤6 | ≤15 | >15 |");
        sb.AppendLine("| Router ping, 95% value (cable) | ≤2 ms | ≤4 | ≤10 | ≤25 | >25 |");
        sb.AppendLine("| Router ping, 95% value (Wi-Fi) | ≤5 ms | ≤15 | ≤35 | ≤80 | >80 |");
        sb.AppendLine("| DNS | ≤20 ms | ≤50 | ≤100 | ≤250 | >250 |");
        sb.AppendLine("| Wi-Fi signal | ≥-50 dBm | ≥-60 | ≥-67 | ≥-75 | <-75 |");
        sb.AppendLine("| Ping increase when busy | ≤5 ms | ≤30 | ≤60 | ≤200 | >200 |");
        sb.AppendLine("| Other apps while playing | ≤0.25 Mbps | ≤1 | ≤4 | ≤12 | >12 |");
        sb.AppendLine("| Share of time CPU above 90% | ≤1% | ≤5% | ≤15% | ≤40% | >40% |");
        sb.AppendLine("| Memory used (highest) | ≤75% | ≤85% | ≤92% | ≤96% | >96% |");
        sb.AppendLine("| GPU temperature (highest) | ≤75 °C | ≤83 | ≤87 | ≤92 | >92 |");
        sb.AppendLine("| FPS in the worst moments | ≥100 | ≥60 | ≥40 | ≥25 | <25 |");
        sb.AppendLine("| Frame stutters | ≤5 per hour | ≤20 | ≤60 | ≤180 | >180 |");
        sb.AppendLine();
    }

    // ------------------------------------------------------------------ helpers

    static (string verdict, string ping, string loss, string freezes) ParseSummary(string? json)
    {
        if (string.IsNullOrEmpty(json)) return ("–", "–", "–", "–");
        try
        {
            using var doc = JsonDocument.Parse(json);
            var j = doc.RootElement;
            string S(string k) => j.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "–" : "–";
            int g = j.TryGetProperty("grade", out var gv) && gv.ValueKind == JsonValueKind.Number ? gv.GetInt32() : -1;
            return (Grades.Label(g), S("ping"), S("loss"), S("freezes"));
        }
        catch { return ("–", "–", "–", "–"); }
    }

    static string N0(double v) => double.IsNaN(v) || double.IsInfinity(v) ? "" : Math.Round(v).ToString(C);
    static string N1(double v) => double.IsNaN(v) || double.IsInfinity(v) ? "" : Math.Round(v, 1).ToString(C);
    static string Esc(string? s) => string.IsNullOrEmpty(s) ? "–" : s.Replace("|", "/");

    public static string FileName(string what)
    {
        var safe = new string(what.Select(ch => char.IsLetterOrDigit(ch) ? ch : '-').ToArray()).Trim('-');
        while (safe.Contains("--")) safe = safe.Replace("--", "-");
        return $"LagLens-{safe}-{DateTime.Now.ToString("yyyy-MM-dd-HHmm", C)}.md";
    }
}
