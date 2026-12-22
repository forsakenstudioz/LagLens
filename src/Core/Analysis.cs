using System.Globalization;

namespace LagLens;

internal static class Fmt
{
    static readonly CultureInfo C = CultureInfo.InvariantCulture;

    public static string Ms(double v) => double.IsNaN(v) ? "–" : v < 1 ? "<1 ms" : v < 10 ? $"{v.ToString("0.#", C)} ms" : $"{Math.Round(v).ToString(C)} ms";
    public static string Pct(double v) => double.IsNaN(v) ? "–" : v <= 0 ? "0%" : v < 0.1 ? "<0.1%" : v < 10 ? $"{v.ToString("0.#", C)}%" : $"{Math.Round(v).ToString(C)}%";
    public static string Num(double v, string f = "0.#") => double.IsNaN(v) ? "–" : v.ToString(f, C);

    public static string Bytes(double b)
    {
        if (double.IsNaN(b)) return "–";
        if (b >= 1e9) return (b / 1e9).ToString("0.##", C) + " GB";
        if (b >= 1e6) return (b / 1e6).ToString(b >= 1e8 ? "0" : "0.#", C) + " MB";
        if (b >= 1e3) return (b / 1e3).ToString("0", C) + " KB";
        return ((long)b).ToString(C) + " B";
    }

    /// <summary>Bytes per second → "1.2 Mbps".</summary>
    public static string Rate(double bps)
    {
        if (double.IsNaN(bps)) return "–";
        double bits = bps * 8;
        if (bits >= 1e9) return (bits / 1e9).ToString("0.##", C) + " Gbps";
        if (bits >= 1e6) return (bits / 1e6).ToString(bits >= 1e8 ? "0" : "0.#", C) + " Mbps";
        if (bits >= 1e3) return (bits / 1e3).ToString("0", C) + " kbps";
        return ((long)bits).ToString(C) + " bps";
    }

    public static string Dur(double seconds)
    {
        if (double.IsNaN(seconds)) return "–";
        long s = (long)Math.Round(seconds);
        if (s < 60) return $"{s} s";
        if (s < 3600) return s % 60 == 0 || s >= 600 ? $"{s / 60} min" : $"{s / 60} min {s % 60} s";
        long h = s / 3600, m = s % 3600 / 60;
        return m == 0 ? $"{h} h" : $"{h} h {m} min";
    }

    public static DateTime Local(long unix) => DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime;
    public static string Time(long unix) => Local(unix).ToString("HH:mm:ss", C);
    public static string DateTimeText(long unix) => Local(unix).ToString("yyyy-MM-dd HH:mm", C);
}

internal sealed class RttStats
{
    public int Probes, Lost;
    public double Avg = double.NaN, P50 = double.NaN, P95 = double.NaN, Max = double.NaN, Min = double.NaN, Jitter = double.NaN;
    public int Spikes;
    public double LossPct => Probes > 0 ? 100.0 * Lost / Probes : double.NaN;
    public bool Has => Probes - Lost > 0;

    /// <summary>Values in time order: ≥ 0 = reply in ms, NaN = lost, negative = not measured (skipped).</summary>
    public static RttStats From(List<float> v)
    {
        var r = new RttStats();
        var ok = new List<float>(v.Count);
        double jsum = 0; int jn = 0; float prev = -1;
        foreach (var x in v)
        {
            if (float.IsNaN(x)) { r.Probes++; r.Lost++; prev = -1; continue; }
            if (x < 0) continue;
            r.Probes++;
            ok.Add(x);
            if (prev >= 0) { jsum += Math.Abs(x - prev); jn++; }
            prev = x;
        }
        if (ok.Count == 0) return r;
        double sum = 0;
        foreach (var x in ok) sum += x;
        r.Avg = sum / ok.Count;
        var sorted = ok.ToArray();
        Array.Sort(sorted);
        r.Min = sorted[0]; r.Max = sorted[^1];
        r.P50 = Pct(sorted, 0.5); r.P95 = Pct(sorted, 0.95);
        r.Jitter = jn > 0 ? jsum / jn : 0;
        double thr = Math.Max(r.P50 * 2, r.P50 + 40);
        bool inSpike = false;
        foreach (var x in v)
        {
            if (x < 0 || float.IsNaN(x)) continue;
            bool sp = x > thr;
            if (sp && !inSpike) r.Spikes++;
            inSpike = sp;
        }
        return r;
    }

    public static double Pct(float[] s, double p)
    {
        if (s.Length == 0) return double.NaN;
        double idx = p * (s.Length - 1);
        int lo = (int)Math.Floor(idx), hi = (int)Math.Ceiling(idx);
        return s[lo] + (s[hi] - s[lo]) * (idx - lo);
    }
}

/// <summary>Everything measured over a period, boiled down.</summary>
internal sealed class WindowStats
{
    public long From, To;
    public int Seconds;
    public RttStats Gw = new(), Inet = new(), Game = new(), A1 = new(), A2 = new();
    public double InetLossPct = double.NaN;
    public double DnsAvg = double.NaN;
    public int DnsN, DnsFail;
    public double RxAvg, TxAvg, RxPeak, TxPeak;
    public long RxTotal, TxTotal;
    public int Stalls, Hitches, GameSeconds;
    public double OtherAvg = double.NaN, GameInPps = double.NaN, GameOutPps = double.NaN;
    public long RetrSum, SegsSum;
    public double RetransPct = double.NaN;
    public int OfflineSeconds, Outages;
    public double WifiQ = double.NaN, WifiRssi = double.NaN;
    public double BloatMs = double.NaN, IdlePing = double.NaN, LoadedPing = double.NaN, IdleSpikeShare = double.NaN;
    public bool Etw, Wifi, Ethernet, Approx;

    // PC hardware
    public int HwSeconds, FrameSeconds, Stutters, VsyncOff, VsyncOn, BatterySecs, BatteryGameSecs;
    public bool IsLaptop;
    public short Refresh;
    public double CpuAvg = double.NaN, CpuP95 = double.NaN, CpuMax = double.NaN, CpuHighShare = double.NaN, CoreP95 = double.NaN,
        CpuPerfLoaded = double.NaN, RamAvg = double.NaN, RamMax = double.NaN, GpuAvg = double.NaN, GpuP95 = double.NaN,
        GpuTempMax = double.NaN, GpuTempAvg = double.NaN, DiskP95 = double.NaN, DiskMsP95 = double.NaN, FpsAvg = double.NaN,
        FpsLow = double.NaN, FtMax = double.NaN, GameCpuAvg = double.NaN, OwnRamAvg = double.NaN;
    // router pings vs real traffic
    public int RouterSpikes, RouterSpikesHit, RouterLost, RouterLostHit;
    public bool RouterHarmless;
    // what caused each laggy second of play
    public int LagChecked, LagNet, LagPc, LagBoth, PcCauseCpu, PcCauseRam, PcCauseHot, PcCauseDisk, PcCauseBattery;

    public double Hours => Seconds / 3600.0;
    public double PerHour(int n) => Seconds <= 0 ? 0 : n / Math.Max(Hours, 1.0 / 6);

    public static WindowStats Of(IReadOnlyList<Sample> s)
    {
        var w = new WindowStats();
        if (s.Count == 0) return w;
        w.From = s[0].Ts; w.To = s[^1].Ts; w.Seconds = s.Count;
        var gw = new List<float>(s.Count); var inet = new List<float>(s.Count);
        var a1 = new List<float>(s.Count); var a2 = new List<float>(s.Count); var game = new List<float>();
        double dnsSum = 0, wq = 0, wr = 0, other = 0; int wn = 0, ioN = 0, matchSecs = 0;
        long gin = 0, gout = 0;
        bool prevOff = false;
        foreach (var x in s)
        {
            gw.Add(x.Gw); inet.Add(x.Inet); a1.Add(x.A1); a2.Add(x.A2);
            if (x.Has(Sample.FGame))
            {
                game.Add(x.Game); w.GameSeconds++; other += x.Other;
                if (x.Match > 0) { gin += x.GIn; gout += x.GOut; matchSecs++; }
            }
            if (x.Dns >= 0) { dnsSum += x.Dns; w.DnsN++; }
            else if (float.IsNaN(x.Dns)) { w.DnsN++; w.DnsFail++; }
            if (x.Rx >= 0)
            {
                w.RxTotal += x.Rx; w.TxTotal += x.Tx; ioN++;
                w.RxPeak = Math.Max(w.RxPeak, x.Rx); w.TxPeak = Math.Max(w.TxPeak, x.Tx);
            }
            w.Stalls += x.Stalls; w.Hitches += x.Hitches; w.RetrSum += x.Retr; w.SegsSum += x.Segs;
            bool off = x.Has(Sample.FOffline);
            if (off) w.OfflineSeconds++;
            if (off && !prevOff) w.Outages++;
            prevOff = off;
            if (x.WQ > 0) { wq += x.WQ; wr += x.WRssi; wn++; }
            if (x.Has(Sample.FEtw)) w.Etw = true;
            if (x.Has(Sample.FWifi)) w.Wifi = true;
            if (x.Has(Sample.FEthernet)) w.Ethernet = true;
        }
        w.Gw = RttStats.From(gw); w.Inet = RttStats.From(inet); w.A1 = RttStats.From(a1); w.A2 = RttStats.From(a2);
        w.Game = RttStats.From(game);
        w.InetLossPct = MinLoss(w.A1, w.A2);
        if (w.DnsN - w.DnsFail > 0) w.DnsAvg = dnsSum / (w.DnsN - w.DnsFail);
        if (ioN > 0) { w.RxAvg = (double)w.RxTotal / ioN; w.TxAvg = (double)w.TxTotal / ioN; }
        if (w.GameSeconds > 0)
        {
            w.OtherAvg = other / w.GameSeconds;
            if (matchSecs > 0) { w.GameInPps = (double)gin / matchSecs; w.GameOutPps = (double)gout / matchSecs; }
        }
        if (w.SegsSum > 0) w.RetransPct = 100.0 * w.RetrSum / w.SegsSum;
        if (wn > 0) { w.WifiQ = wq / wn; w.WifiRssi = wr / wn; }
        Bloat(w, s);
        Hardware(w, s);
        Router(w, s);
        Causes(w, s);
        return w;
    }

