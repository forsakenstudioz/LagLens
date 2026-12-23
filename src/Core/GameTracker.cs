using System.Net;
using System.Numerics;

namespace LagLens;

internal interface IGameSink
{
    long OnSessionStart(GameSession s);
    void OnSessionEnd(GameSession s);
    long OnMatchStart(GameSession s, MatchInfo m);
    void OnMatchEnd(GameSession s, MatchInfo m);
    void OnStall(GameSession s, MatchInfo? m, long startMs, int durMs, string kind);
}

internal struct SecondGame
{
    public int GIn, GOut, GBIn, GBOut;
    public long Other;
    public short Stalls, Hitches;
}

internal sealed class GameSession
{
    public long Id;
    public uint Pid;
    public string Exe = "", Name = "", How = "";
    public long Start, End, LastActive, LastAliveCheck;
    public int MissingChecks;
    public bool Known, Custom;
    public MatchInfo? Match;
    public int MatchCount;
    public readonly Dictionary<FlowKey, FlowWindow> Flows = new();
    public FlowKey Pending;
    public bool HasPending;
    public int PendingSecs;
    public readonly StallDetector Detector = new();
    public int Stalls, Hitches;
}

internal sealed class MatchInfo
{
    public long Id;
    public FlowKey Key;
    public IPAddress Ip = IPAddress.None;
    public string IpText = "";
    public int Port;
    public string Proto = "UDP";
    public long Start, End, LastSeen;
    public int Stalls, Hitches;
    public readonly List<short> InRates = new();
    public RouteTracer? Route;
    public string PingMode = "server";   // server | hop | none
    public IPAddress? PingTarget;
    public int PingOk, PingFail;
    public long LastServerRetry;
    public volatile bool ServerAnswered;
    public IpInfo? Info;

    /// <summary>Typical packets per second arriving from the server (roughly its tick / update rate).</summary>
    public double TickRate
    {
        get
        {
            var v = InRates.Where(x => x > 0).Select(x => (int)x).ToList();
            if (v.Count < 5) return 0;
            v.Sort();
            return v[v.Count / 2];
        }
    }

    public void OnPing(float v)
    {
        if (PingTarget == null) return;
        if (v >= 0) { PingOk++; PingFail = 0; }
        else if (float.IsNaN(v)) PingFail++;
    }
}

/// <summary>Packets and bytes of one flow for the last 8 seconds.</summary>
internal sealed class FlowWindow
{
    readonly int[] _in = new int[8], _out = new int[8];
    readonly long[] _bytes = new long[8], _sec = new long[8];
    public long LastActive;

    public void Push(long sec, in FlowStats st)
    {
        int i = (int)(sec & 7);
        _sec[i] = sec; _in[i] = st.PktsIn; _out[i] = st.PktsOut; _bytes[i] = st.BytesIn + st.BytesOut;
        if (st.PktsIn + st.PktsOut > 0) LastActive = sec;
    }

    public (int inSum, int outSum, long bytes, int bidi) Last(long now, int n)
    {
        int a = 0, b = 0, bidi = 0; long by = 0;
        for (long s = now - n + 1; s <= now; s++)
        {
            int i = (int)(s & 7);
            if (_sec[i] != s) continue;
            a += _in[i]; b += _out[i]; by += _bytes[i];
            if (_in[i] > 0 && _out[i] > 0) bidi++;
        }
        return (a, b, by, bidi);
    }
}

