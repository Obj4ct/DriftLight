using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace DriftLight.Models;

public sealed class AppSettings
{
    // General
    public bool ShowDynamicIsland { get; set; } = true;
    public bool ShowFullscreenLyrics { get; set; } = false;
    public bool EnableLyrics { get; set; } = true;
    public bool EnableNotifications { get; set; } = true;
    public bool ShowTranslation { get; set; } = true;
    public string LyricsSource { get; set; } = "Auto"; // Auto, QQMusic, NetEase, LRCLIB
    public Dictionary<string, int> TrackOffsets { get; set; } = new();
    public bool AutoExitWhenSpotifyCloses { get; set; } = false;

    // Notifications (Dynamic Island)
    public string NotificationStyle { get; set; } = "HoverExpand"; // HoverExpand, Card, Compact
    public string NotificationSplitStyle { get; set; } = "Bubble"; // Bubble, PeekThenBubble, Pill
    public bool EnableLiquidSplitAnimation { get; set; } = true;
    public string StandaloneNotificationAnimation { get; set; } = "Default"; // Default, BeamSplit
    public string LiquidSplitSpeed { get; set; } = "Smooth"; // Fast, Smooth, Slow
    public string HoverExpandSpeed { get; set; } = "Smooth"; // Fast, Smooth, Slow
    public string JellyBounceLevel { get; set; } = "Standard"; // Soft, Standard, Bouncy
    public string NotificationSide { get; set; } = "Both"; // 统一两侧交替弹出
    public int MaxSplitNotifications { get; set; } = 3;
    public bool GroupNotificationsByApp { get; set; } = true;
    public bool NotificationPersistent { get; set; } = false;
    public double NotificationDurationSeconds { get; set; } = 4.5;
    public bool NotificationQueueMode { get; set; } = true;
    public bool NotificationClickToOpen { get; set; } = true;
    public bool NotificationPauseOnHover { get; set; } = true;
    public bool SuppressSystemNotifBanners { get; set; } = false;
    public bool EnableWeChatNotificationAdapter { get; set; } = true;
    public bool HasShownCtrlDragTip { get; set; } = false;

    public int GetTrackOffsetMs(string? cacheKey)
    {
        if (string.IsNullOrWhiteSpace(cacheKey)) return 0;
        return TrackOffsets.TryGetValue(cacheKey, out int val) ? val : 0;
    }

    public void SetTrackOffsetMs(string? cacheKey, int offsetMs)
    {
        if (string.IsNullOrWhiteSpace(cacheKey)) return;
        int clamped = Math.Clamp(offsetMs, -10000, 10000);
        if (clamped == 0)
            TrackOffsets.Remove(cacheKey);
        else
            TrackOffsets[cacheKey] = clamped;
    }

    // Dynamic Island
    public string IslandTheme { get; set; } = "System"; // System, Dark, Light, Midnight, Emerald, Aurora
    public bool IslandLocked { get; set; } = true;
    public bool IslandTopDropMode { get; set; } = true;
    public bool IslandHideOnHover { get; set; } = true;
    public bool IslandHideWhenPaused { get; set; } = true;
    public bool IslandShowAlbumArt { get; set; } = true;
    public double IslandScale { get; set; } = 1.0;
    public double IslandMaxWidth { get; set; } = 460.0;
    public double IslandFontSize { get; set; } = 13.0;
    public double IslandBackgroundOpacity { get; set; } = 0.92;
    public double IslandTopOffset { get; set; } = 8.0;
    public double IslandHorizontalOffset { get; set; } = 0.0;

    // Fullscreen Lyrics
    public double FullscreenFontSize { get; set; } = 26.0;
    public double FullscreenBgOpacity { get; set; } = 0.48;
    public double FullscreenBgBlur { get; set; } = 95.0;
    public bool FullscreenShowAlbumPanel { get; set; } = true;
}

public static class SettingsStore
{
    private static readonly string AppDataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DriftLight");

    private static readonly string SettingsPath = Path.Combine(AppDataDir, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static string CacheDir
    {
        get
        {
            var dir = Path.Combine(AppDataDir, "cache");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
            }
        }
        catch
        {
            // Fall back to default settings if corrupted.
        }
        return new AppSettings();
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(AppDataDir);
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(SettingsPath, json);
        }
        catch
        {
            // Ignore write errors on exit.
        }
    }
}

public static class AutoStartHelper
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "DriftLightDaemon";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
            return key?.GetValue(ValueName) is string s && !string.IsNullOrWhiteSpace(s);
        }
        catch
        {
            return false;
        }
    }

    public static void SetEnabled(bool enable, string? daemonExePath = null)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
            if (key == null) return;

            if (enable)
            {
                var exe = daemonExePath ?? FindDaemonExePath();
                if (!string.IsNullOrEmpty(exe))
                {
                    key.SetValue(ValueName, $"\"{exe}\"");
                }
            }
            else
            {
                key.DeleteValue(ValueName, false);
            }
        }
        catch
        {
            // Ignore registry permission errors.
        }
    }

    public static string? FindDaemonExePath()
    {
        var baseDir = AppContext.BaseDirectory;
        var sameDir = Path.Combine(baseDir, "DriftLight.Daemon.exe");
        if (File.Exists(sameDir)) return sameDir;

        var dir = new DirectoryInfo(baseDir);
        while (dir != null)
        {
            if (dir.Name.Equals("src", StringComparison.OrdinalIgnoreCase))
            {
                var candidate = Directory.EnumerateFiles(
                    Path.Combine(dir.FullName, "DriftLight.Daemon"),
                    "DriftLight.Daemon.exe",
                    SearchOption.AllDirectories).FirstOrDefault();
                if (candidate != null) return candidate;
                break;
            }
            dir = dir.Parent;
        }

        return null;
    }
}