    static double Avg(List<float> v) => v.Count == 0 ? double.NaN : v.Average();
    static double MaxOf(List<float> v) => v.Count == 0 ? double.NaN : v.Max();
    static double Pctl(List<float> v, double p)
    {
        if (v.Count == 0) return double.NaN;
        var a = v.ToArray();
        Array.Sort(a);
        return RttStats.Pct(a, p);
    }

    static void Hardware(WindowStats w, IReadOnlyList<Sample> s)
    {
        var cpu = new List<float>(); var core = new List<float>(); var ram = new List<float>(); var gpu = new List<float>();
        var temp = new List<float>(); var disk = new List<float>(); var dms = new List<float>(); var perf = new List<float>();
        var fps = new List<float>(); var gcpu = new List<float>(); var own = new List<float>();
        int cpuHigh = 0;
        var refresh = new Dictionary<short, int>();
        foreach (var x in s)
        {
            if (!float.IsNaN(x.Cpu)) { cpu.Add(x.Cpu); if (x.Cpu >= 90) cpuHigh++; if (x.Cpu >= 40 && !float.IsNaN(x.CpuPerf) && x.CpuPerf > 0) perf.Add(x.CpuPerf); }
            if (!float.IsNaN(x.CpuCore)) core.Add(x.CpuCore);
            if (!float.IsNaN(x.Ram)) ram.Add(x.Ram);
            if (!float.IsNaN(x.Gpu)) gpu.Add(x.Gpu);
            if (!float.IsNaN(x.GpuTemp)) temp.Add(x.GpuTemp);
            if (!float.IsNaN(x.Disk)) disk.Add(x.Disk);
            if (!float.IsNaN(x.DiskMs)) dms.Add(x.DiskMs);
            if (!float.IsNaN(x.OwnRam)) own.Add(x.OwnRam);
            if (x.Power != 0) w.IsLaptop = true;
            if (x.Power == 2) { w.BatterySecs++; if (x.Has(Sample.FGame)) w.BatteryGameSecs++; }
            if (x.Refresh > 0) refresh[x.Refresh] = (refresh.TryGetValue(x.Refresh, out var rc) ? rc : 0) + 1;
            if (x.Has(Sample.FGame))
            {
                if (!float.IsNaN(x.GameCpu)) gcpu.Add(x.GameCpu);
                if (!float.IsNaN(x.Fps))
                {
                    w.FrameSeconds++;
                    if (x.Fps > 0) fps.Add(x.Fps);
                    w.Stutters += x.Stut;
                    if (!float.IsNaN(x.FtMax)) w.FtMax = double.IsNaN(w.FtMax) ? x.FtMax : Math.Max(w.FtMax, x.FtMax);
                    if (x.VSync == 1) w.VsyncOff++; else if (x.VSync == 2) w.VsyncOn++;
                }
            }
        }
        w.HwSeconds = cpu.Count;
        w.CpuAvg = Avg(cpu); w.CpuP95 = Pctl(cpu, 0.95); w.CpuMax = MaxOf(cpu);
        w.CpuHighShare = cpu.Count > 0 ? (double)cpuHigh / cpu.Count : double.NaN;
        w.CoreP95 = Pctl(core, 0.95); w.CpuPerfLoaded = perf.Count >= 10 ? Avg(perf) : double.NaN;
        w.RamAvg = Avg(ram); w.RamMax = MaxOf(ram); w.GpuAvg = Avg(gpu); w.GpuP95 = Pctl(gpu, 0.95);
        w.GpuTempMax = MaxOf(temp); w.GpuTempAvg = Avg(temp); w.DiskP95 = Pctl(disk, 0.95); w.DiskMsP95 = Pctl(dms, 0.95);
        w.FpsAvg = Avg(fps); w.FpsLow = fps.Count >= 100 ? Pctl(fps, 0.01) : MaxOf(fps) > 0 ? fps.Min() : double.NaN;
        w.GameCpuAvg = Avg(gcpu); w.OwnRamAvg = Avg(own);
        if (refresh.Count > 0) w.Refresh = refresh.OrderByDescending(kv => kv.Value).First().Key;
    }

    /// <summary>Router ping spikes/losses that did not touch internet traffic are the router answering pings slowly: harmless.</summary>
    static void Router(WindowStats w, IReadOnlyList<Sample> s)
    {
        if (!w.Gw.Has) return;
        double gThr = Math.Max(w.Gw.P50 * 3, w.Gw.P50 + 5);
        double iThr = w.Inet.Has ? w.Inet.P50 + Math.Max(10, w.Inet.P50 * 0.5) : double.MaxValue;
        foreach (var x in s)
        {
            float inet = x.Inet;
            bool inetBad = float.IsNaN(inet) || (inet >= 0 && inet > iThr);
            if (x.Gw >= 0 && x.Gw > gThr) { w.RouterSpikes++; if (inetBad) w.RouterSpikesHit++; }
            else if (float.IsNaN(x.Gw)) { w.RouterLost++; if (inetBad) w.RouterLostHit++; }
        }
        int tot = w.RouterSpikes + w.RouterLost, hit = w.RouterSpikesHit + w.RouterLostHit;
        w.RouterHarmless = tot >= 3 && hit <= tot * 0.25;
    }

    /// <summary>For every second of play: was there a network problem, a PC problem, or both?</summary>
    static void Causes(WindowStats w, IReadOnlyList<Sample> s)
    {
        if (w.GameSeconds == 0) return;
        double gThr = w.Game.Has ? Math.Max(w.Game.P50 * 2, w.Game.P50 + 40) : double.MaxValue;
        var fps = s.Where(x => x.Has(Sample.FGame) && x.Fps > 0).Select(x => x.Fps).ToList();
        double fpsMed = fps.Count >= 10 ? Pctl(fps, 0.5) : 0;
        foreach (var x in s)
        {
            if (!x.Has(Sample.FGame)) continue;
            w.LagChecked++;
            bool net = x.Stalls > 0 || float.IsNaN(x.Game) || (x.Game >= 0 && x.Game > gThr) || float.IsNaN(x.Inet) || x.Has(Sample.FOffline);
            bool pc = x.Hitches > 0 || x.Stut > 0 || (fpsMed > 0 && x.Fps > 0 && x.Fps < fpsMed * 0.5);
            if (net && pc) w.LagBoth++; else if (net) w.LagNet++; else if (pc) w.LagPc++;
            if (pc)
            {
                if (x.Cpu >= 95 || x.CpuCore >= 99) w.PcCauseCpu++;
                if (x.Ram >= 92) w.PcCauseRam++;
                if (x.GpuTemp >= 87) w.PcCauseHot++;
                if (x.Disk >= 95) w.PcCauseDisk++;
                if (x.Power == 2) w.PcCauseBattery++;
            }
        }
    }

    static double MinLoss(RttStats a, RttStats b)
    {
        bool ha = a.Probes >= 10, hb = b.Probes >= 10;
        if (ha && hb) return Math.Min(a.LossPct, b.LossPct);
        if (ha) return a.LossPct;
        if (hb) return b.LossPct;
        return double.NaN;
    }

    /// <summary>Compares internet ping while this PC was busy vs idle (bufferbloat), and where spikes happened.</summary>
    static void Bloat(WindowStats w, IReadOnlyList<Sample> s)
    {
        var loads = new List<long>(s.Count);
        foreach (var x in s) if (x.Rx >= 0) loads.Add(x.Rx + x.Tx);
        if (loads.Count < 60) return;
        loads.Sort();
        double p99 = loads[(int)(0.99 * (loads.Count - 1))];
        double busy = Math.Max(0.5 * p99, 250_000);   // ≥ 2 Mbps and half the peak
        double idle = Math.Max(0.1 * p99, 60_000);
        var lp = new List<float>(); var ip = new List<float>();
        foreach (var x in s)
        {
            if (x.Rx < 0) continue;
            float r = x.Inet;
            if (r < 0 || float.IsNaN(r)) continue;
            long l = x.Rx + x.Tx;
            if (l >= busy) lp.Add(r); else if (l < idle) ip.Add(r);
        }
        if (lp.Count >= 10 && ip.Count >= 30)
        {
            var a = lp.ToArray(); Array.Sort(a);
            var b = ip.ToArray(); Array.Sort(b);
            w.LoadedPing = RttStats.Pct(a, 0.5); w.IdlePing = RttStats.Pct(b, 0.5);
            w.BloatMs = w.LoadedPing - w.IdlePing;
        }
        if (w.Inet.Has && w.Inet.Spikes > 0)
        {
            double thr = Math.Max(w.Inet.P50 * 2, w.Inet.P50 + 40);
            int spikes = 0, idleSpikes = 0;
            foreach (var x in s)
            {
                float r = x.Inet;
                if (r < 0 || float.IsNaN(r) || r <= thr) continue;
                spikes++;
                if (x.Rx >= 0 && x.Rx + x.Tx < Math.Max(idle, 125_000)) idleSpikes++;
            }
            if (spikes > 0) w.IdleSpikeShare = (double)idleSpikes / spikes;
        }
    }

