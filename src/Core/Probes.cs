using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace LagLens;

/// <summary>ICMP echo (the same thing the "ping" command does), with a pool of reusable Ping objects.</summary>
internal sealed class Pinger
{
    static readonly byte[] Payload = Encoding.ASCII.GetBytes("LagLens-ping-probe-32-bytes-data");
    static readonly PingOptions Normal = new(128, true);
    readonly ConcurrentBag<Ping> _pool = new();

    Ping Rent() => _pool.TryTake(out var p) ? p : new Ping();

    void Return(Ping p)
    {
        if (_pool.Count < 48) _pool.Add(p); else p.Dispose();
    }

    /// <summary>Round-trip time in ms, or NaN when no reply came within the timeout.</summary>
    public async Task<float> PingAsync(IPAddress addr, int timeoutMs)
    {
        var p = Rent();
        bool ok = true;
        try
        {
            var r = await p.SendPingAsync(addr, timeoutMs, Payload, Normal).ConfigureAwait(false);
            return r.Status == IPStatus.Success ? Math.Max(0, r.RoundtripTime) : float.NaN;
        }
        catch { ok = false; return float.NaN; }
        finally { if (ok) Return(p); else p.Dispose(); }
    }

    /// <summary>One traceroute probe with a limited TTL.</summary>
    public async Task<(IPStatus status, IPAddress? from, float ms)> ProbeAsync(IPAddress addr, int ttl, int timeoutMs)
    {
        var p = Rent();
        bool ok = true;
        var sw = Stopwatch.StartNew();
        try
        {
            var r = await p.SendPingAsync(addr, timeoutMs, Payload, new PingOptions(ttl, true)).ConfigureAwait(false);
            sw.Stop();
            float ms = r.Status == IPStatus.Success ? r.RoundtripTime : (float)sw.Elapsed.TotalMilliseconds;
            return (r.Status, r.Address, ms);
        }
        catch { ok = false; return (IPStatus.Unknown, null, float.NaN); }
        finally { if (ok) Return(p); else p.Dispose(); }
    }
}

/// <summary>Times a real DNS query sent straight to the configured DNS server (bypasses Windows' DNS cache).</summary>
internal static class DnsProbe
{
    static readonly string[] Names = { "www.google.com", "www.cloudflare.com", "www.microsoft.com", "www.wikipedia.org" };
    static int _i;

    public static async Task<float> QueryAsync(IPAddress server, int timeoutMs = 2000)
    {
        string name = Names[(Interlocked.Increment(ref _i) & 0x7fffffff) % Names.Length];
        ushort id = (ushort)Random.Shared.Next(1, 65535);
        var q = Build(id, name);
        try
        {
            using var udp = new UdpClient(server.AddressFamily);
            udp.Connect(server, 53);
            var sw = Stopwatch.StartNew();
            await udp.SendAsync(q, q.Length).ConfigureAwait(false);
            using var cts = new CancellationTokenSource(timeoutMs);
            while (true)
            {
                var r = await udp.ReceiveAsync(cts.Token).ConfigureAwait(false);
                var b = r.Buffer;
                if (b.Length < 12 || b[0] != (byte)(id >> 8) || b[1] != (byte)id || (b[2] & 0x80) == 0) continue;
                int rcode = b[3] & 0x0F;
                return rcode is 0 or 3 ? (float)sw.Elapsed.TotalMilliseconds : float.NaN;
            }
        }
        catch { return float.NaN; }
    }

    static byte[] Build(ushort id, string name)
    {
        var b = new List<byte>(64) { (byte)(id >> 8), (byte)id, 0x01, 0x00, 0, 1, 0, 0, 0, 0, 0, 0 };
        foreach (var label in name.Split('.'))
        {
            b.Add((byte)label.Length);
            b.AddRange(Encoding.ASCII.GetBytes(label));
        }
        b.Add(0);
        b.AddRange(new byte[] { 0, 1, 0, 1 }); // type A, class IN
        return b.ToArray();
    }
}

/// <summary>Traceroute that keeps per-hop statistics over repeated rounds (like WinMTR / PingPlotter).</summary>
internal sealed class RouteTracer
{
    public readonly IPAddress Target;
    public readonly List<Hop> Hops = new();
    public int DestTtl, LastReplyTtl, Rounds;
    public long LastRunMs;
    public volatile bool Busy;
    readonly object _gate = new();

