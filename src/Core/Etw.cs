using System.Net;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace LagLens;

/// <summary>Remote endpoint of a process's traffic. Addresses are kept as 16 bytes (IPv4 mapped into IPv6).</summary>
internal struct FlowKey : IEquatable<FlowKey>
{
    public uint Pid;
    public byte Proto;   // 6 = TCP, 17 = UDP
    public ushort Port;  // remote port
    public ulong Hi, Lo; // remote address, 16 bytes little-endian halves

    public readonly bool Equals(FlowKey o) => Pid == o.Pid && Proto == o.Proto && Port == o.Port && Hi == o.Hi && Lo == o.Lo;
    public override readonly bool Equals(object? obj) => obj is FlowKey k && Equals(k);
    public override readonly int GetHashCode() => HashCode.Combine(Pid, Proto, Port, Hi, Lo);

    public readonly bool IsV4 => Hi == 0 && (Lo & 0xFFFFFFFFUL) == 0xFFFF0000UL;
    public readonly uint V4 => (uint)(Lo >> 32);
    public readonly string ProtoName => Proto == 17 ? "UDP" : "TCP";
    public static string Endpoint(string ip, int port) => ip.Contains(':') ? $"[{ip}]:{port}" : $"{ip}:{port}";
    public readonly FlowKey WithoutPid() { var k = this; k.Pid = 0; return k; }

    public readonly IPAddress Address
    {
        get
        {
            if (IsV4) return new IPAddress((long)V4);
            Span<byte> b = stackalloc byte[16];
            BitConverter.TryWriteBytes(b, Hi);
            BitConverter.TryWriteBytes(b[8..], Lo);
            return new IPAddress(b);
        }
    }

    public static (ulong hi, ulong lo) Pack(IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        Span<byte> b = stackalloc byte[16];
        if (a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            a.TryWriteBytes(b[12..], out _);
            b[10] = 0xFF; b[11] = 0xFF;
        }
        else a.TryWriteBytes(b, out _);
        return (BitConverter.ToUInt64(b), BitConverter.ToUInt64(b[8..]));
    }

    /// <summary>True for addresses that cannot be an internet game server (LAN, CGNAT, link-local, multicast...).</summary>
    public readonly bool IsNonPublic
    {
        get
        {
            if (IsV4)
            {
                uint v = V4; byte a = (byte)v, b = (byte)(v >> 8);
                return a == 10 || a == 127 || a == 0 || a >= 224 || (a == 172 && b >= 16 && b <= 31) ||
                       (a == 192 && b == 168) || (a == 169 && b == 254) || (a == 100 && b >= 64 && b <= 127);
            }
            byte f0 = (byte)Hi, f1 = (byte)(Hi >> 8);
            if (Hi == 0) return true;                       // ::, ::1 and other special forms
            if (f0 == 0xFF) return true;                    // multicast
            if (f0 == 0xFE && (f1 & 0xC0) == 0x80) return true; // link-local
            if ((f0 & 0xFE) == 0xFC) return true;           // unique local
            return false;
        }
    }
}

internal struct FlowStats
{
    public long BytesIn, BytesOut;
    public int PktsIn, PktsOut, Retrans;
    public readonly long Bytes => BytesIn + BytesOut;
    public readonly int Pkts => PktsIn + PktsOut;
    public readonly Traffic ToTraffic() => new() { Bin = BytesIn, Bout = BytesOut, Pin = PktsIn, Pout = PktsOut };
}

/// <summary>
/// Real-time consumer of Windows' own "Microsoft-Windows-Kernel-Network" ETW provider: the same data
/// Resource Monitor shows. It reports every TCP/UDP send and receive with the owning process id, size,
/// and both endpoints. Nothing is injected anywhere and no driver is installed; it needs admin rights.
/// </summary>
internal sealed unsafe class EtwNet : IDisposable
{
    public string SessionName { get; } = "LagLens-KernelNetwork" + AppPaths.InstanceSuffix;
    static readonly Guid KernelNetwork = new("7dd42a49-5329-4832-8dfd-43d979153a88");
    static readonly Guid Dxgi = new("ca11c036-0102-4a2d-a6ad-f03cfed5d3c9");
    static EtwNet? s_self;

    /// <summary>One DXGI Present call of the traced game (FILETIME, swap chain, flags, sync interval).</summary>
    public readonly record struct Frame(long Ts, ulong Chain, uint Flags, int SyncInterval);
    volatile uint _framePid;
    List<Frame> _frames = new();
    public uint FramePid => _framePid;