    /// <summary>Approximate statistics for long periods, from one-minute summaries.</summary>
    public static WindowStats OfMinutes(IReadOnlyList<MinuteRow> m)
    {
        var w = new WindowStats { Approx = true };
        if (m.Count == 0) return w;
        w.From = m[0].M * 60; w.To = m[^1].M * 60 + 59;
        w.Gw = ApproxRtt(m, r => (r.GwAvg, r.GwMax, r.GwN, r.GwLost, r.JitGw));
        w.Inet = ApproxRtt(m, r => (r.InAvg, r.InMax, r.InN, r.InLost, r.JitIn));
        w.Game = ApproxRtt(m, r => (r.GmAvg, r.GmMax, r.GmN, r.GmLost, r.JitGm));
        int a1n = m.Sum(r => r.A1N), a1l = m.Sum(r => r.A1Lost), a2n = m.Sum(r => r.A2N), a2l = m.Sum(r => r.A2Lost);
        w.A1 = new RttStats { Probes = a1n, Lost = a1l };
        w.A2 = new RttStats { Probes = a2n, Lost = a2l };
        w.InetLossPct = MinLoss(w.A1, w.A2);
        double dnsW = 0, dnsSum = 0, wq = 0; int wqN = 0;
        foreach (var r in m)
        {
            w.Seconds += r.N;
            w.RxTotal += r.Rx; w.TxTotal += r.Tx;
            w.Stalls += r.Stalls; w.Hitches += r.Hitches; w.RetrSum += r.Retr; w.SegsSum += r.Segs;
            w.OfflineSeconds += r.Offline;
            w.DnsN += r.DnsN; w.DnsFail += r.DnsFail;
            int dnsOk = r.DnsN - r.DnsFail;
            if (r.DnsAvg.HasValue && dnsOk > 0) { dnsSum += r.DnsAvg.Value * dnsOk; dnsW += dnsOk; }
            if (r.Sess.HasValue) w.GameSeconds += r.N;
            if (r.Wq.HasValue) { wq += r.Wq.Value; wqN++; }
            w.RxPeak = Math.Max(w.RxPeak, r.N > 0 ? (double)r.Rx / r.N : 0);
            w.TxPeak = Math.Max(w.TxPeak, r.N > 0 ? (double)r.Tx / r.N : 0);
        }
        if (dnsW > 0) w.DnsAvg = dnsSum / dnsW;
        if (w.Seconds > 0) { w.RxAvg = (double)w.RxTotal / w.Seconds; w.TxAvg = (double)w.TxTotal / w.Seconds; }
        if (w.SegsSum > 0) w.RetransPct = 100.0 * w.RetrSum / w.SegsSum;
        if (wqN > 0) w.WifiQ = wq / wqN;
        bool prevOff = false;
        foreach (var r in m)
        {
            bool off = r.Offline >= 3;
            if (off && !prevOff) w.Outages++;
            prevOff = off;
        }
        w.Etw = true;
        double cs = 0, cn = 0, rs = 0, rn = 0, gs = 0, gn = 0, fs = 0, fn = 0; int high = 0, hn = 0;
        var lows = new List<float>();
        foreach (var r in m)
        {
            if (r.CpuAvg is double c) { cs += c * r.N; cn += r.N; hn++; if (c >= 90) high++; }
            if (r.RamAvg is double ra) { rs += ra * r.N; rn += r.N; }
            if (r.GpuAvg is double g) { gs += g * r.N; gn += r.N; }
            if (r.FpsAvg is double f && r.Sess.HasValue) { fs += f * r.N; fn += r.N; w.FrameSeconds += r.N; }
            if (r.FpsLow is double fl && r.Sess.HasValue) lows.Add((float)fl);
            if (r.CpuMax is double cm) w.CpuMax = double.IsNaN(w.CpuMax) ? cm : Math.Max(w.CpuMax, cm);
            if (r.CoreMax is double co) w.CoreP95 = double.IsNaN(w.CoreP95) ? co : Math.Max(w.CoreP95, co);
            if (r.RamMax is double rm) w.RamMax = double.IsNaN(w.RamMax) ? rm : Math.Max(w.RamMax, rm);
            if (r.GpuMax is double gm) w.GpuP95 = double.IsNaN(w.GpuP95) ? gm : Math.Max(w.GpuP95, gm);
            if (r.GTempMax is double tm) w.GpuTempMax = double.IsNaN(w.GpuTempMax) ? tm : Math.Max(w.GpuTempMax, tm);
            if (r.DiskMax is double dm) w.DiskP95 = double.IsNaN(w.DiskP95) ? dm : Math.Max(w.DiskP95, dm);
            w.Stutters += r.Stut; w.BatterySecs += r.BattS;
            if (r.Sess.HasValue) w.BatteryGameSecs += r.BattS;
        }
        if (cn > 0) { w.CpuAvg = cs / cn; w.HwSeconds = (int)cn; w.CpuHighShare = (double)high / hn; w.CpuP95 = w.CpuMax; }
        if (rn > 0) w.RamAvg = rs / rn;
        if (gn > 0) w.GpuAvg = gs / gn;
        if (fn > 0) w.FpsAvg = fs / fn;
        if (lows.Count > 0) w.FpsLow = Pctl(lows, 0.05);
        w.IsLaptop = w.BatterySecs > 0;
        return w;
    }

    static RttStats ApproxRtt(IReadOnlyList<MinuteRow> m, Func<MinuteRow, (double? avg, double? max, int n, int lost, double? jit)> f)
    {
        var r = new RttStats();
        double sum = 0, jsum = 0; int ok = 0, jn = 0;
        var avgs = new List<float>();
        double max = double.NaN;
        foreach (var row in m)
        {
            var (avg, mx, n, lost, jit) = f(row);
            r.Probes += n; r.Lost += lost;
            int good = n - lost;
            if (avg.HasValue && good > 0)
            {
                sum += avg.Value * good; ok += good; avgs.Add((float)avg.Value);
                if (jit.HasValue) { jsum += jit.Value * good; jn += good; }
            }
            if (mx.HasValue) max = double.IsNaN(max) ? mx.Value : Math.Max(max, mx.Value);
        }
        if (ok == 0) return r;
        r.Avg = sum / ok; r.Max = max;
        var a = avgs.ToArray(); Array.Sort(a);
        r.P50 = RttStats.Pct(a, 0.5); r.P95 = RttStats.Pct(a, 0.95); r.Min = a[0];
        r.Jitter = jn > 0 ? jsum / jn : double.NaN;
        double thr = Math.Max(r.P50 * 2, r.P50 + 40);
        r.Spikes = m.Count(row => f(row).max is double x && x > thr);
        return r;
    }
}

internal sealed class MetricResult
{
    public string Key = "", Title = "", Text = "", Should = "", Explain = "", Sub = "";
    /// <summary>Plain sentence used as the verdict's reason when this measure decides it.</summary>
    public string? Why;
    public double? Value;
    public string Unit = "";
    public int Grade = -1;          // 0..4, -1 = no data, 5 = information only (not good or bad)
    public string Group = "net";
    public string GradeLabel => Grades.Label(Grade);
}

internal sealed class LagCause
{
    public int Net, Pc, Both, Seconds;
    public string Verdict = "", Detail = "";
}

internal sealed class Finding
{
    public int Sev; // 0 info, 1 worth fixing, 2 serious
    public string Title = "", Detail = "", Fix = "", Evidence = "";
}

internal sealed class Assessment
{
    public int Overall = -1;
    public string Headline = "", Reason = "";
    public List<MetricResult> Metrics = new();
    public List<Finding> Findings = new();
    public WindowStats Stats = new();
    public int PcOverall = -1;
    public string PcHeadline = "", PcReason = "";
    public List<MetricResult> PcMetrics = new();
    public LagCause? Cause;
}

internal sealed class AnalysisContext
{
    public string ConnKind = "";
    public long LinkMbps;
    public WifiInfo? Wifi;
    public bool GameMode, Live;
    public string? GameName, ServerPlace, ServerOwner;
    public string PingMode = "server";
    public List<(string label, long bytes)> OtherApps = new();
    public List<EventRow> Outages = new();
    public List<StallRow> StallRows = new();
    public IReadOnlyList<Sample>? Samples;
    public List<string> DnsServers = new();
    public double EveningExtraMs = double.NaN;
}

internal static class Grades
{
    public static readonly string[] Labels = { "Excellent", "Good", "Okay", "Poor", "Very bad" };
    public static string Label(int g) => g < 0 ? "No data" : g == 5 ? "Info" : Labels[Math.Min(g, 4)];

    public static int Lower(double v, double a, double b, double c, double d) =>
        double.IsNaN(v) ? -1 : v <= a ? 0 : v <= b ? 1 : v <= c ? 2 : v <= d ? 3 : 4;

    public static int Higher(double v, double a, double b, double c, double d) =>
        double.IsNaN(v) ? -1 : v >= a ? 0 : v >= b ? 1 : v >= c ? 2 : v >= d ? 3 : 4;

