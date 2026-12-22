using System.Text.Json;

namespace LagLens;

/// <summary>
/// Development aid: "LagLens.exe --demo --data DIR" fills a separate database with three days of realistic
/// made-up measurements (documentation IP ranges only) so the dashboard and reports can be checked.
/// It refuses to run against the real data folder.
/// </summary>
internal static class Demo
{
    sealed class Sess { public long Id, T0, T1; public List<Mt> Matches = new(); }
    sealed class Mt { public long Id, T0, T1; public string Ip = ""; }

    public static void Seed()
    {
        if (!AppPaths.CustomDataDir)
            throw new InvalidOperationException("--demo only works with --data <folder> (or LAGLENS_DATA) so real history is never touched.");
        foreach (var f in new[] { AppPaths.DbPath, AppPaths.DbPath + "-wal", AppPaths.DbPath + "-shm" })
            if (File.Exists(f)) File.Delete(f);

        var rnd = new Random(7);
        double G()
        {
            double u1 = 1.0 - rnd.NextDouble(), u2 = rnd.NextDouble();
            return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
        }
        long Unix(DateTime local) => new DateTimeOffset(local).ToUnixTimeSeconds();

        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long start = (now - 3 * 86400) / 60 * 60, end = now - 90;
        using var st = new Store(AppPaths.DbPath);

        st.AddNetInfo(start, JsonSerializer.Serialize(new
        {
            kind = "Ethernet", name = "Ethernet", desc = "Realtek PCIe GbE Family Controller", speedMbps = 1000, gateway = "192.168.1.1",
            dns = new[] { "192.168.1.1" }, ipv6 = false, isp = new { org = "AS64500 Example Broadband", place = "Example City" },
        }));
        var servers = new[] { "203.0.113.45", "203.0.113.77", "198.51.100.23" };
        foreach (var ip in servers)
            st.SaveIpInfo(new IpInfo { Ip = ip, City = "Singapore", Country = "SG", Org = "AS64501 Example Cloud Hosting", Host = $"gs-{ip.Replace('.', '-')}.example.net", Fetched = now });

        var today = DateTime.Now.Date;
        var plan = new (long t0, int mins)[]
        {
            (Unix(today.AddDays(-2).AddHours(20).AddMinutes(5)), 72),
            (Unix(today.AddDays(-1).AddHours(21).AddMinutes(30)), 58),
            (now - 260 * 60, 46),
        };
        var sessions = new List<Sess>();
        int sv = 0;
        foreach (var (t0, mins) in plan)
        {
            if (t0 < start || t0 + mins * 60 > end) continue;
            var s = new Sess { T0 = t0, T1 = t0 + mins * 60 };
            s.Id = st.StartSession("THE FINALS", "Discovery.exe", s.T0, "known game");
            long t = s.T0 + 150;
            while (t + 600 < s.T1)
            {
                long len = Math.Min(s.T1 - t - 60, 1200 + rnd.Next(0, 500));
                var m = new Mt { T0 = t, T1 = t + len, Ip = servers[sv++ % servers.Length] };
                m.Id = st.StartMatch(s.Id, m.Ip, 7777, "UDP", m.T0);
                st.SetMatchPing(m.Id, m.Ip, "server", 60);
                s.Matches.Add(m);
                t = m.T1 + 180 + rnd.Next(0, 120);
            }
            sessions.Add(s);
        }
        long steamFrom = sessions.Count > 1 ? sessions[1].T0 + 600 : end - 7200, steamTo = steamFrom + 1800;
        long ispOut = Unix(today.AddDays(-2).AddHours(22).AddMinutes(40)), rtrOut = Unix(today.AddDays(-1).AddHours(7).AddMinutes(12));

        var minute = new Monitor.MinuteAcc();
        var batch = new List<Sample>(20000);
        var apps = new Dictionary<string, Traffic>();
        var flows = new List<(string app, string proto, string ip, int port, Traffic t)>();
        long curMin = start / 60;
        var stalls = new List<(long ms, int dur, string kind, long sess, long mid)>();

        for (long ts = start; ts <= end; ts++)
        {
            var s = Sample.Empty(ts);
            int h = Fmt.Local(ts).Hour;
            bool evening = h >= 19;
            bool steam = ts >= steamFrom && ts < steamTo;
            bool outIsp = ts >= ispOut && ts < ispOut + 95, outRtr = ts >= rtrOut && ts < rtrOut + 41;
            double baseInet = 15 + (evening ? 9 : 0) + G() * 1.2;
            double bloat = steam ? 40 + Math.Abs(G()) * 18 : 0;

            s.Gw = (float)Math.Max(0.2, 0.5 + Math.Abs(G()) * 0.25 + (rnd.NextDouble() < 0.0008 ? 4 + rnd.NextDouble() * 6 : 0));
            if (rnd.NextDouble() < 0.0002) s.Gw = float.NaN;
            s.A1 = (float)Math.Max(1, baseInet + bloat + Math.Abs(G()) * 1.2);
            s.A2 = (float)Math.Max(1, baseInet + 3 + bloat + Math.Abs(G()) * 1.5);
            double lossP = evening ? 0.004 : 0.0012;
            if (rnd.NextDouble() < lossP) s.A1 = float.NaN;
            if (rnd.NextDouble() < lossP) s.A2 = float.NaN;
            if (outIsp) { s.A1 = s.A2 = float.NaN; }
            if (outRtr) { s.Gw = s.A1 = s.A2 = float.NaN; }
            if (ts % 30 == 0) s.Dns = rnd.NextDouble() < 0.01 || outIsp || outRtr ? float.NaN : (float)(9 + Math.Abs(G()) * 4);

            long rx = (long)(25_000 + Math.Abs(G()) * 20_000), tx = (long)(8_000 + Math.Abs(G()) * 5_000);
            if (rnd.NextDouble() < 0.006) rx += rnd.Next(1_000_000, 6_000_000);
            if (steam) { rx += 36_000_000 + (long)(G() * 2_000_000); tx += 900_000; }
            long browser = rx - 0, steamBytes = steam ? 36_000_000 : 0;

            var sess = sessions.FirstOrDefault(x => ts >= x.T0 && ts < x.T1);
            var match = sess?.Matches.FirstOrDefault(x => ts >= x.T0 && ts < x.T1);
            long gameIn = 0, gameOut = 0;
            if (sess != null)
            {
                s.Flags |= Sample.FGame;
                s.Sess = (int)sess.Id;
                if (match != null)
                {
                    s.Match = (int)match.Id;
                    double gp = 61 + (evening ? 4 : 0) + G() * 2.5 + (steam ? bloat * 0.8 : 0) + (rnd.NextDouble() < 0.0015 ? 70 + rnd.NextDouble() * 60 : 0);
                    s.Game = rnd.NextDouble() < (steam ? 0.012 : 0.003) || outIsp ? float.NaN : (float)gp;
                    s.GIn = 60 + rnd.Next(-2, 3); s.GOut = 64 + rnd.Next(-1, 2);
                    s.GBIn = s.GIn * (170 + rnd.Next(0, 60)); s.GBOut = s.GOut * (85 + rnd.Next(0, 20));
                    gameIn = s.GBIn; gameOut = s.GBOut;
                    rx += gameIn; tx += gameOut;
                    if (rnd.NextDouble() < (steam ? 0.004 : 0.0009))
                    {
                        s.Stalls = 1;
                        stalls.Add((ts * 1000 + rnd.Next(0, 900), 260 + rnd.Next(0, 650), "net", sess.Id, match.Id));
                    }
                    if (rnd.NextDouble() < 0.0003)
                    {
                        s.Hitches = 1;
                        stalls.Add((ts * 1000 + rnd.Next(0, 900), 280 + rnd.Next(0, 400), "pc", sess.Id, match.Id));
                    }
                }
                else s.Game = -1;
                s.Other = rx + tx - gameIn - gameOut;
            }
            s.Rx = rx; s.Tx = tx;
            // PC hardware: quiet desktop, busy while playing, hotter + CPU-bound during the big download, battery in session 3
            bool playing = match != null;
            bool battery = sessions.Count > 2 && sess == sessions[2] && ts > sessions[2].T0 + 1200 && ts < sessions[2].T0 + 1900;
            s.Power = battery ? (byte)2 : (byte)1;
            s.Refresh = 165;
            if (playing)
            {
                s.Cpu = (float)Math.Clamp(62 + G() * 6 + (steam ? 24 : 0) + (rnd.NextDouble() < 0.01 ? 30 : 0), 5, 100);
                s.CpuCore = (float)Math.Clamp(s.Cpu + 25 + G() * 4, 0, 100);
                s.CpuPerf = battery ? 58f : (float)(118 + G() * 4);
                s.Gpu = (float)Math.Clamp(94 + G() * 3, 0, 100);
                s.GpuMem = 3100 + (float)(G() * 40);
                s.GpuTemp = (float)Math.Clamp(75 + (steam ? 12 : 0) + G() * 1.5, 30, 99);
                s.Ram = (float)Math.Clamp(74 + (steam ? 12 : 0) + G() * 2, 0, 100);
                s.Disk = steam ? (float)Math.Clamp(92 + G() * 4, 0, 100) : (float)Math.Clamp(6 + Math.Abs(G()) * 5, 0, 100);
                s.DiskMs = steam ? (float)(18 + Math.Abs(G()) * 10) : (float)(0.6 + Math.Abs(G()) * 0.4);
                double fpsBase = battery ? 62 : steam ? 118 : 142;
                s.Fps = (float)Math.Round(Math.Clamp(fpsBase + G() * 6, 20, 240));
                s.FtAvg = 1000f / s.Fps;
                bool stut = rnd.NextDouble() < (steam ? 0.03 : battery ? 0.02 : 0.004);
                s.Stut = (short)(stut ? 1 : 0);
                s.FtMax = stut ? (float)(45 + rnd.NextDouble() * 70) : (float)(s.FtAvg * (1.3 + Math.Abs(G()) * 0.3));
                s.VSync = 1;
                s.GameCpu = s.Cpu * 0.7f; s.GameGpu = s.Gpu - 2;
            }
            else
            {
                s.Cpu = (float)Math.Clamp(8 + Math.Abs(G()) * 4 + (steam ? 20 : 0), 0, 100);
                s.CpuCore = (float)Math.Clamp(s.Cpu + 18 + G() * 4, 0, 100);
                s.CpuPerf = (float)(105 + G() * 6);
                s.Gpu = (float)Math.Clamp(5 + Math.Abs(G()) * 3, 0, 100);
                s.GpuMem = 650 + (float)(G() * 20);
                s.GpuTemp = (float)Math.Clamp(46 + G(), 30, 99);
                s.Ram = (float)Math.Clamp(46 + G() * 1.5 + (steam ? 8 : 0), 0, 100);
                s.Disk = (float)Math.Clamp(2 + Math.Abs(G()) * 2 + (steam ? 60 : 0), 0, 100);
                s.DiskMs = (float)(0.5 + Math.Abs(G()) * 0.3);
            }
            s.OwnRam = (float)(28 + G() * 0.5);
            s.Segs = (int)(tx / 1200 + rx / 2800 + 15);
            s.Retr = (rnd.NextDouble() < 0.05 ? rnd.Next(1, 4) : 0) + (steam ? rnd.Next(0, 25) : 0);
            s.Flags |= Sample.FLinkUp | Sample.FEthernet | Sample.FEtw | Sample.FDnsOk;
            if (s.Gw >= 0) s.Flags |= Sample.FGwOk;
            if (s.Inet >= 0) s.Flags |= Sample.FInetOk;
            if ((outIsp && ts >= ispOut + 2) || (outRtr && ts >= rtrOut + 2)) s.Flags |= Sample.FOffline;

            batch.Add(s);
            var row = minute.Add(s);
            if (row != null) st.AddMinute(row);

            long m = ts / 60;
            if (m != curMin)
            {
                st.AddAppMinute(curMin, apps, flows);
                apps.Clear(); flows.Clear();
                curMin = m;
            }
            void App(string app, long bin, long bout, string? ip = null, string proto = "TCP", int port = 443)
            {
                var t = new Traffic { Bin = bin, Bout = bout, Pin = (int)(bin / 1200 + 1), Pout = (int)(bout / 400 + 1) };
                if (!apps.TryGetValue(app, out var a)) a = new Traffic();
                a.Add(t); apps[app] = a;
                if (ip != null)
                {
                    int i = flows.FindIndex(f => f.app == app && f.ip == ip && f.port == port);
                    if (i < 0) flows.Add((app, proto, ip, port, t));
                    else { var f = flows[i]; f.t.Add(t); flows[i] = f; }
                }
            }
            if (steam) App("steam.exe", steamBytes, 600_000, "198.51.100.80");
            if (gameIn > 0) App("Discovery.exe", gameIn, gameOut, match!.Ip, "UDP", 7777);
            App("chrome.exe", Math.Max(0, browser - steamBytes) * 7 / 10, tx / 3, "192.0.2.10");
            App("Discord.exe", 2_000 + rnd.Next(0, 3000), 1_500, "192.0.2.33");
            if (h == 3 && rnd.NextDouble() < 0.3) App("svchost.exe:DoSvc", 900_000, 20_000, "192.0.2.90");

            if (batch.Count >= 20000) { st.AddSamples(batch); batch.Clear(); }
        }
        st.AddSamples(batch);
        foreach (var x in stalls) st.AddStall(x.ms, x.dur, x.kind, x.sess, x.mid);

        if (ispOut >= start && ispOut < end)
            st.AddEvent(ispOut, ispOut + 95, "outage-isp", 2, "Internet provider outage",
                "Your router kept working, but nothing on the internet answered for 1 min 35 s. The problem was at your provider or on the line to them.", null);
        if (rtrOut >= start && rtrOut < end)
            st.AddEvent(rtrOut, rtrOut + 41, "outage-router", 1, "Your router stopped responding",
                "Your PC was connected, but the router didn't answer, so there was no internet for 41 s. Routers do this when they freeze, overheat or restart.", null);

        string Hops(string last, bool reply) => JsonSerializer.Serialize(new object[]
        {
            new { ttl = 1, ip = "192.168.1.1", host = "router.lan", sent = 60, recv = 60, loss = 0.0, avg = 0.6, best = 0.4, worst = 2.1 },
            new { ttl = 2, ip = "100.72.0.1", host = (string?)null, sent = 60, recv = 60, loss = 0.0, avg = 3.9, best = 2.8, worst = 9.5 },
            new { ttl = 3, ip = "198.51.100.1", host = "core1.example-broadband.net", sent = 60, recv = 51, loss = 15.0, avg = 6.2, best = 4.9, worst = 31.0 },
            new { ttl = 4, ip = (string?)null, host = (string?)null, sent = 60, recv = 0, loss = 100.0, avg = (double?)null, best = (double?)null, worst = (double?)null },
            new { ttl = 5, ip = "198.51.100.9", host = "sgp-ix.example-transit.net", sent = 60, recv = 60, loss = 0.0, avg = 52.4, best = 50.1, worst = 88.0 },
            new { ttl = 6, ip = last, host = reply ? "gs.example.net" : null, sent = 60, recv = reply ? 60 : 59, loss = reply ? 0.0 : 1.7, avg = 61.3, best = 58.9, worst = 140.2 },
        });
        foreach (var s in sessions)
        {
            foreach (var m in s.Matches)
            {
                st.EndMatch(m.Id, m.T1, 60);
                st.SaveRoute(m.Id, m.T1, m.Ip, Hops(m.Ip, true));
            }
        }
        st.SaveRoute(null, now - 600, "1.1.1.1", Hops("1.1.1.1", true).Replace("61.3", "16.1").Replace("58.9", "14.8").Replace("140.2", "33.0").Replace("52.4", "13.9").Replace("50.1", "12.2").Replace("88.0", "41.0"));

        foreach (var s in sessions)
        {
            var samples = st.GetSessionSamples(s.Id);
            var ctx = new AnalysisContext
            {
                ConnKind = "Ethernet", LinkMbps = 1000, GameMode = true, GameName = "THE FINALS", ServerPlace = "Singapore",
                StallRows = st.GetStalls(s.T0, s.T1).Where(x => x.Sess == s.Id).ToList(), Samples = samples,
                OtherApps = st.GetApps(s.T0, s.T1).Where(a => a.App != "Discovery.exe").Select(a => (AppNames.Label(a.App), a.Bin + a.Bout)).Take(6).ToList(),
            };
            var a = Grades.Assess(WindowStats.Of(samples), ctx);
            st.EndSession(s.Id, s.T1, Insights.SummaryJson(a));
        }
        Log.Info($"demo data written to {AppPaths.DbPath}");
    }
}
