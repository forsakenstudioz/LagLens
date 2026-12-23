using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace LagLens;

internal sealed class LiveStatus
{
    public int Grade = -1;
    public string Headline = "Starting…", Reason = "", Tooltip = "LagLens: starting…";
    public bool Online = true;
    public string? Game;
}

internal sealed class SampleRing
{
    readonly Sample[] _a;
    int _start, _count;
    readonly object _g = new();

    public SampleRing(int capacity) { _a = new Sample[capacity]; }

    public void Add(in Sample s)
    {
        lock (_g)
        {
            int i = (_start + _count) % _a.Length;
            _a[i] = s;
            if (_count < _a.Length) _count++; else _start = (_start + 1) % _a.Length;
        }
    }

    public List<Sample> Last(int n)
    {
        lock (_g)
        {
            n = Math.Min(n, _count);
            var r = new List<Sample>(n);
            for (int k = _count - n; k < _count; k++) r.Add(_a[(_start + k) % _a.Length]);
            return r;
        }
    }
}

/// <summary>
/// The always-on engine. Once per second: ping router + internet + game server, read adapter counters,
/// collect per-app traffic from ETW, track games, detect outages, and store everything.
/// All work for second F is finalised two seconds later so slow replies and ETW events have arrived.
/// </summary>
internal sealed class Monitor : IGameSink, IDisposable
{
    public readonly Store Store;
    public readonly Settings Settings;
    public readonly IpLookup Ip;
    public readonly GameTracker Games;
    public readonly InputMonitor Input;
    public readonly SampleRing Ring = new(3600);
    readonly Pinger _pinger = new();
    readonly ProcessTable _procs = new();
    public EtwNet? Etw { get; private set; }
    public string EtwState { get; private set; } = "off";
    public NetSnapshot Net { get; private set; } = new();
    public WifiInfo? Wifi { get; private set; }
    public IpInfo? Isp { get; private set; }
    public LiveStatus Status { get; private set; } = new();
    public Assessment? LiveAssessment { get; private set; }
    public RouteTracer? AnchorRoute { get; private set; }
    public long StartedAt { get; } = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>Set while the dashboard is open: a JSON snapshot is then built every second.</summary>
    public volatile bool LiveWanted;
    /// <summary>Last time (TickCount64) the phone app asked for data; snapshots are built while it is recent.</summary>
    public long PhoneSeen;
    public string? LastLiveJson { get; private set; }
    public long LastLiveAt;
    public event Action<string>? LiveJson;
    public event Action<string, string, bool>? Notify;
    public event Action<string>? GameStarted;

    HardwareMonitor? _hw;
    public HardwareMonitor? Hardware => _hw;
    readonly FrameTracker _frames = new();
    readonly HwSlot[] _hwSlots = { new(), new(), new(), new() };
    public HwReading? LastHw { get; private set; }
    uint _frameTarget;
    bool _framesSeen;
    long _frameTargetSince;
    /// <summary>Process ids of the dashboard's browser engine, to report its memory.</summary>
    public volatile uint[] DashPids = Array.Empty<uint>();
    public string FrameNote { get; private set; } = "";

    IPAddress _a1 = IPAddress.Parse("1.1.1.1"), _a2 = IPAddress.Parse("8.8.8.8");
    readonly ProbeSlot[] _slots = { new(), new(), new(), new() };
    readonly IfSlot[] _ifSlots = { new(), new(), new(), new() };
    long _prevRx = -1, _prevTx = -1, _prevRetr = -1, _prevSegs = -1;
    int _prevIf = -1;
    IPGlobalProperties? _ipProps;
    readonly List<Sample> _dbBuf = new();
    readonly OutageTracker _outage;
    readonly MinuteAcc _minute = new();
    Dictionary<FlowKey, FlowStats> _spare = new();
    readonly Dictionary<string, Traffic> _appMin = new();
    readonly Dictionary<(string app, FlowKey key), Traffic> _flowMin = new();
    long _appMinute = -1;
    readonly Dictionary<string, Traffic>[] _appsSec = { new(), new(), new(), new(), new() };
    readonly HashSet<long> _lossSecs = new();
    long _etwLost;
    long _lastNet, _lastWifi, _lastDns, _lastCleanup, _lastFlush, _lastIsp, _lastProcs, _lastAnchorTrace;
    volatile bool _netDirty = true;
    volatile bool _dnsOk = true;
    readonly CancellationTokenSource _cts = new();
    Thread? _thread;
    readonly bool _wantEtw;

    sealed class ProbeSlot
    {
        public long Sec = -1;
        public float Gw = -1, A1 = -1, A2 = -1, Game = -1, Dns = -1;
        public uint FgPid;
        public bool FgFull;
        public void Reset(long sec) { Sec = sec; Gw = A1 = A2 = Game = Dns = -1; FgPid = 0; FgFull = false; }
        public void Set(int kind, float v)
        {
            switch (kind) { case 0: Gw = v; break; case 1: A1 = v; break; case 2: A2 = v; break; case 3: Game = v; break; }
        }
    }

    sealed class IfSlot { public long Sec = -1, Rx = -1, Tx = -1; public int Retr, Segs; }
    sealed class HwSlot { public long Sec = -1; public HwReading? R; }

    public Monitor(Store store, Settings settings, bool useEtw)
    {
        Store = store;
        Settings = settings;
        Ip = new IpLookup(store);
        Games = new GameTracker(this);
        Input = new InputMonitor(this);
        _outage = new OutageTracker(this);
        _wantEtw = useEtw;
        if (IPAddress.TryParse(settings.Anchor1, out var a1)) _a1 = a1;
        if (IPAddress.TryParse(settings.Anchor2, out var a2)) _a2 = a2;
    }

