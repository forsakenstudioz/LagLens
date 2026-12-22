using System.Globalization;
using System.Net;

namespace LagLens;

/// <summary>One second of measurements.</summary>
internal struct Sample
{
    public long Ts;                       // unix seconds (UTC)
    public float Gw, A1, A2, Game, Dns;   // ms. -1 = not measured this second, NaN = no reply (lost)
    public long Rx, Tx;                   // bytes moved on the active adapter this second (-1 = unknown)
    public int GIn, GOut, GBIn, GBOut;    // game-server flow: packets and bytes this second
    public long Other;                    // bytes moved by other apps (only while a game runs)
    public int Retr, Segs;                // TCP segments retransmitted / sent this second (whole PC)
    public short WQ, WRssi;               // Wi-Fi signal quality % and RSSI dBm (0 = not Wi-Fi)
    public int Flags;
    public short Stalls, Hitches;         // game freezes (server data stopped) / PC hitches detected this second
    public int Sess, Match;               // game session / match ids (0 = none)

    // PC hardware (NaN = not measured this second)
    public float Cpu, CpuCore, CpuPerf, Ram, Gpu, GpuMem, GpuTemp, GameCpu, GameGpu, Disk, DiskMs, Fps, FtAvg, FtMax, OwnRam;
    public short Stut, Refresh;           // frame stutters this second, monitor refresh rate (Hz)
    public byte VSync, Power;             // VSync 0 unknown / 1 off / 2 on;  Power 0 unknown / 1 plugged in / 2 on battery

    public const int FLinkUp = 1, FGwOk = 2, FInetOk = 4, FDnsOk = 8, FGame = 16, FEtw = 32,
        FOffline = 64, FEtwLoss = 128, FWifi = 256, FEthernet = 512;

    public static Sample Empty(long ts) => new()
    {
        Ts = ts, Gw = -1, A1 = -1, A2 = -1, Game = -1, Dns = -1, Rx = -1, Tx = -1,
        Cpu = float.NaN, CpuCore = float.NaN, CpuPerf = float.NaN, Ram = float.NaN, Gpu = float.NaN, GpuMem = float.NaN,
        GpuTemp = float.NaN, GameCpu = float.NaN, GameGpu = float.NaN, Disk = float.NaN, DiskMs = float.NaN,
        Fps = float.NaN, FtAvg = float.NaN, FtMax = float.NaN, OwnRam = float.NaN,
    };

    public readonly bool Has(int f) => (Flags & f) != 0;

    /// <summary>Internet ping this second: best of the two anchors; NaN when both were lost.</summary>
    public readonly float Inet
    {
        get
        {
            bool o1 = A1 >= 0, o2 = A2 >= 0;
            if (o1 && o2) return Math.Min(A1, A2);
            if (o1) return A1;
            if (o2) return A2;
            if (float.IsNaN(A1) || float.IsNaN(A2)) return float.NaN;
            return -1;
        }
    }

    public static bool Ok(float v) => v >= 0;
    public static bool Probed(float v) => v >= 0 || float.IsNaN(v);
}

internal struct Traffic
{
    public long Bin, Bout;
    public int Pin, Pout;
    public void Add(in Traffic t) { Bin += t.Bin; Bout += t.Bout; Pin += t.Pin; Pout += t.Pout; }
    public readonly long Total => Bin + Bout;
}

internal sealed class MinuteRow
{
    public long M; public int N;
    public double? GwAvg, GwMax; public int GwN, GwLost;
    public double? InAvg, InMax; public int InN, InLost;
    public int A1N, A1Lost, A2N, A2Lost;
    public double? GmAvg, GmMax; public int GmN, GmLost;
    public double? DnsAvg; public int DnsN, DnsFail;
    public long Rx, Tx; public int Retr, Segs, Stalls, Hitches, Offline;
    public double? Wq; public long? Sess;
    public double? JitGw, JitIn, JitGm;
    public double? CpuAvg, CpuMax, CoreMax, RamAvg, RamMax, GpuAvg, GpuMax, GTempMax, FpsAvg, FpsLow, DiskMax;
    public int Stut, BattS;
}

internal sealed class SessionRow
{
    public long Id; public string Game = "", Exe = ""; public long T0; public long? T1; public string How = ""; public string? Summary;
}

internal sealed class MatchRow
{
    public long Id, Sess; public string Ip = "", Proto = ""; public int Port; public long T0; public long? T1;
    public string? PingTarget, PingMode; public double? Tick;
}

internal sealed class StallRow { public long TsMs; public int DurMs; public string Kind = ""; public long? Sess, Match; }

internal sealed class EventRow
{
    public long Id, Ts; public long? End; public string Kind = "", Title = "", Detail = ""; public int Sev; public long? Sess;
}

internal sealed class AppRow { public string App = ""; public long Bin, Bout, Pin, Pout; }
internal sealed class FlowRow { public string Proto = "", Ip = ""; public int Port; public long Bin, Bout, Pin, Pout; }
internal sealed class RouteRow { public long Id; public long? Match; public long Ts; public string Target = "", HopsJson = "[]"; }

internal sealed class IpInfo
{
    public string Ip = "";
    public string? Host, City, Region, Country, Org;
    public long Fetched;

    public string CountryName
    {
        get
        {
            if (string.IsNullOrEmpty(Country)) return "";
            if (Country.Length != 2) return Country;
            try { return new RegionInfo(Country).EnglishName; } catch { return Country; }
        }
    }

    /// <summary>"Singapore, SG" style place text, or "" when unknown.</summary>
    public string Place
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(City)) parts.Add(City!);
            if (!string.IsNullOrWhiteSpace(Region) && Region != City) parts.Add(Region!);
            var c = CountryName;
            if (!string.IsNullOrWhiteSpace(c) && !parts.Contains(c)) parts.Add(c);
            return string.Join(", ", parts);
        }
    }
}

/// <summary>The network the PC is using right now.</summary>
internal sealed class NetSnapshot
{
    public bool Up;
    public string Kind = "None";          // Ethernet, Wi-Fi, VPN, Cellular, Other, None
    public string Name = "", Desc = "", Id = "";
    public int IfIndex;
    public long SpeedBps;
    public IPAddress? Gateway;
    public List<IPAddress> Dns = new();
    public List<IPAddress> Local = new();  // every local unicast address on the PC
    public bool HasIPv6;
    public System.Net.NetworkInformation.NetworkInterface? Nic;

    public string Key => $"{IfIndex}|{Gateway}|{string.Join(",", Dns)}|{Up}";
}

internal sealed class WifiInfo
{
    public bool Connected;
    public string? Ssid, Bssid, Profile, Phy, Error;
    public int Quality, Rssi, Channel, RxMbps, TxMbps;
    public int FreqMHz;
    public string Band => FreqMHz >= 5925 ? "6 GHz" : FreqMHz >= 4900 ? "5 GHz" : FreqMHz > 0 ? "2.4 GHz"
        : Channel > 14 ? "5 GHz" : Channel > 0 ? "2.4 GHz" : "";
}
