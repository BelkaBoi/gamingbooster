using System.Text.Json;

namespace GamingModeSwitcher.Models;

public sealed class AppEntry
{
    public string ProcessName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
}

public sealed class ServiceEntry
{
    public string ServiceName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
}

public sealed class AppConfig
{
    public bool OptimizePowerPlan { get; set; } = true;
    public bool TrimAndPurgeMemory { get; set; } = true;
    public bool PauseNonEssentialServices { get; set; } = true;
    public bool CloseAndRelaunchBackgroundApps { get; set; } = true;
    public bool OptimizeGpuAndVisuals { get; set; } = true;
    public bool SuppressNotifications { get; set; } = true;
    public bool BoostTimerResolution { get; set; } = true;
    public bool OptimizeForegroundPriority { get; set; } = true;
    public bool SuspendExplorerShell { get; set; } = false;
    public bool AutoRestoreOnExit { get; set; } = true;
    public bool MinimizeToTrayOnClose { get; set; } = true;

    public bool ReplaceTaskbar { get; set; } = false;

    public bool EnableGlobalHotkey { get; set; } = true;
    public uint HotkeyModifiers { get; set; } = Native.Win32Api.MOD_CONTROL | Native.Win32Api.MOD_ALT;
    public int HotkeyKey { get; set; } = (int)Keys.G;

    public List<AppEntry> TargetApps { get; set; } = [];
    public List<ServiceEntry> TargetServices { get; set; } = [];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static string AppDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GamingModeSwitcher");

    public static string ConfigFilePath => Path.Combine(AppDataDirectory, "config.json");

    public static AppConfig CreateDefault() => new()
    {
        TargetApps =
        [
            new() { ProcessName = "chrome", DisplayName = "Google Chrome", Enabled = true },
            new() { ProcessName = "msedge", DisplayName = "Microsoft Edge", Enabled = true },
            new() { ProcessName = "firefox", DisplayName = "Mozilla Firefox", Enabled = true },
            new() { ProcessName = "opera", DisplayName = "Opera Browser", Enabled = true },
            new() { ProcessName = "brave", DisplayName = "Brave Browser", Enabled = true },
            new() { ProcessName = "OneDrive", DisplayName = "Microsoft OneDrive", Enabled = true },
            new() { ProcessName = "Dropbox", DisplayName = "Dropbox", Enabled = true },
            new() { ProcessName = "GoogleDriveFS", DisplayName = "Google Drive", Enabled = true },
            new() { ProcessName = "ms-teams", DisplayName = "Microsoft Teams (New)", Enabled = true },
            new() { ProcessName = "Teams", DisplayName = "Microsoft Teams", Enabled = true },
            new() { ProcessName = "Slack", DisplayName = "Slack", Enabled = true },
            new() { ProcessName = "Widgets", DisplayName = "Windows Widgets", Enabled = true },
            new() { ProcessName = "WidgetService", DisplayName = "Windows Widget Service", Enabled = true },
            new() { ProcessName = "PhoneExperienceHost", DisplayName = "Phone Link", Enabled = true },
            new() { ProcessName = "wallpaper32", DisplayName = "Wallpaper Engine (32-bit)", Enabled = true },
            new() { ProcessName = "wallpaper64", DisplayName = "Wallpaper Engine (64-bit)", Enabled = true },
            new() { ProcessName = "Creative Cloud", DisplayName = "Adobe Creative Cloud", Enabled = true },
            new() { ProcessName = "CCXProcess", DisplayName = "Adobe CCX Process", Enabled = true },
            new() { ProcessName = "Spotify", DisplayName = "Spotify", Enabled = true },
            // Disabled by default so voice chat or active dev tools aren't closed unexpectedly
            new() { ProcessName = "Discord", DisplayName = "Discord", Enabled = false },
            new() { ProcessName = "Telegram", DisplayName = "Telegram Desktop", Enabled = false },
            new() { ProcessName = "Notion", DisplayName = "Notion", Enabled = false },
            new() { ProcessName = "Obsidian", DisplayName = "Obsidian", Enabled = false },
            new() { ProcessName = "Code", DisplayName = "Visual Studio Code", Enabled = false }
        ],
        TargetServices =
        [
            new() { ServiceName = "WSearch", DisplayName = "Windows Search", Description = "File indexing & search (unchecked by default so Start search stays working)", Enabled = false },
            new() { ServiceName = "SysMain", DisplayName = "SysMain (Superfetch)", Description = "Preloads frequently used apps into RAM", Enabled = true },
            new() { ServiceName = "DiagTrack", DisplayName = "Connected User Experiences & Telemetry", Description = "Windows diagnostic telemetry uploads", Enabled = true },
            new() { ServiceName = "wuauserv", DisplayName = "Windows Update", Description = "Background update downloads & checks", Enabled = true },
            new() { ServiceName = "UsoSvc", DisplayName = "Update Orchestrator Service", Description = "Coordinates Windows Update scans", Enabled = true },
            new() { ServiceName = "BITS", DisplayName = "Background Intelligent Transfer", Description = "Idle-bandwidth background file transfers", Enabled = true },
            new() { ServiceName = "Spooler", DisplayName = "Print Spooler", Description = "Printer queue & spooler service", Enabled = true },
            new() { ServiceName = "MapsBroker", DisplayName = "Downloaded Maps Manager", Description = "Offline maps background updates", Enabled = true },
            new() { ServiceName = "WMPNetworkSvc", DisplayName = "WMP Network Sharing", Description = "Windows Media Player network sharing", Enabled = true },
            new() { ServiceName = "dmwappushservice", DisplayName = "WAP Push Message Routing", Description = "Telemetry push routing service", Enabled = true },
            new() { ServiceName = "lfsvc", DisplayName = "Geolocation Service", Description = "Monitors current location in background", Enabled = true },
            new() { ServiceName = "Fax", DisplayName = "Fax", Description = "Legacy fax transmission service", Enabled = true },
            new() { ServiceName = "RetailDemo", DisplayName = "Retail Demo Service", Description = "Store demo mode service", Enabled = true }
        ]
    };

    public static AppConfig Load() => LoadFrom(ConfigFilePath);

    public static AppConfig LoadFrom(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                string json = File.ReadAllText(path);
                var loaded = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                if (loaded is not null)
                {
                    loaded.TargetApps ??= [];
                    loaded.TargetServices ??= [];
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to defaults on corrupt config
        }

        var def = CreateDefault();
        def.SaveTo(path);
        return def;
    }

    public void Save() => SaveTo(ConfigFilePath);

    public void SaveTo(string path)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
    }

    public string FormatHotkeyDisplay()
    {
        var parts = new List<string>();
        if ((HotkeyModifiers & Native.Win32Api.MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((HotkeyModifiers & Native.Win32Api.MOD_ALT) != 0) parts.Add("Alt");
        if ((HotkeyModifiers & Native.Win32Api.MOD_SHIFT) != 0) parts.Add("Shift");
        parts.Add(((Keys)HotkeyKey).ToString());
        return string.Join(" + ", parts);
    }
}
