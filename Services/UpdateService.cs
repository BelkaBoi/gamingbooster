using System.Net.Http;
using System.Security.Cryptography;

namespace GamingModeSwitcher.Services;

/// <summary>
/// Over-the-air updates. Every push to main is built by CI into the "builds" branch as the exe plus
/// latest.txt ("build sha256"); this replaces the running exe with it.
/// </summary>
internal static class UpdateService
{
    private const string BaseUrl = "https://raw.githubusercontent.com/BelkaBoi/gamingbooster/builds/";

    /// <summary>CI run number; 0 for local builds, which never update themselves.</summary>
    public static int CurrentBuild => typeof(UpdateService).Assembly.GetName().Version?.Build ?? 0;

    /// <summary>Installs a newer build if there is one. Returns true when a restart will run it.</summary>
    public static async Task<bool> TryInstallAsync()
    {
        if (CurrentBuild == 0 || Environment.ProcessPath is not { } exe) return false;
        try { File.Delete(exe + ".old"); } catch { /* previous version still exiting; removed on the next check */ }

        using var http = new HttpClient { MaxResponseContentBufferSize = 64 << 20 };
        string? hash = NewerHash(await http.GetStringAsync(BaseUrl + "latest.txt"), CurrentBuild);
        if (hash is null) return false;

        byte[] data = await http.GetByteArrayAsync(BaseUrl + "GamingModeSwitcher.exe");
        Swap(exe, data, hash);
        return true;
    }

    /// <summary>Returns the SHA-256 from latest.txt when it describes a build newer than <paramref name="current"/>.</summary>
    internal static string? NewerHash(string manifest, int current)
    {
        string[] parts = manifest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2 && int.TryParse(parts[0], out int build) && build > current && parts[1].Length == 64 ? parts[1] : null;
    }

    /// <summary>Windows allows renaming a running exe, so the old one steps aside and is put back on failure.</summary>
    internal static void Swap(string exe, byte[] data, string sha256)
    {
        if (!Convert.ToHexString(SHA256.HashData(data)).Equals(sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("download does not match its checksum");
        }

        File.WriteAllBytes(exe + ".new", data);
        File.Move(exe, exe + ".old", overwrite: true);
        try
        {
            File.Move(exe + ".new", exe);
        }
        catch
        {
            File.Move(exe + ".old", exe);
            throw;
        }
    }
}
