using System.Text.Json;

namespace LagLens;

internal sealed class SessionData
{
    public SessionRow Row = new();
    public List<Sample> Samples = new();
    public List<MatchRow> Matches = new();
    public List<StallRow> Stalls = new();
    public List<EventRow> Outages = new();
    public List<(string label, long bytes)> Apps = new();
    public List<AppRow> AppRows = new();
    public AnalysisContext Context = new();
    public long T0, T1;
    public bool Active;
}

internal sealed class RangeData
{
    public long From, To;
    public List<Sample>? Samples;
    public List<MinuteRow>? Minutes;
    public List<EventRow> Outages = new();
    public AnalysisContext Context = new();
}

internal sealed class NetAtTime
{
    public string Kind = "", Name = "", Desc = "", Gateway = "";
    public long Mbps;
    public string[] Dns = Array.Empty<string>();
    public bool Ipv6;
    public WifiInfo? Wifi;
    public string? IspOrg, IspPlace;
}

/// <summary>Builds assessments for a game session or a time range (shared by the dashboard and the AI report).</summary>
internal static class Insights
{
    public static NetAtTime NetAt(Monitor mon, long ts)
    {
        var n = new NetAtTime();
        string? json = null;
        try { json = mon.Store.LatestNetInfo(ts) ?? mon.Store.LatestNetInfo(); } catch { }
        if (json == null)
        {
            var cur = mon.Net;
            n.Kind = cur.Kind; n.Name = cur.Name; n.Desc = cur.Desc; n.Mbps = cur.SpeedBps / 1_000_000;
            n.Gateway = cur.Gateway?.ToString() ?? ""; n.Dns = cur.Dns.Select(d => d.ToString()).ToArray(); n.Ipv6 = cur.HasIPv6;
            n.Wifi = mon.Wifi; n.IspOrg = mon.Isp?.Org; n.IspPlace = mon.Isp?.Place;
            return n;
        }
        try
        {
            using var doc = JsonDocument.Parse(json);
            var j = doc.RootElement;
            n.Kind = Str(j, "kind"); n.Name = Str(j, "name"); n.Desc = Str(j, "desc"); n.Gateway = Str(j, "gateway");
            n.Mbps = j.TryGetProperty("speedMbps", out var sp) && sp.ValueKind == JsonValueKind.Number ? sp.GetInt64() : 0;
            n.Ipv6 = j.TryGetProperty("ipv6", out var v6) && v6.ValueKind == JsonValueKind.True;
            if (j.TryGetProperty("dns", out var d) && d.ValueKind == JsonValueKind.Array)
                n.Dns = d.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToArray();
            if (j.TryGetProperty("wifi", out var w) && w.ValueKind == JsonValueKind.Object)
            {
                n.Wifi = new WifiInfo
                {
                    Connected = true, Channel = Int(w, "channel"), Phy = Str(w, "phy"), Rssi = Int(w, "rssi"), Quality = Int(w, "quality"),
                    RxMbps = Int(w, "rx"), TxMbps = Int(w, "tx"),
                };
                var band = Str(w, "band");
                n.Wifi.FreqMHz = band == "6 GHz" ? 6000 : band == "5 GHz" ? 5200 : band == "2.4 GHz" ? 2437 : 0;
            }
            if (j.TryGetProperty("isp", out var i) && i.ValueKind == JsonValueKind.Object) { n.IspOrg = Str(i, "org"); n.IspPlace = Str(i, "place"); }
        }
        catch { }
        if (n.IspOrg == null && mon.Isp != null) { n.IspOrg = mon.Isp.Org; n.IspPlace = mon.Isp.Place; }
        return n;
    }

