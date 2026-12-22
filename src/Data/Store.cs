namespace LagLens;

/// <summary>
/// SQLite storage. One connection writes (monitor thread), another reads (dashboard / reports).
/// The database runs in WAL mode so reads never block the monitor.
/// </summary>
internal sealed class Store : IDisposable
{
    readonly Db _w, _r;
    readonly Stmt _insSample;

    const string Schema = """
PRAGMA journal_mode=WAL;
PRAGMA synchronous=NORMAL;
PRAGMA temp_store=MEMORY;
CREATE TABLE IF NOT EXISTS meta(k TEXT PRIMARY KEY, v TEXT);
CREATE TABLE IF NOT EXISTS samples(
  ts INTEGER PRIMARY KEY,
  gw REAL, a1 REAL, a2 REAL, game REAL, dns REAL,
  rx INTEGER, tx INTEGER, gin INTEGER, gout INTEGER, gbin INTEGER, gbout INTEGER, other INTEGER,
  retr INTEGER, segs INTEGER, wq INTEGER, wrssi INTEGER, flags INTEGER, stalls INTEGER, hitches INTEGER,
  sess INTEGER, mid INTEGER);
CREATE INDEX IF NOT EXISTS samples_sess ON samples(sess) WHERE sess IS NOT NULL;
CREATE TABLE IF NOT EXISTS minutes(
  m INTEGER PRIMARY KEY, n INTEGER,
  gw_avg REAL, gw_max REAL, gw_n INTEGER, gw_lost INTEGER,
  in_avg REAL, in_max REAL, in_n INTEGER, in_lost INTEGER,
  a1_n INTEGER, a1_lost INTEGER, a2_n INTEGER, a2_lost INTEGER,
  gm_avg REAL, gm_max REAL, gm_n INTEGER, gm_lost INTEGER,
  dns_avg REAL, dns_n INTEGER, dns_fail INTEGER,
  rx INTEGER, tx INTEGER, retr INTEGER, segs INTEGER,
  stalls INTEGER, hitches INTEGER, offline INTEGER, wq REAL, sess INTEGER,
  jit_gw REAL, jit_in REAL, jit_gm REAL);
CREATE TABLE IF NOT EXISTS sessions(id INTEGER PRIMARY KEY, game TEXT, exe TEXT, t0 INTEGER, t1 INTEGER, how TEXT, summary TEXT);
CREATE TABLE IF NOT EXISTS matches(id INTEGER PRIMARY KEY, sess INTEGER, ip TEXT, port INTEGER, proto TEXT, t0 INTEGER, t1 INTEGER,
  ping_target TEXT, ping_mode TEXT, tick REAL);
CREATE INDEX IF NOT EXISTS matches_sess ON matches(sess);
CREATE TABLE IF NOT EXISTS stalls(id INTEGER PRIMARY KEY, ts_ms INTEGER, dur_ms INTEGER, kind TEXT, sess INTEGER, mid INTEGER);
CREATE INDEX IF NOT EXISTS stalls_ts ON stalls(ts_ms);
CREATE TABLE IF NOT EXISTS events(id INTEGER PRIMARY KEY, ts INTEGER, t1 INTEGER, kind TEXT, sev INTEGER, title TEXT, detail TEXT, sess INTEGER);
CREATE INDEX IF NOT EXISTS events_ts ON events(ts);
CREATE TABLE IF NOT EXISTS app_minute(m INTEGER, app TEXT, bin INTEGER, bout INTEGER, pin INTEGER, pout INTEGER, PRIMARY KEY(m, app)) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS flow_minute(m INTEGER, app TEXT, proto TEXT, ip TEXT, port INTEGER, bin INTEGER, bout INTEGER, pin INTEGER, pout INTEGER);
CREATE INDEX IF NOT EXISTS flow_minute_m ON flow_minute(m);
CREATE TABLE IF NOT EXISTS routes(id INTEGER PRIMARY KEY, mid INTEGER, ts INTEGER, target TEXT, hops TEXT);
CREATE INDEX IF NOT EXISTS routes_mid ON routes(mid);
CREATE TABLE IF NOT EXISTS ipinfo(ip TEXT PRIMARY KEY, host TEXT, city TEXT, region TEXT, country TEXT, org TEXT, fetched INTEGER);
CREATE TABLE IF NOT EXISTS netinfo(ts INTEGER PRIMARY KEY, json TEXT);
CREATE TABLE IF NOT EXISTS input_tests(id INTEGER PRIMARY KEY, ts INTEGER, dev TEXT, name TEXT, kind TEXT, json TEXT);
""";

