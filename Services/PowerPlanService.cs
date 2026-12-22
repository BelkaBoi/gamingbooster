using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using GamingModeSwitcher.Native;

namespace GamingModeSwitcher.Services;

public sealed record PowerSchemeInfo(Guid Guid, string Name, bool IsActive);

public sealed class PowerPlanService
{
    private static readonly Guid UltimatePerformanceTemplateGuid = new("e9a42b02-d5df-448d-aa00-03f14749eb61");
    private static readonly Guid HighPerformanceGuid = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

    public PowerSchemeInfo? GetActiveScheme()
    {
        IntPtr guidPtr = IntPtr.Zero;
        try
        {
            uint res = Win32Api.PowerGetActiveScheme(IntPtr.Zero, out guidPtr);
            if (res != 0 || guidPtr == IntPtr.Zero)
            {
                return null;
            }

            Guid activeGuid = Marshal.PtrToStructure<Guid>(guidPtr);
            string name = ReadFriendlyName(activeGuid) ?? activeGuid.ToString();
            return new PowerSchemeInfo(activeGuid, name, true);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (guidPtr != IntPtr.Zero)
            {
                Win32Api.LocalFree(guidPtr);
            }
        }
    }

    public List<PowerSchemeInfo> EnumerateSchemes()
    {
        var schemes = new List<PowerSchemeInfo>();
        Guid? activeGuid = GetActiveScheme()?.Guid;

        uint index = 0;
        IntPtr buffer = Marshal.AllocHGlobal(Marshal.SizeOf<Guid>());
        try
        {
            while (true)
            {
                uint bufferSize = (uint)Marshal.SizeOf<Guid>();
                uint res = Win32Api.PowerEnumerate(
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    Win32Api.ACCESS_SCHEME,
                    index,
                    buffer,
                    ref bufferSize);

                if (res != 0)
                {
                    break;
                }

                Guid guid = Marshal.PtrToStructure<Guid>(buffer);
                string name = ReadFriendlyName(guid) ?? guid.ToString();
                schemes.Add(new PowerSchemeInfo(guid, name, activeGuid == guid));
                index++;
            }
        }
        catch
        {
            // Fallback handled below
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        if (schemes.Count == 0)
        {
            schemes.AddRange(EnumerateViaPowerCfg());
        }

        return schemes;
    }

    public (bool Success, string? PreviousGuid, string ActiveName, string Message) SwitchToGamingPlan()
    {
        PowerSchemeInfo? previous = GetActiveScheme();
        string? prevGuidStr = previous?.Guid.ToString();

        var schemes = EnumerateSchemes();

        // Prefer Ultimate Performance if already present (unique GUIDs exist per machine)
        PowerSchemeInfo? target =
            schemes.FirstOrDefault(s => s.Name.Contains("Ultimate Performance", StringComparison.OrdinalIgnoreCase))
            ?? schemes.FirstOrDefault(s => s.Guid == UltimatePerformanceTemplateGuid);

        if (target is null)
        {
            Guid? created = TryDuplicateUltimatePerformance();
            if (created.HasValue)
            {
                string createdName = ReadFriendlyName(created.Value) ?? "Ultimate Performance";
                target = new PowerSchemeInfo(created.Value, createdName, false);
            }
        }

        target ??= schemes.FirstOrDefault(s => s.Guid == HighPerformanceGuid)
                   ?? schemes.FirstOrDefault(s => s.Name.Contains("High Performance", StringComparison.OrdinalIgnoreCase));

        if (target is null)
        {
            return (false, prevGuidStr, previous?.Name ?? "Unknown", "No Ultimate or High Performance power plan found.");
        }

        if (previous is not null && previous.Guid == target.Guid)
        {
            return (true, prevGuidStr, target.Name, $"Power plan already set to '{target.Name}'.");
        }

        Guid targetGuid = target.Guid;
        uint err = Win32Api.PowerSetActiveScheme(IntPtr.Zero, ref targetGuid);
        if (err != 0)
        {
            // Fallback to powercfg -setactive
            if (!RunPowerCfg($"-setactive {target.Guid}", out string output))
            {
                return (false, prevGuidStr, previous?.Name ?? "Unknown", $"Failed to switch power plan (code {err}): {output}");
            }
        }

        return (true, prevGuidStr, target.Name, $"Switched power plan from '{previous?.Name ?? "Unknown"}' to '{target.Name}'.");
    }

    public (bool Success, string Message) RestorePowerPlan(string? previousGuidStr)
    {
        if (string.IsNullOrWhiteSpace(previousGuidStr) || !Guid.TryParse(previousGuidStr, out Guid previousGuid))
        {
            return (false, "No previous power plan GUID recorded.");
        }

        PowerSchemeInfo? current = GetActiveScheme();
        if (current is not null && current.Guid == previousGuid)
        {
            return (true, $"Power plan already on '{current.Name}'.");
        }

        uint err = Win32Api.PowerSetActiveScheme(IntPtr.Zero, ref previousGuid);
        string prevName = ReadFriendlyName(previousGuid) ?? previousGuid.ToString();
        if (err != 0 && !RunPowerCfg($"-setactive {previousGuid}", out _))
        {
            return (false, $"Could not restore power plan '{prevName}' (error {err}).");
        }

        return (true, $"Restored power plan to '{prevName}'.");
    }

    private static string? ReadFriendlyName(Guid schemeGuid)
    {
        uint size = 0;
        Win32Api.PowerReadFriendlyName(IntPtr.Zero, ref schemeGuid, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ref size);
        if (size == 0 || size > 4096)
        {
            return null;
        }

        IntPtr buf = Marshal.AllocHGlobal((int)size);
        try
        {
            uint res = Win32Api.PowerReadFriendlyName(IntPtr.Zero, ref schemeGuid, IntPtr.Zero, IntPtr.Zero, buf, ref size);
            if (res == 0)
            {
                return Marshal.PtrToStringUni(buf)?.TrimEnd('\0');
            }
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static Guid? TryDuplicateUltimatePerformance()
    {
        if (!RunPowerCfg($"-duplicatescheme {UltimatePerformanceTemplateGuid}", out string output))
        {
            return null;
        }

        Match match = Regex.Match(output, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
        if (match.Success && Guid.TryParse(match.Value, out Guid created))
        {
            return created;
        }
        return null;
    }

    private static List<PowerSchemeInfo> EnumerateViaPowerCfg()
    {
        var list = new List<PowerSchemeInfo>();
        if (!RunPowerCfg("/list", out string output))
        {
            return list;
        }

        foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            Match m = Regex.Match(line, @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\s+\(([^)]+)\)(\s*\*)?");
            if (m.Success && Guid.TryParse(m.Groups[1].Value, out Guid guid))
            {
                list.Add(new PowerSchemeInfo(guid, m.Groups[2].Value.Trim(), m.Groups[3].Success));
            }
        }
        return list;
    }

    private static bool RunPowerCfg(string arguments, out string output)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "powercfg.exe"),
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var proc = Process.Start(psi);
            if (proc is null)
            {
                output = string.Empty;
                return false;
            }
            string stdout = proc.StandardOutput.ReadToEnd();
            string stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit(5000);
            output = string.IsNullOrWhiteSpace(stdout) ? stderr : stdout;
            return proc.ExitCode == 0;
        }
        catch (Exception ex)
        {
            output = ex.Message;
            return false;
        }
    }
}