    ulong _session;
    ulong _consumer = ulong.MaxValue;
    Thread? _thread;
    IntPtr _logfile, _loggerName;
    EVENT_TRACE_PROPERTIES* _query;

    public bool Running { get; private set; }
    public string? Error { get; private set; }
    public long EventsSeen, LateEvents;

    readonly object _lock = new();
    readonly Bucket[] _buckets = new Bucket[8];
    long _finalizedUpTo;
    volatile uint _watchPid;
    Dictionary<FlowKey, FlowTimes> _times = new();
    (ulong hi, ulong lo)[] _local = Array.Empty<(ulong, ulong)>();

    sealed class Bucket { public long Sec = -1; public Dictionary<FlowKey, FlowStats> Flows = new(); }

    public sealed class FlowTimes { public readonly List<long> In = new(), Out = new(); }

    public EtwNet()
    {
        for (int i = 0; i < _buckets.Length; i++) _buckets[i] = new Bucket();
    }

    public uint WatchPid
    {
        get => _watchPid;
        set { if (_watchPid != value) lock (_lock) { _watchPid = value; _times = new(); } }
    }

    public void SetLocalAddresses(IEnumerable<IPAddress> addrs)
    {
        _local = addrs.Select(FlowKey.Pack).Distinct().ToArray();
    }

    // ------------------------------------------------------------------ session control

    public bool Start()
    {
        s_self = this;
        try
        {
            StopByName();
            uint rc = StartSession(true);
            if (rc == 87) rc = StartSession(false); // older Windows without the millisecond flush timer
            if (rc == 183) { StopByName(); rc = StartSession(true); }
            if (rc != 0)
            {
                Error = rc == 5 ? "needs administrator rights" : $"StartTrace failed ({rc})";
                return false;
            }
            rc = Enable(true);
            if (rc != 0) rc = Enable(false);
            if (rc != 0) { Error = $"EnableTraceEx2 failed ({rc})"; StopByName(); return false; }
            if (!OpenConsumer()) { StopByName(); return false; }
            _query = (EVENT_TRACE_PROPERTIES*)NativeMemory.AllocZeroed((nuint)(sizeof(EVENT_TRACE_PROPERTIES) + 2048));
            Running = true;
            Log.Info("ETW network session started");
            return true;
        }
        catch (Exception e)
        {
            Error = e.Message;
            Log.Error("ETW start failed", e);
            return false;
        }
    }

    uint StartSession(bool msFlush)
    {
        int size = sizeof(EVENT_TRACE_PROPERTIES) + 2048;
        var p = (EVENT_TRACE_PROPERTIES*)NativeMemory.AllocZeroed((nuint)size);
        try
        {
            p->Wnode.BufferSize = (uint)size;
            p->Wnode.Flags = 0x00020000;      // WNODE_FLAG_TRACED_GUID
            p->Wnode.ClientContext = 1;       // QPC timestamps (converted to FILETIME for us)
            p->Wnode.Guid = Guid.NewGuid();
            p->BufferSize = 64;               // KB
            p->MinimumBuffers = 8;
            p->MaximumBuffers = 64;
            p->LogFileMode = 0x00000100u | (msFlush ? 0x00000010u : 0u); // REAL_TIME | USE_MS_FLUSH_TIMER
            p->FlushTimer = msFlush ? 400u : 1u;
            p->LoggerNameOffset = (uint)sizeof(EVENT_TRACE_PROPERTIES);
            ulong h;
            uint rc = StartTraceW(&h, SessionName, p);
            if (rc == 0) _session = h;
            return rc;
        }
        finally { NativeMemory.Free(p); }
    }

    uint Enable(bool withFilter)
    {
        var g = KernelNetwork;
        const ulong keywords = 0x30; // KERNEL_NETWORK_KEYWORD_IPV4 | IPV6
        if (!withFilter) return EnableTraceEx2(_session, &g, 1, 4, keywords, 0, 0, null);
        // Only the events we use: TCP send/recv/retransmit and UDP send/recv, IPv4 + IPv6.
        ushort* ids = stackalloc ushort[] { 10, 11, 14, 26, 27, 30, 42, 43, 58, 59 };
        const int n = 10;
        int fsize = 4 + 2 * n;
        byte* f = stackalloc byte[fsize];
        f[0] = 1; f[1] = 0; *(ushort*)(f + 2) = n;
        for (int i = 0; i < n; i++) *(ushort*)(f + 4 + 2 * i) = ids[i];
        var desc = new EVENT_FILTER_DESCRIPTOR { Ptr = (ulong)f, Size = (uint)fsize, Type = 0x80000200 }; // EVENT_FILTER_TYPE_EVENT_ID
        var p = new ENABLE_TRACE_PARAMETERS { Version = 2, EnableFilterDesc = &desc, FilterDescCount = 1 };
        return EnableTraceEx2(_session, &g, 1, 4, keywords, 0, 0, &p);
    }