    public static string Headline(int g, bool game) => g switch
    {
        0 => game ? "Excellent: a great connection for this game" : "Excellent: your connection is great for gaming",
        1 => "Good: your connection is fine for gaming",
        2 => "Okay: playable, but not perfect",
        3 => "Poor: you will notice lag",
        4 => "Very bad: expect serious lag or disconnects",
        _ => "Collecting data…",
    };

    const string ExplainGamePing = "How long it takes for your actions to reach the game server and come back. Lower feels more responsive. It mostly depends on how far away the server is.";
    const string ExplainInetPing = "Ping to big, nearby internet servers (Cloudflare 1.1.1.1 and Google 8.8.8.8). It shows how quick your own internet line is, without the game server's distance.";
    const string ExplainJitter = "How much your ping jumps around from second to second. High jitter makes movement and hit registration feel inconsistent.";
    const string ExplainLoss = "Messages between you and the server that never arrive. Even 1–2% causes rubber-banding, teleporting players and shots that don't register.";
    const string ExplainFreezes = "Moments when updates from the game server stopped arriving for a quarter of a second or more while your PC kept sending. You feel these as lag spikes, freezes or rubber-banding.";
    const string ExplainHitches = "Moments when the game on your PC stopped sending data for a quarter of a second or more while the server kept sending. That usually means the game itself stuttered (CPU, GPU, disk or a background program), not the internet.";
    const string ExplainRouter = "Ping from your PC to your own router (the box at home). It should be tiny and steady. If it is high, jumpy or losing packets, the problem is inside your home (Wi-Fi or cable), not your provider.";
    const string ExplainDns = "How fast names like 'google.com' are turned into server addresses. Slow or failing DNS makes games slow to log in and find matches, and websites slow to start loading. It does not change in-game ping.";
    const string ExplainWifi = "How strong your Wi-Fi signal is where the PC is. A weak signal causes ping spikes and packet loss. Moving closer to the router, using 5 GHz, or a cable fixes it.";
    const string ExplainLink = "The speed your PC and router agreed on over the cable. 1000 Mbps (1 Gbps) is normal. 100 Mbps usually means an old or damaged cable or port, which caps your download speed.";
    const string ExplainBackground = "Downloads, updates and streams running while you play share your connection and can raise your ping (Steam, Windows Update and cloud backup are common culprits).";
    const string ExplainBloat = "How much your ping goes up when your connection is busy with downloads or uploads. A big increase is called bufferbloat: it makes ping spike whenever something downloads.";
    const string ExplainRetrans = "Share of internet data your PC had to send again because it got lost on the way. A high value is another sign of packet loss.";
    const string ExplainOutages = "Times your internet stopped working completely for 3 seconds or more.";

    static MetricResult M(string key, string title, double v, string text, string unit, int grade, string should, string explain, string sub = "") =>
        new() { Key = key, Title = title, Value = double.IsNaN(v) ? null : Math.Round(v, 2), Text = text, Unit = unit, Grade = grade, Should = should, Explain = explain, Sub = sub };

    public static Assessment Assess(WindowStats w, AnalysisContext c)
    {
        var a = new Assessment { Stats = w };
        var list = a.Metrics;
        bool wifi = c.ConnKind == "Wi-Fi";
        bool game = c.GameMode && w.GameSeconds > 0;
        bool serverPing = game && w.Game.Has && c.PingMode != "none";

        if (serverPing)
        {
            bool hop = c.PingMode == "hop";
            list.Add(M("gamePing", hop ? "Ping toward game server" : "Ping to game server", w.Game.Avg, Fmt.Ms(w.Game.Avg), "ms",
                Lower(w.Game.Avg, 30, 60, 90, 140), "under 60 ms",
                ExplainGamePing + (hop ? " This server ignores ping, so LagLens pings the last router in front of it." : ""),
                double.IsNaN(w.Game.P95) ? "" : $"95% of the time under {Fmt.Ms(w.Game.P95)}"));
        }
        list.Add(M("inetPing", "Internet ping", w.Inet.Avg, Fmt.Ms(w.Inet.Avg), "ms", Lower(w.Inet.Avg, 20, 40, 70, 120), "under 40 ms",
            ExplainInetPing, double.IsNaN(w.Inet.P95) ? "" : $"95% of the time under {Fmt.Ms(w.Inet.P95)}"));

        double jit = serverPing ? w.Game.Jitter : w.Inet.Jitter;
        list.Add(M("jitter", "Jitter (ping stability)", jit, Fmt.Ms(jit), "ms", Lower(jit, 3, 8, 15, 30), "under 8 ms", ExplainJitter,
            serverPing ? "measured on the game-server ping" : "measured on the internet ping"));

        bool gameLoss = serverPing && c.PingMode == "server" && w.Game.Probes >= 30;
        double loss = gameLoss ? w.Game.LossPct : w.InetLossPct;
        list.Add(M("loss", "Packet loss", loss, Fmt.Pct(loss), "%", Lower(loss, 0.1, 0.5, 1.5, 4), "0% (under 0.5%)", ExplainLoss,
            gameLoss ? "pings to the game server" : "pings to the internet"));

        if (game && w.Etw)
        {
            double ph = w.PerHour(w.Stalls);
            list.Add(M("freezes", "Game freezes", ph, w.Stalls == 0 ? "None" : $"{w.Stalls}", "", Lower(ph, 0, 2, 6, 15), "none", ExplainFreezes,
                w.Stalls == 0 ? $"in {Fmt.Dur(w.GameSeconds)} of play" : $"in {Fmt.Dur(w.GameSeconds)} (about {Fmt.Num(ph, "0")} per hour)"));
            list[^1].Why = $"The game server's data stopped arriving {w.Stalls} time{(w.Stalls == 1 ? "" : "s")} in {Fmt.Dur(w.GameSeconds)} (should be never).";
            double hh = w.PerHour(w.Hitches);
            list.Add(M("hitches", "PC hitches", hh, w.Hitches == 0 ? "None" : $"{w.Hitches}", "", Lower(hh, 0, 2, 6, 15), "none", ExplainHitches,
                w.Hitches == 0 ? "the game kept sending smoothly" : $"about {Fmt.Num(hh, "0")} per hour"));
            list[^1].Why = $"Your PC froze {w.Hitches} time{(w.Hitches == 1 ? "" : "s")} during the game (should be never).";
        }

        int rg = wifi ? Lower(w.Gw.P95, 5, 15, 35, 80) : Lower(w.Gw.P95, 2, 4, 10, 25);
        int rgSpeed = rg;
        if (rg >= 0 && w.Gw.Probes >= 20)
        {
            if (w.Gw.LossPct >= 1) rg = Math.Max(rg, 3);
            else if (w.Gw.LossPct >= 0.3) rg = Math.Max(rg, 2);
        }
        string routerWhy = rg > rgSpeed
            ? $"{Fmt.Pct(w.Gw.LossPct)} of pings to your router were lost (should be none)."
            : $"Ping to your router spikes up to {Fmt.Ms(w.Gw.P95)} (should stay {(wifi ? "under 8 ms" : "under 2 ms")}).";
        string routerSub = $"spikes up to {Fmt.Ms(w.Gw.P95)}" + (w.Gw.Lost > 0 ? $" · {Fmt.Pct(w.Gw.LossPct)} lost" : "");
        if (w.RouterHarmless && rg >= 2)
        {
            rg = 1;
            routerSub = $"spikes up to {Fmt.Ms(w.Gw.Max)}, but they didn't slow your traffic (harmless)";
        }
        if (w.Gw.Probes > 0)
            list.Add(M("routerPing", "Router ping", w.Gw.Avg, Fmt.Ms(w.Gw.Avg), "ms", rg,
                wifi ? "under 8 ms and steady" : "under 2 ms and steady", ExplainRouter, routerSub));
        if (w.Gw.Probes > 0) list[^1].Why = routerWhy;

        if (w.DnsN > 0)
        {
            double failPct = 100.0 * w.DnsFail / w.DnsN;
            int dgSpeed = Lower(w.DnsAvg, 20, 50, 100, 250), dg = dgSpeed;
            if (failPct >= 20) dg = 4; else if (failPct >= 5) dg = Math.Max(dg, 3); else if (w.DnsFail > 0) dg = Math.Max(dg, 2);
            list.Add(M("dns", "DNS speed", w.DnsAvg, Fmt.Ms(w.DnsAvg), "ms", dg, "under 50 ms", ExplainDns,
                w.DnsFail > 0 ? $"{w.DnsFail} of {w.DnsN} lookups failed" : $"{w.DnsN} lookup{(w.DnsN == 1 ? "" : "s")}, none failed"));
            if (dg > dgSpeed) list[^1].Why = $"{w.DnsFail} of {w.DnsN} DNS lookups failed (should be none).";
        }

        if (wifi && !double.IsNaN(w.WifiRssi))
            list.Add(M("wifi", "Wi-Fi signal", w.WifiRssi, $"{Math.Round(w.WifiRssi)} dBm", "dBm", Higher(w.WifiRssi, -50, -60, -67, -75),
                "stronger than -60 dBm", ExplainWifi,
                c.Wifi != null ? $"{c.Wifi.Band} · channel {c.Wifi.Channel} · quality {Fmt.Num(w.WifiQ, "0")}%" : $"quality {Fmt.Num(w.WifiQ, "0")}%"));

        if (c.ConnKind == "Ethernet" && c.LinkMbps > 0)
            list.Add(M("link", "Cable link speed", c.LinkMbps, c.LinkMbps >= 1000 ? $"{c.LinkMbps / 1000.0:0.#} Gbps" : $"{c.LinkMbps} Mbps", "Mbps",
                Higher(c.LinkMbps, 1000, 500, 100, 10), "1 Gbps", ExplainLink));

        if (game && w.Etw && !double.IsNaN(w.OtherAvg))
        {
            double mbps = w.OtherAvg * 8 / 1e6;
            list.Add(M("background", "Other apps while playing", mbps, Fmt.Rate(w.OtherAvg), "Mbps", Lower(mbps, 0.25, 1, 4, 12), "close to 0",
                ExplainBackground, c.OtherApps.Count > 0 ? "mostly " + c.OtherApps[0].label : ""));
        }

        if (!double.IsNaN(w.BloatMs))
            list.Add(M("bloat", "Ping when the line is busy", Math.Max(0, w.BloatMs), w.BloatMs < 1 ? "+0 ms" : "+" + Fmt.Ms(w.BloatMs), "ms",
                Lower(w.BloatMs, 5, 30, 60, 200), "under +30 ms", ExplainBloat,
                $"{Fmt.Ms(w.IdlePing)} when idle → {Fmt.Ms(w.LoadedPing)} when busy"));
            list[^1].Why = $"Your ping jumps from {Fmt.Ms(w.IdlePing)} to {Fmt.Ms(w.LoadedPing)} when the connection is busy with downloads (should rise less than 30 ms).";

        if (w.SegsSum > 5000 && !double.IsNaN(w.RetransPct))
        {
            // Only graded when pings also lose packets: retries of connections to unreachable addresses count here too.
            bool lossSeen = (!double.IsNaN(w.InetLossPct) && w.InetLossPct >= 0.3) || (!double.IsNaN(w.Gw.LossPct) && w.Gw.LossPct >= 0.3);
            list.Add(M("retrans", "TCP data re-sent", w.RetransPct, Fmt.Pct(w.RetransPct), "%", lossSeen ? Lower(w.RetransPct, 0.5, 1, 2, 5) : 5,
                lossSeen ? "under 1%" : "For info: only counts as a problem when pings also get lost", ExplainRetrans,
                lossSeen ? "" : "connection retries to unreachable addresses are counted too"));
        }

        if (!c.Live)
        {
            int outs = Math.Max(w.Outages, c.Outages.Count);
            long down = c.Outages.Count > 0 ? c.Outages.Sum(o => Math.Max(0, (o.End ?? o.Ts) - o.Ts)) : w.OfflineSeconds;
            list.Add(M("outages", "Internet drops", outs, outs == 0 ? "None" : $"{outs}", "", Lower(outs, 0, 0.5, 1, 3), "none", ExplainOutages,
                outs == 0 ? "no drops" : $"{Fmt.Dur(down)} offline in total"));
            list[^1].Why = $"Your internet dropped {outs} time{(outs == 1 ? "" : "s")} ({Fmt.Dur(down)} offline in total).";
        }

        var primary = new HashSet<string> { serverPing ? "gamePing" : "inetPing", "jitter", "loss", "freezes", "routerPing", "outages" };
        int overall = -1;
        MetricResult? worst = null;
        foreach (var m in list)
        {
            if (m.Grade < 0 || m.Grade > 4) continue;   // no data, or information only
            int g = m.Grade;
            if (m.Key == "dns" && g < 3) continue; // a few failed lookups don't make gaming worse
            if (!primary.Contains(m.Key)) g = Math.Min(g, m.Key == "hitches" ? 3 : 2);
            if (g > overall) { overall = g; worst = m; }
        }
        a.Overall = overall;
        a.Headline = Headline(overall, game);
        a.Reason = overall < 0 ? "Collecting data…"
            : overall <= 1 || worst == null ? "Ping, stability and packet loss all look healthy."
            : worst.Why ?? $"{worst.Title} is {worst.Text} (should be {worst.Should}).";
        AssessPc(w, c, a);
        a.Findings = Diagnose(w, c, a);
        return a;
    }

