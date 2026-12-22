using System.Runtime.InteropServices;
using System.Text;

namespace LagLens;

/// <summary>One hardware measurement. NaN = not measured.</summary>
internal sealed class HwReading
{
    public float Cpu = float.NaN, CpuCore = float.NaN, CpuPerf = float.NaN, CpuMhz = float.NaN;
    public float Ram = float.NaN, RamUsedGb = float.NaN, RamTotalGb = float.NaN;
    public float Gpu = float.NaN, GpuMemMb = float.NaN, GpuMemTotalMb = float.NaN, GpuTemp = float.NaN, GpuFan = float.NaN;
    public float GameCpu = float.NaN, GameGpu = float.NaN, GameRamMb = float.NaN;
    public float Disk = float.NaN, DiskMs = float.NaN;
    public float OwnCpu = float.NaN, OwnRamMb = float.NaN, DashRamMb = float.NaN;
    public byte Power;       // 0 unknown / desktop, 1 plugged in, 2 on battery
    public byte BatteryPct;
    public bool BatterySaver;
    public short RefreshHz;
    public string? GpuName;
    public List<(string app, float cpu, float ramMb)>? Top;
}

/// <summary>
/// CPU, memory, GPU, disk, power and display readings from Windows' own counters: GetSystemTimes,
/// NtQuerySystemInformation (one system-wide process snapshot, the way Task Manager does it), PDH counters
/// and the graphics kernel (D3DKMT). No handle to any game process is opened.
/// </summary>
internal sealed unsafe class HardwareMonitor : IDisposable
{
    public string CpuName { get; } = ReadCpuName();
    public int Cores { get; } = Environment.ProcessorCount;
    public float RamTotalGb { get; private set; }

    // CPU
    long _pIdle, _pKernel, _pUser;
    byte[] _coreBuf = new byte[48 * Math.Max(1, Environment.ProcessorCount)]; // must be exactly one entry per CPU
    long[] _coreIdle = new long[Environment.ProcessorCount], _coreBusy = new long[Environment.ProcessorCount];
    bool _haveCores;

    // processes
    byte[] _procBuf = new byte[1 << 20];
    readonly Dictionary<uint, long> _prevCpu = new();
    readonly Dictionary<uint, long> _curCpu = new();
    long _prevSnapTicks;

    // PDH
    IntPtr _query, _cEngine, _cAdapterMem, _cDiskIdle, _cDiskLat, _cCpuPerf, _cCpuFreq;
    bool _pdhOk, _pdhPrimed;
    byte[] _pdhBuf = new byte[64 * 1024];
    readonly Dictionary<(long luid, int eng), double> _engSum = new();
    readonly Dictionary<long, double> _gameEng = new();
    readonly Dictionary<long, double> _adapterMem = new();

    // graphics kernel
    readonly List<Adapter> _adapters = new();
    sealed class Adapter { public uint Handle; public long Luid; public string Name = ""; public long VramMb; public bool Software; }

    // cached slow readings
    float _gpu = float.NaN, _gpuMem = float.NaN, _gameGpu = float.NaN, _disk = float.NaN, _diskMs = float.NaN, _perf = float.NaN, _mhz = float.NaN;
    float _temp = float.NaN, _fan = float.NaN;
    long _lastPdh, _lastTemp, _lastPower, _lastRefresh, _lastProc, _lastBasic;
    byte _power, _battery; bool _saver; short _refresh;
    long _gpuLuid;
    HwReading _last = new();
    List<(string app, float cpu, float ramMb)>? _top;
    float _gameCpu = float.NaN, _gameRam = float.NaN, _ownCpu = float.NaN, _ownRam = float.NaN, _dashRam = float.NaN;

    public HardwareMonitor()
    {
        try { OpenAdapters(); } catch (Exception e) { Log.Warn("GPU adapters: " + e.Message); }
        try { OpenPdh(); } catch (Exception e) { Log.Warn("PDH: " + e.Message); }
    }

    public string GpuName => _adapters.Where(a => !a.Software).OrderByDescending(a => a.VramMb).Select(a => a.Name).FirstOrDefault() ?? "";
    public string AllGpuNames => string.Join(" + ", _adapters.Where(a => !a.Software).Select(a => a.Name).Distinct());

