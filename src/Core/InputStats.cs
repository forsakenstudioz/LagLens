namespace LagLens;

/// <summary>
/// Timing maths for one keyboard / mouse / controller. Pure code (times are passed in, in milliseconds), so --selftest-input can check it.
/// Which key was pressed is only held in memory while that key matters for double-press detection; it is never shown, logged or stored.
/// </summary>
internal sealed class InputStats
{
    public const double ChatterMs = 30;
    const double WindowMs = 400, PauseMs = 20;
    const int MaxWindows = 100, MaxGaps = 4096;

    // report rate: rates of 400 ms windows without a pause in them (shorter ones turn uneven arrival at 125/s into 143/s)
    readonly Queue<double> _windows = new();
    double _winStart = double.NaN, _last = double.NaN;
    int _winCount, _lastMag;
    // gaps between reports while the device moved fast (slow movement skips reports on purpose)
    readonly Queue<double> _gaps = new();
    readonly SortedDictionary<long, double> _perSecond = new();

    readonly Dictionary<int, (bool down, double at, double up)> _keys = new();
    readonly List<double> _holds = new();

    public int Reports { get; private set; }
    public int Presses { get; private set; }
    public int Chatter { get; private set; }
    public int MaxHeld { get; private set; }
    public double ShortestHold => _holds.Count == 0 ? double.NaN : _holds.Min();
    public bool HasRate => _windows.Count >= 4;
    public int FastGaps => _gaps.Count;

    /// <summary>The next report starts a new measurement (the time since the last one means nothing).</summary>
    public void Break() => _last = double.NaN;

    /// <summary>A movement (or controller) report. <paramref name="mag"/> = how far it moved, in counts.</summary>
    public void Motion(double ms, int mag)
    {
        Reports++;
        double gap = ms - _last;
        if (double.IsNaN(_last) || gap > PauseMs || gap < 0) { _winStart = ms; _winCount = 0; }
        else
        {
            _winCount++;
            if (mag >= 4 && _lastMag >= 4)
            {
                _gaps.Enqueue(gap);
                if (_gaps.Count > MaxGaps) _gaps.Dequeue();
            }
            double span = ms - _winStart;
            if (span >= WindowMs)
            {
                double rate = _winCount * 1000.0 / span;
                _windows.Enqueue(rate);
                if (_windows.Count > MaxWindows) _windows.Dequeue();
                long sec = (long)(ms / 1000);
                _perSecond[sec] = Math.Max(rate, _perSecond.GetValueOrDefault(sec));
                while (_perSecond.Count > 120) _perSecond.Remove(_perSecond.Keys.First());
                _winStart = ms; _winCount = 0;
            }
        }
        _last = ms; _lastMag = mag;
    }

    /// <summary>A key or button changed. Returns true for a real new press (not the auto-repeat of a held key).</summary>
    public bool Key(double ms, int code, bool down)
    {
        _keys.TryGetValue(code, out var k);
        if (down)
        {
            if (k.down) return false;
            if (k.up > 0 && ms - k.up < ChatterMs) Chatter++;
            _keys[code] = (true, ms, k.up);
            Presses++;
            MaxHeld = Math.Max(MaxHeld, _keys.Values.Count(x => x.down));
            return true;
        }
        if (!k.down) return false;
        _keys[code] = (false, k.at, ms);
        if (_holds.Count < 5000) _holds.Add(ms - k.at);
        return false;
    }

    /// <summary>Reports per second while moving fast (the 90th percentile, so slow movement doesn't pull it down).</summary>
    public double Rate
    {
        get
        {
            if (!HasRate) return double.NaN;
            double windows = Pct(_windows, 0.9);
            if (_gaps.Count < 200) return windows;
            // Reports skipped in slower moments pull the count down a little; the usual gap doesn't suffer from that. Trust it when both roughly agree.
            double usual = 1000 / Pct(_gaps, 0.5);
            return Math.Abs(usual - windows) <= 0.25 * usual ? usual : windows;
        }
    }

    /// <summary>99% of the reports arrived within this many ms of the previous one.</summary>
    public double Gap99 => _gaps.Count >= 200 ? Pct(_gaps, 0.99) : double.NaN;

    /// <summary>Share of reports (%) that came at least three normal gaps (and 2 ms) late while moving fast.</summary>
    public double LatePct
    {
        get
        {
            if (_gaps.Count < 200 || !HasRate) return double.NaN;
            double normal = 1000.0 / Rate, limit = Math.Max(3 * normal, normal + 2);
            return 100.0 * _gaps.Count(g => g > limit) / _gaps.Count;
        }
    }

    public IEnumerable<(long sec, double rate)> History => _perSecond.Select(x => (x.Key, x.Value));

    /// <summary>The usual setting (125, 500, 1000 …) nearest to a measured rate, or the rate itself when none is close.</summary>
    public static int Nominal(double rate)
    {
        if (double.IsNaN(rate)) return 0;
        foreach (int n in new[] { 125, 250, 500, 1000, 2000, 4000, 8000 })
            if (Math.Abs(rate - n) <= n * 0.12) return n;
        return (int)Math.Round(rate);
    }

    static double Pct(IEnumerable<double> v, double p)
    {
        var a = v.ToArray();
        Array.Sort(a);
        return a[(int)Math.Clamp(Math.Ceiling(p * a.Length) - 1, 0, a.Length - 1)];
    }
}

/// <summary>
/// "Press both at once" test: how much later the keyboard reports than the mouse when one push triggers both.
/// This is the only way to see the delay inside the devices (switch, debounce, firmware) without lab equipment.
/// </summary>
internal sealed class CompareTest
{
    public const int Enough = 15;
    const double PairMs = 60;
    double _key = double.NaN, _btn = double.NaN;
    public readonly List<double> Diffs = new();

    public void Key(double ms) { _key = ms; Pair(); }
    public void Button(double ms) { _btn = ms; Pair(); }

    void Pair()
    {
        if (double.IsNaN(_key) || double.IsNaN(_btn) || Math.Abs(_key - _btn) > PairMs) return;
        if (Diffs.Count < 500) Diffs.Add(_key - _btn);
        _key = _btn = double.NaN;
    }

    /// <summary>Median (positive = keyboard later) and the ± uncertainty that comes from uneven presses.</summary>
    public (double median, double margin) Result()
    {
        if (Diffs.Count == 0) return (double.NaN, double.NaN);
        var a = Diffs.ToArray();
        Array.Sort(a);
        double Q(double p) { double x = p * (a.Length - 1); int i = (int)x; return i + 1 < a.Length ? a[i] + (a[i + 1] - a[i]) * (x - i) : a[i]; }
        return (Q(0.5), 1.57 * (Q(0.75) - Q(0.25)) / Math.Sqrt(a.Length));
    }
}
