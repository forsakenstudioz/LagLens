using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace LagLens;

/// <summary>Friendly names for processes, games and Windows services.</summary>
internal static class AppNames
{
    /// <summary>Games recognised by their process name (any other game is detected by its traffic).</summary>
    public static readonly Dictionary<string, string> Games = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Discovery.exe"] = "THE FINALS",
        ["VALORANT-Win64-Shipping.exe"] = "VALORANT",
        ["cs2.exe"] = "Counter-Strike 2",
        ["dota2.exe"] = "Dota 2",
        ["FortniteClient-Win64-Shipping.exe"] = "Fortnite",
        ["r5apex.exe"] = "Apex Legends",
        ["r5apex_dx12.exe"] = "Apex Legends",
        ["TslGame.exe"] = "PUBG: BATTLEGROUNDS",
        ["League of Legends.exe"] = "League of Legends",
        ["RainbowSix.exe"] = "Rainbow Six Siege",
        ["RainbowSix_Vulkan.exe"] = "Rainbow Six Siege",
        ["Overwatch.exe"] = "Overwatch 2",
        ["RocketLeague.exe"] = "Rocket League",
        ["GTA5.exe"] = "GTA V",
        ["GTA5_Enhanced.exe"] = "GTA V",
        ["cod.exe"] = "Call of Duty",
        ["Marvel-Win64-Shipping.exe"] = "Marvel Rivals",
        ["RobloxPlayerBeta.exe"] = "Roblox",
        ["EscapeFromTarkov.exe"] = "Escape from Tarkov",
        ["destiny2.exe"] = "Destiny 2",
        ["BF2042.exe"] = "Battlefield 2042",
        ["HaloInfinite.exe"] = "Halo Infinite",
        ["RustClient.exe"] = "Rust",
        ["DeadByDaylight-Win64-Shipping.exe"] = "Dead by Daylight",
        ["NarakaBladepoint.exe"] = "NARAKA: BLADEPOINT",
        ["deadlock.exe"] = "Deadlock",
        ["project8.exe"] = "Deadlock",
    };

    static readonly Dictionary<string, string> Apps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["steam.exe"] = "Steam", ["steamwebhelper.exe"] = "Steam (store & web pages)", ["steamservice.exe"] = "Steam service",
        ["EpicGamesLauncher.exe"] = "Epic Games Launcher", ["EpicWebHelper.exe"] = "Epic Games (web)",
        ["EADesktop.exe"] = "EA app", ["EABackgroundService.exe"] = "EA app (background)",
        ["Battle.net.exe"] = "Battle.net", ["Agent.exe"] = "Battle.net updater",
        ["RiotClientServices.exe"] = "Riot Client", ["RiotClientUx.exe"] = "Riot Client",
        ["upc.exe"] = "Ubisoft Connect", ["UbisoftConnect.exe"] = "Ubisoft Connect", ["GalaxyClient.exe"] = "GOG Galaxy",
        ["XboxPcApp.exe"] = "Xbox app", ["GamingServices.exe"] = "Xbox Gaming Services",
        ["chrome.exe"] = "Google Chrome", ["msedge.exe"] = "Microsoft Edge", ["firefox.exe"] = "Firefox",
        ["opera.exe"] = "Opera", ["brave.exe"] = "Brave", ["vivaldi.exe"] = "Vivaldi",
        ["msedgewebview2.exe"] = "Edge WebView (inside apps)",
        ["Discord.exe"] = "Discord", ["DiscordPTB.exe"] = "Discord", ["DiscordCanary.exe"] = "Discord",
        ["Spotify.exe"] = "Spotify", ["OneDrive.exe"] = "OneDrive", ["Dropbox.exe"] = "Dropbox", ["GoogleDriveFS.exe"] = "Google Drive",
        ["Teams.exe"] = "Microsoft Teams", ["ms-teams.exe"] = "Microsoft Teams", ["Zoom.exe"] = "Zoom",
        ["WhatsApp.exe"] = "WhatsApp", ["Telegram.exe"] = "Telegram",
        ["qbittorrent.exe"] = "qBittorrent", ["uTorrent.exe"] = "uTorrent", ["BitTorrent.exe"] = "BitTorrent",
        ["IDMan.exe"] = "Internet Download Manager",
        ["obs64.exe"] = "OBS Studio", ["NVIDIA Share.exe"] = "NVIDIA overlay", ["nvcontainer.exe"] = "NVIDIA services",
        ["MsMpEng.exe"] = "Windows Security", ["SearchApp.exe"] = "Windows Search", ["SearchHost.exe"] = "Windows Search",
        ["svchost.exe"] = "Windows services", ["System"] = "Windows (system)",
        ["LagLens.exe"] = "LagLens (this app)",
        ["EasyAntiCheat.exe"] = "Easy Anti-Cheat", ["EasyAntiCheat_EOS.exe"] = "Easy Anti-Cheat",
        ["BEService.exe"] = "BattlEye", ["vgc.exe"] = "Riot Vanguard",
    };

    static readonly Dictionary<string, string> Services = new(StringComparer.OrdinalIgnoreCase)
    {
        ["DoSvc"] = "Windows Update downloads (Delivery Optimization)",
        ["wuauserv"] = "Windows Update", ["UsoSvc"] = "Windows Update", ["BITS"] = "Background downloads (BITS)",
        ["InstallService"] = "Microsoft Store installs", ["ClipSVC"] = "Microsoft Store licensing",
        ["Dnscache"] = "Windows DNS client", ["CryptSvc"] = "Windows certificate updates",
        ["DiagTrack"] = "Windows telemetry", ["WpnService"] = "Windows notifications", ["W32Time"] = "Windows clock sync",
        ["Dhcp"] = "DHCP (gets your IP address)", ["NlaSvc"] = "Windows network check", ["iphlpsvc"] = "IP Helper",
        ["WinHttpAutoProxySvc"] = "Windows proxy detection", ["LanmanWorkstation"] = "File sharing (SMB)",
        ["SSDPSRV"] = "Device discovery (SSDP)", ["FDResPub"] = "Device discovery", ["WSearch"] = "Windows Search",
        ["XblAuthManager"] = "Xbox Live sign-in", ["wlidsvc"] = "Microsoft account", ["StorSvc"] = "Storage service",
    };

    static readonly string[] Preferred = { "DoSvc", "wuauserv", "BITS", "UsoSvc", "InstallService", "Dnscache" };

    public static string PickService(string a, string b)
    {
        int ia = Array.IndexOf(Preferred, a), ib = Array.IndexOf(Preferred, b);
        if (ia < 0 && ib < 0) return a;
        if (ia < 0) return b;
        if (ib < 0) return a;
        return ia <= ib ? a : b;
    }

    /// <summary>App key is an exe name, or "svchost.exe:Service" for Windows services.</summary>
    public static string Label(string app)
    {
        int c = app.IndexOf(':');
        if (c > 0)
        {
            var svc = app[(c + 1)..];
            return Services.TryGetValue(svc, out var l) ? l : $"Windows service ({svc})";
        }
        if (Games.TryGetValue(app, out var g)) return g;
        if (CustomGames.TryName(app, out var own)) return own;
        if (Apps.TryGetValue(app, out var a)) return a;
        return app.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? app[..^4] : app;
    }

    /// <summary>Friendly name for well-known server owners (from the "org" of an IP lookup).</summary>
    public static string Hosting(string? org)
    {
        if (string.IsNullOrWhiteSpace(org)) return "";
        var o = org.ToLowerInvariant();
        (string key, string name)[] map =
        {
            ("amazon", "Amazon Web Services (AWS)"), ("google", "Google Cloud"), ("microsoft", "Microsoft Azure"),
            ("i3d", "i3D.net (game servers)"), ("g-core", "Gcore"), ("gcore", "Gcore"), ("ovh", "OVHcloud"),
            ("valve", "Valve (Steam network)"), ("akamai", "Akamai / Linode"), ("linode", "Akamai / Linode"),
            ("cloudflare", "Cloudflare"), ("riot", "Riot Games"), ("tencent", "Tencent Cloud"), ("alibaba", "Alibaba Cloud"),
            ("oracle", "Oracle Cloud"), ("zenlayer", "Zenlayer"), ("vultr", "Vultr"), ("choopa", "Vultr"),
            ("digitalocean", "DigitalOcean"), ("hetzner", "Hetzner"), ("multiplay", "Unity Multiplay"), ("unity", "Unity Multiplay"),
            ("epic games", "Epic Games"), ("blizzard", "Blizzard"), ("electronic arts", "EA"), ("ubisoft", "Ubisoft"),
            ("leaseweb", "Leaseweb"), ("servers.com", "Servers.com"), ("equinix", "Equinix"),
        };
        foreach (var (key, name) in map) if (o.Contains(key)) return name;
        var s = org.Trim();
        if (s.StartsWith("AS", StringComparison.OrdinalIgnoreCase))
        {
            int sp = s.IndexOf(' ');
            if (sp > 0) s = s[(sp + 1)..];
        }
        return s;
    }
}