    /// <summary>Takes the readings the current mode asks for. Slow ones are reused between their intervals.</summary>
    public HwReading Read(string mode, uint gamePid, IReadOnlyCollection<uint>? dashPids, IProcessInfo procs)
    {
        long now = Environment.TickCount64;
        bool light = mode == "light", detailed = mode == "detailed";
        var r = new HwReading();

        if (!light || now - _lastBasic >= 5000)
        {
            _lastBasic = now;
            ReadCpu(r);
            ReadMemory(r);
            if (!light) ReadCores(r);
        }
        else { r.Cpu = _last.Cpu; r.Ram = _last.Ram; r.RamUsedGb = _last.RamUsedGb; r.RamTotalGb = _last.RamTotalGb; }

        int procEvery = light ? 5000 : detailed ? 1000 : 2000;
        if (now - _lastProc >= procEvery)
        {
            _lastProc = now;
            try { ReadProcesses(gamePid, dashPids, procs, light); } catch (Exception e) { Log.Warn("process snapshot: " + e.Message); }
        }
        r.GameCpu = _gameCpu; r.GameRamMb = _gameRam; r.OwnCpu = _ownCpu; r.OwnRamMb = _ownRam; r.DashRamMb = _dashRam; r.Top = _top;

        if (!light)
        {
            if (_pdhOk && now - _lastPdh >= (detailed ? 1000 : 2000))
            {
                _lastPdh = now;
                try { ReadPdh(gamePid); } catch (Exception e) { Log.Warn("PDH read: " + e.Message); }
            }
            if (now - _lastTemp >= (detailed ? 2000 : 5000))
            {
                _lastTemp = now;
                try { ReadGpuSensors(); } catch { }
            }
            r.Gpu = _gpu; r.GpuMemMb = _gpuMem; r.GameGpu = _gameGpu; r.Disk = _disk; r.DiskMs = _diskMs;
            r.CpuPerf = _perf; r.CpuMhz = _mhz; r.GpuTemp = _temp; r.GpuFan = _fan;
            var ad = _adapters.FirstOrDefault(a => a.Luid == _gpuLuid) ?? _adapters.Where(a => !a.Software).OrderByDescending(a => a.VramMb).FirstOrDefault();
            if (ad != null) { r.GpuName = ad.Name; r.GpuMemTotalMb = ad.VramMb > 0 ? ad.VramMb : float.NaN; }
        }

        if (now - _lastPower >= 15000 || _lastPower == 0) { _lastPower = now; ReadPower(); }
        r.Power = _power; r.BatteryPct = _battery; r.BatterySaver = _saver;

        if (gamePid != 0 && now - _lastRefresh >= 10000) { _lastRefresh = now; _refresh = ReadRefreshRate(); }
        else if (_refresh == 0 && now - _lastRefresh >= 60000) { _lastRefresh = now; _refresh = ReadRefreshRate(); }
        r.RefreshHz = _refresh;

        _last = r;
        return r;
    }

    // ------------------------------------------------------------------ CPU and memory

    void ReadCpu(HwReading r)
    {
        if (!GetSystemTimes(out long idle, out long kernel, out long user)) return;
        long di = idle - _pIdle, dk = kernel - _pKernel, du = user - _pUser;
        if (_pKernel != 0 && dk + du > 0) r.Cpu = (float)Math.Clamp(100.0 * (1.0 - (double)di / (dk + du)), 0, 100);
        _pIdle = idle; _pKernel = kernel; _pUser = user;
    }

    void ReadCores(HwReading r)
    {
        int n = Cores;
        fixed (byte* b = _coreBuf)
        {
            if (NtQuerySystemInformation(8, b, _coreBuf.Length, out _) != 0) return;
            double max = 0;
            bool ok = _haveCores;
            for (int i = 0; i < n; i++)
            {
                byte* e = b + i * 48;
                long idle = *(long*)e, kernel = *(long*)(e + 8), user = *(long*)(e + 16);
                long busyTotal = kernel + user;
                long di = idle - _coreIdle[i], dt = busyTotal - _coreBusy[i];
                if (ok && dt > 0) max = Math.Max(max, 100.0 * (1.0 - (double)di / dt));
                _coreIdle[i] = idle; _coreBusy[i] = busyTotal;
            }
            _haveCores = true;
            if (ok) r.CpuCore = (float)Math.Clamp(max, 0, 100);
        }
    }