    static readonly (string name, string type)[] HwCols =
    {
        ("cpu", "REAL"), ("ccore", "REAL"), ("cperf", "REAL"), ("ram", "REAL"), ("gpu", "REAL"), ("gmem", "REAL"), ("gtemp", "REAL"),
        ("gcpu", "REAL"), ("ggpu", "REAL"), ("disk", "REAL"), ("dms", "REAL"), ("fps", "REAL"), ("ftavg", "REAL"), ("ftmax", "REAL"),
        ("ownram", "REAL"), ("stut", "INTEGER"), ("refresh", "INTEGER"), ("vsync", "INTEGER"), ("power", "INTEGER"),
    };
    static readonly (string name, string type)[] MinHwCols =
    {
        ("cpu_avg", "REAL"), ("cpu_max", "REAL"), ("ccore_max", "REAL"), ("ram_avg", "REAL"), ("ram_max", "REAL"), ("gpu_avg", "REAL"),
        ("gpu_max", "REAL"), ("gtemp_max", "REAL"), ("fps_avg", "REAL"), ("fps_low", "REAL"), ("disk_max", "REAL"), ("stut", "INTEGER"),
        ("batt_s", "INTEGER"),
    };

    const string SampleCols = "ts,gw,a1,a2,game,dns,rx,tx,gin,gout,gbin,gbout,other,retr,segs,wq,wrssi,flags,stalls,hitches,sess,mid," +
        "cpu,ccore,cperf,ram,gpu,gmem,gtemp,gcpu,ggpu,disk,dms,fps,ftavg,ftmax,ownram,stut,refresh,vsync,power";
    const string MinuteCols = "m,n,gw_avg,gw_max,gw_n,gw_lost,in_avg,in_max,in_n,in_lost,a1_n,a1_lost,a2_n,a2_lost,gm_avg,gm_max,gm_n,gm_lost," +
        "dns_avg,dns_n,dns_fail,rx,tx,retr,segs,stalls,hitches,offline,wq,sess,jit_gw,jit_in,jit_gm," +
        "cpu_avg,cpu_max,ccore_max,ram_avg,ram_max,gpu_avg,gpu_max,gtemp_max,fps_avg,fps_low,disk_max,stut,batt_s";

    static string Params(string cols) => string.Join(",", cols.Split(',').Select(_ => "?"));

