namespace LagLens;

/// <summary>A program the user told LagLens to treat as a game.</summary>
internal sealed class CustomGame
{
    public string Exe { get; set; } = "";
    public string Name { get; set; } = "";
}

/// <summary>
/// The user's own games ("Add my game"). The dictionary is replaced, never changed in place, so the monitor
/// thread can read it while the dashboard edits it.
/// </summary>
internal static class CustomGames
{
    static readonly object Gate = new();
    static volatile Dictionary<string, string> _map = new(StringComparer.OrdinalIgnoreCase);

    public static bool Any => _map.Count > 0;
    public static bool Has(string exe) => _map.ContainsKey(exe);
    public static bool TryName(string exe, out string name)
    {
        bool ok = _map.TryGetValue(exe, out var n);
        name = n ?? "";
        return ok;
    }

    public static void Load(IEnumerable<CustomGame?>? list)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in list ?? Array.Empty<CustomGame?>())
            if (!string.IsNullOrWhiteSpace(g?.Exe)) map[g.Exe] = CleanName(g.Name, g.Exe);
        _map = map;
    }

    /// <summary>Desktop and Windows parts that own windows but can never be a game.</summary>
    static readonly HashSet<string> WindowsParts = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "ApplicationFrameHost.exe", "TextInputHost.exe", "SystemSettings.exe", "ShellExperienceHost.exe",
        "StartMenuExperienceHost.exe", "SearchHost.exe", "SearchApp.exe", "LockApp.exe", "Taskmgr.exe", "dwm.exe", "csrss.exe", "winlogon.exe",
    };

    public static bool Blocked(string exe) => GameTracker.NotGames.Contains(exe) || WindowsParts.Contains(exe);

    public static void Add(string exe, string name)
    {
        exe = exe.Trim();
        if (exe.Length == 0 || exe.IndexOfAny(new[] { '\\', '/', ':' }) >= 0) throw new InvalidOperationException("Pick an app from the list.");
        if (AppNames.Games.TryGetValue(exe, out var known)) throw new InvalidOperationException($"LagLens already recognises {known}.");
        if (Blocked(exe)) throw new InvalidOperationException($"{AppNames.Label(exe)} can't be added: it isn't a game and is often open all day.");
        Change(l => { l.RemoveAll(g => Same(g, exe)); l.Add(new CustomGame { Exe = exe, Name = CleanName(name, exe) }); });
    }

    public static void Remove(string exe) => Change(l => l.RemoveAll(g => Same(g, exe)));

    static bool Same(CustomGame g, string exe) => g.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase);

    static void Change(Action<List<CustomGame>> edit)
    {
        lock (Gate)
        {
            var list = Settings.Current.CustomGames.ToList();
            edit(list);
            Settings.Current.CustomGames = list;
            Load(list);
            Settings.Current.Save();
        }
    }

    static string CleanName(string? name, string exe)
    {
        var s = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (s.Length > 60) s = s[..60].Trim();
        return s.Length > 0 ? s : exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe[..^4] : exe;
    }

    /// <summary>Your games plus every app with an open window, for the "Add my game" box.</summary>
    public static object List()
    {
        var procs = new ProcessTable();
        procs.Refresh(true);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var open = new List<(string exe, string title)>();
        foreach (var (pid, title) in Native.AppWindows())
        {
            var exe = procs.Exe(pid);
            if (exe == null || pid == AppInfo.OwnPid || Blocked(exe) || Has(exe) || !seen.Add(exe)) continue;
            open.Add((exe, title));
        }
        var alive = procs.All().Select(x => x.exe).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new
        {
            mine = _map.OrderBy(g => g.Value, StringComparer.CurrentCultureIgnoreCase)
                .Select(g => new { exe = g.Key, name = g.Value, running = alive.Contains(g.Key) }).ToList(),
            open = open.Select(a => new { a.exe, a.title, known = AppNames.Games.TryGetValue(a.exe, out var k) ? k : null }).ToList(),
        };
    }
}