    public void Start()
    {
        try { Store.CloseDangling(); } catch (Exception e) { Log.Error("close dangling", e); }
        if (_wantEtw)
        {
            Etw = new EtwNet();
            if (Etw.Start()) EtwState = "on";
            else { EtwState = "error: " + Etw.Error; Log.Warn("ETW unavailable: " + Etw.Error); Etw.Dispose(); Etw = null; }
        }
        else EtwState = "off";
        try { _hw = new HardwareMonitor(); }
        catch (Exception e) { Log.Error("hardware monitor", e); }
        NetworkChange.NetworkAddressChanged += OnNetChanged;
        NetworkChange.NetworkAvailabilityChanged += OnNetAvail;
        long now = Environment.TickCount64;
        _lastCleanup = now - 3600_000 + 90_000;
        _lastFlush = now;
        _outage.SuppressUntil = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 20;
        _thread = new Thread(Loop) { IsBackground = true, Name = "LagLens monitor", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
        Log.Info($"monitor started (ETW {EtwState})");
    }

    void OnNetChanged(object? s, EventArgs e) => _netDirty = true;
    void OnNetAvail(object? s, NetworkAvailabilityEventArgs e) => _netDirty = true;

    public void Dispose()
    {
        Input.Dispose();
        _cts.Cancel();
        _thread?.Join(4000);
        NetworkChange.NetworkAddressChanged -= OnNetChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnNetAvail;
        try
        {
            if (Games.Current != null) Games.EndSession(Games.Current.LastActive);
            Flush();
            if (_appMinute >= 0) WriteAppMinute();
        }
        catch (Exception e) { Log.Error("monitor shutdown", e); }
        Etw?.Dispose();
        _hw?.Dispose();
        Log.Info("monitor stopped");
    }

    void Loop()
    {
        long prev = 0;
        while (!_cts.IsCancellationRequested)
        {
            int wait = 1000 - DateTime.UtcNow.Millisecond + 3;
            if (_cts.Token.WaitHandle.WaitOne(wait)) break;
            long t = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (t == prev) continue;
            if (prev != 0 && (t - prev > 5 || t < prev))
            {
                // Sleep / hibernate / clock change: start the pipeline fresh and don't call the gap an outage.
                _prevRx = -1; _prevSegs = -1; _netDirty = true;
                _outage.Reset();
                _outage.SuppressUntil = t + 30;
            }
            prev = t;
            try { Tick(t); }
            catch (Exception e) { Log.Error("tick failed", e); }
        }
    }

    void Tick(long T)
    {
        long nowMs = Environment.TickCount64;
        if (_netDirty || nowMs - _lastNet > 15000) RefreshNet(T);
        ReadCounters(T - 1);
        if (Etw is { Running: true })
        {
            long lost = Etw.QueryLost();
            if (lost > _etwLost) for (long s = T - 3; s <= T; s++) _lossSecs.Add(s);
            _etwLost = lost;
            if (_lossSecs.Count > 0) _lossSecs.RemoveWhere(s => s < T - 60);
        }
        else if (Etw != null && EtwState == "on")
        {
            EtwState = "error: the network trace stopped";
            Log.Warn("ETW session stopped unexpectedly");
        }
        if (nowMs - _lastProcs > 3000) { _procs.Refresh(true); _lastProcs = nowMs; }

        var slot = _slots[T & 3];
        var (fgPid, fgFull) = Native.Foreground();
        lock (slot) { slot.Reset(T); slot.FgPid = fgPid; slot.FgFull = fgFull; }

        string mode = Settings.Mode;
        if (_hw != null)
        {
            try
            {
                var hr = _hw.Read(mode, Games.Current?.Pid ?? 0, DashPids, _procs);
                var hs = _hwSlots[(T - 1) & 3];
                hs.Sec = T - 1; hs.R = hr;
                LastHw = hr;
            }
            catch (Exception e) { Log.Warn("hardware read: " + e.Message); }
        }
        UpdateFrameTarget(mode, fgPid, fgFull, T);

        var net = Net;
        if (net.Gateway != null) Launch(slot, 0, net.Gateway);
        Launch(slot, 1, _a1);
        Launch(slot, 2, _a2);
        var m = Games.Current?.Match;
        if (m?.PingTarget != null) Launch(slot, 3, m.PingTarget);
        if (m != null && m.PingMode != "server" && T - m.LastServerRetry >= 30) { m.LastServerRetry = T; _ = RetryServer(m); }
        if (m?.Route != null && !m.Route.Busy && nowMs - m.Route.LastRunMs > (m.Route.Rounds < 3 ? 2000 : 15000)) _ = RouteRound(m);
        if (net.Dns.Count > 0 && nowMs - _lastDns > 30000) { _lastDns = nowMs; LaunchDns(slot, net.Dns); }
        if (net.Kind == "Wi-Fi")
        {
            if (nowMs - _lastWifi > 5000)
            {
                _lastWifi = nowMs;
                try { Wifi = WifiReader.Read(net.Id); } catch (Exception e) { Log.Warn("wifi read: " + e.Message); }
            }
        }
        else Wifi = null;
        if (Settings.OnlineLookups && nowMs - _lastIsp > (Isp == null ? 120_000 : 6 * 3600_000)) { _lastIsp = nowMs; _ = LookupIsp(); }
        if (net.Up && nowMs - _lastAnchorTrace > 30 * 60_000) { _lastAnchorTrace = nowMs; _ = TraceAnchor(); }

        Finalize(T - 2);

        if (nowMs - _lastFlush > 10000) Flush();
        if (nowMs - _lastCleanup > 3600_000)
        {
            _lastCleanup = nowMs;
            try { Store.Cleanup(Settings.KeepDetailDays); } catch (Exception e) { Log.Error("cleanup", e); }
        }
    }

    // ------------------------------------------------------------------ probes

    void Launch(ProbeSlot slot, int kind, IPAddress addr)
    {
        long sec;
        lock (slot) { sec = slot.Sec; slot.Set(kind, float.NaN); }
        _ = PingInto(slot, sec, kind, addr);
    }

    async Task PingInto(ProbeSlot slot, long sec, int kind, IPAddress addr)
    {
        float v = await _pinger.PingAsync(addr, 900).ConfigureAwait(false);
        lock (slot) if (slot.Sec == sec) slot.Set(kind, v);
    }

    const int DnsKeep = 20; // lookups kept per server: 10 minutes
    readonly Dictionary<string, Queue<float>> _dnsTimes = new();

    async Task<float> TimeDns(IPAddress server)
    {
        float v = await DnsProbe.QueryAsync(server, 1800).ConfigureAwait(false);
        lock (_dnsTimes)
        {
            var key = server.ToString();
            if (!_dnsTimes.TryGetValue(key, out var q)) _dnsTimes[key] = q = new Queue<float>();
            q.Enqueue(v);
            while (q.Count > DnsKeep) q.Dequeue();
        }
        return v;
    }

    /// <summary>Every DNS server of the current connection with its answer times over the last 10 minutes.</summary>
    object[] DnsJson(NetSnapshot net)
    {
        lock (_dnsTimes)
            return net.Dns.Take(6).Select(d =>
            {
                var t = _dnsTimes.TryGetValue(d.ToString(), out var q) ? q.ToArray() : Array.Empty<float>();
                var ok = t.Where(v => !float.IsNaN(v)).ToArray();
                return (object)new
                {
                    ip = d.ToString(), v6 = d.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6, router = d.Equals(net.Gateway),
                    n = t.Length, fail = t.Length - ok.Length,
                    last = t.Length > 0 && !float.IsNaN(t[^1]) ? Math.Round(t[^1], 1) : (double?)null,
                    avg = ok.Length > 0 ? Math.Round(ok.Average(), 1) : (double?)null,
                };
            }).ToArray();
    }

    void LaunchDns(ProbeSlot slot, List<IPAddress> servers)
    {
        long sec;
        lock (slot) { sec = slot.Sec; slot.Dns = float.NaN; }
        var list = servers.Take(2).ToList();
        foreach (var extra in servers.Skip(2).Take(4)) _ = Task.Run(() => TimeDns(extra)); // only for the server list; the score uses the first two
        _ = Task.Run(async () =>
        {
            var res = await Task.WhenAll(list.Select(TimeDns)).ConfigureAwait(false);
            float best = float.NaN;
            foreach (var v in res) if (v >= 0 && (float.IsNaN(best) || v < best)) best = v;
            _dnsOk = !float.IsNaN(best);
            lock (slot) if (slot.Sec == sec) slot.Dns = best;
        });
    }

    async Task RetryServer(MatchInfo m)
    {
        var v = await _pinger.PingAsync(m.Ip, 900).ConfigureAwait(false);
        if (v >= 0) m.ServerAnswered = true;
    }

    async Task RouteRound(MatchInfo m)
    {
        var r = m.Route!;
        await r.RoundAsync(_pinger).ConfigureAwait(false);
        r.FillHosts(Ip);
        if (r.Rounds % 20 == 3 && m.Id > 0)
        {
            try { Store.SaveRoute(m.Id, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), m.IpText, r.ToJson()); } catch { }
        }
    }