    void Migrate(string table, (string name, string type)[] cols)
    {
        var have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var st = _w.Prepare($"PRAGMA table_info({table})"))
            while (st.Step()) have.Add(st.Text(1) ?? "");
        foreach (var (name, type) in cols)
            if (!have.Contains(name)) _w.Exec($"ALTER TABLE {table} ADD COLUMN {name} {type};");
    }

    public Store(string path)
    {
        _w = new Db(path);
        _w.Exec(Schema);
        _w.Exec("INSERT OR IGNORE INTO meta(k, v) VALUES('schema', '1');");
        Migrate("samples", HwCols);
        Migrate("minutes", MinHwCols);
        _w.Exec("INSERT OR REPLACE INTO meta(k, v) VALUES('schema', '2');");
        _insSample = _w.Prepare($"INSERT OR REPLACE INTO samples ({SampleCols}) VALUES ({Params(SampleCols)})");
        _r = new Db(path);
        _r.Exec("PRAGMA query_only=1;");
    }

    public void Dispose()
    {
        lock (_w.Gate) { _insSample.Dispose(); _w.Dispose(); }
        lock (_r.Gate) _r.Dispose();
    }

    // ------------------------------------------------------------------ writes

    static double? Rtt(float v) => float.IsNaN(v) ? -1 : v < 0 ? null : v;
    static long? Pos(long v) => v < 0 ? null : v;
    static long? NZ(long v) => v == 0 ? null : v;

    public void AddSamples(List<Sample> list)
    {
        if (list.Count == 0) return;
        lock (_w.Gate)
        {
            _w.Exec("BEGIN");
            try
            {
                foreach (var s in list)
                {
                    _insSample.Bind(1, s.Ts).Bind(2, Rtt(s.Gw)).Bind(3, Rtt(s.A1)).Bind(4, Rtt(s.A2)).Bind(5, Rtt(s.Game))
                        .Bind(6, Rtt(s.Dns)).Bind(7, Pos(s.Rx)).Bind(8, Pos(s.Tx)).Bind(9, s.GIn).Bind(10, s.GOut)
                        .Bind(11, s.GBIn).Bind(12, s.GBOut).Bind(13, s.Other).Bind(14, s.Retr).Bind(15, s.Segs)
                        .Bind(16, NZ(s.WQ)).Bind(17, NZ(s.WRssi)).Bind(18, s.Flags).Bind(19, s.Stalls).Bind(20, s.Hitches)
                        .Bind(21, NZ(s.Sess)).Bind(22, NZ(s.Match))
                        .Bind(23, s.Cpu).Bind(24, s.CpuCore).Bind(25, s.CpuPerf).Bind(26, s.Ram).Bind(27, s.Gpu).Bind(28, s.GpuMem)
                        .Bind(29, s.GpuTemp).Bind(30, s.GameCpu).Bind(31, s.GameGpu).Bind(32, s.Disk).Bind(33, s.DiskMs).Bind(34, s.Fps)
                        .Bind(35, s.FtAvg).Bind(36, s.FtMax).Bind(37, s.OwnRam).Bind(38, NZ(s.Stut)).Bind(39, NZ(s.Refresh))
                        .Bind(40, NZ(s.VSync)).Bind(41, NZ(s.Power));
                    _insSample.Run();
                }
                _w.Exec("COMMIT");
            }
            catch
            {
                try { _w.Exec("ROLLBACK"); } catch { }
                throw;
            }
        }
    }

    public void AddMinute(MinuteRow r)
    {
        lock (_w.Gate)
        {
            using var st = _w.Prepare($"INSERT OR REPLACE INTO minutes ({MinuteCols}) VALUES ({Params(MinuteCols)})");
            st.Bind(1, r.M).Bind(2, r.N).Bind(3, r.GwAvg).Bind(4, r.GwMax).Bind(5, r.GwN).Bind(6, r.GwLost)
              .Bind(7, r.InAvg).Bind(8, r.InMax).Bind(9, r.InN).Bind(10, r.InLost)
              .Bind(11, r.A1N).Bind(12, r.A1Lost).Bind(13, r.A2N).Bind(14, r.A2Lost)
              .Bind(15, r.GmAvg).Bind(16, r.GmMax).Bind(17, r.GmN).Bind(18, r.GmLost)
              .Bind(19, r.DnsAvg).Bind(20, r.DnsN).Bind(21, r.DnsFail)
              .Bind(22, r.Rx).Bind(23, r.Tx).Bind(24, r.Retr).Bind(25, r.Segs)
              .Bind(26, r.Stalls).Bind(27, r.Hitches).Bind(28, r.Offline).Bind(29, r.Wq).Bind(30, r.Sess)
              .Bind(31, r.JitGw).Bind(32, r.JitIn).Bind(33, r.JitGm)
              .Bind(34, r.CpuAvg).Bind(35, r.CpuMax).Bind(36, r.CoreMax).Bind(37, r.RamAvg).Bind(38, r.RamMax).Bind(39, r.GpuAvg)
              .Bind(40, r.GpuMax).Bind(41, r.GTempMax).Bind(42, r.FpsAvg).Bind(43, r.FpsLow).Bind(44, r.DiskMax).Bind(45, r.Stut)
              .Bind(46, r.BattS);
            st.Run();
        }
    }

    public long StartSession(string game, string exe, long t0, string how)
    {
        lock (_w.Gate)
        {
            using var st = _w.Prepare("INSERT INTO sessions(game, exe, t0, how) VALUES(?,?,?,?)");
            st.Bind(1, game).Bind(2, exe).Bind(3, t0).Bind(4, how).Run();
            return _w.LastId;
        }
    }

    public void EndSession(long id, long t1, string? summary)
    {
        lock (_w.Gate)
        {
            using var st = _w.Prepare("UPDATE sessions SET t1=?, summary=? WHERE id=?");
            st.Bind(1, t1).Bind(2, summary).Bind(3, id).Run();
        }
    }

    public long StartMatch(long sess, string ip, int port, string proto, long t0)
    {
        lock (_w.Gate)
        {
            using var st = _w.Prepare("INSERT INTO matches(sess, ip, port, proto, t0) VALUES(?,?,?,?,?)");
            st.Bind(1, sess).Bind(2, ip).Bind(3, port).Bind(4, proto).Bind(5, t0).Run();
            return _w.LastId;
        }
    }

    public void EndMatch(long id, long t1, double? tick)
    {
        lock (_w.Gate)
        {
            using var st = _w.Prepare("UPDATE matches SET t1=?, tick=COALESCE(?, tick) WHERE id=?");
            st.Bind(1, t1).Bind(2, tick).Bind(3, id).Run();
        }
    }

    public void SetMatchPing(long id, string? target, string mode, double? tick)
    {
        lock (_w.Gate)
        {
            using var st = _w.Prepare("UPDATE matches SET ping_target=?, ping_mode=?, tick=COALESCE(?, tick) WHERE id=?");
            st.Bind(1, target).Bind(2, mode).Bind(3, tick).Bind(4, id).Run();
        }
    }

    public void AddStall(long tsMs, int durMs, string kind, long? sess, long? mid)
    {
        lock (_w.Gate)
        {
            using var st = _w.Prepare("INSERT INTO stalls(ts_ms, dur_ms, kind, sess, mid) VALUES(?,?,?,?,?)");
            st.Bind(1, tsMs).Bind(2, durMs).Bind(3, kind).Bind(4, sess).Bind(5, mid).Run();
        }
    }

    public long AddEvent(long ts, long? t1, string kind, int sev, string title, string detail, long? sess)
    {
        lock (_w.Gate)
        {
            using var st = _w.Prepare("INSERT INTO events(ts, t1, kind, sev, title, detail, sess) VALUES(?,?,?,?,?,?,?)");
            st.Bind(1, ts).Bind(2, t1).Bind(3, kind).Bind(4, sev).Bind(5, title).Bind(6, detail).Bind(7, sess).Run();
            return _w.LastId;
        }
    }

    public void UpdateEvent(long id, long? t1, int sev, string title, string detail)
    {
        lock (_w.Gate)
        {
            using var st = _w.Prepare("UPDATE events SET t1=?, sev=?, title=?, detail=? WHERE id=?");
            st.Bind(1, t1).Bind(2, sev).Bind(3, title).Bind(4, detail).Bind(5, id).Run();
        }
    }

    public void AddAppMinute(long m, Dictionary<string, Traffic> apps,
        List<(string app, string proto, string ip, int port, Traffic t)> flows)
    {
        if (apps.Count == 0 && flows.Count == 0) return;
        lock (_w.Gate)
        {
            _w.Exec("BEGIN");
            try
            {
                using (var st = _w.Prepare("INSERT OR REPLACE INTO app_minute VALUES(?,?,?,?,?,?)"))
                    foreach (var (app, t) in apps)
                    {
                        st.Bind(1, m).Bind(2, app).Bind(3, t.Bin).Bind(4, t.Bout).Bind(5, t.Pin).Bind(6, t.Pout);
                        st.Run();
                    }
                using (var st = _w.Prepare("INSERT INTO flow_minute VALUES(?,?,?,?,?,?,?,?,?)"))
                    foreach (var f in flows)
                    {
                        st.Bind(1, m).Bind(2, f.app).Bind(3, f.proto).Bind(4, f.ip).Bind(5, f.port)
                          .Bind(6, f.t.Bin).Bind(7, f.t.Bout).Bind(8, f.t.Pin).Bind(9, f.t.Pout);
                        st.Run();
                    }
                _w.Exec("COMMIT");
            }
            catch
            {
                try { _w.Exec("ROLLBACK"); } catch { }
                throw;
            }
        }
    }

    public void SaveRoute(long? mid, long ts, string target, string hopsJson)
    {
        lock (_w.Gate)
        {
            if (mid != null)
            {
                using var del = _w.Prepare("DELETE FROM routes WHERE mid=?");
                del.Bind(1, mid).Run();
            }
            using var st = _w.Prepare("INSERT INTO routes(mid, ts, target, hops) VALUES(?,?,?,?)");
            st.Bind(1, mid).Bind(2, ts).Bind(3, target).Bind(4, hopsJson).Run();
        }
    }

    public void SaveIpInfo(IpInfo i)
    {
        lock (_w.Gate)
        {
            using var st = _w.Prepare("INSERT OR REPLACE INTO ipinfo VALUES(?,?,?,?,?,?,?)");
            st.Bind(1, i.Ip).Bind(2, i.Host).Bind(3, i.City).Bind(4, i.Region).Bind(5, i.Country).Bind(6, i.Org).Bind(7, i.Fetched).Run();
        }
    }

    public void AddNetInfo(long ts, string json)
    {
        lock (_w.Gate)
        {
            using var st = _w.Prepare("INSERT OR REPLACE INTO netinfo VALUES(?,?)");
            st.Bind(1, ts).Bind(2, json).Run();
        }
    }

    public void AddInputTest(long ts, string dev, string name, string kind, string json)
    {
        lock (_w.Gate)
        {
            using var st = _w.Prepare("INSERT INTO input_tests(ts, dev, name, kind, json) VALUES(?,?,?,?,?)");
            st.Bind(1, ts).Bind(2, dev).Bind(3, name).Bind(4, kind).Bind(5, json).Run();
        }
    }

    /// <summary>Closes sessions/matches left open by a crash or shutdown.</summary>
    public void CloseDangling()
    {
        lock (_w.Gate)
        {
            _w.Exec("""
UPDATE sessions SET t1 = COALESCE((SELECT MAX(ts) FROM samples WHERE samples.sess = sessions.id), t0) WHERE t1 IS NULL;
UPDATE matches SET t1 = COALESCE((SELECT MAX(ts) FROM samples WHERE samples.mid = matches.id), t0) WHERE t1 IS NULL;
UPDATE events SET t1 = ts WHERE t1 IS NULL AND kind = 'outage';
""");
        }
    }

    public void Cleanup(int keepDetailDays)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long detail = now - keepDetailDays * 86400L;
        long year = now - 366 * 86400L;
        long apps = now - 90 * 86400L;
        lock (_w.Gate)
        {
            using (var st = _w.Prepare("DELETE FROM samples WHERE ts < ?")) st.Bind(1, detail).Run();
            using (var st = _w.Prepare("DELETE FROM flow_minute WHERE m < ?")) st.Bind(1, detail / 60).Run();
            using (var st = _w.Prepare("DELETE FROM app_minute WHERE m < ?")) st.Bind(1, apps / 60).Run();
            using (var st = _w.Prepare("DELETE FROM minutes WHERE m < ?")) st.Bind(1, year / 60).Run();
            using (var st = _w.Prepare("DELETE FROM stalls WHERE ts_ms < ?")) st.Bind(1, year * 1000).Run();
            using (var st = _w.Prepare("DELETE FROM netinfo WHERE ts < ?")) st.Bind(1, year).Run();
            using (var st = _w.Prepare("DELETE FROM input_tests WHERE ts < ?")) st.Bind(1, year).Run();
            _w.Exec("PRAGMA wal_checkpoint(TRUNCATE);");
        }
    }

    public void DeleteAll()
    {
        lock (_w.Gate)
        {
            _w.Exec("""
DELETE FROM samples; DELETE FROM minutes; DELETE FROM sessions; DELETE FROM matches; DELETE FROM stalls;
DELETE FROM events; DELETE FROM app_minute; DELETE FROM flow_minute; DELETE FROM routes; DELETE FROM netinfo; DELETE FROM input_tests;
""");
            _w.Exec("VACUUM;");
        }
    }

    // ------------------------------------------------------------------ reads

    static float RttOut(Stmt st, int c)
    {
        if (st.IsNull(c)) return -1f;
        var v = st.Double(c);
        return v < 0 ? float.NaN : (float)v;
    }

    static float F(Stmt st, int c) => st.IsNull(c) ? float.NaN : (float)st.Double(c);

    static Sample ReadSample(Stmt st) => new()
    {
        Ts = st.Long(0), Gw = RttOut(st, 1), A1 = RttOut(st, 2), A2 = RttOut(st, 3), Game = RttOut(st, 4), Dns = RttOut(st, 5),
        Rx = st.IsNull(6) ? -1 : st.Long(6), Tx = st.IsNull(7) ? -1 : st.Long(7),
        GIn = st.Int(8), GOut = st.Int(9), GBIn = st.Int(10), GBOut = st.Int(11), Other = st.Long(12),
        Retr = st.Int(13), Segs = st.Int(14), WQ = (short)st.Int(15), WRssi = (short)st.Int(16), Flags = st.Int(17),
        Stalls = (short)st.Int(18), Hitches = (short)st.Int(19), Sess = st.Int(20), Match = st.Int(21),
        Cpu = F(st, 22), CpuCore = F(st, 23), CpuPerf = F(st, 24), Ram = F(st, 25), Gpu = F(st, 26), GpuMem = F(st, 27),
        GpuTemp = F(st, 28), GameCpu = F(st, 29), GameGpu = F(st, 30), Disk = F(st, 31), DiskMs = F(st, 32), Fps = F(st, 33),
        FtAvg = F(st, 34), FtMax = F(st, 35), OwnRam = F(st, 36), Stut = (short)st.Int(37), Refresh = (short)st.Int(38),
        VSync = (byte)st.Int(39), Power = (byte)st.Int(40),
    };

    public List<Sample> GetSamples(long from, long to)
    {
        var list = new List<Sample>((int)Math.Clamp(to - from + 1, 0, 700_000));
        lock (_r.Gate)
        {
            using var st = _r.Prepare($"SELECT {SampleCols} FROM samples WHERE ts BETWEEN ? AND ? ORDER BY ts");
            st.Bind(1, from).Bind(2, to);
            while (st.Step()) list.Add(ReadSample(st));
        }
        return list;
    }

    public List<Sample> GetSessionSamples(long sess)
    {
        var list = new List<Sample>();
        lock (_r.Gate)
        {
            using var st = _r.Prepare($"SELECT {SampleCols} FROM samples WHERE sess = ? ORDER BY ts");
            st.Bind(1, sess);
            while (st.Step()) list.Add(ReadSample(st));
        }
        return list;
    }

    public List<MinuteRow> GetMinutes(long fromMin, long toMin)
    {
        var list = new List<MinuteRow>();
        lock (_r.Gate)
        {
            using var st = _r.Prepare($"SELECT {MinuteCols} FROM minutes WHERE m BETWEEN ? AND ? ORDER BY m");
            st.Bind(1, fromMin).Bind(2, toMin);
            while (st.Step())
            {
                list.Add(new MinuteRow
                {
                    M = st.Long(0), N = st.Int(1), GwAvg = st.DoubleN(2), GwMax = st.DoubleN(3), GwN = st.Int(4), GwLost = st.Int(5),
                    InAvg = st.DoubleN(6), InMax = st.DoubleN(7), InN = st.Int(8), InLost = st.Int(9),
                    A1N = st.Int(10), A1Lost = st.Int(11), A2N = st.Int(12), A2Lost = st.Int(13),
                    GmAvg = st.DoubleN(14), GmMax = st.DoubleN(15), GmN = st.Int(16), GmLost = st.Int(17),
                    DnsAvg = st.DoubleN(18), DnsN = st.Int(19), DnsFail = st.Int(20),
                    Rx = st.Long(21), Tx = st.Long(22), Retr = st.Int(23), Segs = st.Int(24),
                    Stalls = st.Int(25), Hitches = st.Int(26), Offline = st.Int(27), Wq = st.DoubleN(28), Sess = st.LongN(29),
                    JitGw = st.DoubleN(30), JitIn = st.DoubleN(31), JitGm = st.DoubleN(32),
                    CpuAvg = st.DoubleN(33), CpuMax = st.DoubleN(34), CoreMax = st.DoubleN(35), RamAvg = st.DoubleN(36), RamMax = st.DoubleN(37),
                    GpuAvg = st.DoubleN(38), GpuMax = st.DoubleN(39), GTempMax = st.DoubleN(40), FpsAvg = st.DoubleN(41), FpsLow = st.DoubleN(42),
                    DiskMax = st.DoubleN(43), Stut = st.Int(44), BattS = st.Int(45),
                });
            }
        }
        return list;
    }

    static SessionRow ReadSession(Stmt st) => new()
    {
        Id = st.Long(0), Game = st.Text(1) ?? "", Exe = st.Text(2) ?? "", T0 = st.Long(3), T1 = st.LongN(4),
        How = st.Text(5) ?? "", Summary = st.Text(6),
    };

    public List<SessionRow> GetSessions(int limit)
    {
        var list = new List<SessionRow>();
        lock (_r.Gate)
        {
            using var st = _r.Prepare("SELECT id, game, exe, t0, t1, how, summary FROM sessions ORDER BY t0 DESC LIMIT ?");
            st.Bind(1, limit);
            while (st.Step()) list.Add(ReadSession(st));
        }
        return list;
    }

    public List<SessionRow> GetSessionsInRange(long from, long to)
    {
        var list = new List<SessionRow>();
        lock (_r.Gate)
        {
            using var st = _r.Prepare("SELECT id, game, exe, t0, t1, how, summary FROM sessions WHERE t0 <= ? AND COALESCE(t1, t0) >= ? ORDER BY t0");
            st.Bind(1, to).Bind(2, from);
            while (st.Step()) list.Add(ReadSession(st));
        }
        return list;
    }

    public SessionRow? GetSession(long id)
    {
        lock (_r.Gate)
        {
            using var st = _r.Prepare("SELECT id, game, exe, t0, t1, how, summary FROM sessions WHERE id = ?");
            st.Bind(1, id);
            return st.Step() ? ReadSession(st) : null;
        }
    }

    public List<MatchRow> GetMatches(long sess)
    {
        var list = new List<MatchRow>();
        lock (_r.Gate)
        {
            using var st = _r.Prepare("SELECT id, sess, ip, port, proto, t0, t1, ping_target, ping_mode, tick FROM matches WHERE sess = ? ORDER BY t0");
            st.Bind(1, sess);
            while (st.Step())
                list.Add(new MatchRow
                {
                    Id = st.Long(0), Sess = st.Long(1), Ip = st.Text(2) ?? "", Port = st.Int(3), Proto = st.Text(4) ?? "",
                    T0 = st.Long(5), T1 = st.LongN(6), PingTarget = st.Text(7), PingMode = st.Text(8), Tick = st.DoubleN(9),
                });
        }
        return list;
    }

    public List<StallRow> GetStalls(long fromSec, long toSec)
    {
        var list = new List<StallRow>();
        lock (_r.Gate)
        {
            using var st = _r.Prepare("SELECT ts_ms, dur_ms, kind, sess, mid FROM stalls WHERE ts_ms BETWEEN ? AND ? ORDER BY ts_ms");
            st.Bind(1, fromSec * 1000).Bind(2, toSec * 1000 + 999);
            while (st.Step())
                list.Add(new StallRow { TsMs = st.Long(0), DurMs = st.Int(1), Kind = st.Text(2) ?? "", Sess = st.LongN(3), Match = st.LongN(4) });
        }
        return list;
    }

    public List<EventRow> GetEvents(long from, long to, int limit, string? kind = null)
    {
        var list = new List<EventRow>();
        lock (_r.Gate)
        {
            using var st = _r.Prepare("SELECT id, ts, t1, kind, sev, title, detail, sess FROM events WHERE ts BETWEEN ? AND ? " +
                                      (kind != null ? "AND kind LIKE ? " : "") + "ORDER BY ts DESC LIMIT ?");
            st.Bind(1, from).Bind(2, to);
            if (kind != null) st.Bind(3, kind).Bind(4, limit); else st.Bind(3, limit);
            while (st.Step())
                list.Add(new EventRow
                {
                    Id = st.Long(0), Ts = st.Long(1), End = st.LongN(2), Kind = st.Text(3) ?? "", Sev = st.Int(4),
                    Title = st.Text(5) ?? "", Detail = st.Text(6) ?? "", Sess = st.LongN(7),
                });
        }
        return list;
    }

    public List<AppRow> GetApps(long fromSec, long toSec, int limit = 60)
    {
        var list = new List<AppRow>();
        lock (_r.Gate)
        {
            using var st = _r.Prepare("SELECT app, SUM(bin), SUM(bout), SUM(pin), SUM(pout) FROM app_minute WHERE m BETWEEN ? AND ? " +
                                      "GROUP BY app ORDER BY SUM(bin) + SUM(bout) DESC LIMIT ?");
            st.Bind(1, fromSec / 60).Bind(2, toSec / 60).Bind(3, limit);
            while (st.Step())
                list.Add(new AppRow { App = st.Text(0) ?? "", Bin = st.Long(1), Bout = st.Long(2), Pin = st.Long(3), Pout = st.Long(4) });
        }
        return list;
    }

    public List<FlowRow> GetFlows(string app, long fromSec, long toSec, int limit = 40)
    {
        var list = new List<FlowRow>();
        lock (_r.Gate)
        {
            using var st = _r.Prepare("SELECT proto, ip, port, SUM(bin), SUM(bout), SUM(pin), SUM(pout) FROM flow_minute " +
                                      "WHERE app = ? AND m BETWEEN ? AND ? GROUP BY proto, ip, port ORDER BY SUM(bin) + SUM(bout) DESC LIMIT ?");
            st.Bind(1, app).Bind(2, fromSec / 60).Bind(3, toSec / 60).Bind(4, limit);
            while (st.Step())
                list.Add(new FlowRow { Proto = st.Text(0) ?? "", Ip = st.Text(1) ?? "", Port = st.Int(2), Bin = st.Long(3), Bout = st.Long(4), Pin = st.Long(5), Pout = st.Long(6) });
        }
        return list;
    }

    public RouteRow? GetRoute(long? mid, string? target = null)
    {
        lock (_r.Gate)
        {
            using var st = mid != null
                ? _r.Prepare("SELECT id, mid, ts, target, hops FROM routes WHERE mid = ? ORDER BY ts DESC LIMIT 1")
                : _r.Prepare("SELECT id, mid, ts, target, hops FROM routes WHERE mid IS NULL AND (? IS NULL OR target = ?) ORDER BY ts DESC LIMIT 1");
            if (mid != null) st.Bind(1, mid); else st.Bind(1, target).Bind(2, target);
            if (!st.Step()) return null;
            return new RouteRow { Id = st.Long(0), Match = st.LongN(1), Ts = st.Long(2), Target = st.Text(3) ?? "", HopsJson = st.Text(4) ?? "[]" };
        }
    }

    public IpInfo? GetIpInfo(string ip)
    {
        lock (_r.Gate)
        {
            using var st = _r.Prepare("SELECT ip, host, city, region, country, org, fetched FROM ipinfo WHERE ip = ?");
            st.Bind(1, ip);
            if (!st.Step()) return null;
            return new IpInfo
            {
                Ip = st.Text(0) ?? ip, Host = st.Text(1), City = st.Text(2), Region = st.Text(3), Country = st.Text(4),
                Org = st.Text(5), Fetched = st.Long(6),
            };
        }
    }

    public string? LatestNetInfo(long atOrBefore = long.MaxValue)
    {
        lock (_r.Gate)
        {
            using var st = _r.Prepare("SELECT json FROM netinfo WHERE ts <= ? ORDER BY ts DESC LIMIT 1");
            st.Bind(1, atOrBefore);
            return st.Step() ? st.Text(0) : null;
        }
    }

    /// <summary>Saved keyboard / mouse / controller results, newest first.</summary>
    public List<(long ts, string dev, string name, string kind, string json)> GetInputTests(int limit)
    {
        var list = new List<(long, string, string, string, string)>();
        lock (_r.Gate)
        {
            using var st = _r.Prepare("SELECT ts, dev, name, kind, json FROM input_tests ORDER BY id DESC LIMIT ?");
            st.Bind(1, limit);
            while (st.Step()) list.Add((st.Long(0), st.Text(1) ?? "", st.Text(2) ?? "", st.Text(3) ?? "", st.Text(4) ?? "[]"));
        }
        return list;
    }

    public (long first, long last, long rows) SampleSpan()
    {
        lock (_r.Gate)
        {
            using var st = _r.Prepare("SELECT MIN(ts), MAX(ts), COUNT(*) FROM samples");
            return st.Step() ? (st.IsNull(0) ? 0 : st.Long(0), st.IsNull(1) ? 0 : st.Long(1), st.Long(2)) : (0, 0, 0);
        }
    }
}
