using System.Text.Json;

namespace LagLens;

internal sealed class PhoneDevice
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string TokenHash { get; set; } = "";
    public long Added { get; set; }
    public long LastSeen { get; set; }
}

internal sealed class Settings
{
    public bool StartWithWindows { get; set; } = true;
    public bool Notifications { get; set; } = true;
    /// <summary>Look up game-server location / owner and the user's ISP name online (ipinfo.io).</summary>
    public bool OnlineLookups { get; set; } = true;
    public string Anchor1 { get; set; } = "1.1.1.1";
    public string Anchor2 { get; set; } = "8.8.8.8";
    /// <summary>Days of second-by-second history to keep (minute summaries are kept for a year).</summary>
    public int KeepDetailDays { get; set; } = 14;
    public int[]? Window { get; set; }
    public bool WelcomeShown { get; set; }
    /// <summary>light = network only + basic CPU/RAM; standard = + GPU, disk, FPS while gaming; detailed = everything every second.</summary>
    public string Mode { get; set; } = "standard";
    /// <summary>Close the dashboard window by itself when a game starts (frees its memory while you play).</summary>
    public bool CloseDashboardInGame { get; set; }
    /// <summary>Let the LagLens phone app read the live status over the home Wi-Fi.</summary>
    public bool PhoneLink { get; set; }
    public int PhonePort { get; set; } = 47620;
    public List<PhoneDevice> Phones { get; set; } = new();
    /// <summary>Programs the user added as games.</summary>
    public List<CustomGame> CustomGames { get; set; } = new();

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    static readonly object Gate = new();

    public static Settings Current { get; private set; } = new();

    public static Settings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsPath))
            {
                var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(AppPaths.SettingsPath));
                if (s != null) Current = s;
            }
        }
        catch (Exception e) { Log.Warn("settings unreadable, using defaults: " + e.Message); }
        Current.KeepDetailDays = Math.Clamp(Current.KeepDetailDays, 2, 60);
        if (Current.Mode is not ("light" or "standard" or "detailed")) Current.Mode = "standard";
        if (Current.PhonePort is < 1024 or > 65000) Current.PhonePort = 47620;
        Current.Phones ??= new();
        Current.CustomGames = (Current.CustomGames ?? new()).Where(g => !string.IsNullOrWhiteSpace(g?.Exe)).ToList();
        LagLens.CustomGames.Load(Current.CustomGames);
        return Current;
    }

    public void Save()
    {
        try
        {
            lock (Gate)
            {
                var tmp = AppPaths.SettingsPath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
                File.Move(tmp, AppPaths.SettingsPath, true);
            }
        }
        catch (Exception e) { Log.Error("settings save failed", e); }
    }
}