/// <summary>
/// Finds the game you are playing (known games and the ones the user added by process name, any other game by its traffic pattern:
/// steady two-way UDP to one server while a full-screen app runs), the server it talks to, and moments
/// when the server's data stopped arriving.
/// </summary>
internal sealed class GameTracker
{
    /// <summary>Apps that look like games on the wire (voice/video calls, streaming, launchers) but are not.</summary>
    public static readonly HashSet<string> NotGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "discord.exe", "discordptb.exe", "discordcanary.exe", "teams.exe", "ms-teams.exe", "zoom.exe", "skype.exe",
        "whatsapp.exe", "telegram.exe", "signal.exe", "slack.exe", "chrome.exe", "msedge.exe", "firefox.exe", "opera.exe",
        "brave.exe", "vivaldi.exe", "msedgewebview2.exe", "steam.exe", "steamwebhelper.exe", "steamservice.exe",
        "epicgameslauncher.exe", "eadesktop.exe", "battle.net.exe", "agent.exe", "riotclientservices.exe", "upc.exe",
        "galaxyclient.exe", "spotify.exe", "obs64.exe", "nvcontainer.exe", "nvidia share.exe", "parsecd.exe", "moonlight.exe",
        "sunshine.exe", "anydesk.exe", "teamviewer.exe", "rustdesk.exe", "svchost.exe", "system", "lsass.exe", "services.exe",
        "laglens.exe", "onedrive.exe", "dropbox.exe", "googledrivefs.exe", "qbittorrent.exe", "utorrent.exe", "bittorrent.exe",
        "idman.exe", "wireguard.exe", "openvpn.exe", "nordvpn.exe", "expressvpn.exe", "protonvpn.exe", "tailscaled.exe",
        "zerotier-one_x64.exe", "warp-svc.exe", "vmware-vmx.exe", "vmmem", "vmmemwsl", "wsl.exe", "xboxpcapp.exe",
    };

    static readonly HashSet<int> IgnoredPorts = new() { 53, 67, 68, 123, 137, 138, 1900, 3702, 5353, 5355 };

    readonly IGameSink _sink;
    readonly Dictionary<uint, Candidate> _cands = new();
    readonly Dictionary<uint, long> _fullscreen = new();
    readonly HashSet<uint> _gameLike = new();
    readonly List<StallDetector.Found> _found = new();
    long _lastKnownScan;

    public GameSession? Current { get; private set; }

    public GameTracker(IGameSink sink) { _sink = sink; }

    sealed class Candidate
    {
        ulong _bits; long _last; public long LastTrue;
        public void Mark(long sec, bool v)
        {
            long d = sec - _last;
            if (d > 0) { _bits = d >= 64 ? 0 : _bits << (int)d; _last = sec; }
            if (v) { _bits |= 1; LastTrue = sec; }
        }
        public int CountLast(int n) => BitOperations.PopCount(_bits & ((1UL << n) - 1));
    }

    public SecondGame Process(long sec, Dictionary<FlowKey, FlowStats>? flows, IProcessInfo procs, uint fgPid, bool fgFull,
        Dictionary<FlowKey, EtwNet.FlowTimes>? times, HashSet<long> lossSecs, bool etwOk)
    {
        var res = new SecondGame();
        if (fgFull && fgPid > 4) _fullscreen[fgPid] = sec;
        if ((sec & 63) == 0)
            foreach (var k in _fullscreen.Where(kv => sec - kv.Value > 300).Select(kv => kv.Key).ToList()) _fullscreen.Remove(k);

        if (Current is { Custom: true } own && !CustomGames.Has(own.Exe)) EndSession(sec); // removed from "My games"
        if (Current == null) Detect(sec, flows, procs, fgPid, etwOk);
        var s = Current;
        if (s == null) return res;

        // A launcher and its game can share one program name (Java games do): follow the one being used.
        if (s.Custom && fgPid > 4 && fgPid != s.Pid && s.Exe.Equals(procs.Exe(fgPid), StringComparison.OrdinalIgnoreCase))
        {
            if (s.Match != null) EndMatch(s, s.Match.LastSeen);
            s.Flows.Clear();
            s.HasPending = false;
            s.MissingChecks = 0;
            s.Pid = fgPid;
        }

        // Has the game closed?
        if (sec - s.LastAliveCheck >= 3)
        {
            s.LastAliveCheck = sec;
            if (!procs.Alive(s.Pid))
            {
                if (++s.MissingChecks >= 2) { EndSession(Math.Max(s.LastActive, s.Start)); return res; }
            }
            else s.MissingChecks = 0;
        }

        bool traffic = false;
        if (flows != null)
        {
            foreach (var (k, st) in flows)
            {
                if (k.Pid == s.Pid)
                {
                    traffic = true;
                    if (!s.Flows.TryGetValue(k, out var w)) { w = new FlowWindow(); s.Flows[k] = w; }
                    w.Push(sec, st);
                }
                else if (k.Pid != AppInfo.OwnPid) res.Other += st.BytesIn + st.BytesOut;
            }
        }
        if (traffic || fgPid == s.Pid) s.LastActive = sec;
        if (!s.Known && sec - s.LastActive > 900) { EndSession(s.LastActive); return res; }
        if ((sec & 15) == 0)
            foreach (var k in s.Flows.Where(kv => sec - kv.Value.LastActive > 60).Select(kv => kv.Key).ToList()) s.Flows.Remove(k);

        // Which connection is the game server?
        var best = PickServerFlow(s, sec, out long bestScore);
        var m = s.Match;
        if (m != null)
        {
            if (flows != null && flows.TryGetValue(m.Key, out var cur) && cur.Pkts > 0) m.LastSeen = sec;
            if (best.HasValue && !best.Value.Equals(m.Key))
            {
                long curScore = s.Flows.TryGetValue(m.Key, out var cw) ? cw.Last(sec, 5).bytes : 0;
                bool curSilent = sec - m.LastSeen >= 3;
                if (!curSilent && curScore * 3 >= bestScore * 2) s.HasPending = false;  // current server still carries most traffic
                else
                {
                    Pend(s, best.Value);
                    if (s.PendingSecs >= (curSilent ? 2 : 5))
                    {
                        EndMatch(s, m.LastSeen);
                        StartMatch(s, best.Value, sec - s.PendingSecs + 1);
                    }
                }
            }
            else s.HasPending = false;
            if (s.Match != null && sec - s.Match.LastSeen > 20) EndMatch(s, s.Match.LastSeen);
        }
        else if (best.HasValue)
        {
            Pend(s, best.Value);
            if (s.PendingSecs >= 3) StartMatch(s, best.Value, sec - s.PendingSecs + 1);
        }

        m = s.Match;
        if (m != null && flows != null && flows.TryGetValue(m.Key, out var ms))
        {
            res.GIn = ms.PktsIn; res.GOut = ms.PktsOut;
            res.GBIn = (int)Math.Min(ms.BytesIn, int.MaxValue); res.GBOut = (int)Math.Min(ms.BytesOut, int.MaxValue);
            if (m.InRates.Count < 7200) m.InRates.Add((short)Math.Min(ms.PktsIn, short.MaxValue));
        }

        // Freezes (server data stopped) and PC hitches (the game stopped sending).
        if (m != null && etwOk && times != null)
        {
            if (times.TryGetValue(m.Key, out var ft)) s.Detector.Add(ft.In, ft.Out);
            long upTo = (sec + 1) * 10_000_000L + 116444736000000000L - 1;
            _found.Clear();
            s.Detector.Process(upTo, lossSecs, _found);
            foreach (var f in _found)
            {
                long startMs = (f.StartFt - 116444736000000000L) / 10_000;
                int dur = (int)(f.DurTicks / 10_000);
                if (f.Kind == "net") { res.Stalls++; s.Stalls++; m.Stalls++; }
                else { res.Hitches++; s.Hitches++; m.Hitches++; }
                _sink.OnStall(s, m, startMs, dur, f.Kind);
            }
        }
        return res;
    }

    static void Pend(GameSession s, FlowKey k)
    {
        if (s.HasPending && s.Pending.Equals(k)) s.PendingSecs++;
        else { s.Pending = k; s.HasPending = true; s.PendingSecs = 1; }
    }

    static FlowKey? PickServerFlow(GameSession s, long sec, out long bestScore)
    {
        FlowKey? best = null;
        bestScore = 0;
        bool bestUdp = false;
        foreach (var (k, w) in s.Flows)
        {
            if (sec - w.LastActive > 3) continue;
            if (k.IsNonPublic || IgnoredPorts.Contains(k.Port)) continue;
            var (i, o, bytes, bidi) = w.Last(sec, 5);
            bool udp = k.Proto == 17;
            if (bidi < 3 || i < 5 || o < 5) continue;
            if (!udp && (i < 25 || o < 25)) continue; // TCP only when it is a steady real-time stream
            if (udp && !bestUdp) { best = k; bestScore = bytes; bestUdp = true; continue; }
            if (udp != bestUdp) continue;
            if (bytes > bestScore) { best = k; bestScore = bytes; }
        }
        return best;
    }

    void Detect(long sec, Dictionary<FlowKey, FlowStats>? flows, IProcessInfo procs, uint fgPid, bool etwOk)
    {
        if (sec - _lastKnownScan >= 5)
        {
            _lastKnownScan = sec;
            foreach (var (pid, exe) in procs.All())
                if (AppNames.Games.TryGetValue(exe, out var name))
                {
                    StartSession(pid, exe, name, "known game", sec, true);
                    return;
                }
            if (CustomGames.Any && FindCustom(procs, fgPid) is var (cpid, cexe) && CustomGames.TryName(cexe, out var cname))
            {
                StartSession(cpid, cexe, cname, "a game you added", sec, true, true);
                return;
            }
        }
        if (!etwOk || flows == null) return;

        _gameLike.Clear();
        foreach (var (k, st) in flows)
        {
            if (k.Pid <= 4 || k.Pid == AppInfo.OwnPid) continue;
            if (k.Proto != 17 || k.IsNonPublic || IgnoredPorts.Contains(k.Port) || k.Port == 443) continue;
            if (st.PktsIn < 8 || st.PktsOut < 8) continue;
            if ((st.BytesIn + st.BytesOut) / (double)(st.PktsIn + st.PktsOut) > 1200) continue;
            _gameLike.Add(k.Pid);
        }
        foreach (var pid in _gameLike)
        {
            if (!_cands.TryGetValue(pid, out var c)) { c = new Candidate(); _cands[pid] = c; }
            c.Mark(sec, true);
        }
        foreach (var (pid, c) in _cands.ToList())
        {
            if (!_gameLike.Contains(pid)) c.Mark(sec, false);
            if (sec - c.LastTrue > 120) { _cands.Remove(pid); continue; }
            if (c.CountLast(20) < 15) continue;
            var exe = procs.Exe(pid);
            if (exe == null || NotGames.Contains(exe)) continue;
            if (!_fullscreen.TryGetValue(pid, out var fs) || sec - fs > 120) continue;
            StartSession(pid, exe, AppNames.Label(exe), "detected from its traffic", sec, false);
            return;
        }
    }

    /// <summary>The user's game that is running: the one in front, else the first program with only one process
    /// (with several, wait until its window is used to know which one is the game).</summary>
    static (uint pid, string exe)? FindCustom(IProcessInfo procs, uint fgPid)
    {
        var fg = fgPid > 4 ? procs.Exe(fgPid) : null;
        if (fg != null && CustomGames.Has(fg)) return (fgPid, fg);
        foreach (var g in procs.All().Where(x => CustomGames.Has(x.exe)).GroupBy(x => x.exe, StringComparer.OrdinalIgnoreCase))
            if (g.Count() == 1) return g.First();
        return null;
    }

    void StartSession(uint pid, string exe, string name, string how, long sec, bool known, bool custom = false)
    {
        var s = new GameSession
        {
            Pid = pid, Exe = exe, Name = name, How = how, Start = sec, LastActive = sec, LastAliveCheck = sec, Known = known, Custom = custom,
        };
        _cands.Clear();
        Current = s;
        s.Id = _sink.OnSessionStart(s);
        Log.Info($"game session {s.Id}: {name} ({exe}, pid {pid}) - {how}");
    }

    public void EndSession(long end)
    {
        var s = Current;
        if (s == null) return;
        if (s.Match != null) EndMatch(s, s.Match.LastSeen);
        s.End = Math.Max(end, s.Start);
        Current = null;
        _sink.OnSessionEnd(s);
        Log.Info($"game session {s.Id} ended");
    }

    void StartMatch(GameSession s, FlowKey key, long t0)
    {
        var m = new MatchInfo
        {
            Key = key, Ip = key.Address, Port = key.Port, Proto = key.ProtoName, Start = t0, LastSeen = t0 + 2,
        };
        m.IpText = m.Ip.ToString();
        m.PingTarget = m.Ip;
        s.Match = m;
        s.MatchCount++;
        s.HasPending = false;
        s.Detector.Reset();
        m.Id = _sink.OnMatchStart(s, m);
        Log.Info($"server {m.IpText}:{m.Port}/{m.Proto} (match {m.Id})");
    }

    void EndMatch(GameSession s, long end)
    {
        var m = s.Match;
        if (m == null) return;
        m.End = Math.Max(end, m.Start);
        s.Match = null;
        _sink.OnMatchEnd(s, m);
    }
}