internal interface IProcessInfo
{
    string? Exe(uint pid);
    bool Alive(uint pid);
    IEnumerable<(uint pid, string exe)> All();
}

/// <summary>Process id → exe name, from a Toolhelp snapshot (no handle to any process is opened).</summary>
internal sealed unsafe class ProcessTable : IProcessInfo
{
    Dictionary<uint, string> _exe = new();
    Dictionary<uint, string> _svc = new();
    long _lastSnap, _lastSvc;

    public void Refresh(bool force = false)
    {
        long now = Environment.TickCount64;
        if (!force && now - _lastSnap < 1500) return;
        _lastSnap = now;
        var map = new Dictionary<uint, string>(_exe.Count + 32);
        IntPtr snap = Native.CreateToolhelp32Snapshot(2, 0); // TH32CS_SNAPPROCESS
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return;
        try
        {
            PROCESSENTRY32W pe;
            pe.dwSize = (uint)sizeof(PROCESSENTRY32W);
            if (Native.Process32FirstW(snap, &pe))
            {
                do { map[pe.th32ProcessID] = new string(pe.szExeFile); }
                while (Native.Process32NextW(snap, &pe));
            }
        }
        finally { Native.CloseHandle(snap); }
        _exe = map;
        if (now - _lastSvc > 60_000 || _lastSvc == 0) { _lastSvc = now; _svc = ServiceMap(); }
    }

