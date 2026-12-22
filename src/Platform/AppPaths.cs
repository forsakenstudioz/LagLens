using System.Reflection;

namespace LagLens;

internal static class AppInfo
{
    public const string Name = "LagLens";
    public static readonly string Version =
        Assembly.GetExecutingAssembly().GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "1.0.0";
    public static readonly int OwnPid = Environment.ProcessId;
}

internal static class AppPaths
{
    public static string DataDir { get; private set; } = "";
    public static string DbPath => Path.Combine(DataDir, "laglens.db");
    public static string SettingsPath => Path.Combine(DataDir, "settings.json");
    public static string LogDir => Path.Combine(DataDir, "logs");
    public static string WebViewDir => Path.Combine(DataDir, "webview2");
    public static string ReportsDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "LagLens Reports");

    public static string InstallDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), AppInfo.Name);
    public static string InstalledExe => Path.Combine(InstallDir, AppInfo.Name + ".exe");
    public static string StartMenuShortcut =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppInfo.Name + ".lnk");

    public static bool CustomDataDir { get; private set; }

    /// <summary>"" for the normal data folder; a short hash for test folders, so test copies never clash with the real one.</summary>
    public static string InstanceSuffix { get; private set; } = "";

    public static void Init(string? overrideDir)
    {
        var env = Environment.GetEnvironmentVariable("LAGLENS_DATA");
        var dir = !string.IsNullOrWhiteSpace(overrideDir) ? overrideDir
                : !string.IsNullOrWhiteSpace(env) ? env
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppInfo.Name);
        CustomDataDir = !string.IsNullOrWhiteSpace(overrideDir) || !string.IsNullOrWhiteSpace(env);
        DataDir = Path.GetFullPath(dir);
        if (CustomDataDir)
        {
            uint h = 2166136261;
            foreach (char ch in DataDir.ToLowerInvariant()) { h ^= ch; h *= 16777619; }
            InstanceSuffix = "-" + h.ToString("x8");
        }
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(LogDir);
    }

    public static bool SamePath(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        try
        {
            return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'),
                StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }
}

internal static class Log
{
    static readonly object Gate = new();
    static string? _file;

    public static void Init()
    {
        _file = Path.Combine(AppPaths.LogDir, "laglens.log");
    }

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg, Exception? e = null) => Write("ERROR", e == null ? msg : msg + ": " + e);

    static void Write(string level, string msg)
    {
        if (_file == null) return;
        try
        {
            lock (Gate)
            {
                var fi = new FileInfo(_file);
                if (fi.Exists && fi.Length > 1_000_000)
                {
                    var old = _file + ".1";
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(_file, old);
                }
                File.AppendAllText(_file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {msg}{Environment.NewLine}");
            }
        }
        catch { /* logging must never crash the app */ }
    }
}