/// <summary>
/// Looks at packet timestamps of the game-server connection. A "freeze" is a gap in data arriving from the
/// server (≥ 250 ms, or 5× the usual gap) while the game kept sending; a "PC hitch" is a gap in what the game
/// sends. Periods where ETW dropped events are skipped.
/// </summary>
internal sealed class StallDetector
{
    const long Ms = 10_000; // FILETIME ticks per millisecond
    readonly List<long> _pin = new(), _pout = new(), _tmpIn = new(), _tmpOut = new();
    readonly Queue<long> _recentIn = new(), _recentOut = new();
    readonly long[] _gapsIn = new long[256], _gapsOut = new long[256];
    int _nIn, _nOut, _iIn, _iOut;
    long _lastIn, _lastOut, _medIn, _medOut;

    public readonly record struct Found(long StartFt, long DurTicks, string Kind);

    public void Reset()
    {
        _pin.Clear(); _pout.Clear(); _recentIn.Clear(); _recentOut.Clear();
        _nIn = _nOut = _iIn = _iOut = 0;
        _lastIn = _lastOut = _medIn = _medOut = 0;
    }

    public void Add(List<long> ins, List<long> outs)
    {
        _pin.AddRange(ins);
        _pout.AddRange(outs);
    }

    public void Process(long upTo, HashSet<long> lossSecs, List<Found> found)
    {
        Take(_pin, _tmpIn, upTo);
        Take(_pout, _tmpOut, upTo);
        int i = 0, j = 0;
        while (i < _tmpIn.Count || j < _tmpOut.Count)
        {
            if (j >= _tmpOut.Count || (i < _tmpIn.Count && _tmpIn[i] <= _tmpOut[j])) OnIn(_tmpIn[i++], lossSecs, found);
            else OnOut(_tmpOut[j++], lossSecs, found);
        }
        _medIn = Median(_gapsIn, _nIn);
        _medOut = Median(_gapsOut, _nOut);
    }

