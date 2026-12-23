using System.Net;

namespace LagLens;

/// <summary>
/// "LagLens.exe --selftest-game [--data DIR]": feeds simulated game traffic through the real GameTracker and
/// StallDetector and checks what they report. Writes selftest-game.txt to the data folder.
/// </summary>
internal static class GameSim
{
    sealed class FakeProcs : IProcessInfo
    {
        public readonly Dictionary<uint, string> Map = new();
        public string? Exe(uint pid) => Map.TryGetValue(pid, out var e) ? e : null;
        public bool Alive(uint pid) => Map.ContainsKey(pid);
        public IEnumerable<(uint pid, string exe)> All() => Map.Select(kv => (kv.Key, kv.Value)).ToList();
    }

    sealed class Sink : IGameSink
    {
        public readonly List<string> Lines = new();
        public long Base, Id;
        public int Net, Pc;
        public readonly List<(long sec, string ip)> Matches = new();
        public long? SessionStart, SessionEnd;
        public string? Name;

        public long OnSessionStart(GameSession s)
        {
            SessionStart = s.Start; Name = s.Name;
            Lines.Add($"session start: {s.Name} at +{s.Start - Base}s ({s.How})");
            return ++Id;
        }
        public void OnSessionEnd(GameSession s) { SessionEnd = s.End; Lines.Add($"session end at +{s.End - Base}s"); }
        public long OnMatchStart(GameSession s, MatchInfo m)
        {
            Matches.Add((m.Start, m.IpText));
            Lines.Add($"server {FlowKey.Endpoint(m.IpText, m.Port)} from +{m.Start - Base}s");
            return ++Id;
        }
        public void OnMatchEnd(GameSession s, MatchInfo m) => Lines.Add($"server {m.IpText} until +{m.End - Base}s (≈{m.TickRate} updates/s)");
        public void OnStall(GameSession s, MatchInfo? m, long startMs, int durMs, string kind)
        {
            if (kind == "net") Net++; else Pc++;
            Lines.Add($"{(kind == "net" ? "game freeze" : "PC hitch")} at +{startMs / 1000.0 - Base:0.000}s lasting {durMs} ms");
        }
    }

    const long Epoch = 116444736000000000L;
    static long Ft(double unix) => (long)Math.Round(unix * 10_000_000) + Epoch;
    static bool In(double x, double a, double b) => x >= a && x < b;

    static FlowKey Key(uint pid, string ip, int port)
    {
        var (hi, lo) = FlowKey.Pack(IPAddress.Parse(ip));
        return new FlowKey { Pid = pid, Proto = 17, Port = (ushort)port, Hi = hi, Lo = lo };
    }