    const string ExplainCpu = "How busy your processor is, over all its cores. Near 100%, games stutter and even network data gets handled late. One core stuck at 100% can hold a game back even when the total looks fine.";
    const string ExplainCpuSpeed = "How fast your processor runs while it is busy, compared with its normal speed. Well below 100% means it is slowing down to save power or because it is too hot.";
    const string ExplainRam = "How much of your memory (RAM) is in use. Above about 90%, Windows starts moving things to the disk, which causes stutters.";
    const string ExplainGpu = "How hard your graphics card is working. Near 100% while gaming is normal: it just means the graphics card is what decides your FPS.";
    const string ExplainGpuTemp = "Graphics card temperature. Above about 85 °C most cards slow themselves down to cool off, and your FPS drops.";
    const string ExplainFps = "Frames per second the game draws. Higher and steadier feels smoother. FPS drops feel like lag even when the internet is perfect.";
    const string ExplainStutter = "Frames that took far longer than usual (3× the normal frame time and at least 25 ms). You see them as hitches or micro-freezes.";
    const string ExplainTearing = "Tearing is a horizontal 'cut' in the picture when frames arrive out of step with your screen. It can happen when VSync is off. G-Sync/FreeSync with an FPS cap removes it; VSync also does but adds a little input delay.";
    const string ExplainDisk = "How long your disk takes to answer. Slow answers while gaming cause loading hitches and stutters.";
    const string ExplainPower = "Laptops lower processor and graphics power on battery, which often cuts FPS a lot.";

    static string P0(double v) => double.IsNaN(v) ? "–" : $"{Math.Round(v):0}%";

    static void AssessPc(WindowStats w, AnalysisContext c, Assessment a)
    {
        var L = a.PcMetrics;
        bool game = c.GameMode && w.GameSeconds > 0;
        if (w.HwSeconds == 0) { a.PcOverall = -1; a.PcHeadline = "No PC data yet"; a.PcReason = ""; return; }
        void Add(MetricResult m) { m.Group = "pc"; L.Add(m); }

        double high = w.CpuHighShare * 100;
        Add(M("cpu", "CPU load", w.CpuAvg, P0(w.CpuAvg), "%", Lower(high, 1, 5, 15, 40), "under 90% most of the time", ExplainCpu,
            $"peaks at {P0(w.CpuMax)}" + (double.IsNaN(w.CoreP95) ? "" : $" · busiest core {P0(w.CoreP95)}")));
        L[^1].Why = $"Your processor was above 90% busy {P0(high)} of the time (should be rare).";
        if (!double.IsNaN(w.CpuPerfLoaded))
        {
            Add(M("cpuSpeed", "CPU speed when busy", w.CpuPerfLoaded, $"{Math.Round(w.CpuPerfLoaded):0}%", "%", Higher(w.CpuPerfLoaded, 90, 75, 60, 45),
                "near 100% or more", ExplainCpuSpeed, "of its normal speed"));
            L[^1].Why = $"Your processor ran at only {Math.Round(w.CpuPerfLoaded):0}% of its normal speed while busy (power saving or heat).";
        }
        if (!double.IsNaN(w.RamAvg))
        {
            Add(M("ram", "Memory (RAM) used", w.RamAvg, P0(w.RamAvg), "%", Lower(w.RamMax, 75, 85, 92, 96), "under 85%", ExplainRam, $"highest {P0(w.RamMax)}"));
            L[^1].Why = $"Memory use reached {P0(w.RamMax)} (should stay under 85%).";
        }
        if (!double.IsNaN(w.GpuAvg))
            Add(M("gpu", "Graphics card busy", w.GpuAvg, P0(w.GpuAvg), "%", 5, "Not good or bad by itself: high is normal while gaming", ExplainGpu, $"busiest {P0(w.GpuP95)}"));
        if (!double.IsNaN(w.GpuTempMax))
        {
            Add(M("gpuTemp", "GPU temperature", w.GpuTempMax, $"{Math.Round(w.GpuTempMax):0} °C", "°C", Lower(w.GpuTempMax, 75, 83, 87, 92), "under 83 °C",
                ExplainGpuTemp, double.IsNaN(w.GpuTempAvg) ? "the highest reading" : $"the highest reading · average {Math.Round(w.GpuTempAvg):0} °C"));
            L[^1].Why = $"Your graphics card reached {Math.Round(w.GpuTempMax):0} °C (should stay under 83 °C).";
        }
        if (game && w.FrameSeconds >= 10 && !double.IsNaN(w.FpsAvg))
        {
            Add(M("fps", "FPS (frames per second)", w.FpsAvg, $"{Math.Round(w.FpsAvg):0}", "fps", Higher(w.FpsLow, 100, 60, 40, 25),
                w.Refresh > 0 ? $"steady, ideally near your screen's {w.Refresh} Hz" : "steady and above 60", ExplainFps,
                double.IsNaN(w.FpsLow) ? "" : $"drops to {Math.Round(w.FpsLow):0} at worst"));
            L[^1].Why = $"Your FPS dropped to {Math.Round(w.FpsLow):0} at worst (average {Math.Round(w.FpsAvg):0}).";
            double ph = w.PerHour(w.Stutters);
            Add(M("stutter", "Frame stutters", ph, w.Stutters == 0 ? "None" : $"{w.Stutters}", "", Lower(ph, 5, 20, 60, 180), "rare", ExplainStutter,
                w.Stutters == 0 ? "frames were smooth" : $"about {Math.Round(ph):0} per hour · longest frame {Fmt.Ms(w.FtMax)}"));
            L[^1].Why = $"The game stuttered {w.Stutters} times (frames far slower than normal).";
            if (w.VsyncOff + w.VsyncOn > 0)
            {
                bool off = w.VsyncOff >= w.VsyncOn;
                string t = !off ? "Unlikely" : w.Refresh > 0 && w.FpsAvg > w.Refresh + 3 ? "Likely" : "Possible";
                Add(M("tearing", "Screen tearing", double.NaN, t, "", 5, "Your choice: VSync or G-Sync/FreeSync removes it", ExplainTearing,
                    off ? (w.Refresh > 0 ? $"VSync off · {Math.Round(w.FpsAvg):0} FPS on a {w.Refresh} Hz screen" : "VSync off") : "VSync on"));
            }
        }
        if (!double.IsNaN(w.DiskMsP95))
        {
            Add(M("disk", "Disk response", w.DiskMsP95, Fmt.Ms(w.DiskMsP95), "ms", Lower(w.DiskMsP95, 10, 25, 60, 150), "under 25 ms", ExplainDisk,
                double.IsNaN(w.DiskP95) ? "" : $"busy {P0(w.DiskP95)} at peaks"));
            L[^1].Why = $"Your disk took up to {Fmt.Ms(w.DiskMsP95)} to answer (should be under 25 ms).";
        }
        if (w.IsLaptop)
        {
            int batt = game ? w.BatteryGameSecs : w.BatterySecs, total = game ? w.GameSeconds : Math.Max(1, w.HwSeconds);
            bool onBatt = batt * 2 > total;
            Add(M("power", "Power", double.NaN, onBatt ? "On battery" : batt > 0 ? "Mostly plugged in" : "Plugged in", "", onBatt ? 3 : 0,
                "plugged in while gaming", ExplainPower, batt > 0 ? $"{Fmt.Dur(batt)} on battery" : ""));
            L[^1].Why = "You were running on battery: laptops cut processor and graphics power on battery.";
        }

        int worst = -1;
        MetricResult? wm = null;
        foreach (var m in L)
        {
            if (m.Grade < 0 || m.Grade > 4) continue;
            if (m.Grade > worst) { worst = m.Grade; wm = m; }
        }
        a.PcOverall = worst;
        a.PcHeadline = worst switch
        {
            0 or 1 => "Your PC is handling things well",
            2 => "Your PC is coping, with some strain",
            3 => "Your PC is struggling",
            4 => "Your PC is overloaded",
            _ => "No PC data yet",
        };
        a.PcReason = worst <= 1 ? "Processor, memory and graphics card all have room to spare." : wm?.Why ?? $"{wm?.Title} is {wm?.Text}.";

        if (game && w.LagChecked > 0)
        {
            int n = w.LagNet, p = w.LagPc, b = w.LagBoth;
            var cause = new LagCause { Net = n, Pc = p, Both = b, Seconds = w.LagChecked };
            int total = n + p + b;
            if (total == 0) cause.Verdict = "No laggy moments: both your connection and your PC kept up.";
            else if (n >= 2 * Math.Max(p, 1) && n > p) cause.Verdict = "Mostly the network";
            else if (p >= 2 * Math.Max(n, 1) && p > n) cause.Verdict = "Mostly your PC";
            else cause.Verdict = "Both the network and your PC";
            if (total > 0)
                cause.Detail = $"Of {total} laggy second{(total == 1 ? "" : "s")}: {n} came from the network (freezes, lost or slow pings), " +
                               $"{p} from your PC (stutters, FPS drops, hitches), {b} from both at once.";
            a.Cause = cause;
        }
    }