    static void Take(List<long> src, List<long> dst, long upTo)
    {
        dst.Clear();
        int w = 0;
        for (int k = 0; k < src.Count; k++)
        {
            var t = src[k];
            if (t <= upTo) dst.Add(t); else src[w++] = t;
        }
        src.RemoveRange(w, src.Count - w);
        dst.Sort();
    }

    void OnIn(long t, HashSet<long> loss, List<Found> found)
    {
        if (t <= _lastIn) return;
        if (_lastIn > 0)
        {
            long gap = t - _lastIn;
            if (_medIn > 0 && _medIn < 150 * Ms)
            {
                long thr = Math.Clamp(5 * _medIn, 250 * Ms, 1500 * Ms);
                if (gap > thr && gap < 10_000 * Ms && CountSince(_recentIn, _lastIn - 2000 * Ms) >= 20)
                {
                    bool clientKeptSending = AnyBetween(_recentOut, _lastIn + 100 * Ms, t - 100 * Ms);
                    if (clientKeptSending && !LossIn(loss, _lastIn, t)) found.Add(new Found(_lastIn, gap, "net"));
                }
            }
            if (gap < 2000 * Ms) Push(_gapsIn, ref _nIn, ref _iIn, gap);
        }
        _lastIn = t;
        _recentIn.Enqueue(t);
        while (_recentIn.Count > 0 && _recentIn.Peek() < t - 2500 * Ms) _recentIn.Dequeue();
    }