    public static int Run()
    {
        var lines = new List<string>();
        bool allOk = true;
        void Check(bool ok, string what) { lines.Add((ok ? "PASS  " : "FAIL  ") + what); allOk &= ok; }
        var noLoss = new HashSet<long>();

        // 1) THE FINALS: known by name, two servers, one network freeze, two PC hitches, Discord voice alongside.
        {
            var procs = new FakeProcs();
            procs.Map[4242] = "Discovery.exe";
            procs.Map[777] = "Discord.exe";
            var sink = new Sink();
            var gt = new GameTracker(sink);
            long b = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 300;
            sink.Base = b;
            var A = Key(4242, "203.0.113.45", 7777);
            var B = Key(4242, "198.51.100.23", 7777);
            var V = Key(777, "192.0.2.50", 50001);
            var rnd = new Random(1);
            for (int t = 0; t < 100; t++)
            {
                if (t == 90) procs.Map.Remove(4242);
                var flows = new Dictionary<FlowKey, FlowStats>();
                var times = new Dictionary<FlowKey, EtwNet.FlowTimes>();
                if (t < 90)
                {
                    var key = t < 60 ? A : B;
                    var ft = new EtwNet.FlowTimes();
                    for (int k = 0; k < 60; k++)
                    {
                        double x = t + k / 60.0 + rnd.NextDouble() * 0.002;
                        if (In(x, 20.0, 20.6) || In(x, 40.0, 40.7)) continue;  // server data stops
                        ft.In.Add(Ft(b + x));
                    }
                    for (int k = 0; k < 64; k++)
                    {
                        double x = t + k / 64.0 + rnd.NextDouble() * 0.002;
                        if (In(x, 30.0, 30.5) || In(x, 40.0, 40.7)) continue;  // the game stops sending
                        ft.Out.Add(Ft(b + x));
                    }
                    times[key] = ft;
                    flows[key] = new FlowStats { PktsIn = ft.In.Count, BytesIn = ft.In.Count * 200, PktsOut = ft.Out.Count, BytesOut = ft.Out.Count * 90 };
                }
                flows[V] = new FlowStats { PktsIn = 50, BytesIn = 50 * 120, PktsOut = 50, BytesOut = 50 * 110 };
                gt.Process(b + t, flows, procs, t < 90 ? 4242u : 0u, t < 90, times, noLoss, true);
            }
            lines.Add("-- 1) THE FINALS, known by its process name");
            lines.AddRange(sink.Lines.Select(l => "      " + l));
            Check(sink.Name == "THE FINALS" && sink.SessionStart <= b + 5, "THE FINALS recognised within 5 s");
            Check(sink.Matches.Count == 2 && sink.Matches[0].ip == "203.0.113.45" && sink.Matches[1].ip == "198.51.100.23", "both game servers found, in order");
            Check(sink.Matches.Count == 2 && sink.Matches[1].sec >= b + 59 && sink.Matches[1].sec <= b + 63, "server change noticed within 3 s");
            Check(sink.Net == 1, $"exactly one game freeze found (got {sink.Net})");
            Check(sink.Pc == 2, $"exactly two PC hitches found (got {sink.Pc}); the freeze where both sides stopped counts as a PC hitch");
            Check(sink.SessionEnd is long e && e >= b + 88 && e <= b + 90, "session ends when the game closes");
        }

        // 2) A game LagLens doesn't know: full screen + steady two-way UDP. Discord voice must not win.
        {
            var procs = new FakeProcs();
            procs.Map[5151] = "SomeNewShooter.exe";
            procs.Map[777] = "Discord.exe";
            var sink = new Sink();
            var gt = new GameTracker(sink);
            long b = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 200;
            sink.Base = b;
            var G = Key(5151, "203.0.113.99", 27015);
            var V = Key(777, "192.0.2.50", 50001);
            for (int t = 0; t < 40; t++)
            {
                var flows = new Dictionary<FlowKey, FlowStats>
                {
                    [G] = new FlowStats { PktsIn = 30, BytesIn = 30 * 300, PktsOut = 30, BytesOut = 30 * 100 },
                    [V] = new FlowStats { PktsIn = 50, BytesIn = 50 * 120, PktsOut = 50, BytesOut = 50 * 110 },
                };
                gt.Process(b + t, flows, procs, 5151, true, null, noLoss, true);
            }
            lines.Add("-- 2) an unknown game, recognised by its traffic");
            lines.AddRange(sink.Lines.Select(l => "      " + l));
            Check(sink.Name == "SomeNewShooter" && sink.SessionStart is long st && st <= b + 20, "unknown full-screen game detected within 20 s");
            Check(sink.Matches.Count == 1 && sink.Matches[0].ip == "203.0.113.99", "its server found (not the voice server)");
        }

        // 3) Only voice/video calls and nothing full screen: no game.
        {
            var procs = new FakeProcs();
            procs.Map[777] = "Discord.exe";
            procs.Map[888] = "VideoCallApp.exe";
            var sink = new Sink();
            var gt = new GameTracker(sink);
            long b = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 100;
            sink.Base = b;
            var V = Key(777, "192.0.2.50", 50001);
            var Z = Key(888, "192.0.2.60", 8801);
            for (int t = 0; t < 60; t++)
            {
                var flows = new Dictionary<FlowKey, FlowStats>
                {
                    [V] = new FlowStats { PktsIn = 50, BytesIn = 50 * 120, PktsOut = 50, BytesOut = 50 * 110 },
                    [Z] = new FlowStats { PktsIn = 40, BytesIn = 40 * 900, PktsOut = 40, BytesOut = 40 * 700 },
                };
                gt.Process(b + t, flows, procs, 888, false, null, noLoss, true);
            }
            lines.Add("-- 3) voice and video calls only");
            Check(sink.SessionStart == null, "calls are not mistaken for games");
        }

        // 4) Games the user added: offline and windowed, several processes with one name, removal.
        {
            CustomGames.Load(new[] { new CustomGame { Exe = "javaw.exe", Name = "Minecraft" } });
            lines.Add("-- 4) a game the user added");

            var procs = new FakeProcs();
            procs.Map[6001] = "JavaW.exe";
            var sink = new Sink();
            var gt = new GameTracker(sink);
            long b = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 2000;
            sink.Base = b;
            for (int t = 0; t < 1000; t++) gt.Process(b + t, null, procs, 0, false, null, noLoss, false);
            Check(sink.Name == "Minecraft" && sink.SessionStart <= b + 5, "offline game in the background recognised within 5 s, without the network trace");
            Check(sink.SessionEnd == null, "an idle offline game stays one session");
            procs.Map.Remove(6001);
            for (int t = 1000; t < 1010; t++) gt.Process(b + t, null, procs, 0, false, null, noLoss, false);
            Check(sink.SessionEnd != null, "session ends when it closes");

            procs = new FakeProcs();
            procs.Map[6001] = "javaw.exe"; procs.Map[6002] = "javaw.exe";
            sink = new Sink { Base = b };
            gt = new GameTracker(sink);
            for (int t = 0; t < 10; t++) gt.Process(b + t, null, procs, 0, false, null, noLoss, true);
            Check(sink.SessionStart == null, "two processes with that name: waits until one is used");
            for (int t = 10; t < 20; t++) gt.Process(b + t, null, procs, 6001, false, null, noLoss, true);
            var k = Key(6002, "203.0.113.77", 25565);
            k = new FlowKey { Pid = k.Pid, Proto = 6, Port = k.Port, Hi = k.Hi, Lo = k.Lo };
            for (int t = 20; t < 40; t++)
                gt.Process(b + t, new() { [k] = new FlowStats { PktsIn = 40, BytesIn = 8000, PktsOut = 20, BytesOut = 1500 } }, procs, 6002, false, null, noLoss, true);
            Check(gt.Current?.Pid == 6002 && sink.Id == 2, "moves from the launcher to the game in the same session");
            Check(sink.Matches.Count == 1 && sink.Matches[0].ip == "203.0.113.77", "its TCP server found in a small window");
            CustomGames.Load(null);
            gt.Process(b + 40, null, procs, 6002, false, null, noLoss, true);
            Check(sink.SessionEnd != null && gt.Current == null, "session ends when the game is removed from the list");
        }

        lines.Insert(0, $"LagLens game-tracking simulation, {DateTime.Now:yyyy-MM-dd HH:mm:ss}: {(allOk ? "ALL PASS" : "SOME CHECKS FAILED")}");
        File.WriteAllText(Path.Combine(AppPaths.DataDir, "selftest-game.txt"), string.Join(Environment.NewLine, lines));
        return allOk ? 0 : 2;
    }
}