    public sealed class Hop
    {
        public int Ttl;
        public string? Ip, Host;
        public int Sent, Recv;
        public double Sum, Best = double.MaxValue, Worst, Last = double.NaN;
        public double Avg => Recv > 0 ? Sum / Recv : double.NaN;
        public double LossPct => Sent > 0 ? 100.0 * (Sent - Recv) / Sent : 0;
    }

    public RouteTracer(IPAddress target) { Target = target; }

    public async Task RoundAsync(Pinger pinger, int timeoutMs = 1500)
    {
        if (Busy) return;
        Busy = true;
        try
        {
            int max = DestTtl > 0 ? DestTtl : Math.Min(30, LastReplyTtl > 0 ? LastReplyTtl + 4 : 30);
            var tasks = new Task<(IPStatus, IPAddress?, float)>[max];
            for (int t = 1; t <= max; t++) tasks[t - 1] = pinger.ProbeAsync(Target, t, timeoutMs);
            var res = await Task.WhenAll(tasks).ConfigureAwait(false);
            lock (_gate)
            {
                int dest = 0;
                for (int i = 0; i < res.Length; i++)
                    if (res[i].Item1 == IPStatus.Success) { dest = i + 1; break; }
                if (dest > 0) DestTtl = DestTtl == 0 ? dest : Math.Min(DestTtl, dest);
                int upto = DestTtl > 0 ? Math.Min(DestTtl, res.Length) : res.Length;
                while (Hops.Count < upto) Hops.Add(new Hop { Ttl = Hops.Count + 1 });
                if (DestTtl > 0 && Hops.Count > DestTtl) Hops.RemoveRange(DestTtl, Hops.Count - DestTtl);
                for (int i = 0; i < upto; i++)
                {
                    var (st, from, ms) = res[i];
                    var h = Hops[i];
                    h.Sent++;
                    if ((st == IPStatus.TtlExpired || st == IPStatus.Success) && from != null && !float.IsNaN(ms))
                    {
                        h.Recv++;
                        h.Sum += ms;
                        h.Best = Math.Min(h.Best, ms);
                        h.Worst = Math.Max(h.Worst, ms);
                        h.Last = ms;
                        var s = from.ToString();
                        if (h.Ip != s) { h.Ip = s; h.Host = null; }
                        if (i + 1 > LastReplyTtl) LastReplyTtl = i + 1;
                    }
                    else h.Last = double.NaN;
                }
                // Trailing hops that never answered are noise.
                if (DestTtl == 0)
                {
                    int keep = Math.Min(Hops.Count, LastReplyTtl + 1);
                    if (Hops.Count > keep && Rounds >= 1) Hops.RemoveRange(keep, Hops.Count - keep);
                }
                Rounds++;
                LastRunMs = Environment.TickCount64;
            }
        }
        catch (Exception e) { Log.Warn("traceroute round failed: " + e.Message); }
        finally { Busy = false; }
    }

    /// <summary>Farthest public router that reliably answers, used when the game server ignores ping.</summary>
    public IPAddress? BestProxy()
    {
        lock (_gate)
        {
            for (int i = Hops.Count - 1; i >= 0; i--)
            {
                var h = Hops[i];
                if (h.Ip == null || h.Recv == 0 || h.Recv * 2 < h.Sent) continue;
                if (!IPAddress.TryParse(h.Ip, out var a) || a.Equals(Target)) continue;
                var (hi, lo) = FlowKey.Pack(a);
                if (new FlowKey { Hi = hi, Lo = lo }.IsNonPublic) continue;
                return a;
            }
            return null;
        }
    }

    public List<object> Snapshot()
    {
        lock (_gate)
        {
            return Hops.Select(h => (object)new
            {
                ttl = h.Ttl, ip = h.Ip, host = h.Host, sent = h.Sent, recv = h.Recv,
                loss = Math.Round(h.LossPct, 1),
                avg = Num(h.Avg), best = h.Recv > 0 ? Num(h.Best) : null, worst = h.Recv > 0 ? Num(h.Worst) : null,
            }).ToList();
        }
    }

    public string ToJson() => JsonSerializer.Serialize(Snapshot());

    public void FillHosts(IpLookup ip)
    {
        List<Hop> todo;
        lock (_gate) todo = Hops.Where(h => h.Ip != null && h.Host == null).ToList();
        foreach (var h in todo)
        {
            var addr = h.Ip!;
            _ = Task.Run(async () =>
            {
                var host = await ip.ReverseAsync(addr).ConfigureAwait(false);
                lock (_gate) if (h.Ip == addr) h.Host = host ?? "";
            });
        }
    }