    void OnOut(long t, HashSet<long> loss, List<Found> found)
    {
        if (t <= _lastOut) return;
        if (_lastOut > 0)
        {
            long gap = t - _lastOut;
            if (_medOut > 0 && _medOut < 150 * Ms)
            {
                long thr = Math.Clamp(5 * _medOut, 250 * Ms, 1500 * Ms);
                if (gap > thr && gap < 10_000 * Ms && CountSince(_recentOut, _lastOut - 2000 * Ms) >= 20 && !LossIn(loss, _lastOut, t))
                    found.Add(new Found(_lastOut, gap, "pc"));
            }
            if (gap < 2000 * Ms) Push(_gapsOut, ref _nOut, ref _iOut, gap);
        }
        _lastOut = t;
        _recentOut.Enqueue(t);
        while (_recentOut.Count > 0 && _recentOut.Peek() < t - 11_000 * Ms) _recentOut.Dequeue();
    }

    static void Push(long[] ring, ref int n, ref int i, long v)
    {
        ring[i] = v;
        i = (i + 1) % ring.Length;
        if (n < ring.Length) n++;
    }

    static long Median(long[] ring, int n)
    {
        if (n < 20) return 0;
        var tmp = new long[n];
        Array.Copy(ring, tmp, n);
        Array.Sort(tmp);
        return tmp[n / 2];
    }

    static int CountSince(Queue<long> q, long since)
    {
        int c = 0;
        foreach (var t in q) if (t >= since) c++;
        return c;
    }

    static bool AnyBetween(Queue<long> q, long a, long b)
    {
        if (b <= a) return true;
        foreach (var t in q) if (t > a && t < b) return true;
        return false;
    }

    static bool LossIn(HashSet<long> loss, long ftA, long ftB)
    {
        if (loss.Count == 0) return false;
        long a = (ftA - 116444736000000000L) / 10_000_000L, b = (ftB - 116444736000000000L) / 10_000_000L;
        for (long s = a; s <= b; s++) if (loss.Contains(s)) return true;
        return false;
    }
}