    bool OpenConsumer()
    {
        _loggerName = Marshal.StringToHGlobalUni(SessionName);
        _logfile = (IntPtr)NativeMemory.AllocZeroed((nuint)sizeof(EVENT_TRACE_LOGFILEW));
        var lf = (EVENT_TRACE_LOGFILEW*)_logfile;
        lf->LoggerName = _loggerName;
        lf->ProcessTraceMode = 0x00000100 | 0x10000000; // PROCESS_TRACE_MODE_REAL_TIME | EVENT_RECORD
        lf->EventRecordCallback = (IntPtr)(delegate* unmanaged[Stdcall]<EVENT_RECORD*, void>)&OnEvent;
        _consumer = OpenTraceW(lf);
        if (_consumer == ulong.MaxValue)
        {
            Error = $"OpenTrace failed ({Marshal.GetLastPInvokeError()})";
            return false;
        }
        _thread = new Thread(Pump) { IsBackground = true, Name = "LagLens ETW", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        return true;
    }

    void Pump()
    {
        ulong h = _consumer;
        uint rc = ProcessTrace(&h, 1, IntPtr.Zero, IntPtr.Zero);
        if (rc != 0 && rc != 1223) Log.Warn($"ETW ProcessTrace ended ({rc})");
        Running = false;
    }

    void StopByName()
    {
        int size = sizeof(EVENT_TRACE_PROPERTIES) + 2048;
        var p = (EVENT_TRACE_PROPERTIES*)NativeMemory.AllocZeroed((nuint)size);
        try
        {
            p->Wnode.BufferSize = (uint)size;
            p->LoggerNameOffset = (uint)sizeof(EVENT_TRACE_PROPERTIES);
            p->LogFileNameOffset = (uint)sizeof(EVENT_TRACE_PROPERTIES) + 1024;
            ControlTraceW(0, SessionName, p, 1); // EVENT_TRACE_CONTROL_STOP
        }
        finally { NativeMemory.Free(p); }
    }

    /// <summary>Total events dropped by ETW so far (buffers full = we could not keep up).</summary>
    public long QueryLost()
    {
        if (!Running || _query == null) return 0;
        int size = sizeof(EVENT_TRACE_PROPERTIES) + 2048;
        NativeMemory.Clear(_query, (nuint)size);
        _query->Wnode.BufferSize = (uint)size;
        _query->LoggerNameOffset = (uint)sizeof(EVENT_TRACE_PROPERTIES);
        _query->LogFileNameOffset = (uint)sizeof(EVENT_TRACE_PROPERTIES) + 1024;
        if (ControlTraceW(_session, null, _query, 0) != 0) return 0;
        return (long)_query->EventsLost + _query->RealTimeBuffersLost;
    }

    public void Dispose()
    {
        bool wasRunning = _session != 0;
        if (wasRunning) { StopByName(); _session = 0; }
        if (_consumer != ulong.MaxValue) { CloseTrace(_consumer); _consumer = ulong.MaxValue; }
        bool joined = _thread == null || _thread.Join(3000);
        if (joined)
        {
            if (_logfile != IntPtr.Zero) { NativeMemory.Free((void*)_logfile); _logfile = IntPtr.Zero; }
            if (_loggerName != IntPtr.Zero) { Marshal.FreeHGlobal(_loggerName); _loggerName = IntPtr.Zero; }
        }
        if (_query != null) { NativeMemory.Free(_query); _query = null; }
        Running = false;
        if (ReferenceEquals(s_self, this)) s_self = null;
    }

    // ------------------------------------------------------------------ event handling

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static void OnEvent(EVENT_RECORD* r)
    {
        try { s_self?.Handle(r); } catch { /* never let an exception cross into ETW */ }
    }

    void Handle(EVENT_RECORD* r)
    {
        if (r->EventHeader.ProviderId == Dxgi)
        {
            if (r->EventHeader.EventDescriptor.Id != 42) return; // Present_Start
            uint fpid = r->EventHeader.ProcessId;
            if (fpid == 0 || fpid != _framePid) return;
            byte* p = (byte*)r->UserData;
            bool is32 = (r->EventHeader.Flags & 0x20) != 0;
            int need = is32 ? 12 : 16;
            if (p == null || r->UserDataLength < need) return;
            ulong chain = is32 ? *(uint*)p : *(ulong*)p;
            uint flags = *(uint*)(p + (is32 ? 4 : 8));
            int sync = *(int*)(p + (is32 ? 8 : 12));
            var fr = new Frame(r->EventHeader.TimeStamp, chain, flags, sync);
            lock (_lock) { if (_frames.Count < 20000) _frames.Add(fr); }
            return;
        }
        if (r->EventHeader.ProviderId != KernelNetwork) return;
        byte proto; bool v6; int dir; // dir: 0 out, 1 in, 2 retransmit
        switch (r->EventHeader.EventDescriptor.Id)
        {
            case 10: proto = 6; v6 = false; dir = 0; break;
            case 11: proto = 6; v6 = false; dir = 1; break;
            case 14: proto = 6; v6 = false; dir = 2; break;
            case 26: proto = 6; v6 = true; dir = 0; break;
            case 27: proto = 6; v6 = true; dir = 1; break;
            case 30: proto = 6; v6 = true; dir = 2; break;
            case 42: proto = 17; v6 = false; dir = 0; break;
            case 43: proto = 17; v6 = false; dir = 1; break;
            case 58: proto = 17; v6 = true; dir = 0; break;
            case 59: proto = 17; v6 = true; dir = 1; break;
            default: return;
        }
        byte* d = (byte*)r->UserData;
        int len = r->UserDataLength;
        if (d == null || len < (v6 ? 44 : 20)) return;

        // Payload: PID, size, daddr, saddr, dport, sport, ... (addresses and ports in network byte order)
        uint pid = *(uint*)d;
        uint size = *(uint*)(d + 4);
        ulong rHi, rLo, lHi, lLo;
        ushort rPort, lPort;
        if (!v6)
        {
            uint da = *(uint*)(d + 8), sa = *(uint*)(d + 12);
            rHi = 0; rLo = ((ulong)da << 32) | 0xFFFF0000UL;
            lHi = 0; lLo = ((ulong)sa << 32) | 0xFFFF0000UL;
            rPort = (ushort)(d[16] << 8 | d[17]);
            lPort = (ushort)(d[18] << 8 | d[19]);
        }
        else
        {
            rHi = *(ulong*)(d + 8); rLo = *(ulong*)(d + 16);
            lHi = *(ulong*)(d + 24); lLo = *(ulong*)(d + 32);
            rPort = (ushort)(d[40] << 8 | d[41]);
            lPort = (ushort)(d[42] << 8 | d[43]);
        }
        // "daddr" is the remote side; guard against the opposite convention by checking our own addresses.
        var local = _local;
        if (IsLocal(local, rHi, rLo) && !IsLocal(local, lHi, lLo))
        {
            (rHi, lHi) = (lHi, rHi);
            (rLo, lLo) = (lLo, rLo);
            (rPort, lPort) = (lPort, rPort);
        }
        if (IsLoopbackOrZero(rHi, rLo)) return;

        long ft = r->EventHeader.TimeStamp; // FILETIME (UTC)
        long sec = (ft - 116444736000000000L) / 10_000_000L;
        var key = new FlowKey { Pid = pid, Proto = proto, Port = rPort, Hi = rHi, Lo = rLo };
        lock (_lock)
        {
            EventsSeen++;
            if (sec <= _finalizedUpTo) { LateEvents++; sec = _finalizedUpTo + 1; }
            var b = _buckets[sec & 7];
            if (b.Sec != sec)
            {
                if (b.Sec > sec) return;
                b.Sec = sec;
                b.Flows.Clear();
            }
            ref var st = ref CollectionsMarshal.GetValueRefOrAddDefault(b.Flows, key, out _);
            if (dir == 0) { st.BytesOut += size; st.PktsOut++; }
            else if (dir == 1) { st.BytesIn += size; st.PktsIn++; }
            else st.Retrans++;

            if (dir != 2 && pid != 0 && pid == _watchPid)
            {
                if (!_times.TryGetValue(key, out var t)) { t = new FlowTimes(); _times[key] = t; }
                (dir == 0 ? t.Out : t.In).Add(ft);
            }
        }
    }

    static bool IsLocal((ulong hi, ulong lo)[] local, ulong hi, ulong lo)
    {
        for (int i = 0; i < local.Length; i++)
            if (local[i].hi == hi && local[i].lo == lo) return true;
        return false;
    }

    static bool IsLoopbackOrZero(ulong hi, ulong lo)
    {
        if (hi != 0) return false;
        if ((lo & 0xFFFFFFFFUL) == 0xFFFF0000UL)
        {
            uint v4 = (uint)(lo >> 32);
            return v4 == 0 || (byte)v4 == 127;
        }
        return lo == 0 || lo == 1UL << 56;
    }

    /// <summary>
    /// Hands over the per-flow totals of one second and marks it finished. Late events go to the next second.
    /// <paramref name="spare"/> must be an empty dictionary; it replaces the returned one.
    /// </summary>
    public Dictionary<FlowKey, FlowStats>? TakeSecond(long sec, Dictionary<FlowKey, FlowStats> spare)
    {
        lock (_lock)
        {
            if (sec > _finalizedUpTo) _finalizedUpTo = sec;
            var b = _buckets[sec & 7];
            if (b.Sec != sec) return null;
            var flows = b.Flows;
            b.Flows = spare;
            b.Sec = -1;
            return flows;
        }
    }

    static readonly List<Frame> NoFrames = new();

    /// <summary>Frames presented by the traced game since the last call.</summary>
    public List<Frame> TakeFrames()
    {
        lock (_lock)
        {
            if (_frames.Count == 0) return NoFrames;
            var f = _frames;
            _frames = new();
            return f;
        }
    }

    /// <summary>Starts (or stops, with 0) tracing the frames of one process via the DXGI provider.</summary>
    public bool SetFramePid(uint pid)
    {
        if (!Running || pid == _framePid) return true;
        var g = Dxgi;
        uint rc;
        if (pid == 0)
        {
            rc = EnableTraceEx2(_session, &g, 0, 0, 0, 0, 0, null);
            _framePid = 0;
            lock (_lock) _frames = new();
            return rc == 0;
        }
        _framePid = pid;
        uint* pids = stackalloc uint[1];
        pids[0] = pid;
        byte* f = stackalloc byte[6];
        f[0] = 1; f[1] = 0; *(ushort*)(f + 2) = 1; *(ushort*)(f + 4) = 42;
        var descs = stackalloc EVENT_FILTER_DESCRIPTOR[2];
        descs[0] = new EVENT_FILTER_DESCRIPTOR { Ptr = (ulong)pids, Size = 4, Type = 0x80000004 };  // EVENT_FILTER_TYPE_PID
        descs[1] = new EVENT_FILTER_DESCRIPTOR { Ptr = (ulong)f, Size = 6, Type = 0x80000200 };     // EVENT_FILTER_TYPE_EVENT_ID
        var p = new ENABLE_TRACE_PARAMETERS { Version = 2, EnableFilterDesc = descs, FilterDescCount = 2 };
        rc = EnableTraceEx2(_session, &g, 1, 5, 0x2, 0, 0, &p);
        if (rc != 0)
        {
            var p1 = new ENABLE_TRACE_PARAMETERS { Version = 2, EnableFilterDesc = descs + 1, FilterDescCount = 1 };
            rc = EnableTraceEx2(_session, &g, 1, 5, 0x2, 0, 0, &p1);
        }
        if (rc != 0) Log.Warn($"frame tracing for pid {pid} failed ({rc})");
        else Log.Info($"frame tracing on for pid {pid}");
        return rc == 0;
    }

    static readonly Dictionary<FlowKey, FlowTimes> NoTimes = new();

    /// <summary>Packet timestamps (FILETIME) collected for the watched game process since the last call.</summary>
    public Dictionary<FlowKey, FlowTimes> TakeTimes()
    {
        lock (_lock)
        {
            if (_times.Count == 0) return NoTimes;
            var t = _times;
            _times = new();
            return t;
        }
    }

    // ------------------------------------------------------------------ interop

    [StructLayout(LayoutKind.Sequential)]
    struct WNODE_HEADER { public uint BufferSize, ProviderId; public ulong HistoricalContext; public long TimeStamp; public Guid Guid; public uint ClientContext, Flags; }

    [StructLayout(LayoutKind.Sequential)]
    struct EVENT_TRACE_PROPERTIES
    {
        public WNODE_HEADER Wnode;
        public uint BufferSize, MinimumBuffers, MaximumBuffers, MaximumFileSize, LogFileMode, FlushTimer, EnableFlags;
        public int AgeLimit;
        public uint NumberOfBuffers, FreeBuffers, EventsLost, BuffersWritten, LogBuffersLost, RealTimeBuffersLost;
        public IntPtr LoggerThreadId;
        public uint LogFileNameOffset, LoggerNameOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct EVENT_FILTER_DESCRIPTOR { public ulong Ptr; public uint Size, Type; }

    [StructLayout(LayoutKind.Sequential)]
    struct ENABLE_TRACE_PARAMETERS
    {
        public uint Version, EnableProperty, ControlFlags;
        public Guid SourceId;
        public EVENT_FILTER_DESCRIPTOR* EnableFilterDesc;
        public uint FilterDescCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct EVENT_DESCRIPTOR { public ushort Id; public byte Version, Channel, Level, Opcode; public ushort Task; public ulong Keyword; }

    [StructLayout(LayoutKind.Sequential)]
    struct EVENT_HEADER
    {
        public ushort Size, HeaderType, Flags, EventProperty;
        public uint ThreadId, ProcessId;
        public long TimeStamp;
        public Guid ProviderId;
        public EVENT_DESCRIPTOR EventDescriptor;
        public ulong ProcessorTime;
        public Guid ActivityId;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct EVENT_RECORD
    {
        public EVENT_HEADER EventHeader;
        public uint BufferContext;
        public ushort ExtendedDataCount, UserDataLength;
        public IntPtr ExtendedData, UserData, UserContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct EVENT_TRACE_HEADER
    {
        public ushort Size, FieldTypeFlags; public uint Version, ThreadId, ProcessId; public long TimeStamp;
        public Guid Guid; public ulong ProcessorTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct EVENT_TRACE
    {
        public EVENT_TRACE_HEADER Header; public uint InstanceId, ParentInstanceId; public Guid ParentGuid;
        public IntPtr MofData; public uint MofLength, ClientContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SYSTEMTIME { public ushort A, B, C, D, E, F, G, H; }

    [StructLayout(LayoutKind.Sequential)]
    struct TIME_ZONE_INFORMATION
    {
        public int Bias; public fixed char StandardName[32]; public SYSTEMTIME StandardDate; public int StandardBias;
        public fixed char DaylightName[32]; public SYSTEMTIME DaylightDate; public int DaylightBias;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct TRACE_LOGFILE_HEADER
    {
        public uint BufferSize, Version, ProviderVersion, NumberOfProcessors; public long EndTime;
        public uint TimerResolution, MaximumFileSize, LogFileMode, BuffersWritten; public Guid LogInstanceGuid;
        public IntPtr LoggerName, LogFileName; public TIME_ZONE_INFORMATION TimeZone;
        public long BootTime, PerfFreq, StartTime; public uint ReservedFlags, BuffersLost;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct EVENT_TRACE_LOGFILEW
    {
        public IntPtr LogFileName, LoggerName; public long CurrentTime; public uint BuffersRead, ProcessTraceMode;
        public EVENT_TRACE CurrentEvent; public TRACE_LOGFILE_HEADER LogfileHeader; public IntPtr BufferCallback;
        public uint BufferSize, Filled, EventsLost; public IntPtr EventRecordCallback; public uint IsKernelTrace;
        public IntPtr Context;
    }

    public static string LayoutCheck() =>
        $"EVENT_RECORD={sizeof(EVENT_RECORD)} (112) EVENT_TRACE_PROPERTIES={sizeof(EVENT_TRACE_PROPERTIES)} (120) " +
        $"EVENT_TRACE_LOGFILEW={sizeof(EVENT_TRACE_LOGFILEW)} (448) TRACE_LOGFILE_HEADER={sizeof(TRACE_LOGFILE_HEADER)} (280) " +
        $"ENABLE_TRACE_PARAMETERS={sizeof(ENABLE_TRACE_PARAMETERS)} (48)";

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    static extern uint StartTraceW(ulong* handle, string name, EVENT_TRACE_PROPERTIES* props);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    static extern uint ControlTraceW(ulong handle, string? name, EVENT_TRACE_PROPERTIES* props, uint code);
    [DllImport("advapi32.dll")]
    static extern uint EnableTraceEx2(ulong handle, Guid* provider, uint code, byte level, ulong any, ulong all, uint timeout, ENABLE_TRACE_PARAMETERS* p);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern ulong OpenTraceW(EVENT_TRACE_LOGFILEW* lf);
    [DllImport("advapi32.dll")]
    static extern uint ProcessTrace(ulong* handles, uint count, IntPtr start, IntPtr end);
    [DllImport("advapi32.dll")]
    static extern uint CloseTrace(ulong handle);
}