    static List<Finding> Diagnose(WindowStats w, AnalysisContext c, Assessment a)
    {
        var f = new List<Finding>();
        bool wifi = c.ConnKind == "Wi-Fi";
        bool game = c.GameMode && w.GameSeconds > 0;
        var router = a.Metrics.FirstOrDefault(m => m.Key == "routerPing");

        // Internet drops
        int outs = Math.Max(w.Outages, c.Outages.Count);
        if (outs > 0)
        {
            long down = c.Outages.Count > 0 ? c.Outages.Sum(o => Math.Max(0, (o.End ?? o.Ts) - o.Ts)) : w.OfflineSeconds;
            int link = c.Outages.Count(o => o.Kind == "outage-link"), rtr = c.Outages.Count(o => o.Kind == "outage-router"),
                isp = c.Outages.Count(o => o.Kind == "outage-isp");
            var parts = new List<string>();
            if (link > 0) parts.Add($"{link}× your PC lost its connection to the router (cable unplugged or Wi-Fi dropped)");
            if (rtr > 0) parts.Add($"{rtr}× your router stopped answering (it froze or restarted)");
            if (isp > 0) parts.Add($"{isp}× your internet provider was down while your router kept working");
            string fix = isp >= Math.Max(link, rtr) && isp > 0
                ? "The drops were outside your home. Note the times listed in this report and send them to your internet provider."
                : rtr >= link && rtr > 0
                    ? "Restart the router and make sure it isn't overheating or overloaded. If it keeps happening, the router may be failing."
                    : "Check the network cable, or the Wi-Fi signal where the PC is. Update the network driver and turn off power saving for the network adapter (Device Manager > adapter > Power Management).";
            f.Add(new Finding
            {
                Sev = outs >= 2 || down >= 60 ? 2 : 1,
                Title = $"Your internet dropped {outs} time{(outs == 1 ? "" : "s")} ({Fmt.Dur(down)} offline in total)",
                Detail = parts.Count > 0 ? "What failed: " + string.Join("; ", parts) + "." : "Your connection stopped responding completely for a while.",
                Fix = fix,
            });
        }

        // Home network
        double gwLoss = w.Gw.LossPct;
        if (w.RouterHarmless && w.Gw.Probes >= 30 && (w.RouterSpikes + w.RouterLost) >= 3)
            f.Add(new Finding
            {
                Sev = 0,
                Title = "Your router is slow to answer pings, which is harmless",
                Detail = $"Ping to your router jumped {w.RouterSpikes + w.RouterLost} times, but your internet ping stayed steady at those moments. " +
                         "Many routers answer pings to themselves with low priority while still passing your game's traffic at full speed, so this isn't slowing you down.",
            });
        else if (w.Gw.Probes >= 30 && router != null && (gwLoss >= 0.5 || router.Grade >= 2))
        {
            f.Add(new Finding
            {
                Sev = gwLoss >= 1 || router.Grade >= 4 ? 2 : gwLoss >= 0.5 || router.Grade >= 3 ? 1 : 0,
                Title = gwLoss >= 0.5 || router.Grade >= 3 ? "Problem inside your home network" : "Small ping spikes inside your home network",
                Detail = $"Ping from your PC to your own router averaged {Fmt.Ms(w.Gw.Avg)}, with spikes up to {Fmt.Ms(w.Gw.P95)} (worst {Fmt.Ms(w.Gw.Max)}) " +
                         $"and {Fmt.Pct(gwLoss)} of pings lost. A healthy {(wifi ? "Wi-Fi" : "cable")} connection stays under {(wifi ? "8" : "2")} ms with nothing lost. " +
                         "Anything wrong here hurts every game and app.",
                Fix = wifi
                    ? "Use a network cable if you can. Otherwise move closer to the router, connect to its 5 GHz (or 6 GHz) network, keep the router out in the open, and restart it."
                    : "Try a different network cable and another port on the router, restart the router, and update your network card driver.",
                Evidence = $"router ping avg {Fmt.Ms(w.Gw.Avg)}, 95th percentile {Fmt.Ms(w.Gw.P95)}, max {Fmt.Ms(w.Gw.Max)}, loss {Fmt.Pct(gwLoss)} of {w.Gw.Probes} pings",
            });
        }

        // Provider loss
        double inetLoss = w.InetLossPct;
        if (!double.IsNaN(inetLoss) && w.A1.Probes + w.A2.Probes >= 120 && inetLoss - (double.IsNaN(gwLoss) ? 0 : gwLoss) >= 0.5)
        {
            f.Add(new Finding
            {
                Sev = inetLoss >= 1.5 ? 2 : 1,
                Title = "Packet loss in your internet provider's network",
                Detail = $"Your router answered {Fmt.Pct(100 - (double.IsNaN(gwLoss) ? 0 : gwLoss))} of pings, but {Fmt.Pct(inetLoss)} of pings to the internet " +
                         "(Cloudflare 1.1.1.1 and Google 8.8.8.8) got no reply. So the loss happens after your router: on the line to your provider or inside their network.",
                Fix = "Restart your modem/router and check the cable from the wall socket or fibre box. If it continues, contact your internet provider and give them this report.",
                Evidence = $"loss to 1.1.1.1 {Fmt.Pct(w.A1.LossPct)}, to 8.8.8.8 {Fmt.Pct(w.A2.LossPct)}, to router {Fmt.Pct(gwLoss)}",
            });
        }

        // Game server loss that the rest of the path doesn't show
        if (game && c.PingMode == "server" && w.Game.Probes >= 60 && w.Game.LossPct >= 0.5 &&
            (double.IsNaN(inetLoss) || inetLoss <= w.Game.LossPct - 0.3) && (double.IsNaN(gwLoss) || gwLoss < 0.5))
        {
            f.Add(new Finding
            {
                Sev = w.Game.LossPct >= 1.5 ? 2 : 1,
                Title = "Packets get lost on the way to the game server",
                Detail = $"{Fmt.Pct(w.Game.LossPct)} of pings to the game server got no reply, while your router and nearby internet servers answered " +
                         $"(internet loss {Fmt.Pct(inetLoss)}). So the loss happens further away: on the route to the server or in the server's own network.",
                Fix = "Try another server region. If it happens on every server of this game but not in other games, report it to the game's support with this report. " +
                      "Some servers drop a few pings on purpose: if there were no game freezes, the game itself was probably not affected.",
            });
        }

        // Unsteady ping
        var jitM = a.Metrics.FirstOrDefault(m => m.Key == "jitter");
        if (jitM != null && jitM.Grade >= 2 && jitM.Value.HasValue)
        {
            f.Add(new Finding
            {
                Sev = jitM.Grade >= 4 ? 2 : jitM.Grade == 3 ? 1 : 0,
                Title = "Your ping is unsteady (jitter)",
                Detail = $"Your ping changed by {jitM.Text} on average from one second to the next (a steady connection stays under 8 ms). Unsteady ping makes movement and shots feel inconsistent.",
                Fix = wifi
                    ? "Wi-Fi is the most common cause: use a network cable, or move closer to the router and use its 5 GHz network."
                    : "This usually comes from other traffic on your connection (downloads or streams, also on other devices at home) or from congestion at your provider. Pause downloads and compare at a quieter time of day.",
            });
        }

        // Slow internet line
        var inetM = a.Metrics.FirstOrDefault(m => m.Key == "inetPing");
        if (inetM != null && inetM.Grade >= 2 && w.Inet.Has && (router?.Grade ?? 0) <= 1)
        {
            f.Add(new Finding
            {
                Sev = inetM.Grade >= 3 ? 1 : 0,
                Title = "Your internet line itself has high ping",
                Detail = $"Even big servers close to you (Cloudflare and Google) take {Fmt.Ms(w.Inet.Avg)} to answer; most fixed lines manage under 40 ms. Your home network is fine, so the delay is on your provider's side.",
                Fix = "This is normal for mobile data and satellite internet. On cable or fibre, restart the modem/router, make sure nothing is downloading, and ask your provider about it.",
            });
        }

        // Bufferbloat
        if (!double.IsNaN(w.BloatMs) && w.BloatMs >= 30)
        {
            f.Add(new Finding
            {
                Sev = w.BloatMs >= 100 ? 2 : 1,
                Title = "Your ping jumps when the connection is busy (bufferbloat)",
                Detail = $"While this PC was downloading or uploading a lot, internet ping rose from about {Fmt.Ms(w.IdlePing)} to {Fmt.Ms(w.LoadedPing)}.",
                Fix = "Pause or speed-limit big downloads while you play (Steam, Windows Update, cloud backup, torrents). If your router has QoS, SQM or a 'gaming' mode, turn it on.",
            });
        }

        // Spikes that are not caused by this PC
        double spikesPerHour = w.PerHour(w.Inet.Spikes);
        if (!w.Approx && w.Inet.Probes >= 300 && spikesPerHour >= 10 && !double.IsNaN(w.IdleSpikeShare) && w.IdleSpikeShare >= 0.6 &&
            (router?.Grade ?? 0) <= 2)
        {
            f.Add(new Finding
            {
                Sev = 1,
                Title = "Ping spikes even when this PC isn't busy",
                Detail = $"Internet ping spiked {w.Inet.Spikes} times, and {Fmt.Pct(w.IdleSpikeShare * 100)} of the spikes happened while this PC was barely using the internet. Your router ping stayed normal.",
                Fix = "Another device at home (TV, phone, console, another PC) may be downloading or streaming, or your provider is congested. Ask others to pause big downloads while you play, and compare at another time of day.",
            });
        }

        // Far-away server
        if (game && w.Game.Has && c.PingMode != "none" && w.Game.Avg >= 60 && w.Inet.Has && w.Inet.Avg <= 45 && w.Game.LossPct < 1)
        {
            f.Add(new Finding
            {
                Sev = w.Game.Avg >= 90 ? 1 : 0,
                Title = w.Game.Avg >= 90 ? "The game server is far away" : "Most of your game ping is the distance to the server",
                Detail = $"Your internet itself is quick ({Fmt.Ms(w.Inet.Avg)} to nearby servers), but the game server" +
                         (string.IsNullOrEmpty(c.ServerPlace) ? "" : $" in {c.ServerPlace}") +
                         $" answers in {Fmt.Ms(w.Game.Avg)}. Most of that delay is the distance to the server, not a fault on your side.",
                Fix = "If the game lets you choose a server region, pick the closest one. Otherwise there is little you can change; VPNs rarely help.",
            });
        }

        // Freezes
        if (game && w.Stalls >= 3 && w.PerHour(w.Stalls) >= 2)
        {
            var net = c.StallRows.Where(s => s.Kind == "net").ToList();
            int withLocal = net.Count(s => LocalLossNear(c.Samples, s));
            bool local = net.Count > 0 && withLocal * 2 >= net.Count;
            f.Add(new Finding
            {
                Sev = w.PerHour(w.Stalls) >= 6 ? 2 : 1,
                Title = $"Data from the game server stopped {w.Stalls} times",
                Detail = local
                    ? $"{withLocal} of these freezes happened while your own connection was losing packets, so fixing that loss should fix them."
                    : "At those moments your router and internet pings were normal, so the hold-up was further away: on the route to the game server or on the server itself.",
                Fix = local
                    ? "Fix the packet-loss problem described above."
                    : "If this happens in every match, try another server region, check the game's server status, and report it to the game's support. If it only happens at busy times of day, your provider's route to the server may be congested.",
                Evidence = $"{w.Stalls} gaps of ≥250 ms in server data while the PC kept sending; {withLocal} coincided with ping loss",
            });
        }

        // PC hitches
        if (game && w.Hitches >= 3)
        {
            f.Add(new Finding
            {
                Sev = w.PerHour(w.Hitches) >= 6 ? 2 : 1,
                Title = $"Your PC froze {w.Hitches} times during the game",
                Detail = "The game on this PC stopped sending data for a moment while the server kept sending. That points to the PC itself (a stutter in the game), not the internet.",
                Fix = "Close heavy background programs, update the graphics driver, check CPU/GPU temperatures, cap FPS slightly below your monitor's refresh rate, and keep the game on an SSD.",
            });
        }

        // Background traffic while playing
        if (game && w.Etw && !double.IsNaN(w.OtherAvg))
        {
            double mbps = w.OtherAvg * 8 / 1e6;
            long top = c.OtherApps.Count > 0 ? c.OtherApps[0].bytes : 0;
            if (mbps >= 1 || top >= 200_000_000)
            {
                f.Add(new Finding
                {
                    Sev = mbps >= 8 ? 2 : 1,
                    Title = "Other apps used your internet while you played",
                    Detail = "While the game ran, other programs moved " +
                             string.Join(", ", c.OtherApps.Take(4).Select(x => $"{x.label} {Fmt.Bytes(x.bytes)}")) +
                             $" (about {Fmt.Rate(w.OtherAvg)} on average).",
                    Fix = "Pause them while you play. Steam: Settings > Downloads > turn off 'Allow downloads during gameplay'. Windows Update: Settings > Windows Update > Pause updates. Pause cloud backup and sync apps.",
                });
            }
        }

        // DNS
        if (w.DnsN >= 4)
        {
            double failPct = 100.0 * w.DnsFail / w.DnsN;
            string servers = c.DnsServers.Count > 0 ? $" ({string.Join(", ", c.DnsServers)})" : "";
            if (failPct >= 10 || (w.DnsAvg >= 100 && !double.IsNaN(w.DnsAvg)))
                f.Add(new Finding
                {
                    Sev = failPct >= 10 ? 2 : 1,
                    Title = failPct >= 10 ? "DNS lookups are failing" : "DNS is slow",
                    Detail = $"Your DNS server{servers} answered in {Fmt.Ms(w.DnsAvg)} on average and failed {Fmt.Pct(failPct)} of the time. " +
                             "DNS turns names like 'google.com' into addresses; when it's slow or failing, logins, matchmaking and websites are slow to start. It doesn't change in-game ping.",
                    Fix = "Switch to a public DNS: Windows Settings > Network & internet > your connection > DNS server assignment > Edit > Manual, then use 1.1.1.1 and 8.8.8.8.",
                });
        }

        // Wi-Fi
        if (wifi)
        {
            double rssi = !double.IsNaN(w.WifiRssi) ? w.WifiRssi : c.Wifi?.Rssi ?? double.NaN;
            if (!double.IsNaN(rssi) && rssi < -67)
                f.Add(new Finding
                {
                    Sev = rssi < -75 ? 2 : 1,
                    Title = "Weak Wi-Fi signal",
                    Detail = $"Your Wi-Fi signal is {Math.Round(rssi)} dBm (stronger than -60 dBm is good). Weak signal makes ping jumpy and loses packets.",
                    Fix = "Move the PC or router so fewer walls are in between, use a Wi-Fi extender/mesh, or use a network cable.",
                });
            if (c.Wifi?.Band == "2.4 GHz")
                f.Add(new Finding
                {
                    Sev = 1,
                    Title = "Your PC uses 2.4 GHz Wi-Fi",
                    Detail = "2.4 GHz reaches further but is slower and suffers from interference (neighbours' Wi-Fi, Bluetooth, microwaves).",
                    Fix = "Connect to your router's 5 GHz network (often named with '5G'), or use a network cable.",
                });
        }

        if (c.ConnKind == "Ethernet" && c.LinkMbps > 0 && c.LinkMbps <= 100)
            f.Add(new Finding
            {
                Sev = 1,
                Title = $"Your cable connection runs at only {c.LinkMbps} Mbps",
                Detail = "Normal is 1000 Mbps (1 Gbps). 100 Mbps usually means an old or damaged cable or port. It barely changes ping, but it caps download speed.",
                Fix = "Try another cable (Cat5e or Cat6) and another port on the router.",
            });

        if (w.SegsSum > 20000 && !double.IsNaN(w.RetransPct) && w.RetransPct >= 2 && !double.IsNaN(w.InetLossPct) && w.InetLossPct >= 0.3)
            f.Add(new Finding
            {
                Sev = 1,
                Title = "A lot of data had to be sent again",
                Detail = $"{Fmt.Pct(w.RetransPct)} of the TCP data this PC sent had to be re-sent because it was lost on the way. That's another sign of packet loss.",
                Fix = "See the packet-loss advice above.",
            });

        if (!double.IsNaN(c.EveningExtraMs) && c.EveningExtraMs >= 15)
            f.Add(new Finding
            {
                Sev = 1,
                Title = "Your internet is slower in the evenings",
                Detail = $"Between 6 pm and midnight your internet ping was about {Fmt.Ms(c.EveningExtraMs)} higher than during the day: a sign your provider gets congested at busy hours.",
                Fix = "Report it to your provider with this report. If you can, play outside peak hours or consider another provider.",
            });

        // ---------- PC side
        var cause = a.Cause;
        if (cause != null && cause.Net + cause.Pc + cause.Both >= 3 && cause.Pc + cause.Both > 0)
        {
            int pcTotal = cause.Pc + cause.Both;
            if (cause.Verdict == "Mostly your PC" || cause.Verdict.StartsWith("Both"))
            {
                var why = new List<string>();
                if (w.PcCauseCpu > 0) why.Add($"the processor was maxed out in {w.PcCauseCpu}");
                if (w.PcCauseRam > 0) why.Add($"memory was almost full in {w.PcCauseRam}");
                if (w.PcCauseHot > 0) why.Add($"the graphics card was hot (87 °C+) in {w.PcCauseHot}");
                if (w.PcCauseDisk > 0) why.Add($"the disk was 100% busy in {w.PcCauseDisk}");
                if (w.PcCauseBattery > 0) why.Add($"the laptop was on battery in {w.PcCauseBattery}");
                f.Add(new Finding
                {
                    Sev = cause.Verdict == "Mostly your PC" ? 2 : 1,
                    Title = cause.Verdict == "Mostly your PC" ? "Most of the lag came from your PC, not the internet" : "Your PC caused part of the lag",
                    Detail = cause.Detail + (why.Count > 0 ? $" Of the {pcTotal} PC moments, " + string.Join(", ", why) + "." : " The PC wasn't obviously overloaded at those moments: look at drivers, background apps and the game's own settings."),
                    Fix = "Close heavy background programs, update the graphics driver, lower graphics settings or cap FPS, keep the laptop plugged in and well ventilated.",
                });
            }
        }
        if (w.HwSeconds >= 60 && !double.IsNaN(w.CpuHighShare) && w.CpuHighShare >= 0.15)
            f.Add(new Finding
            {
                Sev = w.CpuHighShare >= 0.4 ? 2 : 1,
                Title = "Your processor was maxed out",
                Detail = $"The CPU was above 90% busy {P0(w.CpuHighShare * 100)} of the time (peak {P0(w.CpuMax)}). When the processor is full, frames and even network data get handled late.",
                Fix = "Close background apps (browsers with many tabs, launchers, recorders, updates), lower CPU-heavy game settings (view distance, physics, crowd), or cap your FPS.",
            });
        if (!double.IsNaN(w.RamMax) && w.RamMax >= 92)
            f.Add(new Finding
            {
                Sev = w.RamMax >= 96 ? 2 : 1,
                Title = "Your memory was almost full",
                Detail = $"Memory use reached {P0(w.RamMax)}. Windows then moves things to the disk, which causes stutters.",
                Fix = "Close browsers and other big apps before playing. If it keeps happening, more RAM would help.",
            });
        if (!double.IsNaN(w.GpuTempMax) && w.GpuTempMax >= 87)
            f.Add(new Finding
            {
                Sev = w.GpuTempMax >= 92 ? 2 : 1,
                Title = "Your graphics card ran hot",
                Detail = $"It reached {Math.Round(w.GpuTempMax):0} °C. Above about 85 °C graphics cards slow down to protect themselves, so FPS drops.",
                Fix = "Clean the fans and vents, raise the back of the laptop or use a cooling pad, and cap your FPS to your screen's refresh rate.",
            });
        if (game && w.BatteryGameSecs >= 60)
            f.Add(new Finding
            {
                Sev = 1,
                Title = "You played on battery",
                Detail = $"The laptop ran on battery for {Fmt.Dur(w.BatteryGameSecs)} of the game. Laptops cut processor and graphics power on battery.",
                Fix = "Plug in the charger while gaming.",
            });
        if (!double.IsNaN(w.CpuPerfLoaded) && w.CpuPerfLoaded < 70)
            f.Add(new Finding
            {
                Sev = 1,
                Title = "Your processor slowed itself down",
                Detail = $"While busy it ran at only {Math.Round(w.CpuPerfLoaded):0}% of its normal speed: a power-saving mode or overheating.",
                Fix = "Set Windows' power mode to Best performance (Settings > System > Power), plug in the laptop, and check that its fans aren't blocked.",
            });
        if (game && w.FrameSeconds >= 30 && !double.IsNaN(w.FpsLow) && w.FpsLow < 40)
            f.Add(new Finding
            {
                Sev = w.FpsLow < 25 ? 2 : 1,
                Title = "Your FPS dropped a lot at times",
                Detail = $"Average {Math.Round(w.FpsAvg):0} FPS, but it fell to {Math.Round(w.FpsLow):0} in the worst moments. Low FPS feels like lag even on a perfect connection.",
                Fix = "Lower graphics settings (shadows, effects, resolution scale), update the graphics driver, and close background apps.",
            });
        if (game && w.FrameSeconds >= 60 && w.PerHour(w.Stutters) >= 20)
            f.Add(new Finding
            {
                Sev = w.PerHour(w.Stutters) >= 60 ? 2 : 1,
                Title = $"The game stuttered {w.Stutters} times",
                Detail = $"Frames that took far longer than usual (longest {Fmt.Ms(w.FtMax)}). These hitches come from the PC: shader compiling, background work, disk loading or an overloaded CPU/GPU.",
                Fix = "Let the game finish compiling shaders, keep it on an SSD, close background apps, and update the graphics driver.",
            });
        if (game && w.VsyncOff > w.VsyncOn && w.Refresh > 0 && !double.IsNaN(w.FpsAvg) && w.FpsAvg > w.Refresh + 3)
            f.Add(new Finding
            {
                Sev = 0,
                Title = "Screen tearing is likely",
                Detail = $"VSync is off and the game ran at {Math.Round(w.FpsAvg):0} FPS on a {w.Refresh} Hz screen, so the picture can show horizontal tears.",
                Fix = $"If it bothers you: turn on G-Sync/FreeSync and cap FPS at {w.Refresh - 3}, or turn on VSync (adds a little input delay).",
            });

        if (!w.Etw && w.Seconds > 0)
            f.Add(new Finding
            {
                Sev = 0,
                Title = "LagLens ran in limited mode",
                Detail = "Without administrator rights LagLens can't see which server a game talks to, game freezes, or which apps use the internet. Ping, loss, router and DNS checks still worked.",
                Fix = "Run LagLens as administrator (it asks when you start it).",
            });

        bool explained = f.Any(x => x.Sev == 0 && x.Title != "LagLens ran in limited mode");
        if (!f.Any(x => x.Sev > 0))
            f.Insert(0, new Finding
            {
                Sev = 0,
                Title = "Nothing is broken",
                Detail = a.Overall >= 2 && explained
                    ? "Your PC, your home network and your internet connection all worked properly. The verdict is held back only by what is explained below."
                    : game
                        ? "Ping to the game server, stability, packet loss and your home network all looked healthy."
                        : "Ping, stability, packet loss and your home network all looked healthy in this period.",
            });
        return f.Select((x, i) => (x, i)).OrderByDescending(t => t.x.Sev).ThenBy(t => t.i).Select(t => t.x).ToList();
    }

    /// <summary>Did the router or internet pings lose packets within 2 s of this freeze?</summary>
    static bool LocalLossNear(IReadOnlyList<Sample>? s, StallRow st)
    {
        if (s == null || s.Count == 0) return false;
        long a = st.TsMs / 1000 - 2, b = (st.TsMs + st.DurMs) / 1000 + 2;
        int lo = 0, hi = s.Count - 1;
        while (lo < hi) { int mid = (lo + hi) / 2; if (s[mid].Ts < a) lo = mid + 1; else hi = mid; }
        for (int i = lo; i < s.Count && s[i].Ts <= b; i++)
        {
            var x = s[i];
            if (float.IsNaN(x.Gw) || float.IsNaN(x.Inet) || (float.IsNaN(x.A1) && float.IsNaN(x.A2))) return true;
            if (float.IsNaN(x.A1) || float.IsNaN(x.A2)) return true;
        }
        return false;
    }
}
