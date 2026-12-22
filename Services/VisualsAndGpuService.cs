using System.Runtime.InteropServices;
using GamingModeSwitcher.Models;
using GamingModeSwitcher.Native;
using Microsoft.Win32;

namespace GamingModeSwitcher.Services;

public sealed class VisualsAndGpuService
{
    // active_state.json is user-writable and we run elevated: restore only values this app itself changes
    private static readonly HashSet<string> RestorableValues = new(StringComparer.OrdinalIgnoreCase)
    {
        @"HKCU\Software\Microsoft\GameBar\AutoGameModeEnabled",
        @"HKCU\System\GameConfigStore\GameDVR_Enabled",
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\GameDVR\AppCaptureEnabled",
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\EnableTransparency",
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\Notifications\Settings\NOC_GLOBAL_SETTING_TOASTS_ENABLED",
        @"HKLM\SYSTEM\CurrentControlSet\Control\PriorityControl\Win32PrioritySeparation",
        @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon\AutoRestartShell"
    };

    internal static bool IsRestorable(RegistryBackup b) => RestorableValues.Contains($@"{b.Root}\{b.SubKey}\{b.ValueName}");

    public List<string> ApplyOptimizations(
        GamingSessionState state,
        bool optimizeGpuAndVisuals,
        bool suppressNotifications,
        bool optimizeForegroundPriority)
    {
        var logs = new List<string>();
        state.RegistryBackups ??= [];

        if (optimizeGpuAndVisuals)
        {
            SetAndBackupDword(state, "HKCU", @"Software\Microsoft\GameBar", "AutoGameModeEnabled", 1);
            SetAndBackupDword(state, "HKCU", @"System\GameConfigStore", "GameDVR_Enabled", 0);
            SetAndBackupDword(state, "HKCU", @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0);
            SetAndBackupDword(state, "HKCU", @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 0);
            logs.Add("Enabled Windows Game Mode, disabled Game DVR background capture, and disabled UI transparency.");

            ApplyVisualEffectsOff(state);
            logs.Add("Disabled desktop window animations, drop shadows, and extra UI effects.");
        }

        if (suppressNotifications)
        {
            SetAndBackupDword(state, "HKCU", @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings", "NOC_GLOBAL_SETTING_TOASTS_ENABLED", 0);
            logs.Add("Suppressed Windows toast notifications (Do Not Disturb).");
        }

        if (optimizeForegroundPriority)
        {
            // 0x26 = Short intervals, variable quantum, high foreground boost
            bool hklmOk = SetAndBackupDword(state, "HKLM", @"SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation", 0x26);
            logs.Add(hklmOk
                ? "Tuned Win32PrioritySeparation (0x26) for foreground CPU responsiveness."
                : "Skipped Win32PrioritySeparation (requires administrator rights).");
        }

        return logs;
    }

    public List<string> RestoreAll(GamingSessionState state)
    {
        var logs = new List<string>();

        foreach (RegistryBackup backup in state.RegistryBackups)
        {
            if (!IsRestorable(backup))
            {
                logs.Add($"Ignored unexpected registry backup {backup.Root}\\{backup.SubKey}\\{backup.ValueName}.");
                continue;
            }

            try
            {
                RegistryKey root = backup.Root.Equals("HKLM", StringComparison.OrdinalIgnoreCase)
                    ? Registry.LocalMachine
                    : Registry.CurrentUser;

                if (backup.Existed)
                {
                    using RegistryKey key = root.CreateSubKey(backup.SubKey, writable: true);
                    if (backup.Kind == "String" && backup.StringValue is not null)
                    {
                        key.SetValue(backup.ValueName, backup.StringValue, RegistryValueKind.String);
                    }
                    else if (backup.DwordValue.HasValue)
                    {
                        key.SetValue(backup.ValueName, backup.DwordValue.Value, RegistryValueKind.DWord);
                    }
                }
                else
                {
                    using RegistryKey? key = root.OpenSubKey(backup.SubKey, writable: true);
                    key?.DeleteValue(backup.ValueName, throwOnMissingValue: false);
                }
            }
            catch (Exception ex)
            {
                logs.Add($"Could not restore registry {backup.Root}\\{backup.SubKey}\\{backup.ValueName}: {ex.Message}");
            }
        }

        if (state.RegistryBackups.Count > 0)
        {
            logs.Add($"Restored {state.RegistryBackups.Count} GPU/UI/notification registry setting(s).");
        }

        if (state.VisualEffectsBackup.Captured)
        {
            RestoreVisualEffects(state.VisualEffectsBackup);
            logs.Add("Restored desktop animations, drop shadows, and UI visual effects.");
        }

        return logs;
    }

    public bool SetAndBackupDword(
        GamingSessionState state,
        string rootName,
        string subKeyPath,
        string valueName,
        int newValue)
    {
        try
        {
            RegistryKey root = rootName.Equals("HKLM", StringComparison.OrdinalIgnoreCase)
                ? Registry.LocalMachine
                : Registry.CurrentUser;

            // Avoid overwriting original backup if already captured in this session
            bool alreadyBackedUp = state.RegistryBackups.Any(b =>
                b.Root.Equals(rootName, StringComparison.OrdinalIgnoreCase) &&
                b.SubKey.Equals(subKeyPath, StringComparison.OrdinalIgnoreCase) &&
                b.ValueName.Equals(valueName, StringComparison.OrdinalIgnoreCase));

            if (!alreadyBackedUp)
            {
                using RegistryKey? existingKey = root.OpenSubKey(subKeyPath, writable: false);
                object? existingVal = existingKey?.GetValue(valueName);
                var backup = new RegistryBackup
                {
                    Root = rootName,
                    SubKey = subKeyPath,
                    ValueName = valueName,
                    Existed = existingVal is not null,
                    Kind = "DWord",
                    DwordValue = existingVal is int i ? i : (existingVal is not null && int.TryParse(existingVal.ToString(), out int parsed) ? parsed : null)
                };
                state.RegistryBackups.Add(backup);
            }

            using RegistryKey writeKey = root.CreateSubKey(subKeyPath, writable: true);
            writeKey.SetValue(valueName, newValue, RegistryValueKind.DWord);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void ApplyVisualEffectsOff(GamingSessionState state)
    {
        if (!state.VisualEffectsBackup.Captured)
        {
            bool clientAnim = true;
            _ = Win32Api.SystemParametersInfo(Win32Api.SPI_GETCLIENTAREAANIMATION, 0, ref clientAnim, 0);

            var animInfo = new Win32Api.ANIMATIONINFO
            {
                cbSize = (uint)Marshal.SizeOf<Win32Api.ANIMATIONINFO>()
            };
            _ = Win32Api.SystemParametersInfo(Win32Api.SPI_GETANIMATION, animInfo.cbSize, ref animInfo, 0);

            bool dropShadow = true;
            _ = Win32Api.SystemParametersInfo(Win32Api.SPI_GETDROPSHADOW, 0, ref dropShadow, 0);

            bool uiEffects = true;
            _ = Win32Api.SystemParametersInfo(Win32Api.SPI_GETUIEFFECTS, 0, ref uiEffects, 0);

            state.VisualEffectsBackup = new VisualEffectsBackup
            {
                Captured = true,
                ClientAreaAnimation = clientAnim,
                MinAnimate = animInfo.iMinAnimate,
                DropShadow = dropShadow,
                UiEffects = uiEffects
            };
        }

        uint flags = Win32Api.SPIF_UPDATEINIFILE | Win32Api.SPIF_SENDCHANGE;
        _ = Win32Api.SystemParametersInfo(Win32Api.SPI_SETCLIENTAREAANIMATION, 0, IntPtr.Zero, flags);

        var offAnim = new Win32Api.ANIMATIONINFO
        {
            cbSize = (uint)Marshal.SizeOf<Win32Api.ANIMATIONINFO>(),
            iMinAnimate = 0
        };
        _ = Win32Api.SystemParametersInfo(Win32Api.SPI_SETANIMATION, offAnim.cbSize, ref offAnim, flags);
        _ = Win32Api.SystemParametersInfo(Win32Api.SPI_SETDROPSHADOW, 0, IntPtr.Zero, flags);
        _ = Win32Api.SystemParametersInfo(Win32Api.SPI_SETUIEFFECTS, 0, IntPtr.Zero, flags);
    }

    private static void RestoreVisualEffects(VisualEffectsBackup backup)
    {
        uint flags = Win32Api.SPIF_UPDATEINIFILE | Win32Api.SPIF_SENDCHANGE;
        _ = Win32Api.SystemParametersInfo(
            Win32Api.SPI_SETCLIENTAREAANIMATION,
            0,
            backup.ClientAreaAnimation ? (IntPtr)1 : IntPtr.Zero,
            flags);

        var anim = new Win32Api.ANIMATIONINFO
        {
            cbSize = (uint)Marshal.SizeOf<Win32Api.ANIMATIONINFO>(),
            iMinAnimate = backup.MinAnimate
        };
        _ = Win32Api.SystemParametersInfo(Win32Api.SPI_SETANIMATION, anim.cbSize, ref anim, flags);

        _ = Win32Api.SystemParametersInfo(
            Win32Api.SPI_SETDROPSHADOW,
            0,
            backup.DropShadow ? (IntPtr)1 : IntPtr.Zero,
            flags);

        _ = Win32Api.SystemParametersInfo(
            Win32Api.SPI_SETUIEFFECTS,
            0,
            backup.UiEffects ? (IntPtr)1 : IntPtr.Zero,
            flags);
    }
}