    static double? Num(double v) => double.IsNaN(v) || double.IsInfinity(v) || v == double.MaxValue ? null : Math.Round(v, 1);
}

/// <summary>Reverse DNS plus (optional) location / owner lookups for IP addresses, cached in the database.</summary>
internal sealed class IpLookup
{
    readonly Store _store;
    readonly HttpClient _http;
    readonly ConcurrentDictionary<string, IpInfo> _mem = new();
    readonly ConcurrentDictionary<string, Task<IpInfo>> _inflight = new();
    readonly ConcurrentDictionary<string, string?> _rdns = new();

    public IpLookup(Store store)
    {
        _store = store;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("LagLens/" + AppInfo.Version);
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    public IpInfo? Get(string ip)
    {
        if (_mem.TryGetValue(ip, out var i)) return i;
        try
        {
            var db = _store.GetIpInfo(ip);
            if (db != null) _mem[ip] = db;
            return db;
        }
        catch { return null; }
    }

    public Task<IpInfo> LookupAsync(string ip, bool online)
    {
        var cached = Get(ip);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        bool needOnline = online && cached != null && cached.Org == null && cached.City == null && now - cached.Fetched > 3600;
        if (cached != null && now - cached.Fetched < 30 * 86400L && !needOnline) return Task.FromResult(cached);
        return _inflight.GetOrAdd(ip, k => Task.Run(async () =>
        {
            try { return await DoLookup(k, online).ConfigureAwait(false); }
            finally { _inflight.TryRemove(k, out _); }
        }));
    }

    async Task<IpInfo> DoLookup(string ip, bool online)
    {
        var info = new IpInfo { Ip = ip, Fetched = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
        info.Host = await ReverseAsync(ip).ConfigureAwait(false);
        bool isPublic = IPAddress.TryParse(ip, out var a) && !IsNonPublic(a);
        if (online && isPublic) await FillOnline(info, $"https://ipinfo.io/{ip}/json", $"https://ipwho.is/{ip}").ConfigureAwait(false);
        _mem[ip] = info;
        try { _store.SaveIpInfo(info); } catch { }
        return info;
    }

    public async Task<string?> ReverseAsync(string ip)
    {
        if (_rdns.TryGetValue(ip, out var known)) return known;
        string? host = null;
        try
        {
            using var cts = new CancellationTokenSource(3000);
            var e = await Dns.GetHostEntryAsync(ip, cts.Token).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(e.HostName) && e.HostName != ip) host = e.HostName;
        }
        catch { }
        _rdns[ip] = host;
        return host;
    }

    /// <summary>The user's internet provider name and rough location (the public IP itself is not kept).</summary>
    public async Task<IpInfo?> MyIspAsync()
    {
        var info = new IpInfo { Ip = "", Fetched = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
        await FillOnline(info, "https://ipinfo.io/json", "https://ipwho.is/").ConfigureAwait(false);
        return info.Org == null && info.City == null ? null : info;
    }

    async Task FillOnline(IpInfo info, string primary, string fallback)
    {
        try
        {
            using var doc = await GetJson(primary).ConfigureAwait(false);
            if (doc != null)
            {
                var j = doc.RootElement;
                info.City = S(j, "city"); info.Region = S(j, "region"); info.Country = S(j, "country"); info.Org = S(j, "org");
                info.Host ??= S(j, "hostname");
                if (info.Org != null || info.City != null) return;
            }
        }
        catch { }
        try
        {
            using var doc = await GetJson(fallback).ConfigureAwait(false);
            if (doc == null) return;
            var j = doc.RootElement;
            if (j.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.False) return;
            info.City = S(j, "city"); info.Region = S(j, "region"); info.Country = S(j, "country_code") ?? S(j, "country");
            if (j.TryGetProperty("connection", out var c) && c.ValueKind == JsonValueKind.Object)
            {
                string? asn = c.TryGetProperty("asn", out var an) ? an.ToString() : null;
                var org = S(c, "org") ?? S(c, "isp");
                info.Org = asn != null && org != null ? $"AS{asn} {org}" : org;
            }
        }
        catch { }
    }

    async Task<JsonDocument?> GetJson(string url)
    {
        using var resp = await _http.GetAsync(url).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        var s = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        return JsonDocument.Parse(s);
    }

    static string? S(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString() : null;

    public static bool IsNonPublic(IPAddress a)
    {
        var (hi, lo) = FlowKey.Pack(a);
        return new FlowKey { Hi = hi, Lo = lo }.IsNonPublic;
    }
}