    static string Str(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    static int Int(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;

    static void MergeRing(Monitor mon, List<Sample> list, Func<Sample, bool> keep)
    {
        long last = list.Count > 0 ? list[^1].Ts : long.MinValue;
        foreach (var s in mon.Ring.Last(3600))
            if (s.Ts > last && keep(s)) list.Add(s);
    }

    public static (Assessment? a, SessionData? d) Session(Monitor mon, long id)
    {
        var row = mon.Store.GetSession(id);
        if (row == null) return (null, null);
        var samples = mon.Store.GetSessionSamples(id);
        MergeRing(mon, samples, s => s.Sess == id);
        bool active = mon.Games.Current?.Id == id;
        long t0 = row.T0, t1 = row.T1 ?? (samples.Count > 0 ? samples[^1].Ts : row.T0);
        var matches = mon.Store.GetMatches(id);
        var stalls = mon.Store.GetStalls(t0, t1 + 5).Where(x => x.Sess == id).ToList();
        var outages = mon.Store.GetEvents(t0, t1, 200, "outage%");
        var appRows = mon.Store.GetApps(t0, t1 + 60, 40);
        var apps = appRows
            .Where(a => !a.App.Equals(row.Exe, StringComparison.OrdinalIgnoreCase) && !a.App.Equals("LagLens.exe", StringComparison.OrdinalIgnoreCase))
            .Select(a => (AppNames.Label(a.App), a.Bin + a.Bout)).Where(x => x.Item2 > 0).Take(8).ToList();
        var net = NetAt(mon, t0);
        var liveMatch = active ? mon.Games.Current?.Match : null;
        string pingMode = liveMatch?.PingMode ?? matches
            .GroupBy(m => m.PingMode ?? "server")
            .OrderByDescending(g => g.Sum(m => (m.T1 ?? t1) - m.T0))
            .FirstOrDefault()?.Key ?? "server";
        var info = matches.Select(m => mon.Ip.Get(m.Ip)).FirstOrDefault(i => i != null);
        var ctx = new AnalysisContext
        {
            ConnKind = net.Kind, LinkMbps = net.Mbps, Wifi = net.Wifi, GameMode = true, GameName = row.Game, PingMode = pingMode,
            ServerPlace = info?.Place, ServerOwner = AppNames.Hosting(info?.Org), OtherApps = apps, Outages = outages,
            StallRows = stalls, Samples = samples, DnsServers = net.Dns.ToList(),
        };
        var w = WindowStats.Of(samples);
        var a = Grades.Assess(w, ctx);
        return (a, new SessionData
        {
            Row = row, Samples = samples, Matches = matches, Stalls = stalls, Outages = outages, Apps = apps, AppRows = appRows,
            Context = ctx, T0 = t0, T1 = t1, Active = active,
        });
    }

    public static (Assessment a, RangeData d) Range(Monitor mon, long from, long to)
    {
        var d = new RangeData { From = from, To = to };
        WindowStats w;
        if (to - from <= 48 * 3600)
        {
            d.Samples = mon.Store.GetSamples(from, to);
            MergeRing(mon, d.Samples, s => s.Ts >= from && s.Ts <= to);
            w = WindowStats.Of(d.Samples);
        }
        else
        {
            d.Minutes = mon.Store.GetMinutes(from / 60, to / 60);
            w = WindowStats.OfMinutes(d.Minutes);
        }
        d.Outages = mon.Store.GetEvents(from, to, 500, "outage%");
        var net = NetAt(mon, to);
        d.Context = new AnalysisContext
        {
            ConnKind = net.Kind, LinkMbps = net.Mbps, Wifi = net.Wifi, Outages = d.Outages, Samples = d.Samples,
            DnsServers = net.Dns.ToList(),
        };
        if (to - from >= 3 * 86400) d.Context.EveningExtraMs = Evening(d.Minutes ?? mon.Store.GetMinutes(from / 60, to / 60));
        return (Grades.Assess(w, d.Context), d);
    }

    /// <summary>Average internet ping 18:00–24:00 minus 08:00–18:00 (local time).</summary>
    static double Evening(List<MinuteRow> m)
    {
        double es = 0, ds = 0; int en = 0, dn = 0;
        foreach (var r in m)
        {
            if (!r.InAvg.HasValue) continue;
            int h = Fmt.Local(r.M * 60).Hour;
            if (h >= 18) { es += r.InAvg.Value; en++; }
            else if (h >= 8) { ds += r.InAvg.Value; dn++; }
        }
        return en >= 120 && dn >= 120 ? es / en - ds / dn : double.NaN;
    }

    public static string SummaryJson(Assessment a)
    {
        string? T(string key) => a.Metrics.FirstOrDefault(m => m.Key == key)?.Text;
        return JsonSerializer.Serialize(new
        {
            grade = a.Overall, headline = a.Headline, reason = a.Reason,
            ping = T("gamePing") ?? T("inetPing"), loss = T("loss"), jitter = T("jitter"), freezes = T("freezes"), hitches = T("hitches"),
        });
    }
}