    public bool Alive(uint pid) => _exe.ContainsKey(pid);

    public string? Exe(uint pid)
    {
        if (_exe.TryGetValue(pid, out var n)) return n;
        Refresh();
        return _exe.TryGetValue(pid, out n) ? n : null;
    }

    public IEnumerable<(uint pid, string exe)> All() => _exe.Select(kv => (kv.Key, kv.Value));

    /// <summary>Stable app key used for traffic statistics.</summary>
    public string AppKey(uint pid)
    {
        if (pid == 0 || pid == 4) return "System";
        var e = Exe(pid);
        if (e == null) return "Unknown app";
        if (e.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase) && _svc.TryGetValue(pid, out var s)) return "svchost.exe:" + s;
        return e;
    }

    static Dictionary<uint, string> ServiceMap()
    {
        var map = new Dictionary<uint, string>();
        IntPtr scm = Native.OpenSCManagerW(null, null, 0x0004); // SC_MANAGER_ENUMERATE_SERVICE
        if (scm == IntPtr.Zero) return map;
        try
        {
            uint resume = 0;
            Native.EnumServicesStatusExW(scm, 0, 0x30, 1, null, 0, out uint needed, out _, ref resume, null);
            if (needed == 0) return map;
            var buf = new byte[needed + 8192];
            fixed (byte* p = buf)
            {
                resume = 0;
                if (!Native.EnumServicesStatusExW(scm, 0, 0x30, 1, p, (uint)buf.Length, out _, out uint count, ref resume, null))
                    return map;
                for (int i = 0; i < count; i++)
                {
                    byte* e = p + i * 56; // ENUM_SERVICE_STATUS_PROCESSW on x64
                    char* namePtr = *(char**)e;
                    uint pid = *(uint*)(e + 16 + 28);
                    if (pid == 0 || namePtr == null) continue;
                    var name = new string(namePtr);
                    map[pid] = map.TryGetValue(pid, out var prev) ? AppNames.PickService(prev, name) : name;
                }
            }
        }
        catch (Exception e) { Log.Warn("service map failed: " + e.Message); }
        finally { Native.CloseServiceHandle(scm); }
        return map;
    }
}

