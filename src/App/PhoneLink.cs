using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LagLens;

/// <summary>
/// Lets the LagLens phone app read the live status over the home network.
/// TCP <see cref="Settings.PhonePort"/>: a tiny HTTP/1.1 JSON API; every call except hello/pair needs a token.
/// UDP <see cref="DiscoveryPort"/>: answers "LAGLENS?" broadcasts so the phone can find the PC.
/// Pairing: LagLens shows a 6-digit PIN (one use, 10 minutes); the phone sends it once and gets a random token
/// (only its SHA-256 is stored). Only local-network addresses are served, and the Windows Firewall rule only lets in
/// devices on the PC's own subnet, on any network type (Windows often marks home networks "Public").
/// Everything is off until the user switches it on.
/// </summary>
internal static class PhoneLink
{
    public const int DiscoveryPort = 47621;
    const string RuleName = "LagLens phone link";
    static Monitor? _mon;
    static TcpListener? _tcp;
    static UdpClient? _udp;
    static CancellationTokenSource? _cts;
    static string _pin = "";
    static long _pinUntil, _failWindow;
    static int _failures;
    static readonly object Gate = new();

    static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    static bool PinValid => _pin.Length == 6 && Now < _pinUntil;

    public static void Init(Monitor mon, string? testPin = null)
    {
        _mon = mon;
        if (!Settings.Current.PhoneLink) return;
        Start();
        // keep the firewall rule pointing at this exe (it moves when LagLens is updated or run from elsewhere)
        if (Elevation.IsElevated) Task.Run(AddFirewallRule);
        if (testPin is { Length: 6 } && AppPaths.CustomDataDir)
            lock (Gate) { _pin = testPin; _pinUntil = Now + 3600; }
    }

    public static void Enable(bool on)
    {
        var s = Settings.Current;
        if (on)
        {
            if (!Elevation.IsElevated) throw new InvalidOperationException("LagLens needs to run as administrator to let your phone through the Windows firewall.");
            s.PhoneLink = true;
            s.Save();
            AddFirewallRule();
            Start();
            NewPin();
        }
        else
        {
            s.PhoneLink = false;
            s.Save();
            Stop();
            RemoveFirewallRule();
        }
    }

    public static object Status()
    {
        var s = Settings.Current;
        return new
        {
            enabled = s.PhoneLink, running = _tcp != null, port = s.PhonePort, pin = PinValid ? _pin : null, pinUntil = _pinUntil,
            addresses = LanAddresses(), pc = Environment.MachineName, network = NetworkCategory(), elevated = Elevation.IsElevated,
            phones = s.Phones.Select(p => new { p.Id, p.Name, p.Added, p.LastSeen }).ToList(),
        };
    }

