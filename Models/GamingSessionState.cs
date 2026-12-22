using System.Text.Json;

namespace GamingModeSwitcher.Models;

public sealed class ClosedAppRecord
{
    public string ProcessName { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    public string WorkingDirectory { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
}

public sealed class RegistryBackup
{
    public string Root { get; set; } = "HKCU";
    public string SubKey { get; set; } = string.Empty;
    public string ValueName { get; set; } = string.Empty;
    public bool Existed { get; set; }
    public string Kind { get; set; } = "DWord";
    public int? DwordValue { get; set; }
    public string? StringValue { get; set; }
}

public sealed class VisualEffectsBackup
{
    public bool Captured { get; set; }
    public bool ClientAreaAnimation { get; set; }
    public int MinAnimate { get; set; }
    public bool DropShadow { get; set; }
    public bool UiEffects { get; set; }
}

public sealed class GamingSessionState
{
    public bool IsActive { get; set; }
    public DateTime? EnabledAtUtc { get; set; }
    public ulong RamFreeBeforeBytes { get; set; }
    public ulong RamFreeAfterBytes { get; set; }
    public ulong RamFreedByTrimBytes { get; set; }
    public string? PreviousPowerSchemeGuid { get; set; }
    public string? ActiveGamingPowerSchemeName { get; set; }
    public List<string> StoppedServices { get; set; } = [];
    public List<ClosedAppRecord> ClosedApps { get; set; } = [];
    public List<RegistryBackup> RegistryBackups { get; set; } = [];
    public VisualEffectsBackup VisualEffectsBackup { get; set; } = new();
    public bool ExplorerWasSuspended { get; set; }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static string StateFilePath => Path.Combine(AppConfig.AppDataDirectory, "active_state.json");

    public static GamingSessionState Load() => LoadFrom(StateFilePath);

    public static GamingSessionState LoadFrom(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                string json = File.ReadAllText(path);
                var state = JsonSerializer.Deserialize<GamingSessionState>(json, JsonOptions);
                if (state is not null)
                {
                    state.StoppedServices ??= [];
                    state.ClosedApps ??= [];
                    state.RegistryBackups ??= [];
                    state.VisualEffectsBackup ??= new VisualEffectsBackup();
                    return state;
                }
            }
        }
        catch
        {
            // Ignore malformed state file
        }

        return new GamingSessionState();
    }

    public void Save() => SaveTo(StateFilePath);

    public void SaveTo(string path)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
    }

    public static void Clear() => ClearFile(StateFilePath);

    public static void ClearFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best effort
        }
    }
}