internal static class NetEnv
{
    static readonly string[] VpnWords =
    {
        "vpn", "wireguard", "tap-windows", "openvpn", "nordlynx", "tailscale", "zerotier", "wintun", "warp",
        "protonvpn", "expressvpn", "mullvad", "hamachi", "radmin", "softether", "fortinet", "anyconnect", "globalprotect", "pangp",
    };

    public static NetSnapshot Read()
    {
        var snap = new NetSnapshot();
        NetworkInterface[] nics;
        try { nics = NetworkInterface.GetAllNetworkInterfaces(); } catch { return snap; }

        uint best = 0;
        try
        {
            if (Native.GetBestInterface(BitConverter.ToUInt32(new byte[] { 1, 1, 1, 1 }), out var idx) == 0) best = idx;
        }
        catch { }

        NetworkInterface? chosen = null;
        int chosenIdx = 0;
        foreach (var n in nics)
        {
            if (n.OperationalStatus != OperationalStatus.Up) continue;
            IPInterfaceProperties props;
            try { props = n.GetIPProperties(); } catch { continue; }
            foreach (var u in props.UnicastAddresses) snap.Local.Add(u.Address);
            int idx = IndexOf(props);
            if (best != 0 && idx == best) { chosen = n; chosenIdx = idx; }
        }
        if (chosen == null)
        {
            foreach (var n in nics)
            {
                if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                try
                {
                    var p = n.GetIPProperties();
                    if (p.GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any) && !g.Address.Equals(IPAddress.IPv6Any)))
                    {
                        chosen = n; chosenIdx = IndexOf(p); break;
                    }
                }
                catch { }
            }
        }
        if (chosen == null) return snap;

        var ip = chosen.GetIPProperties();
        snap.Up = true;
        snap.Nic = chosen;
        snap.Name = chosen.Name;
        snap.Desc = chosen.Description;
        snap.Id = chosen.Id;
        snap.IfIndex = chosenIdx;
        try { snap.SpeedBps = chosen.Speed; } catch { }
        snap.Kind = KindOf(chosen);
        var gws = ip.GatewayAddresses.Select(g => g.Address).Where(a => !a.Equals(IPAddress.Any) && !a.Equals(IPAddress.IPv6Any)).ToList();
        snap.Gateway = gws.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? gws.FirstOrDefault();
        snap.Dns = ip.DnsAddresses.Where(a => !(a.AddressFamily == AddressFamily.InterNetworkV6 && a.IsIPv6SiteLocal)).Distinct().ToList();
        snap.HasIPv6 = ip.UnicastAddresses.Any(u => u.Address.AddressFamily == AddressFamily.InterNetworkV6 &&
                                                   !u.Address.IsIPv6LinkLocal && !u.Address.IsIPv6SiteLocal &&
                                                   (u.Address.GetAddressBytes()[0] & 0xFE) != 0xFC);
        return snap;
    }

    static int IndexOf(IPInterfaceProperties p)
    {
        try { return p.GetIPv4Properties()?.Index ?? 0; } catch { return 0; }
    }

    static string KindOf(NetworkInterface n)
    {
        var d = (n.Description + " " + n.Name).ToLowerInvariant();
        if (VpnWords.Any(d.Contains)) return "VPN";
        return n.NetworkInterfaceType switch
        {
            NetworkInterfaceType.Wireless80211 => "Wi-Fi",
            NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT
                or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Ethernet3Megabit => "Ethernet",
            NetworkInterfaceType.Wwanpp or NetworkInterfaceType.Wwanpp2 => "Cellular",
            NetworkInterfaceType.Ppp or NetworkInterfaceType.Tunnel => "VPN",
            _ => "Other",
        };
    }
}