    void ReadMemory(HwReading r)
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)sizeof(MEMORYSTATUSEX) };
        if (!GlobalMemoryStatusEx(&m)) return;
        r.Ram = m.dwMemoryLoad;
        r.RamTotalGb = (float)(m.ullTotalPhys / 1073741824.0);
        r.RamUsedGb = (float)((m.ullTotalPhys - m.ullAvailPhys) / 1073741824.0);
        RamTotalGb = r.RamTotalGb;
    }

    /// <summary>One NtQuerySystemInformation snapshot: CPU and memory of every process without opening any of them.</summary>
    void ReadProcesses(uint gamePid, IReadOnlyCollection<uint>? dashPids, IProcessInfo procs, bool light)
    {
        int needed;
        uint st;
        while (true)
        {
            fixed (byte* b = _procBuf) st = NtQuerySystemInformation(5, b, _procBuf.Length, out needed);
            if (st == 0xC0000004 || st == 0x80000005) { _procBuf = new byte[Math.Max(needed, _procBuf.Length) + (256 << 10)]; continue; }
            break;
        }
        if (st != 0) return;
        long nowTicks = DateTime.UtcNow.Ticks;
        double wall = _prevSnapTicks == 0 ? 0 : (nowTicks - _prevSnapTicks) * (double)Cores;
        _curCpu.Clear();
        var byApp = light ? null : new Dictionary<string, (double cpu, double ram)>();
        float game = float.NaN, gameRam = float.NaN, own = float.NaN, ownRam = float.NaN;
        double dash = 0; bool dashAny = false;
        uint ownPid = (uint)AppInfo.OwnPid;
        fixed (byte* b = _procBuf)
        {
            int off = 0;
            while (true)
            {
                byte* e = b + off;
                uint pid = (uint)(*(IntPtr*)(e + 80));
                long cpu = *(long*)(e + 40) + *(long*)(e + 48);
                long privWs = *(long*)(e + 8);
                _curCpu[pid] = cpu;
                double pct = double.NaN;
                if (wall > 0 && _prevCpu.TryGetValue(pid, out long prev) && cpu >= prev) pct = 100.0 * (cpu - prev) / wall;
                double ramMb = privWs / 1048576.0;
                if (pid == ownPid) { own = (float)pct; ownRam = (float)ramMb; }
                if (gamePid != 0 && pid == gamePid) { game = (float)pct; gameRam = (float)ramMb; }
                if (dashPids != null && dashPids.Contains(pid)) { dash += ramMb; dashAny = true; }
                if (byApp != null && pid > 4 && !double.IsNaN(pct))
                {
                    string? exe = procs.Exe(pid);
                    if (exe == null)
                    {
                        ushort len = *(ushort*)(e + 56);
                        char* name = *(char**)(e + 64);
                        exe = name != null && len > 0 ? new string(name, 0, len / 2) : null;
                    }
                    if (exe != null && !exe.Equals("Memory Compression", StringComparison.OrdinalIgnoreCase))
                    {
                        var key = AppNames.Label(exe);
                        byApp.TryGetValue(key, out var cur);
                        byApp[key] = (cur.cpu + pct, cur.ram + ramMb);
                    }
                }
                uint next = *(uint*)e;
                if (next == 0) break;
                off += (int)next;
                if (off >= _procBuf.Length) break;
            }
        }
        _prevCpu.Clear();
        foreach (var kv in _curCpu) _prevCpu[kv.Key] = kv.Value;
        _prevSnapTicks = nowTicks;
        _gameCpu = game; _gameRam = gameRam; _ownCpu = own; _ownRam = ownRam;
        _dashRam = dashAny ? (float)dash : float.NaN;
        if (byApp != null)
            _top = byApp.OrderByDescending(kv => kv.Value.cpu).Take(8)
                .Select(kv => (kv.Key, (float)Math.Round(kv.Value.cpu, 1), (float)Math.Round(kv.Value.ram))).ToList();
        else _top = null;
    }

    // ------------------------------------------------------------------ PDH (GPU usage, VRAM, disk, CPU clock)

    void OpenPdh()
    {
        if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0) return;
        PdhAddEnglishCounterW(_query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _cEngine);
        PdhAddEnglishCounterW(_query, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out _cAdapterMem);
        PdhAddEnglishCounterW(_query, @"\PhysicalDisk(_Total)\% Idle Time", IntPtr.Zero, out _cDiskIdle);
        PdhAddEnglishCounterW(_query, @"\PhysicalDisk(_Total)\Avg. Disk sec/Transfer", IntPtr.Zero, out _cDiskLat);
        PdhAddEnglishCounterW(_query, @"\Processor Information(_Total)\% Processor Performance", IntPtr.Zero, out _cCpuPerf);
        PdhAddEnglishCounterW(_query, @"\Processor Information(_Total)\Actual Frequency", IntPtr.Zero, out _cCpuFreq);
        _pdhOk = true;
    }

    void ReadPdh(uint gamePid)
    {
        if (PdhCollectQueryData(_query) != 0) return;
        if (!_pdhPrimed) { _pdhPrimed = true; return; } // rate counters need two samples
        // GPU engines: utilisation per engine = sum over processes; GPU busy = busiest engine (Task Manager's method)
        _engSum.Clear(); _gameEng.Clear();
        ForEachInstance(_cEngine, (name, v) =>
        {
            if (!ParseEngine(name, out uint pid, out long luid, out int eng)) return;
            var k = (luid, eng);
            _engSum[k] = (_engSum.TryGetValue(k, out var s) ? s : 0) + v;
            if (gamePid != 0 && pid == gamePid) _gameEng[luid] = Math.Max(_gameEng.TryGetValue(luid, out var g) ? g : 0, v);
        });
        var perAdapter = new Dictionary<long, double>();
        foreach (var ((luid, _), v) in _engSum) perAdapter[luid] = Math.Max(perAdapter.TryGetValue(luid, out var c) ? c : 0, v);
        _adapterMem.Clear();
        ForEachInstance(_cAdapterMem, (name, v) =>
        {
            if (ParseLuid(name, out long luid)) _adapterMem[luid] = (_adapterMem.TryGetValue(luid, out var m) ? m : 0) + v;
        });
        // Which GPU to report: the one the game draws on; otherwise the one with the most video memory.
        long pick = 0;
        if (_gameEng.Count > 0) pick = _gameEng.OrderByDescending(kv => kv.Value).First().Key;
        if (pick == 0 || (_gameEng.TryGetValue(pick, out var gv) && gv <= 0.5))
        {
            var dg = _adapters.Where(a => !a.Software).OrderByDescending(a => a.VramMb).FirstOrDefault();
            if (dg != null) pick = dg.Luid;
            else if (perAdapter.Count > 0) pick = perAdapter.OrderByDescending(kv => kv.Value).First().Key;
        }
        _gpuLuid = pick;
        _gpu = perAdapter.TryGetValue(pick, out var u) ? (float)Math.Clamp(u, 0, 100) : (perAdapter.Count > 0 ? (float)Math.Clamp(perAdapter.Values.Max(), 0, 100) : float.NaN);
        _gameGpu = gamePid != 0 ? (_gameEng.TryGetValue(pick, out var gu) ? (float)Math.Clamp(gu, 0, 100) : 0f) : float.NaN;
        _gpuMem = _adapterMem.TryGetValue(pick, out var mem) ? (float)(mem / 1048576.0) : float.NaN;
        double idle = Value(_cDiskIdle);
        _disk = double.IsNaN(idle) ? float.NaN : (float)Math.Clamp(100 - idle, 0, 100);
        double lat = Value(_cDiskLat);
        _diskMs = double.IsNaN(lat) ? float.NaN : (float)(lat * 1000);
        _perf = (float)Value(_cCpuPerf);
        _mhz = (float)Value(_cCpuFreq);
    }

    double Value(IntPtr counter)
    {
        if (counter == IntPtr.Zero) return double.NaN;
        if (PdhGetFormattedCounterValue(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, out _, out var v) != 0) return double.NaN;
        return v.CStatus <= 1 ? v.Value : double.NaN;
    }

    void ForEachInstance(IntPtr counter, Action<ReadOnlySpan<char>, double> f)
    {
        if (counter == IntPtr.Zero) return;
        uint size = 0;
        uint rc = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out uint count, null);
        if (rc != PDH_MORE_DATA) return;
        if (size > _pdhBuf.Length) _pdhBuf = new byte[size + 16384];
        fixed (byte* b = _pdhBuf)
        {
            size = (uint)_pdhBuf.Length;
            if (PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out count, b) != 0) return;
            for (int i = 0; i < count; i++)
            {
                byte* item = b + i * 24;
                char* name = *(char**)item;
                uint status = *(uint*)(item + 8);
                double v = *(double*)(item + 16);
                if (name == null || status > 1) continue;
                int len = 0;
                while (name[len] != 0 && len < 512) len++;
                f(new ReadOnlySpan<char>(name, len), v);
            }
        }
    }

    // "pid_1234_luid_0x00000000_0x0000F2F4_phys_0_eng_0_engtype_3D"
    static bool ParseEngine(ReadOnlySpan<char> s, out uint pid, out long luid, out int eng)
    {
        pid = 0; luid = 0; eng = 0;
        if (!s.StartsWith("pid_")) return false;
        int i = 4;
        while (i < s.Length && char.IsDigit(s[i])) pid = pid * 10 + (uint)(s[i++] - '0');
        int l = s.IndexOf("luid_");
        if (l < 0 || !ParseLuid(s[l..], out luid)) return false;
        int e = s.IndexOf("_eng_");
        if (e < 0) return false;
        for (int k = e + 5; k < s.Length && char.IsDigit(s[k]); k++) eng = eng * 10 + (s[k] - '0');
        return true;
    }

    // "luid_0x00000000_0x0000F2F4..."
    static bool ParseLuid(ReadOnlySpan<char> s, out long luid)
    {
        luid = 0;
        int l = s.IndexOf("luid_0x");
        if (l < 0 || s.Length < l + 26) return false;
        var hi = s.Slice(l + 7, 8);
        var lo = s.Slice(l + 18, 8);
        if (!uint.TryParse(hi, System.Globalization.NumberStyles.HexNumber, null, out uint h)) return false;
        if (!uint.TryParse(lo, System.Globalization.NumberStyles.HexNumber, null, out uint w)) return false;
        luid = ((long)h << 32) | w;
        return true;
    }

    // ------------------------------------------------------------------ graphics kernel: names, VRAM, temperature

    void OpenAdapters()
    {
        var e = new D3DKMT_ENUMADAPTERS2();
        if (D3DKMTEnumAdapters2(&e) != 0 || e.NumAdapters == 0) return;
        var arr = new D3DKMT_ADAPTERINFO[e.NumAdapters];
        fixed (D3DKMT_ADAPTERINFO* p = arr)
        {
            e.pAdapters = p;
            if (D3DKMTEnumAdapters2(&e) != 0) return;
        }
        for (int i = 0; i < e.NumAdapters; i++)
        {
            var a = new Adapter { Handle = arr[i].hAdapter, Luid = ((long)arr[i].LuidHigh << 32) | arr[i].LuidLow };
            var reg = new byte[260 * 2 * 4];
            fixed (byte* rp = reg)
            {
                var q = new D3DKMT_QUERYADAPTERINFO { hAdapter = a.Handle, Type = 8, pPrivateDriverData = rp, PrivateDriverDataSize = (uint)reg.Length };
                if (D3DKMTQueryAdapterInfo(&q) == 0) a.Name = new string((char*)rp).Trim();
            }
            var seg = stackalloc ulong[3];
            var qs = new D3DKMT_QUERYADAPTERINFO { hAdapter = a.Handle, Type = 3, pPrivateDriverData = seg, PrivateDriverDataSize = 24 };
            if (D3DKMTQueryAdapterInfo(&qs) == 0) a.VramMb = (long)(seg[0] / 1048576);
            a.Software = a.Name.Length == 0 || a.Name.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase);
            _adapters.Add(a);
        }
        Log.Info("GPUs: " + string.Join("; ", _adapters.Select(a => $"{a.Name} {a.VramMb} MB")));
    }

    void ReadGpuSensors()
    {
        var ad = _adapters.FirstOrDefault(a => a.Luid == _gpuLuid) ?? _adapters.Where(a => !a.Software).OrderByDescending(a => a.VramMb).FirstOrDefault();
        if (ad == null) return;
        var perf = stackalloc byte[64];
        new Span<byte>(perf, 64).Clear();
        var q = new D3DKMT_QUERYADAPTERINFO { hAdapter = ad.Handle, Type = 62, pPrivateDriverData = perf, PrivateDriverDataSize = 64 };
        if (D3DKMTQueryAdapterInfo(&q) != 0) { _temp = float.NaN; return; }
        uint temp = *(uint*)(perf + 56), fan = *(uint*)(perf + 48);
        _temp = temp > 0 && temp < 1500 ? temp / 10f : float.NaN;
        _fan = fan > 0 ? fan : float.NaN;
    }

    // ------------------------------------------------------------------ power and display

    void ReadPower()
    {
        if (!GetSystemPowerStatus(out var p)) return;
        bool noBattery = (p.BatteryFlag & 128) != 0 || p.BatteryFlag == 255;
        _power = noBattery ? (byte)0 : p.ACLineStatus == 1 ? (byte)1 : p.ACLineStatus == 0 ? (byte)2 : (byte)0;
        _battery = p.BatteryLifePercent <= 100 ? p.BatteryLifePercent : (byte)0;
        _saver = p.SystemStatusFlag == 1;
    }

    static short ReadRefreshRate()
    {
        try
        {
            var h = Native.GetForegroundWindow();
            var mon = Native.MonitorFromWindow(h, 2);
            var mi = new MONITORINFOEXW { cbSize = sizeof(MONITORINFOEXW) };
            string? device = null;
            if (mon != IntPtr.Zero && GetMonitorInfoW(mon, &mi)) device = new string(mi.szDevice);
            var dm = stackalloc byte[220];
            new Span<byte>(dm, 220).Clear();
            *(ushort*)(dm + 68) = 220;
            if (!EnumDisplaySettingsW(device, -1, dm)) return 0;
            uint hz = *(uint*)(dm + 184);
            return (short)(hz is > 1 and < 1000 ? hz : 0);
        }
        catch { return 0; }
    }

    static string ReadCpuName()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            return (k?.GetValue("ProcessorNameString") as string)?.Trim() ?? "";
        }
        catch { return ""; }
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero) { PdhCloseQuery(_query); _query = IntPtr.Zero; }
        foreach (var a in _adapters)
        {
            var c = new D3DKMT_CLOSEADAPTER { hAdapter = a.Handle };
            D3DKMTCloseAdapter(&c);
        }
        _adapters.Clear();
    }

    // ------------------------------------------------------------------ interop

    const uint PDH_FMT_DOUBLE = 0x200, PDH_FMT_NOCAP100 = 0x8000, PDH_MORE_DATA = 0x800007D2;

    [StructLayout(LayoutKind.Sequential)]
    struct PDH_FMT_COUNTERVALUE { public uint CStatus; public uint Pad; public double Value; }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SYSTEM_POWER_STATUS { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public uint BatteryLifeTime, BatteryFullLifeTime; }

    [StructLayout(LayoutKind.Sequential)]
    struct MONITORINFOEXW { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; public fixed char szDevice[32]; }

    [StructLayout(LayoutKind.Sequential)]
    struct D3DKMT_ADAPTERINFO { public uint hAdapter; public uint LuidLow; public int LuidHigh; public uint NumOfSources; public int bPrecisePresentRegionsPreferred; }

    [StructLayout(LayoutKind.Sequential)]
    struct D3DKMT_ENUMADAPTERS2 { public uint NumAdapters; public D3DKMT_ADAPTERINFO* pAdapters; }

    [StructLayout(LayoutKind.Sequential)]
    struct D3DKMT_QUERYADAPTERINFO { public uint hAdapter; public int Type; public void* pPrivateDriverData; public uint PrivateDriverDataSize; }

    [StructLayout(LayoutKind.Sequential)]
    struct D3DKMT_CLOSEADAPTER { public uint hAdapter; }

    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(MEMORYSTATUSEX* m);
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS s);
    [DllImport("ntdll.dll")] static extern uint NtQuerySystemInformation(int cls, void* buf, int len, out int ret);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhOpenQueryW(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PDH_FMT_COUNTERVALUE value);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, byte* buffer);
    [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr query);
    [DllImport("gdi32.dll")] static extern int D3DKMTEnumAdapters2(D3DKMT_ENUMADAPTERS2* p);
    [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(D3DKMT_QUERYADAPTERINFO* p);
    [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(D3DKMT_CLOSEADAPTER* p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfoW(IntPtr mon, MONITORINFOEXW* mi);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsW(string? device, int mode, byte* devmode);

    public static string LayoutCheck() =>
        $"MEMORYSTATUSEX={sizeof(MEMORYSTATUSEX)} (64) MONITORINFOEXW={sizeof(MONITORINFOEXW)} (104) " +
        $"D3DKMT_ADAPTERINFO={sizeof(D3DKMT_ADAPTERINFO)} (20) D3DKMT_QUERYADAPTERINFO={sizeof(D3DKMT_QUERYADAPTERINFO)} (24)";
}

/// <summary>
/// Frame timing from DXGI "Present" events (the same events PresentMon / FrameView use): FPS, frame times,
/// stutters and whether VSync is on. Only the game's own presents are traced.
/// </summary>
internal sealed class FrameTracker
{
    readonly List<EtwNet.Frame> _pending = new(), _tmp = new();
    readonly Dictionary<ulong, int> _chainCount = new();
    readonly long[] _ft = new long[600];
    int _ftN, _ftI;
    long _median, _last;
    ulong _chain;
    public byte VSync;          // 0 unknown, 1 off, 2 on
    public bool TearingAllowed;

    public void Reset()
    {
        _pending.Clear(); _chainCount.Clear(); _ftN = _ftI = 0; _median = _last = 0; _chain = 0; VSync = 0; TearingAllowed = false;
    }

    public void Add(List<EtwNet.Frame> frames) => _pending.AddRange(frames);

    /// <summary>Frames presented in the second ending at <paramref name="upTo"/> (FILETIME).</summary>
    public (int frames, float ftAvg, float ftMax, short stutters) Process(long upTo)
    {
        _tmp.Clear();
        int w = 0;
        for (int i = 0; i < _pending.Count; i++)
        {
            var f = _pending[i];
            if (f.Ts <= upTo) _tmp.Add(f); else _pending[w++] = f;
        }
        _pending.RemoveRange(w, _pending.Count - w);
        if (_tmp.Count == 0) return (0, float.NaN, float.NaN, 0);

        // The game's main swap chain is the one presenting most often.
        _chainCount.Clear();
        foreach (var f in _tmp) _chainCount[f.Chain] = (_chainCount.TryGetValue(f.Chain, out var c) ? c : 0) + 1;
        var top = _chainCount.OrderByDescending(kv => kv.Value).First();
        if (_chain == 0 || !_chainCount.TryGetValue(_chain, out int cur) || top.Value > cur * 2) { if (_chain != top.Key) _last = 0; _chain = top.Key; }
        _tmp.Sort((a, b) => a.Ts.CompareTo(b.Ts));

        int frames = 0;
        double sum = 0, max = 0;
        short stutters = 0;
        foreach (var f in _tmp)
        {
            if (f.Chain != _chain) continue;
            frames++;
            VSync = f.SyncInterval > 0 ? (byte)2 : (byte)1;
            TearingAllowed = (f.Flags & 0x200) != 0;
            if (_last > 0 && f.Ts > _last)
            {
                long d = f.Ts - _last;
                double ms = d / 10_000.0;
                if (ms < 2000)
                {
                    sum += ms;
                    max = Math.Max(max, ms);
                    double med = _median / 10_000.0;
                    if (_ftN >= 30 && ms >= Math.Max(25, 3 * med)) stutters++;
                    _ft[_ftI] = d; _ftI = (_ftI + 1) % _ft.Length; if (_ftN < _ft.Length) _ftN++;
                }
            }
            _last = f.Ts;
        }
        if (_ftN >= 30)
        {
            var copy = new long[_ftN];
            Array.Copy(_ft, copy, _ftN);
            Array.Sort(copy);
            _median = copy[_ftN / 2];
        }
        int intervals = Math.Max(1, frames - (sum > 0 ? 0 : 1));
        return (frames, frames > 0 && sum > 0 ? (float)(sum / intervals) : float.NaN, max > 0 ? (float)max : float.NaN, stutters);
    }
}
