using System.Runtime.InteropServices;
using System.Text;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace LagLens;

/// <summary>Minimal binding to Windows' built-in SQLite (System32\winsqlite3.dll): nothing extra to ship.</summary>
internal static unsafe class SqliteNative
{
    const string Lib = "winsqlite3.dll";
    public const int OK = 0, ROW = 100, DONE = 101;
    public const int OPEN_READWRITE = 0x2, OPEN_CREATE = 0x4, OPEN_FULLMUTEX = 0x10000;

    [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern int sqlite3_open_v2(byte* filename, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern int sqlite3_close_v2(IntPtr db);
    [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern int sqlite3_exec(IntPtr db, byte* sql, IntPtr cb, IntPtr arg, out IntPtr errmsg);
    [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern void sqlite3_free(IntPtr p);
    [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern int sqlite3_prepare16_v2(IntPtr db, char* sql, int nBytes, out IntPtr stmt, IntPtr tail);
    [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern int sqlite3_bind_int64(IntPtr st, int i, long v);
    [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern int sqlite3_bind_double(IntPtr st, int i, double v);
    [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern int sqlite3_bind_text16(IntPtr st, int i, char* text, int nBytes, IntPtr destructor);
    [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern int sqlite3_bind_null(IntPtr st, int i);
    [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern int sqlite3_step(IntPtr st);
    [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern int sqlite3_reset(IntPtr st);
    [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern int sqlite3_clear_bindings(IntPtr st);
    [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern int sqlite3_finalize(IntPtr st);
    [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern int sqlite3_column_type(IntPtr st, int col);
    [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern long sqlite3_column_int64(IntPtr st, int col);
    [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern double sqlite3_column_double(IntPtr st, int col);
    [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern char* sqlite3_column_text16(IntPtr st, int col);
    [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern int sqlite3_column_bytes16(IntPtr st, int col);
    [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern char* sqlite3_errmsg16(IntPtr db);
    [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern int sqlite3_busy_timeout(IntPtr db, int ms);
    [DllImport(Lib, CallingConvention = CallingConvention.StdCall)] public static extern long sqlite3_last_insert_rowid(IntPtr db);
}

internal sealed unsafe class Db : IDisposable
{
    IntPtr _db;
    public readonly object Gate = new();

    public Db(string path)
    {
        var bytes = Encoding.UTF8.GetBytes(path + "\0");
        fixed (byte* p = bytes)
        {
            int rc = SqliteNative.sqlite3_open_v2(p, out _db,
                SqliteNative.OPEN_READWRITE | SqliteNative.OPEN_CREATE | SqliteNative.OPEN_FULLMUTEX, IntPtr.Zero);
            if (rc != SqliteNative.OK)
            {
                var msg = _db != IntPtr.Zero ? Err() : "";
                if (_db != IntPtr.Zero) SqliteNative.sqlite3_close_v2(_db);
                throw new InvalidOperationException($"SQLite open failed ({rc}): {msg}");
            }
        }
        SqliteNative.sqlite3_busy_timeout(_db, 5000);
    }

    public void Exec(string sql)
    {
        var b = Encoding.UTF8.GetBytes(sql + "\0");
        fixed (byte* p = b)
        {
            int rc = SqliteNative.sqlite3_exec(_db, p, IntPtr.Zero, IntPtr.Zero, out var err);
            if (rc != SqliteNative.OK)
            {
                string m = err != IntPtr.Zero ? Marshal.PtrToStringUTF8(err) ?? "" : Err();
                if (err != IntPtr.Zero) SqliteNative.sqlite3_free(err);
                throw new InvalidOperationException($"SQLite error ({rc}): {m}");
            }
        }
    }

    public Stmt Prepare(string sql)
    {
        fixed (char* p = sql)
        {
            int rc = SqliteNative.sqlite3_prepare16_v2(_db, p, sql.Length * 2, out var st, IntPtr.Zero);
            if (rc != SqliteNative.OK) throw new InvalidOperationException($"SQLite prepare failed ({rc}): {Err()} in: {sql}");
            return new Stmt(this, st);
        }
    }

    public string Err()
    {
        var p = SqliteNative.sqlite3_errmsg16(_db);
        return p == null ? "" : new string(p);
    }

    public long LastId => SqliteNative.sqlite3_last_insert_rowid(_db);

    public void Dispose()
    {
        if (_db != IntPtr.Zero) { SqliteNative.sqlite3_close_v2(_db); _db = IntPtr.Zero; }
    }
}

internal sealed unsafe class Stmt : IDisposable
{
    readonly Db _db;
    IntPtr _st;

    public Stmt(Db db, IntPtr st) { _db = db; _st = st; }

    void Check(int rc)
    {
        if (rc != SqliteNative.OK) throw new InvalidOperationException($"SQLite bind failed ({rc}): {_db.Err()}");
    }

    public Stmt Bind(int i, long v) { Check(SqliteNative.sqlite3_bind_int64(_st, i, v)); return this; }
    public Stmt Bind(int i, int v) => Bind(i, (long)v);
    public Stmt Bind(int i, double v)
    {
        if (double.IsNaN(v) || double.IsInfinity(v)) return BindNull(i);
        Check(SqliteNative.sqlite3_bind_double(_st, i, v));
        return this;
    }
    public Stmt Bind(int i, long? v) => v.HasValue ? Bind(i, v.Value) : BindNull(i);
    public Stmt Bind(int i, double? v) => v.HasValue ? Bind(i, v.Value) : BindNull(i);
    public Stmt Bind(int i, string? v)
    {
        if (v == null) return BindNull(i);
        fixed (char* p = v) Check(SqliteNative.sqlite3_bind_text16(_st, i, p, v.Length * 2, (IntPtr)(-1)));
        return this;
    }
    public Stmt BindNull(int i) { Check(SqliteNative.sqlite3_bind_null(_st, i)); return this; }

    public bool Step()
    {
        int rc = SqliteNative.sqlite3_step(_st);
        if (rc == SqliteNative.ROW) return true;
        if (rc == SqliteNative.DONE) return false;
        throw new InvalidOperationException($"SQLite step failed ({rc}): {_db.Err()}");
    }

    public void Run() { try { Step(); } finally { Reset(); } }

    public void Reset()
    {
        SqliteNative.sqlite3_reset(_st);
        SqliteNative.sqlite3_clear_bindings(_st);
    }

    public bool IsNull(int c) => SqliteNative.sqlite3_column_type(_st, c) == 5;
    public long Long(int c) => SqliteNative.sqlite3_column_int64(_st, c);
    public int Int(int c) => (int)SqliteNative.sqlite3_column_int64(_st, c);
    public double Double(int c) => SqliteNative.sqlite3_column_double(_st, c);
    public long? LongN(int c) => IsNull(c) ? null : Long(c);
    public double? DoubleN(int c) => IsNull(c) ? null : Double(c);
    public string? Text(int c)
    {
        var p = SqliteNative.sqlite3_column_text16(_st, c);
        if (p == null) return null;
        int n = SqliteNative.sqlite3_column_bytes16(_st, c);
        return new string(p, 0, n / 2);
    }

    public void Dispose()
    {
        if (_st != IntPtr.Zero) { SqliteNative.sqlite3_finalize(_st); _st = IntPtr.Zero; }
    }
}