/// <summary>Wi-Fi details from the WLAN API (signal, band, channel, speeds).</summary>
internal static unsafe class WifiReader
{
    static IntPtr _h;
    static bool _failed;

    public static WifiInfo? Read(string ifId)
    {
        if (!Guid.TryParse(ifId, out var guid)) return null;
        if (_h == IntPtr.Zero)
        {
            if (_failed) return null;
            if (Native.WlanOpenHandle(2, IntPtr.Zero, out _, out _h) != 0) { _failed = true; _h = IntPtr.Zero; return null; }
        }
        var info = new WifiInfo();
        uint rc = Native.WlanQueryInterface(_h, &guid, 7, IntPtr.Zero, out _, out var data, out _); // current_connection
        if (rc != 0)
        {
            info.Error = rc == 5 ? "Windows blocked Wi-Fi details: turn on Settings > Privacy & security > Location > 'Let desktop apps access your location'"
                                 : $"Wi-Fi details unavailable (error {rc})";
            return info;
        }
        byte[] bssid = new byte[6];
        try
        {
            byte* p = (byte*)data;
            int state = *(int*)p;
            info.Connected = state == 1;
            if (!info.Connected) return info;
            info.Profile = new string((char*)(p + 8));
            uint ssidLen = Math.Min(*(uint*)(p + 520), 32u);
            info.Ssid = Encoding.UTF8.GetString(p + 524, (int)ssidLen);
            for (int i = 0; i < 6; i++) bssid[i] = p[560 + i];
            info.Bssid = string.Join(":", bssid.Select(b => b.ToString("x2")));
            info.Phy = *(int*)(p + 568) switch
            {
                4 => "802.11a", 5 => "802.11b", 6 => "802.11g", 7 => "Wi-Fi 4 (802.11n)", 8 => "Wi-Fi 5 (802.11ac)",
                9 => "802.11ad", 10 => "Wi-Fi 6 (802.11ax)", 11 => "Wi-Fi 7 (802.11be)", _ => "",
            };
            info.Quality = (int)*(uint*)(p + 576);
            info.RxMbps = (int)(*(uint*)(p + 580) / 1000);
            info.TxMbps = (int)(*(uint*)(p + 584) / 1000);
        }
        finally { Native.WlanFreeMemory(data); }

        if (Native.WlanQueryInterface(_h, &guid, 8, IntPtr.Zero, out _, out data, out _) == 0)
        {
            info.Channel = (int)*(uint*)data;
            Native.WlanFreeMemory(data);
        }
        if (Native.WlanQueryInterface(_h, &guid, 0x10000102, IntPtr.Zero, out _, out data, out _) == 0) // rssi
        {
            info.Rssi = *(int*)data;
            Native.WlanFreeMemory(data);
        }
        if (Native.WlanGetNetworkBssList(_h, &guid, IntPtr.Zero, 3, 0, IntPtr.Zero, out var list) == 0)
        {
            try
            {
                byte* l = (byte*)list;
                uint n = *(uint*)(l + 4);
                for (int i = 0; i < n; i++)
                {
                    byte* e = l + 8 + i * 360;
                    bool same = true;
                    for (int k = 0; k < 6; k++) if (e[40 + k] != bssid[k]) { same = false; break; }
                    if (!same) continue;
                    info.FreqMHz = (int)(*(uint*)(e + 92) / 1000);
                    if (info.Rssi == 0) info.Rssi = *(int*)(e + 56);
                    break;
                }
            }
            finally { Native.WlanFreeMemory(list); }
        }
        if (info.Rssi == 0 && info.Quality > 0) info.Rssi = info.Quality / 2 - 100; // Windows' own quality↔dBm mapping
        return info;
    }
}