    /// <summary>Developer self-test: runs the real server on loopback and walks through hello, pair and live.</summary>
    public static string SelfTest(Monitor mon, int port)
    {
        var sb = new StringBuilder();
        _mon = mon;
        Settings.Current.PhonePort = port;
        Start();
        NewPin();
        string pin = _pin;
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = TimeSpan.FromSeconds(5) };
        string Get(string path, string? token = null)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, path);
            if (token != null) req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            var r = http.Send(req);
            var body = r.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            return $"{(int)r.StatusCode} {(body.Length > 160 ? body[..160] + "…" : body)}";
        }
        sb.AppendLine("hello: " + Get("/v1/hello"));
        sb.AppendLine("live without token: " + Get("/v1/live"));
        var bad = http.PostAsync("/v1/pair", new StringContent("{\"pin\":\"000000\",\"name\":\"Test phone\"}")).GetAwaiter().GetResult();
        sb.AppendLine("pair with wrong PIN: " + (int)bad.StatusCode);
        var ok = http.PostAsync("/v1/pair", new StringContent($"{{\"pin\":\"{pin}\",\"name\":\"Test phone\"}}")).GetAwaiter().GetResult();
        var okBody = ok.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        sb.AppendLine("pair with right PIN: " + (int)ok.StatusCode);
        string? token = null;
        try { token = JsonDocument.Parse(okBody).RootElement.GetProperty("token").GetString(); } catch { }
        sb.AppendLine("token received: " + (token != null && token.Length >= 40));
        sb.AppendLine("PIN reuse: " + (int)http.PostAsync("/v1/pair", new StringContent($"{{\"pin\":\"{pin}\"}}")).GetAwaiter().GetResult().StatusCode);
        Thread.Sleep(3500);
        sb.AppendLine("live with token: " + Get("/v1/live", token));
        sb.AppendLine("series with token: " + Get("/v1/series?seconds=60", token));
        mon.Store.AddInputTest(Now, "t:1", "Test mouse", "mouse", "[{\"title\":\"Report rate\",\"text\":\"1000 per second\",\"grade\":0,\"should\":\"500 or more\",\"sub\":\"\"}]");
        sb.AppendLine("input tests without token: " + Get("/v1/input"));
        sb.AppendLine("input tests with token: " + Get("/v1/input", token));
        sb.AppendLine("events with token: " + Get("/v1/events", token));
        // discovery
        try
        {
            using var u = new UdpClient();
            u.Client.ReceiveTimeout = 2000;
            var q = Encoding.ASCII.GetBytes("LAGLENS?");
            u.Send(q, q.Length, new IPEndPoint(IPAddress.Loopback, DiscoveryPort));
            var from = new IPEndPoint(IPAddress.Any, 0);
            sb.AppendLine("discovery reply: " + Encoding.UTF8.GetString(u.Receive(ref from)));
        }
        catch (Exception e) { sb.AppendLine("discovery failed: " + e.Message); }
        Settings.Current.Phones.RemoveAll(p => p.Name == "Test phone");
        Stop();
        return sb.ToString();
    }

    public static void NewPin()
    {
        lock (Gate)
        {
            _pin = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
            _pinUntil = Now + 600;
        }
    }

    public static void Remove(string id)
    {
        var s = Settings.Current;
        s.Phones.RemoveAll(p => p.Id == id);
        s.Save();
    }

    static void Start()
    {
        Stop();
        try
        {
            _cts = new CancellationTokenSource();
            _tcp = new TcpListener(IPAddress.Any, Settings.Current.PhonePort);
            _tcp.Start();
            _ = AcceptLoop(_tcp, _cts.Token);
            try
            {
                _udp = new UdpClient(new IPEndPoint(IPAddress.Any, DiscoveryPort)) { EnableBroadcast = true };
                _ = DiscoveryLoop(_udp, _cts.Token);
            }
            catch (SocketException e)
            {
                // Another program holds the discovery port: phones can still connect by typing this PC's address.
                _udp = null;
                Log.Warn($"phone discovery port {DiscoveryPort} unavailable ({e.SocketErrorCode}); manual address still works");
            }
            Log.Info($"phone link on: tcp {Settings.Current.PhonePort}, udp {(_udp != null ? DiscoveryPort.ToString() : "off")}");
        }
        catch (Exception e)
        {
            Log.Error("phone link start", e);
            Stop();
        }
    }

    public static void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _tcp?.Stop(); } catch { }
        try { _udp?.Dispose(); } catch { }
        _tcp = null; _udp = null; _cts = null;
    }

    // ------------------------------------------------------------------ discovery

    static async Task DiscoveryLoop(UdpClient udp, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var r = await udp.ReceiveAsync(ct).ConfigureAwait(false);
                if (!IsLan(r.RemoteEndPoint.Address)) continue;
                var text = Encoding.ASCII.GetString(r.Buffer);
                if (!text.StartsWith("LAGLENS?", StringComparison.Ordinal)) continue;
                var reply = Encoding.UTF8.GetBytes($"LAGLENS|{Settings.Current.PhonePort}|{Environment.MachineName}|{AppInfo.Version}");
                await udp.SendAsync(reply, reply.Length, r.RemoteEndPoint).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (Exception e) { Log.Warn("phone discovery: " + e.Message); await Task.Delay(500).ConfigureAwait(false); }
        }
    }

    // ------------------------------------------------------------------ HTTP

    static async Task AcceptLoop(TcpListener l, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await l.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch { break; }
            _ = Task.Run(() => Serve(c));
        }
    }

    static async Task Serve(TcpClient c)
    {
        using (c)
        {
            try
            {
                var remote = (c.Client.RemoteEndPoint as IPEndPoint)?.Address;
                if (remote == null || !IsLan(remote)) return;
                var ns = c.GetStream();
                using var cts = new CancellationTokenSource(5000);
                var buf = new byte[8192];
                int len = 0, headerEnd = -1;
                while (len < buf.Length)
                {
                    int n = await ns.ReadAsync(buf.AsMemory(len), cts.Token).ConfigureAwait(false);
                    if (n == 0) break;
                    len += n;
                    headerEnd = Find(buf, len);
                    if (headerEnd >= 0) break;
                }
                if (headerEnd < 0) return;
                var lines = Encoding.ASCII.GetString(buf, 0, headerEnd).Split("\r\n");
                var req = lines[0].Split(' ');
                if (req.Length < 2) return;
                string? auth = null;
                int contentLength = 0;
                foreach (var line in lines.Skip(1))
                {
                    int i = line.IndexOf(':');
                    if (i < 0) continue;
                    var k = line[..i].Trim();
                    var v = line[(i + 1)..].Trim();
                    if (k.Equals("Authorization", StringComparison.OrdinalIgnoreCase)) auth = v;
                    else if (k.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) int.TryParse(v, out contentLength);
                }
                contentLength = Math.Clamp(contentLength, 0, 4096);
                var body = new byte[contentLength];
                int have = Math.Clamp(len - headerEnd - 4, 0, contentLength);
                Array.Copy(buf, headerEnd + 4, body, 0, have);
                while (have < contentLength)
                {
                    int n = await ns.ReadAsync(body.AsMemory(have), cts.Token).ConfigureAwait(false);
                    if (n == 0) break;
                    have += n;
                }
                byte[] payload;
                string type = "application/json; charset=utf-8", extra = "";
                int code;
                if (req[1].Split('?')[0] is "/app" or "/app/" or "/LagLens-Phone.apk")
                {
                    var apk = PhoneApk();
                    if (apk != null)
                    {
                        code = 200; payload = apk; type = "application/vnd.android.package-archive";
                        extra = "Content-Disposition: attachment; filename=\"LagLens-Phone.apk\"\r\n";
                    }
                    else { code = 404; payload = Encoding.UTF8.GetBytes("This LagLens build has no phone app inside."); type = "text/plain; charset=utf-8"; }
                }
                else
                {
                    (code, var json) = Route(req[0], req[1], auth, Encoding.UTF8.GetString(body, 0, have));
                    payload = Encoding.UTF8.GetBytes(json);
                }
                string reason = code switch { 200 => "OK", 401 => "Unauthorized", 404 => "Not Found", 429 => "Too Many Requests", _ => "Error" };
                var hdr = Encoding.ASCII.GetBytes($"HTTP/1.1 {code} {reason}\r\nContent-Type: {type}\r\n{extra}" +
                                                  $"Content-Length: {payload.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
                await ns.WriteAsync(hdr, cts.Token).ConfigureAwait(false);
                await ns.WriteAsync(payload, cts.Token).ConfigureAwait(false);
            }
            catch (Exception e) { Log.Warn("phone request: " + e.Message); }
        }
    }

    static int Find(byte[] b, int len)
    {
        for (int i = 3; i < len; i++)
            if (b[i - 3] == '\r' && b[i - 2] == '\n' && b[i - 1] == '\r' && b[i] == '\n') return i - 3;
        return -1;
    }

    static string J(object o) => JsonSerializer.Serialize(o, Bridge.Json);

    static (int, string) Route(string method, string target, string? auth, string body)
    {
        int q = target.IndexOf('?');
        string path = q >= 0 ? target[..q] : target, query = q >= 0 ? target[(q + 1)..] : "";
        if (path == "/v1/hello")
            return (200, J(new { app = "LagLens", version = AppInfo.Version, pc = Environment.MachineName, pairing = PinValid }));
        if (path == "/v1/pair" && method == "POST") return Pair(body);
        var dev = Check(auth);
        if (dev == null) return (401, J(new { error = "This phone isn't paired. On the PC open LagLens > Settings > Phone app and pair again." }));
        var mon = _mon;
        if (mon == null) return (500, J(new { error = "LagLens is starting" }));
        Interlocked.Exchange(ref mon.PhoneSeen, Environment.TickCount64);
        switch (path)
        {
            case "/v1/live":
                bool fresh = Environment.TickCount64 - Interlocked.Read(ref mon.LastLiveAt) < 3000;
                return (200, fresh && mon.LastLiveJson != null ? mon.LastLiveJson : J(new { push = "live", waiting = true }));
            case "/v1/series":
            {
                int sec = int.TryParse(Query(query, "seconds"), out var x) ? Math.Clamp(x, 30, 1800) : 300;
                return (200, J(Bridge.Series(mon.Ring.Last(sec), 600)));
            }
            case "/v1/input":
                // Latest keyboard / mouse / controller test of each device.
                return (200, J(mon.Store.GetInputTests(200).DistinctBy(x => x.dev).Take(8)
                    .Select(x => new { x.ts, x.dev, x.name, x.kind, metrics = JsonSerializer.Deserialize<JsonElement>(x.json) }).ToList()));
            case "/v1/events":
            {
                long to = Now;
                var ev = mon.Store.GetEvents(to - 86400, to, 20).Select(e => new { e.Ts, end = e.End, e.Kind, e.Sev, e.Title, e.Detail }).ToList();
                return (200, J(ev));
            }
        }
        return (404, J(new { error = "Not found" }));
    }

    static byte[]? _apk;
    static byte[]? PhoneApk()
    {
        if (_apk != null) return _apk;
        using var s = typeof(PhoneLink).Assembly.GetManifestResourceStream("phone.apk");
        if (s == null) return null;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return _apk = ms.ToArray();
    }

    static string? Query(string query, string key)
    {
        foreach (var part in query.Split('&'))
        {
            int i = part.IndexOf('=');
            if (i > 0 && part[..i] == key) return Uri.UnescapeDataString(part[(i + 1)..]);
        }
        return null;
    }

    static (int, string) Pair(string body)
    {
        lock (Gate)
        {
            long now = Now;
            if (now - _failWindow > 60) { _failWindow = now; _failures = 0; }
            if (_failures >= 5) return (429, J(new { error = "Too many wrong PINs. Wait a minute and try again." }));
            string pin = "", name = "Phone";
            try
            {
                using var d = JsonDocument.Parse(body);
                pin = d.RootElement.GetProperty("pin").GetString() ?? "";
                if (d.RootElement.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String) name = n.GetString() ?? "Phone";
            }
            catch { }
            if (!PinValid || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(pin.Trim()), Encoding.ASCII.GetBytes(_pin)))
            {
                _failures++;
                return (401, J(new { error = "Wrong or expired PIN. Check the PIN shown in LagLens on the PC." }));
            }
            var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            name = new string(name.Where(ch => !char.IsControl(ch)).Take(40).ToArray());
            var dev = new PhoneDevice { Id = Guid.NewGuid().ToString("N")[..12], Name = name.Length == 0 ? "Phone" : name, TokenHash = Hash(token), Added = now, LastSeen = now };
            var s = Settings.Current;
            s.Phones.Add(dev);
            while (s.Phones.Count > 8) s.Phones.RemoveAt(0);
            s.Save();
            _pin = "";
            Log.Info($"phone paired: {dev.Name}");
            return (200, J(new { token, pc = Environment.MachineName, id = dev.Id }));
        }
    }

    static PhoneDevice? Check(string? auth)
    {
        if (auth == null || !auth.StartsWith("Bearer ", StringComparison.Ordinal)) return null;
        var h = Encoding.ASCII.GetBytes(Hash(auth[7..].Trim()));
        foreach (var p in Settings.Current.Phones)
        {
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(p.TokenHash), h)) continue;
            if (Now - p.LastSeen > 300) { p.LastSeen = Now; Settings.Current.Save(); }
            return p;
        }
        return null;
    }

    static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    static bool IsLan(IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (IPAddress.IsLoopback(a)) return true;
        var b = a.GetAddressBytes();
        if (b.Length == 4) return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
        return a.IsIPv6LinkLocal || (b[0] & 0xFE) == 0xFC;
    }

    static List<string> LanAddresses()
    {
        var list = new List<string>();
        try
        {
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                if (n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) || n.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase)) continue;
                var p = n.GetIPProperties();
                if (p.GatewayAddresses.Count == 0) continue;
                foreach (var u in p.UnicastAddresses)
                    if (u.Address.AddressFamily == AddressFamily.InterNetwork && IsLan(u.Address)) list.Add(u.Address.ToString());
            }
        }
        catch { }
        return list.Distinct().ToList();
    }

    /// <summary>"Private", "Public" or "Domain" for the connected network (shown for information; the rule covers all three).</summary>
    static string NetworkCategory()
    {
        try
        {
            var t = Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"));
            if (t == null) return "";
            dynamic nlm = Activator.CreateInstance(t)!;
            foreach (dynamic net in nlm.GetNetworks(1))
            {
                int cat = net.GetCategory();
                return cat switch { 0 => "Public", 1 => "Private", 2 => "Domain", _ => "" };
            }
        }
        catch { }
        return "";
    }

    static void AddFirewallRule()
    {
        var exe = Environment.ProcessPath!;
        int port = Settings.Current.PhonePort;
        RemoveFirewallRule();
        // profile=any: home networks are often marked "Public"; remoteip=localsubnet still keeps everyone else out
        Netsh($"advfirewall firewall add rule name=\"{RuleName}\" dir=in action=allow program=\"{exe}\" enable=yes profile=any remoteip=localsubnet protocol=TCP localport={port}");
        Netsh($"advfirewall firewall add rule name=\"{RuleName}\" dir=in action=allow program=\"{exe}\" enable=yes profile=any remoteip=localsubnet protocol=UDP localport={DiscoveryPort}");
    }

    public static void RemoveFirewallRule() => Netsh($"advfirewall firewall delete rule name=\"{RuleName}\"");

    static void Netsh(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"), args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            })!;
            p.StandardOutput.ReadToEnd();
            p.WaitForExit(10000);
        }
        catch (Exception e) { Log.Warn("netsh: " + e.Message); }
    }
}
