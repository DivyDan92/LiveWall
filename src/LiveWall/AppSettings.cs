using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace LiveWall;

public enum PauseMode
{
    Never,
    WhenCovered,     // a maximized or fullscreen window covers the desktop
    WhenAppFocused,  // any app window is in focus
}

/// <summary>A website opened in the Gallery's built-in browser.</summary>
public sealed class BrowserSite
{
    public string Name { get; set; } = "";
    /// <summary>Search address with {q} where the search words go, or just a home page.</summary>
    public string Url { get; set; } = "";
}

/// <summary>User settings, saved as JSON in %AppData%\LiveWall\settings.json.</summary>
public sealed class AppSettings
{
    public PauseMode PauseMode { get; set; } = PauseMode.WhenAppFocused;
    public bool PauseOnBatterySaver { get; set; } = true;
    public bool PlaySound { get; set; }
    public FitMode DefaultFit { get; set; } = FitMode.Fill;
    public bool StartWithWindows { get; set; }
    public string PixabayKey { get; set; } = "";
    public AttachMethod AttachMethod { get; set; } = AttachMethod.Auto;
    public bool ClassicEngine { get; set; }
    public int SettingsVersion { get; set; } = 2;
    public bool AutoUpdateCheck { get; set; } = true;
    public DateTime? LastUpdateCheck { get; set; }
    public string? SkippedVersion { get; set; }
    public string? CurrentWallpaper { get; set; }
    /// <summary>GIF/video wallpapers showing now, with their displays (restored at startup).</summary>
    public List<LiveAssignment>? LiveWallpapers { get; set; }
    /// <summary>The displays picked last time in the preview panel.</summary>
    public DisplayTarget? LastTarget { get; set; }
    public List<string> RecentSearches { get; set; } = new();
    public List<BrowserSite> Sites { get; set; } = new()
    {
        // Search address pattern is a guess at the site's own search page; edit it in settings.json if it changes.
        new BrowserSite { Name = "MotionBGs", Url = "https://motionbgs.com/search?q={q}" },
        new BrowserSite { Name = "Wallsflow", Url = "https://wallsflow.com/?s={q}" },
        new BrowserSite { Name = "MyLiveWallpapers", Url = "https://mylivewallpapers.com/?s={q}" },
    };

    /// <summary>
    /// The key used for Pixabay: the user's own if they entered one, otherwise the app's built-in key,
    /// built into LiveWall.exe at release time (or read from pixabay-key.txt next to it), so nobody has to sign up.
    /// </summary>
    [JsonIgnore]
    public string EffectivePixabayKey => !string.IsNullOrWhiteSpace(PixabayKey) ? PixabayKey.Trim() : BuiltInPixabayKey;

    public static string BuiltInPixabayKey { get; } = ReadBuiltInKey();

    private static string ReadBuiltInKey()
    {
        try
        {
            using (var res = typeof(AppSettings).Assembly.GetManifestResourceStream("pixabay-key.txt"))
                if (res != null)
                {
                    var key = new StreamReader(res).ReadToEnd().Trim();
                    if (key.Length > 0) return key;
                }
            var file = Path.Combine(AppContext.BaseDirectory, "pixabay-key.txt");
            return File.Exists(file) ? File.ReadAllText(file).Trim() : "";
        }
        catch { return ""; }
    }

    public static string DataDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LiveWall");
    public static string LibraryDir => Path.Combine(DataDir, "Library");
    public static string CacheDir => Path.Combine(DataDir, "Cache");
    public static string DownloadTempDir => Path.Combine(DataDir, "Downloads");
    public static string WebViewDir => Path.Combine(DataDir, "WebView");
    private static string FilePath => Path.Combine(DataDir, "settings.json");

    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static AppSettings Load()
    {
        Directory.CreateDirectory(LibraryDir);
        Directory.CreateDirectory(CacheDir);
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new AppSettings();
                if (!File.ReadAllText(FilePath).Contains("SettingsVersion"))
                {
                    // 0.2.2: pausing whenever an app is focused became the default.
                    s.PauseMode = PauseMode.WhenAppFocused;
                    s.SettingsVersion = 2;
                }
                return s;
            }
        }
        catch { /* corrupt settings: start fresh */ }
        return new AppSettings();
    }

    public void Save()
    {
        Directory.CreateDirectory(DataDir);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        ApplyStartup();
    }

    public void AddRecent(string q)
    {
        q = q.Trim();
        if (q.Length == 0) return;
        RecentSearches.RemoveAll(s => string.Equals(s, q, StringComparison.OrdinalIgnoreCase));
        RecentSearches.Insert(0, q);
        if (RecentSearches.Count > 6) RecentSearches.RemoveRange(6, RecentSearches.Count - 6);
        Save();
    }

    private void ApplyStartup()
    {
        const string runKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        using var key = Registry.CurrentUser.CreateSubKey(runKey);
        if (StartWithWindows && Environment.ProcessPath is { } exe)
            key.SetValue("LiveWall", $"\"{exe}\" --background");
        else if (key.GetValue("LiveWall") != null)
            key.DeleteValue("LiveWall");
    }
}