    async Task TraceAnchor()
    {
        try
        {
            var r = new RouteTracer(_a1);
            for (int i = 0; i < 3; i++) { await r.RoundAsync(_pinger).ConfigureAwait(false); await Task.Delay(1000).ConfigureAwait(false); }
            r.FillHosts(Ip);
            await Task.Delay(3500).ConfigureAwait(false);
            AnchorRoute = r;
            Store.SaveRoute(null, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), _a1.ToString(), r.ToJson());
        }
        catch (Exception e) { Log.Warn("anchor trace: " + e.Message); }
    }

    async Task LookupIsp()
    {
        try
        {
            var isp = await Ip.MyIspAsync().ConfigureAwait(false);
            if (isp != null)
            {
                bool changed = Isp?.Org != isp.Org;
                Isp = isp;
                if (changed) SaveNetInfo(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            }
        }
        catch (Exception e) { Log.Warn("isp lookup: " + e.Message); }
    }

    public void TraceNow() { _lastAnchorTrace = 0; }

    // ------------------------------------------------------------------ environment

    void RefreshNet(long T)
    {
        _lastNet = Environment.TickCount64;
        _netDirty = false;
        var n = NetEnv.Read();
        var old = Net;
        Net = n;
        Etw?.SetLocalAddresses(n.Local);
        if (old.Key != n.Key)
        {
            Log.Info($"network: {n.Kind} '{n.Name}' ({n.Desc}) gw={n.Gateway} dns={string.Join(",", n.Dns)} up={n.Up}");
            _prevRx = -1;
            _lastDns = 0;
            lock (_dnsTimes) _dnsTimes.Clear();
            if (n.Up && old.Up && old.IfIndex != n.IfIndex)
                AddEvent(T, null, "network", 0, $"Switched to {n.Kind}", $"{n.Name} ({n.Desc})");
            if (n.Kind == "Wi-Fi") { try { Wifi = WifiReader.Read(n.Id); } catch { } }
            SaveNetInfo(T);
            if (Settings.OnlineLookups && old.Gateway?.ToString() != n.Gateway?.ToString()) _lastIsp = 0;
        }
    }

    void SaveNetInfo(long T)
    {
        try { Store.AddNetInfo(T, NetInfoJson()); } catch (Exception e) { Log.Warn("netinfo: " + e.Message); }
    }

    public string NetInfoJson()
    {
        var n = Net; var w = Wifi; var isp = Isp;
        return JsonSerializer.Serialize(new
        {
            kind = n.Kind, name = n.Name, desc = n.Desc, speedMbps = n.SpeedBps / 1_000_000, gateway = n.Gateway?.ToString(),
            dns = n.Dns.Select(d => d.ToString()).ToArray(), ipv6 = n.HasIPv6,
            wifi = w is { Connected: true } ? new { band = w.Band, channel = w.Channel, phy = w.Phy, rssi = w.Rssi, quality = w.Quality, rx = w.RxMbps, tx = w.TxMbps } : null,
            isp = isp == null ? null : new { org = isp.Org, place = isp.Place },
        });
    }

    void ReadCounters(long sec)
    {
        var io = _ifSlots[sec & 3];
        io.Sec = sec; io.Rx = -1; io.Tx = -1; io.Retr = 0; io.Segs = 0;
        var net = Net;
        if (net.Nic != null)
        {
            try
            {
                var st = net.Nic.GetIPStatistics();
                long rx = st.BytesReceived, tx = st.BytesSent;
                if (_prevIf == net.IfIndex && _prevRx >= 0 && rx >= _prevRx && tx >= _prevTx) { io.Rx = rx - _prevRx; io.Tx = tx - _prevTx; }
                _prevRx = rx; _prevTx = tx; _prevIf = net.IfIndex;
            }
            catch { _prevRx = -1; }
        }
        try
        {
            _ipProps ??= IPGlobalProperties.GetIPGlobalProperties();
            var t4 = _ipProps.GetTcpIPv4Statistics();
            long retr = t4.SegmentsResent, segs = t4.SegmentsSent;
            try { var t6 = _ipProps.GetTcpIPv6Statistics(); retr += t6.SegmentsResent; segs += t6.SegmentsSent; } catch { }
            if (_prevSegs >= 0 && segs >= _prevSegs && retr >= _prevRetr)
            {
                io.Retr = (int)Math.Min(retr - _prevRetr, int.MaxValue);
                io.Segs = (int)Math.Min(segs - _prevSegs, int.MaxValue);
            }
            _prevRetr = retr; _prevSegs = segs;
        }
        catch { }
    }

    // ------------------------------------------------------------------ the per-second record

    void Finalize(long F)
    {
        var slot = _slots[F & 3];
        var s = Sample.Empty(F);
        uint fgPid; bool fgFull;
        lock (slot)
        {
            if (slot.Sec != F) return;
            s.Gw = slot.Gw; s.A1 = slot.A1; s.A2 = slot.A2; s.Game = slot.Game; s.Dns = slot.Dns;
            fgPid = slot.FgPid; fgFull = slot.FgFull;
            slot.Sec = -1;
        }
        var io = _ifSlots[F & 3];
        if (io.Sec == F) { s.Rx = io.Rx; s.Tx = io.Tx; s.Retr = io.Retr; s.Segs = io.Segs; }

        var net = Net;
        if (net.Up) s.Flags |= Sample.FLinkUp;
        if (net.Kind == "Wi-Fi") s.Flags |= Sample.FWifi;
        else if (net.Kind == "Ethernet") s.Flags |= Sample.FEthernet;
        if (s.Gw >= 0) s.Flags |= Sample.FGwOk;
        if (s.Inet >= 0) s.Flags |= Sample.FInetOk;
        if (_dnsOk) s.Flags |= Sample.FDnsOk;
        var wifi = Wifi;
        if (wifi is { Connected: true }) { s.WQ = (short)wifi.Quality; s.WRssi = (short)wifi.Rssi; }

        bool etwOk = Etw is { Running: true };
        Dictionary<FlowKey, FlowStats>? flows = null;
        Dictionary<FlowKey, EtwNet.FlowTimes>? times = null;
        if (etwOk)
        {
            s.Flags |= Sample.FEtw;
            flows = Etw!.TakeSecond(F, _spare);
            times = Etw.TakeTimes();
            if (_lossSecs.Contains(F)) s.Flags |= Sample.FEtwLoss;
        }

        var g = Games.Process(F, flows, _procs, fgPid, fgFull, times, _lossSecs, etwOk);
        var sess = Games.Current;
        if (Etw != null) Etw.WatchPid = sess?.Pid ?? 0;
        if (sess != null)
        {
            s.Flags |= Sample.FGame;
            s.Sess = (int)sess.Id;
            s.Other = g.Other; s.Stalls = g.Stalls; s.Hitches = g.Hitches;
            var m = sess.Match;
            if (m != null)
            {
                s.Match = (int)m.Id;
                s.GIn = g.GIn; s.GOut = g.GOut; s.GBIn = g.GBIn; s.GBOut = g.GBOut;
                UpdatePingMode(m, s.Game);
            }
            else s.Game = -1;
        }
        else s.Game = -1;

        if (flows != null) { AccumulateApps(F, flows); flows.Clear(); _spare = flows; }
        else AccumulateApps(F, null);

        var hws = _hwSlots[F & 3];
        var hwr = hws.Sec == F ? hws.R : LastHw;
        if (hwr != null) ApplyHw(ref s, hwr);
        if (_frameTarget != 0 && Etw is { Running: true })
        {
            _frames.Add(Etw.TakeFrames());
            var (n, avg, max, stut) = _frames.Process((F + 1) * 10_000_000L + 116444736000000000L - 1);
            if (n > 0) _framesSeen = true;
            if (_framesSeen)
            {
                s.Fps = n; s.FtAvg = avg; s.FtMax = max; s.Stut = stut; s.VSync = _frames.VSync;
                FrameNote = "";
            }
            else if (F - _frameTargetSince > 20)
                FrameNote = "No frames seen yet: the game may not use DirectX, or it is in a menu that doesn't draw.";
        }

        _outage.Update(ref s, net);

        Ring.Add(s);
        _dbBuf.Add(s);
        var row = _minute.Add(s);
        if (row != null) { try { Store.AddMinute(row); } catch (Exception e) { Log.Error("minute write", e); } }
        UpdateStatus();
        bool phone = Environment.TickCount64 - Interlocked.Read(ref PhoneSeen) < 15000;
        if ((LiveWanted && LiveJson != null) || phone)
        {
            try
            {
                var json = BuildLiveJson(s);
                LastLiveJson = json;
                Interlocked.Exchange(ref LastLiveAt, Environment.TickCount64);
                if (LiveWanted) LiveJson?.Invoke(json);
            }
            catch (Exception e) { Log.Error("live snapshot", e); }
        }
    }

    static void ApplyHw(ref Sample s, HwReading r)
    {
        s.Cpu = r.Cpu; s.CpuCore = r.CpuCore; s.CpuPerf = r.CpuPerf; s.Ram = r.Ram; s.Gpu = r.Gpu; s.GpuMem = r.GpuMemMb;
        s.GpuTemp = r.GpuTemp; s.GameCpu = r.GameCpu; s.GameGpu = r.GameGpu; s.Disk = r.Disk; s.DiskMs = r.DiskMs;
        s.OwnRam = r.OwnRamMb; s.Power = r.Power; s.Refresh = r.RefreshHz;
    }

    /// <summary>Frames are traced for the game (standard/detailed), or any full-screen app in detailed mode.</summary>
    void UpdateFrameTarget(string mode, uint fgPid, bool fgFull, long T)
    {
        uint target = 0;
        if (mode != "light" && Etw is { Running: true })
        {
            var g = Games.Current;
            if (g != null) target = g.Pid;
            else if (mode == "detailed" && fgFull && fgPid > 4 && fgPid != AppInfo.OwnPid)
            {
                var exe = _procs.Exe(fgPid);
                if (exe != null && !GameTracker.NotGames.Contains(exe) && !exe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)) target = fgPid;
            }
        }
        if (target == _frameTarget) return;
        _frames.Reset();
        _framesSeen = false;
        _frameTargetSince = T;
        FrameNote = "";
        Etw?.SetFramePid(target);
        _frameTarget = target;
    }

    void UpdatePingMode(MatchInfo m, float v)
    {
        m.OnPing(v);
        if (m.ServerAnswered)
        {
            m.ServerAnswered = false;
            if (m.PingMode != "server")
            {
                m.PingMode = "server"; m.PingTarget = m.Ip; m.PingOk = m.PingFail = 0;
                SaveMatchPing(m);
            }
            return;
        }
        if (m.PingMode == "server" && m.PingOk == 0 && m.PingFail >= 5)
        {
            var proxy = m.Route?.BestProxy();
            if (proxy != null) { m.PingMode = "hop"; m.PingTarget = proxy; m.PingOk = m.PingFail = 0; SaveMatchPing(m); }
            else if (m.PingFail >= 20) { m.PingMode = "none"; m.PingTarget = null; SaveMatchPing(m); }
        }
        else if (m.PingMode == "none")
        {
            var proxy = m.Route?.BestProxy();
            if (proxy != null) { m.PingMode = "hop"; m.PingTarget = proxy; m.PingOk = m.PingFail = 0; SaveMatchPing(m); }
        }
    }

    void SaveMatchPing(MatchInfo m)
    {
        Log.Info($"match {m.Id}: ping mode {m.PingMode} {m.PingTarget}");
        try { Store.SetMatchPing(m.Id, m.PingTarget?.ToString(), m.PingMode, m.TickRate > 0 ? m.TickRate : null); } catch { }
    }

    void AccumulateApps(long F, Dictionary<FlowKey, FlowStats>? flows)
    {
        long minute = F / 60;
        if (_appMinute >= 0 && minute != _appMinute) WriteAppMinute();
        _appMinute = minute;
        var sec = _appsSec[(int)(F % 5)];
        sec.Clear();
        if (flows == null) return;
        foreach (var (k, st) in flows)
        {
            var app = _procs.AppKey(k.Pid);
            var t = st.ToTraffic();
            CollectionsMarshal.GetValueRefOrAddDefault(_appMin, app, out _).Add(t);
            CollectionsMarshal.GetValueRefOrAddDefault(_flowMin, (app, k.WithoutPid()), out _).Add(t);
            CollectionsMarshal.GetValueRefOrAddDefault(sec, app, out _).Add(t);
        }
    }

    void WriteAppMinute()
    {
        if (_appMin.Count == 0 && _flowMin.Count == 0) return;
        var flows = _flowMin.OrderByDescending(kv => kv.Value.Total).Take(40)
            .Select(kv => (kv.Key.app, kv.Key.key.ProtoName, kv.Key.key.Address.ToString(), (int)kv.Key.key.Port, kv.Value)).ToList();
        try { Store.AddAppMinute(_appMinute, _appMin, flows); }
        catch (Exception e) { Log.Error("app minute", e); }
        _appMin.Clear();
        _flowMin.Clear();
    }

    public void Flush()
    {
        _lastFlush = Environment.TickCount64;
        if (_dbBuf.Count == 0) return;
        try { Store.AddSamples(_dbBuf); _dbBuf.Clear(); }
        catch (Exception e)
        {
            Log.Error("flush", e);
            if (_dbBuf.Count > 600) _dbBuf.RemoveRange(0, _dbBuf.Count - 600);
        }
    }

    // ------------------------------------------------------------------ status for tray + dashboard

    void UpdateStatus()
    {
        var win = Ring.Last(120);
        var w = WindowStats.Of(win);
        var sess = Games.Current;
        var m = sess?.Match;
        var ctx = new AnalysisContext
        {
            ConnKind = Net.Kind, LinkMbps = Net.SpeedBps / 1_000_000, Wifi = Wifi, Live = true,
            GameMode = m != null, GameName = sess?.Name, PingMode = m?.PingMode ?? "server", ServerPlace = m?.Info?.Place,
        };
        var a = Grades.Assess(w, ctx);
        LiveAssessment = a;
        var st = new LiveStatus { Grade = a.Overall, Headline = a.Headline, Reason = a.Reason, Online = !_outage.Offline, Game = sess?.Name };
        if (_outage.Offline)
        {
            st.Grade = 4;
            st.Headline = "No internet";
            st.Reason = _outage.CauseText();
        }
        var ping = m != null && w.Game.Has ? w.Game.Avg : w.Inet.Avg;
        var lossTxt = Fmt.Pct(m != null && w.Game.Probes >= 10 && m.PingMode == "server" ? w.Game.LossPct : w.InetLossPct);
        string line = _outage.Offline ? st.Reason
            : sess != null ? $"{sess.Name} · {Fmt.Ms(ping)} · loss {lossTxt}"
            : $"Ping {Fmt.Ms(ping)} · loss {lossTxt}";
        var tip = $"LagLens: {(st.Grade < 0 ? "starting" : _outage.Offline ? "no internet" : Grades.Label(st.Grade))}\n{line}";
        st.Tooltip = tip.Length > 120 ? tip[..120] : tip;
        Status = st;
    }

    string BuildLiveJson(in Sample s)
    {
        var a = LiveAssessment;
        var sess = Games.Current;
        var m = sess?.Match;
        var net = Net; var wifi = Wifi; var isp = Isp;
        var apps = new Dictionary<string, Traffic>();
        foreach (var d in _appsSec) foreach (var (k, v) in d) CollectionsMarshal.GetValueRefOrAddDefault(apps, k, out _).Add(v);
        var top = apps.OrderByDescending(kv => kv.Value.Total).Take(8)
            .Select(kv => new { app = kv.Key, label = AppNames.Label(kv.Key), down = kv.Value.Bin / 5.0, up = kv.Value.Bout / 5.0 }).ToList();
        var info = m?.Info;
        var o = new
        {
            push = "live",
            t = s.Ts,
            p = Bridge.Point(s),
            status = new { grade = Status.Grade, headline = Status.Headline, reason = Status.Reason, online = Status.Online, outageSince = _outage.Offline ? _outage.Since : (long?)null },
            metrics = a?.Metrics.Select(Bridge.Metric).ToList(),
            game = sess == null ? null : new
            {
                name = sess.Name, exe = sess.Exe, since = sess.Start, how = sess.How, stalls = sess.Stalls, hitches = sess.Hitches,
                match = m == null ? null : new
                {
                    ip = m.IpText, port = m.Port, proto = m.Proto, since = m.Start, tick = m.TickRate,
                    place = info?.Place, owner = AppNames.Hosting(info?.Org), org = info?.Org, host = info?.Host,
                    pingMode = m.PingMode, pingTarget = m.PingTarget?.ToString(), stalls = m.Stalls, hitches = m.Hitches,
                    route = m.Route?.Snapshot(),
                },
            },
            net = new
            {
                kind = net.Kind, name = net.Name, desc = net.Desc, speedMbps = net.SpeedBps / 1_000_000, gateway = net.Gateway?.ToString(),
                dns = net.Dns.Select(d => d.ToString()).ToArray(), dnsServers = DnsJson(net), ipv6 = net.HasIPv6, up = net.Up,
                wifi = wifi == null ? null : new { wifi.Connected, ssid = wifi.Ssid, band = wifi.Band, wifi.Channel, wifi.Phy, wifi.Rssi, wifi.Quality, rx = wifi.RxMbps, tx = wifi.TxMbps, error = wifi.Error },
                isp = isp == null ? null : new { org = isp.Org, place = isp.Place },
            },
            apps = top,
            etw = EtwState,
            mode = Settings.Mode,
            pc = PcJson(s),
            pcStatus = a == null ? null : new { grade = a.PcOverall, headline = a.PcHeadline, reason = a.PcReason },
            pcMetrics = a?.PcMetrics.Select(Bridge.Metric).ToList(),
            cause = Bridge.CauseDto(a?.Cause),
            usage = new { ram = Bridge.N(LastHw?.OwnRamMb ?? double.NaN), cpu = Bridge.N(LastHw?.OwnCpu ?? double.NaN), dash = Bridge.N(LastHw?.DashRamMb ?? double.NaN) },
        };
        return JsonSerializer.Serialize(o, Bridge.Json);
    }

    object? PcJson(in Sample s)
    {
        var h = LastHw;
        if (h == null) return null;
        static double? N(float v) => float.IsNaN(v) ? null : Math.Round(v, 1);
        return new
        {
            cpu = N(h.Cpu), core = N(h.CpuCore), perf = N(h.CpuPerf), mhz = N(h.CpuMhz), cpuName = _hw?.CpuName, cores = _hw?.Cores,
            ram = N(h.Ram), ramUsed = N(h.RamUsedGb), ramTotal = N(h.RamTotalGb),
            gpu = N(h.Gpu), gpuName = h.GpuName ?? _hw?.GpuName, gpuMem = N(h.GpuMemMb), gpuMemTotal = N(h.GpuMemTotalMb),
            gpuTemp = N(h.GpuTemp), gpuFan = N(h.GpuFan),
            gameCpu = N(h.GameCpu), gameGpu = N(h.GameGpu), gameRam = N(h.GameRamMb),
            disk = N(h.Disk), diskMs = N(h.DiskMs),
            fps = N(s.Fps), ftAvg = N(s.FtAvg), ftMax = N(s.FtMax), framesOn = _frameTarget != 0, frameNote = FrameNote,
            vsync = _frames.VSync, tearing = _frames.TearingAllowed, refresh = h.RefreshHz,
            power = h.Power, battery = h.BatteryPct, saver = h.BatterySaver,
            top = h.Top?.Select(t => new { app = t.app, cpu = t.cpu, ram = t.ramMb }).ToList(),
        };
    }

    public long AddEvent(long ts, long? t1, string kind, int sev, string title, string detail)
    {
        try { return Store.AddEvent(ts, t1, kind, sev, title, detail, Games.Current?.Id); }
        catch (Exception e) { Log.Error("event", e); return 0; }
    }

    public void RaiseNotify(string title, string text, bool warn)
    {
        if (!Settings.Notifications) return;
        try { Notify?.Invoke(title, text, warn); } catch { }
    }

    // ------------------------------------------------------------------ game sink

    long IGameSink.OnSessionStart(GameSession s)
    {
        try { GameStarted?.Invoke(s.Name); } catch { }
        try { return Store.StartSession(s.Name, s.Exe, s.Start, s.How); }
        catch (Exception e) { Log.Error("session start", e); return 0; }
    }

    void IGameSink.OnSessionEnd(GameSession s)
    {
        Flush();
        long id = s.Id, t0 = s.Start, t1 = s.End;
        string name = s.Name;
        Task.Run(() =>
        {
            string? json = null;
            try
            {
                var (a, _) = Insights.Session(this, id);
                if (a != null)
                {
                    json = Insights.SummaryJson(a);
                    if (t1 - t0 >= 120)
                    {
                        var parts = new List<string>();
                        var gp = a.Metrics.FirstOrDefault(x => x.Key == "gamePing") ?? a.Metrics.FirstOrDefault(x => x.Key == "inetPing");
                        if (gp != null) parts.Add($"ping {gp.Text}");
                        var lo = a.Metrics.FirstOrDefault(x => x.Key == "loss");
                        if (lo != null) parts.Add($"loss {lo.Text}");
                        var fr = a.Metrics.FirstOrDefault(x => x.Key == "freezes");
                        if (fr != null) parts.Add($"freezes {fr.Text.ToLowerInvariant()}");
                        RaiseNotify($"{name}: {Grades.Label(a.Overall)}", $"{Fmt.Dur(t1 - t0)} · {string.Join(" · ", parts)}. Open LagLens for details.", a.Overall >= 3);
                    }
                }
            }
            catch (Exception e) { Log.Error("session summary", e); }
            try { Store.EndSession(id, t1, json); } catch (Exception e) { Log.Error("session end", e); }
        });
    }

    long IGameSink.OnMatchStart(GameSession s, MatchInfo m)
    {
        long id = 0;
        try { id = Store.StartMatch(s.Id, m.IpText, m.Port, m.Proto, m.Start); }
        catch (Exception e) { Log.Error("match start", e); }
        m.Route = new RouteTracer(m.Ip);
        bool online = Settings.OnlineLookups;
        _ = Task.Run(async () =>
        {
            try { m.Info = await Ip.LookupAsync(m.IpText, online).ConfigureAwait(false); }
            catch (Exception e) { Log.Warn("server lookup: " + e.Message); }
        });
        return id;
    }

    void IGameSink.OnMatchEnd(GameSession s, MatchInfo m)
    {
        try
        {
            Store.EndMatch(m.Id, m.End, m.TickRate > 0 ? m.TickRate : null);
            if (m.Route is { Rounds: > 0 }) Store.SaveRoute(m.Id, m.End, m.IpText, m.Route.ToJson());
        }
        catch (Exception e) { Log.Error("match end", e); }
    }

    void IGameSink.OnStall(GameSession s, MatchInfo? m, long startMs, int durMs, string kind)
    {
        try { Store.AddStall(startMs, durMs, kind, s.Id, m?.Id); }
        catch (Exception e) { Log.Error("stall", e); }
    }

    // ------------------------------------------------------------------ helpers

    internal sealed class MinuteAcc
    {
        long _m = -1;
        int _n, _a1n, _a1l, _a2n, _a2l, _dnsN, _dnsFail, _retr, _segs, _stalls, _hitches, _off, _wqN;
        double _dnsSum, _wq;
        long _rx, _tx, _sess;
        readonly RttAcc _gw = new(), _in = new(), _gm = new();
        readonly Stat _cpu = new(), _core = new(), _ram = new(), _gpu = new(), _gtemp = new(), _fps = new(), _disk = new();
        int _stut, _batt;

        sealed class Stat
        {
            double _sum, _max = double.NaN, _min = double.NaN; int _n;
            public void Add(float v)
            {
                if (float.IsNaN(v)) return;
                _sum += v; _n++;
                _max = double.IsNaN(_max) ? v : Math.Max(_max, v);
                _min = double.IsNaN(_min) ? v : Math.Min(_min, v);
            }
            public double? Avg => _n > 0 ? _sum / _n : null;
            public double? Max => _n > 0 ? _max : null;
            public double? Min => _n > 0 ? _min : null;
            public void Reset() { _sum = 0; _n = 0; _max = _min = double.NaN; }
        }

        public MinuteRow? Add(in Sample s)
        {
            long m = s.Ts / 60;
            MinuteRow? done = null;
            if (_m != -1 && m != _m) { done = Build(); Reset(); }
            _m = m;
            _n++;
            _gw.Add(s.Gw); _in.Add(s.Inet); _gm.Add(s.Game);
            if (Sample.Probed(s.A1)) { _a1n++; if (float.IsNaN(s.A1)) _a1l++; }
            if (Sample.Probed(s.A2)) { _a2n++; if (float.IsNaN(s.A2)) _a2l++; }
            if (s.Dns >= 0) { _dnsSum += s.Dns; _dnsN++; }
            else if (float.IsNaN(s.Dns)) { _dnsN++; _dnsFail++; }
            if (s.Rx > 0) _rx += s.Rx;
            if (s.Tx > 0) _tx += s.Tx;
            _retr += s.Retr; _segs += s.Segs; _stalls += s.Stalls; _hitches += s.Hitches;
            if (s.Has(Sample.FOffline)) _off++;
            if (s.WQ > 0) { _wq += s.WQ; _wqN++; }
            if (s.Sess > 0) _sess = s.Sess;
            _cpu.Add(s.Cpu); _core.Add(s.CpuCore); _ram.Add(s.Ram); _gpu.Add(s.Gpu); _gtemp.Add(s.GpuTemp); _disk.Add(s.Disk);
            if (!float.IsNaN(s.Fps) && s.Fps > 0) _fps.Add(s.Fps);
            _stut += s.Stut;
            if (s.Power == 2) _batt++;
            return done;
        }

        MinuteRow Build()
        {
            var g = _gw.Result; var i = _in.Result; var gm = _gm.Result;
            return new MinuteRow
            {
                M = _m, N = _n,
                GwAvg = g.avg, GwMax = g.max, GwN = g.n, GwLost = g.lost, JitGw = g.jit,
                InAvg = i.avg, InMax = i.max, InN = i.n, InLost = i.lost, JitIn = i.jit,
                GmAvg = gm.avg, GmMax = gm.max, GmN = gm.n, GmLost = gm.lost, JitGm = gm.jit,
                A1N = _a1n, A1Lost = _a1l, A2N = _a2n, A2Lost = _a2l,
                DnsAvg = _dnsN - _dnsFail > 0 ? _dnsSum / (_dnsN - _dnsFail) : null, DnsN = _dnsN, DnsFail = _dnsFail,
                Rx = _rx, Tx = _tx, Retr = _retr, Segs = _segs, Stalls = _stalls, Hitches = _hitches, Offline = _off,
                Wq = _wqN > 0 ? _wq / _wqN : null, Sess = _sess > 0 ? _sess : null,
                CpuAvg = _cpu.Avg, CpuMax = _cpu.Max, CoreMax = _core.Max, RamAvg = _ram.Avg, RamMax = _ram.Max,
                GpuAvg = _gpu.Avg, GpuMax = _gpu.Max, GTempMax = _gtemp.Max, FpsAvg = _fps.Avg, FpsLow = _fps.Min,
                DiskMax = _disk.Max, Stut = _stut, BattS = _batt,
            };
        }

        void Reset()
        {
            _n = _a1n = _a1l = _a2n = _a2l = _dnsN = _dnsFail = _retr = _segs = _stalls = _hitches = _off = _wqN = 0;
            _dnsSum = _wq = 0; _rx = _tx = _sess = 0;
            _gw.Reset(); _in.Reset(); _gm.Reset();
            _cpu.Reset(); _core.Reset(); _ram.Reset(); _gpu.Reset(); _gtemp.Reset(); _fps.Reset(); _disk.Reset();
            _stut = _batt = 0;
        }
    }

    internal sealed class RttAcc
    {
        double _sum, _max = double.NaN, _jsum;
        int _ok, _lost, _jn;
        float _prev = -1;

        public void Add(float v)
        {
            if (float.IsNaN(v)) { _lost++; _prev = -1; return; }
            if (v < 0) return;
            _sum += v; _ok++;
            _max = double.IsNaN(_max) ? v : Math.Max(_max, v);
            if (_prev >= 0) { _jsum += Math.Abs(v - _prev); _jn++; }
            _prev = v;
        }

        public (double? avg, double? max, int n, int lost, double? jit) Result =>
            (_ok > 0 ? _sum / _ok : null, _ok > 0 ? _max : null, _ok + _lost, _lost, _jn > 0 ? _jsum / _jn : null);

        public void Reset() { _sum = _jsum = 0; _max = double.NaN; _ok = _lost = _jn = 0; _prev = -1; }
    }

    /// <summary>Detects internet drops (3+ seconds with no reply from either internet server) and why they happened.</summary>
    sealed class OutageTracker
    {
        readonly Monitor _m;
        public bool Offline;
        public long Since, SuppressUntil;
        int _fail, _ok, _link, _router, _isp;

        public OutageTracker(Monitor m) { _m = m; }

        public void Reset() { Offline = false; _fail = _ok = 0; }

        public void Update(ref Sample s, NetSnapshot net)
        {
            bool probed = Sample.Probed(s.A1) || Sample.Probed(s.A2);
            bool ok = s.Inet >= 0;
            if (!Offline)
            {
                if (probed && !ok) _fail++; else _fail = 0;
                if (_fail >= 3 && s.Ts >= SuppressUntil)
                {
                    Offline = true; Since = s.Ts - 2; _ok = 0; _link = _router = _isp = 0; _notified = false;
                    Log.Info("internet down");
                }
            }
            if (!Offline) return;
            s.Flags |= Sample.FOffline;
            if (ok) _ok++;
            else
            {
                _ok = 0;
                if (!s.Has(Sample.FLinkUp) || net.Gateway == null) _link++;
                else if (!(s.Gw >= 0)) _router++;
                else _isp++;
            }
            if (!_notified && s.Ts - Since >= 15)
            {
                _notified = true;
                _m.RaiseNotify("No internet right now", CauseText(), true);
            }
            if (_ok >= 2)
            {
                Offline = false;
                long end = s.Ts - 1;
                long dur = Math.Max(1, end - Since);
                var (kind, title, detail) = Describe(dur);
                _m.AddEvent(Since, end, kind, dur >= 60 ? 2 : 1, title, detail);
                Log.Info($"internet back after {dur}s ({kind})");
                if (dur >= 10) _m.RaiseNotify($"Internet was down for {Fmt.Dur(dur)}", title + ". The times are saved in LagLens.", true);
            }
        }

        bool _notified;

        string Cause => _link >= Math.Max(_router, _isp) && _link > 0 ? "link" : _router >= _isp && _router > 0 ? "router" : "isp";

        public string CauseText() => Cause switch
        {
            "link" => "Your PC is not connected to the router (cable or Wi-Fi).",
            "router" => "Your router is not responding.",
            _ => "Your router works, but the internet provider is not responding.",
        };

        (string kind, string title, string detail) Describe(long dur) => Cause switch
        {
            "link" => ("outage-link", "Your PC lost its connection to the router",
                $"The cable was unplugged or the Wi-Fi disconnected, so there was no internet for {Fmt.Dur(dur)}."),
            "router" => ("outage-router", "Your router stopped responding",
                $"Your PC was connected, but the router didn't answer, so there was no internet for {Fmt.Dur(dur)}. Routers do this when they freeze, overheat or restart."),
            _ => ("outage-isp", "Internet provider outage",
                $"Your router kept working, but nothing on the internet answered for {Fmt.Dur(dur)}. The problem was at your provider or on the line to them."),
        };
    }
}
