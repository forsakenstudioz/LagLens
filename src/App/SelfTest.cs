using System.Diagnostics;
using System.Net;
using System.Text;

namespace LagLens;

/// <summary>
/// "LagLens.exe --selftest [--seconds N] [--data DIR]" checks every probe and, when elevated, the ETW
/// session (it makes some DNS + HTTPS traffic of its own and verifies how it is reported).
/// The result is written to selftest.txt in the data folder.
/// </summary>
internal static class SelfTest
{
    public static int Run(Options o)
    {
        var sb = new StringBuilder();
        void W(string s) => sb.AppendLine(s);
        var file = Path.Combine(AppPaths.DataDir, "selftest.txt");
        try
        {
            W($"LagLens {AppInfo.Version} self-test {DateTime.Now:yyyy-MM-dd HH:mm:ss}, elevated={Elevation.IsElevated}, pid={AppInfo.OwnPid}");
            W(EtwNet.LayoutCheck());
            var net = NetEnv.Read();
            W($"net: kind={net.Kind} name={net.Name} desc={net.Desc} up={net.Up} speed={net.SpeedBps / 1_000_000}Mbps gw={net.Gateway} " +
              $"dns={string.Join(",", net.Dns)} ipv6={net.HasIPv6} local={string.Join(",", net.Local)}");

            var p = new Pinger();
            var targets = new List<IPAddress>();
            if (net.Gateway != null) targets.Add(net.Gateway);
            targets.Add(IPAddress.Parse("1.1.1.1"));
            targets.Add(IPAddress.Parse("8.8.8.8"));
            foreach (var t in targets)
            {
                var r = new List<string>();
                for (int i = 0; i < 3; i++) r.Add(Fmt.Ms(p.PingAsync(t, 900).GetAwaiter().GetResult()));
                W($"ping {t}: {string.Join(", ", r)}");
            }
            foreach (var d in net.Dns.Take(2))
                W($"dns {d}: {Fmt.Ms(DnsProbe.QueryAsync(d).GetAwaiter().GetResult())}");
            if (net.Kind == "Wi-Fi")
            {
                var w = WifiReader.Read(net.Id);
                W(w == null ? "wifi: unavailable" : $"wifi: connected={w.Connected} band={w.Band} ch={w.Channel} rssi={w.Rssi} q={w.Quality} phy={w.Phy} err={w.Error}");
            }
            var procs = new ProcessTable();
            procs.Refresh(true);
            W($"processes: {procs.All().Count()}, own app key: {procs.AppKey((uint)AppInfo.OwnPid)}");
            var svc = procs.All().Where(x => x.exe.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase)).Select(x => procs.AppKey(x.pid)).Distinct().Take(12);
            W("svchost examples: " + string.Join(" | ", svc));
            var fg = Native.Foreground();
            W($"foreground pid={fg.pid} fullscreen={fg.fullscreen} exe={procs.Exe(fg.pid)}");
            W(HardwareMonitor.LayoutCheck());
            using (var hw = new HardwareMonitor())
            {
                hw.Read("standard", 0, null, procs);
                Thread.Sleep(2100);
                var r = hw.Read("standard", 0, null, procs);
                Thread.Sleep(2100);
                r = hw.Read("standard", 0, null, procs);
                W($"hardware: cpu={r.Cpu:0.0}% core={r.CpuCore:0.0}% perf={r.CpuPerf:0}% mhz={r.CpuMhz:0} ram={r.Ram:0}% ({r.RamUsedGb:0.0}/{r.RamTotalGb:0.0} GB) " +
                  $"gpu={r.Gpu:0.0}% vram={r.GpuMemMb:0}/{r.GpuMemTotalMb:0} MB gpuTemp={r.GpuTemp:0.0}C fan={r.GpuFan} disk={r.Disk:0.0}% diskMs={r.DiskMs:0.00} " +
                  $"power={r.Power} batt={r.BatteryPct}% saver={r.BatterySaver} refresh={r.RefreshHz}Hz own={r.OwnRamMb:0.0}MB/{r.OwnCpu:0.00}%");
                W($"cpu name: {hw.CpuName}; gpus: {hw.AllGpuNames}; gpu chosen: {r.GpuName}");
                W("top cpu: " + string.Join(" | ", (r.Top ?? new()).Select(t => $"{t.app} {t.cpu}% {t.ramMb}MB")));
            }
            var route = new RouteTracer(IPAddress.Parse("1.1.1.1"));
            route.RoundAsync(p).GetAwaiter().GetResult();
            W("route to 1.1.1.1: " + string.Join(" > ", route.Hops.Select(h => $"{h.Ttl}:{h.Ip ?? "*"}({Fmt.Ms(h.Last)})")));

            try
            {
                Settings.Load();
                using var store = new Store(Path.Combine(AppPaths.DataDir, "phonetest.db"));
                using var mon = new Monitor(store, Settings.Current, useEtw: false);
                mon.Start();
                W("phone link test:\n" + PhoneLink.SelfTest(mon, 47639));
                mon.Dispose();
            }
            catch (Exception e) { W("phone link test failed: " + e.Message); }

            if (Elevation.IsElevated)
            {
                var etw = new EtwNet();
                etw.SetLocalAddresses(net.Local);
                bool ok = etw.Start();
                W($"ETW start: {ok} {etw.Error}");
                if (ok)
                {
                    etw.WatchPid = (uint)AppInfo.OwnPid;
                    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
                    var totals = new Dictionary<FlowKey, FlowStats>();
                    var spare = new Dictionary<FlowKey, FlowStats>();
                    int timesIn = 0, timesOut = 0;
                    double maxSkew = 0;
                    var sw = Stopwatch.StartNew();
                    int secs = Math.Clamp(o.Seconds, 5, 120);
                    for (int i = 0; i < secs; i++)
                    {
                        _ = http.GetAsync("https://www.msftconnecttest.com/connecttest.txt");
                        _ = DnsProbe.QueryAsync(IPAddress.Parse("1.1.1.1"));
                        Thread.Sleep(1000);
                        long sec = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 2;
                        var d = etw.TakeSecond(sec, spare);
                        if (d != null)
                        {
                            foreach (var (k, v) in d)
                            {
                                totals.TryGetValue(k, out var t);
                                t.BytesIn += v.BytesIn; t.BytesOut += v.BytesOut; t.PktsIn += v.PktsIn; t.PktsOut += v.PktsOut; t.Retrans += v.Retrans;
                                totals[k] = t;
                            }
                            d.Clear();
                            spare = d;
                        }
                        foreach (var (_, ft) in etw.TakeTimes())
                        {
                            timesIn += ft.In.Count; timesOut += ft.Out.Count;
                            foreach (var t in ft.In.Concat(ft.Out))
                            {
                                var when = DateTime.FromFileTimeUtc(t);
                                maxSkew = Math.Max(maxSkew, Math.Abs((DateTime.UtcNow - when).TotalSeconds));
                            }
                        }
                    }
                    W($"ETW: {secs}s, events={etw.EventsSeen}, late={etw.LateEvents}, lost={etw.QueryLost()}, own timestamps in/out={timesIn}/{timesOut}, max age={maxSkew:0.00}s");
                    procs.Refresh(true);
                    W("own flows (expect UDP 1.1.1.1:53 in+out, TCP :443/:80 to msftconnecttest):");
                    foreach (var (k, v) in totals.Where(kv => kv.Key.Pid == AppInfo.OwnPid).OrderByDescending(kv => kv.Value.Bytes))
                        W($"  {k.ProtoName} {FlowKey.Endpoint(k.Address.ToString(), k.Port)}  in {v.BytesIn}B/{v.PktsIn}p  out {v.BytesOut}B/{v.PktsOut}p  retr {v.Retrans}");
                    W("top flows on the PC:");
                    foreach (var (k, v) in totals.OrderByDescending(kv => kv.Value.Bytes).Take(25))
                        W($"  {procs.AppKey(k.Pid),-40} {k.ProtoName} {FlowKey.Endpoint(k.Address.ToString(), k.Port)}  in {v.BytesIn}B/{v.PktsIn}p  out {v.BytesOut}B/{v.PktsOut}p  public={!k.IsNonPublic}");
                    if (o.FramesExe != null && File.Exists(o.FramesExe))
                    {
                        using var game = Process.Start(new ProcessStartInfo(o.FramesExe) { UseShellExecute = false, CreateNoWindow = false })!;
                        Thread.Sleep(1500);
                        W($"frames: tracing pid {game.Id} -> {etw.SetFramePid((uint)game.Id)}");
                        var ft = new FrameTracker();
                        for (int i = 0; i < 8; i++)
                        {
                            Thread.Sleep(1000);
                            long sec = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 2;
                            ft.Add(etw.TakeFrames());
                            var (n, avg, max, stut) = ft.Process((sec + 1) * 10_000_000L + 116444736000000000L - 1);
                            W($"  second {i}: frames={n} avgFrame={avg:0.00}ms slowest={max:0.0}ms stutters={stut} vsync={ft.VSync} tearingFlag={ft.TearingAllowed}");
                        }
                        etw.SetFramePid(0);
                        try { game.Kill(); } catch { }
                    }
                    etw.Dispose();
                    W($"ETW stopped after {sw.Elapsed.TotalSeconds:0}s");
                }
            }
            W("self-test done");
        }
        catch (Exception e) { W("SELF-TEST ERROR: " + e); }
        File.WriteAllText(file, sb.ToString());
        return 0;
    }
}
