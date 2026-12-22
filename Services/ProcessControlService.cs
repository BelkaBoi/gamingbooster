using System.Diagnostics;
using System.Text;
using GamingModeSwitcher.Models;
using GamingModeSwitcher.Native;

namespace GamingModeSwitcher.Services;

public sealed record RunningAppSummary(string ProcessName, string DisplayName, int InstanceCount, double TotalMemoryMb, string? ExecutablePath);

public sealed class ProcessControlService
{
    public static readonly HashSet<string> ProtectedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "services", "lsass",
        "lsaiso", "svchost", "fontdrvhost", "dwm", "audiodg", "conhost", "sihost",
        "taskhostw", "RuntimeBroker", "ctfmon", "dllhost", "WmiPrvSE", "spoolsv",
        "SearchIndexer", "SecurityHealthService", "MsMpEng", "NisSrv",
        "NVDisplay.Container", "nvcontainer", "NVIDIA Overlay", "RadeonSoftware",
        "AMDRSServ", "GamingModeSwitcher"
    };

    private readonly object _boostLock = new();
    private int? _boostedPid;
    private ProcessPriorityClass? _originalPriority;

    public List<RunningAppSummary> GetRunningUserApps()
    {
        var selfPid = Environment.ProcessId;
        var grouped = new Dictionary<string, (int Count, long Bytes, string? ExePath, string DisplayName)>(StringComparer.OrdinalIgnoreCase);

        foreach (Process p in Process.GetProcesses())
        {
            try
            {
                if (p.Id == selfPid || p.Id <= 4)
                {
                    continue;
                }

                string name = p.ProcessName;
                if (ProtectedProcessNames.Contains(name) || string.Equals(name, "explorer", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string? exePath = TryGetProcessExecutablePath(p);
                if (string.IsNullOrEmpty(exePath))
                {
                    continue;
                }

                string displayName = name;
                try
                {
                    if (!string.IsNullOrWhiteSpace(p.MainWindowTitle) && p.MainWindowHandle != IntPtr.Zero)
                    {
                        displayName = $"{name} ({p.MainWindowTitle})";
                    }
                    else
                    {
                        var info = FileVersionInfo.GetVersionInfo(exePath);
                        if (!string.IsNullOrWhiteSpace(info.FileDescription))
                        {
                            displayName = info.FileDescription;
                        }
                    }
                }
                catch
                {
                    // Use process name
                }

                long mem = p.WorkingSet64;
                if (grouped.TryGetValue(name, out var existing))
                {
                    grouped[name] = (
                        existing.Count + 1,
                        existing.Bytes + mem,
                        existing.ExePath ?? exePath,
                        existing.DisplayName.Length >= displayName.Length ? existing.DisplayName : displayName);
                }
                else
                {
                    grouped[name] = (1, mem, exePath, displayName);
                }
            }
            catch
            {
                // Access denied or exited
            }
            finally
            {
                p.Dispose();
            }
        }

        return grouped
            .Select(kvp => new RunningAppSummary(
                kvp.Key,
                kvp.Value.DisplayName,
                kvp.Value.Count,
                kvp.Value.Bytes / (1024.0 * 1024.0),
                kvp.Value.ExePath))
            .OrderByDescending(a => a.TotalMemoryMb)
            .ToList();
    }

    public async Task<(List<ClosedAppRecord> ClosedApps, List<string> Logs)> CloseConfiguredAppsAsync(
        IEnumerable<AppEntry> entries,
        CancellationToken ct = default)
    {
        var closedRecords = new List<ClosedAppRecord>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var logs = new List<string>();

        foreach (AppEntry entry in entries.Where(e => e.Enabled))
        {
            ct.ThrowIfCancellationRequested();

            string targetName = NormalizeProcessName(entry.ProcessName);
            if (ProtectedProcessNames.Contains(targetName) || string.Equals(targetName, "explorer", StringComparison.OrdinalIgnoreCase))
            {
                logs.Add($"Skipped protected process '{entry.ProcessName}'.");
                continue;
            }

            Process[] procs = Process.GetProcessesByName(targetName);
            if (procs.Length == 0)
            {
                continue;
            }

            string? capturedExePath = null;
            foreach (Process p in procs)
            {
                try
                {
                    capturedExePath ??= TryGetProcessExecutablePath(p);
                    if (p.MainWindowHandle != IntPtr.Zero)
                    {
                        p.CloseMainWindow();
                    }
                }
                catch
                {
                    // Ignore exited
                }
            }

            if (!string.IsNullOrWhiteSpace(capturedExePath) && seenPaths.Add(capturedExePath))
            {
                closedRecords.Add(new ClosedAppRecord
                {
                    ProcessName = targetName,
                    ExecutablePath = capturedExePath,
                    WorkingDirectory = Path.GetDirectoryName(capturedExePath) ?? string.Empty,
                    DisplayName = string.IsNullOrWhiteSpace(entry.DisplayName) ? targetName : entry.DisplayName
                });
            }

            // Wait gracefully so browsers/apps save tabs and state cleanly
            DateTime waitUntil = DateTime.UtcNow + TimeSpan.FromMilliseconds(2500);
            while (DateTime.UtcNow < waitUntil)
            {
                bool anyAlive = procs.Any(p =>
                {
                    try { return !p.HasExited; } catch { return false; }
                });
                if (!anyAlive) break;
                await Task.Delay(150, ct);
            }

            int killedCount = 0;
            foreach (Process p in procs)
            {
                try
                {
                    if (!p.HasExited)
                    {
                        p.Kill(entireProcessTree: false);
                        killedCount++;
                    }
                }
                catch
                {
                    // Process already exited or protected
                }
                finally
                {
                    p.Dispose();
                }
            }

            logs.Add($"Closed {entry.DisplayName} ({procs.Length} process{(procs.Length == 1 ? "" : "es")}, {killedCount} force-ended).");
        }

        return (closedRecords, logs);
    }

    public async Task<(bool ExplorerSuspended, List<string> Logs)> StopExplorerShellAsync(
        GamingSessionState state,
        VisualsAndGpuService registryHelper,
        CancellationToken ct = default)
    {
        var logs = new List<string>();
        Process[] initialExplorers = Process.GetProcessesByName("explorer");
        if (initialExplorers.Length == 0)
        {
            return (false, logs);
        }

        foreach (Process p in initialExplorers)
        {
            p.Dispose();
        }

        // Prevent winlogon.exe from automatically respawning explorer.exe after it exits
        bool autoRestartDisabled = registryHelper.SetAndBackupDword(
            state,
            "HKLM",
            @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon",
            "AutoRestartShell",
            0);
        state.Save();

        if (!autoRestartDisabled)
        {
            logs.Add("Warning: Could not set Winlogon AutoRestartShell=0 (requires administrator rights); Windows may restart explorer.exe.");
        }

        // Ask the desktop shell to exit cleanly first
        IntPtr trayHwnd = Win32Api.FindShellTray();
        if (trayHwnd != IntPtr.Zero)
        {
            _ = Win32Api.PostMessageW(trayHwnd, Win32Api.WM_EXITEXPLORER, IntPtr.Zero, IntPtr.Zero);
            DateTime gracefulDeadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(2500);
            while (DateTime.UtcNow < gracefulDeadline)
            {
                if (GetRunningExplorerCount() == 0)
                {
                    break;
                }
                await Task.Delay(150, ct);
            }
        }

        // Force-close any remaining explorer.exe instances if graceful exit didn't finish
        if (GetRunningExplorerCount() > 0)
        {
            foreach (Process exp in Process.GetProcessesByName("explorer"))
            {
                try
                {
                    if (!exp.HasExited)
                    {
                        exp.Kill();
                    }
                }
                catch
                {
                    // Ignore
                }
                finally
                {
                    exp.Dispose();
                }
            }

            await Task.Delay(600, ct);
        }

        bool stayedClosed = GetRunningExplorerCount() == 0;
        if (stayedClosed)
        {
            logs.Add("Suspended Windows Desktop Shell (explorer.exe) for extreme RAM/CPU savings.");
            return (true, logs);
        }

        logs.Add("Explorer.exe restarted or remained running (AutoRestartShell policy or insufficient privileges).");
        return (false, logs);
    }

    private static int GetRunningExplorerCount()
    {
        Process[] procs = Process.GetProcessesByName("explorer");
        int count = procs.Length;
        foreach (Process p in procs)
        {
            p.Dispose();
        }
        return count;
    }

    public async Task<(int RelaunchedCount, List<string> Logs)> RestoreClosedAppsAsync(
        IEnumerable<ClosedAppRecord> closedApps,
        CancellationToken ct = default)
    {
        var logs = new List<string>();
        int relaunched = 0;

        // Gaming Mode off always means a working desktop, even if the suspend was never recorded
        if (Win32Api.GetShellWindow() == IntPtr.Zero)
        {
            try
            {
                string explorerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                if (!PrivilegeHelper.StartExplorerNonElevated(explorerPath))
                {
                    logs.Add("Failed to restart Windows Desktop Shell (explorer.exe).");
                }
                else
                {
                    DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
                    while (DateTime.UtcNow < deadline)
                    {
                        if (Win32Api.GetShellWindow() != IntPtr.Zero)
                        {
                            break;
                        }
                        await Task.Delay(150, ct);
                    }
                    logs.Add(Win32Api.GetShellWindow() != IntPtr.Zero
                        ? "Restored Windows Desktop Shell (explorer.exe) in standard user mode."
                        : "Started explorer.exe, but the desktop has not appeared yet.");

                    // Reset SearchHost so Windows 11 Start menu search reconnects cleanly to the shell & WSearch
                    foreach (Process sh in Process.GetProcessesByName("SearchHost"))
                    {
                        try { if (!sh.HasExited) sh.Kill(); } catch { } finally { sh.Dispose(); }
                    }
                }
            }
            catch (Exception ex)
            {
                logs.Add($"Failed to restart explorer.exe: {ex.Message}");
            }
        }

        foreach (ClosedAppRecord app in closedApps)
        {
            ct.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(app.ExecutablePath) || !File.Exists(app.ExecutablePath))
            {
                logs.Add($"Skipped relaunch of '{app.DisplayName}': executable not found.");
                continue;
            }

            string procName = NormalizeProcessName(app.ProcessName);
            if (Process.GetProcessesByName(procName).Length > 0)
            {
                logs.Add($"'{app.DisplayName}' is already running.");
                continue;
            }

            if (PrivilegeHelper.StartAsDesktopUser(app.ExecutablePath, app.WorkingDirectory))
            {
                relaunched++;
                logs.Add($"Relaunched: {app.DisplayName}.");
            }
            else
            {
                logs.Add($"Failed to relaunch: {app.DisplayName}.");
            }
        }

        return (relaunched, logs);
    }

    public string? TickFullscreenGameBooster()
    {
        try
        {
            IntPtr fgHwnd = Win32Api.GetForegroundWindow();
            if (fgHwnd == IntPtr.Zero)
            {
                return RestoreBoostedProcess();
            }

            _ = Win32Api.GetWindowThreadProcessId(fgHwnd, out uint pid);
            if (pid == 0 || pid == Environment.ProcessId)
            {
                return null;
            }

            if (!IsFullscreenWindow(fgHwnd))
            {
                lock (_boostLock)
                {
                    if (_boostedPid.HasValue && _boostedPid.Value != (int)pid)
                    {
                        return RestoreBoostedProcess();
                    }
                }
                return null;
            }

            using var proc = Process.GetProcessById((int)pid);
            string name = proc.ProcessName;
            if (ProtectedProcessNames.Contains(name) ||
                string.Equals(name, "explorer", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "SearchHost", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "ShellExperienceHost", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            lock (_boostLock)
            {
                if (_boostedPid == (int)pid)
                {
                    return null;
                }

                string? restoreMsg = RestoreBoostedProcessUnlocked();
                try
                {
                    ProcessPriorityClass prev = proc.PriorityClass;
                    if (prev < ProcessPriorityClass.High)
                    {
                        _originalPriority = prev;
                        _boostedPid = (int)pid;
                        proc.PriorityClass = ProcessPriorityClass.High;
                        return restoreMsg is null
                            ? $"Boosted fullscreen app '{name}' (PID {pid}) to High CPU priority."
                            : $"{restoreMsg} Boosted fullscreen app '{name}' (PID {pid}) to High CPU priority.";
                    }
                }
                catch
                {
                    _boostedPid = null;
                    _originalPriority = null;
                }
                return restoreMsg;
            }
        }
        catch
        {
            return null;
        }
    }

    public string? RestoreBoostedProcess()
    {
        lock (_boostLock)
        {
            return RestoreBoostedProcessUnlocked();
        }
    }

    private string? RestoreBoostedProcessUnlocked()
    {
        if (!_boostedPid.HasValue || !_originalPriority.HasValue)
        {
            _boostedPid = null;
            _originalPriority = null;
            return null;
        }

        int pid = _boostedPid.Value;
        ProcessPriorityClass orig = _originalPriority.Value;
        _boostedPid = null;
        _originalPriority = null;

        try
        {
            using var proc = Process.GetProcessById(pid);
            if (!proc.HasExited)
            {
                proc.PriorityClass = orig;
                return $"Restored '{proc.ProcessName}' (PID {pid}) CPU priority to {orig}.";
            }
        }
        catch
        {
            // Process already exited
        }
        return null;
    }

    public static bool IsForegroundFullscreen()
    {
        IntPtr hwnd = Win32Api.GetForegroundWindow();
        if (hwnd == IntPtr.Zero || !IsFullscreenWindow(hwnd)) return false;

        // The desktop itself also covers the whole monitor
        var cls = new StringBuilder(64);
        _ = Win32Api.GetClassNameW(hwnd, cls, cls.Capacity);
        return cls.ToString() is not ("Progman" or "WorkerW");
    }

    private static bool IsFullscreenWindow(IntPtr hwnd)
    {
        // With the taskbar auto-hidden, ordinary maximized windows cover the monitor too
        const long maximizedFrame = Win32Api.WS_MAXIMIZE | Win32Api.WS_CAPTION;
        if ((Win32Api.GetWindowLongPtrW(hwnd, Win32Api.GWL_STYLE) & maximizedFrame) == maximizedFrame)
        {
            return false;
        }

        if (!Win32Api.GetWindowRect(hwnd, out Win32Api.RECT rect))
        {
            return false;
        }

        IntPtr monitor = Win32Api.MonitorFromWindow(hwnd, Win32Api.MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero)
        {
            return false;
        }

        var mi = new Win32Api.MONITORINFO { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Win32Api.MONITORINFO>() };
        if (!Win32Api.GetMonitorInfoW(monitor, ref mi))
        {
            return false;
        }

        int winWidth = rect.Right - rect.Left;
        int winHeight = rect.Bottom - rect.Top;
        int monWidth = mi.rcMonitor.Right - mi.rcMonitor.Left;
        int monHeight = mi.rcMonitor.Bottom - mi.rcMonitor.Top;

        return winWidth >= monWidth - 2 && winHeight >= monHeight - 2;
    }

    private static string? TryGetProcessExecutablePath(Process process)
    {
        if (GetExecutablePath((uint)process.Id) is { } path) return path;

        try
        {
            return process.MainModule?.FileName;
        }
        catch
        {
            return null;
        }
    }

    public static string? GetExecutablePath(uint pid)
    {
        try
        {
            uint capacity = 1024;
            var sb = new StringBuilder((int)capacity);
            IntPtr hProc = Win32Api.OpenProcess(Win32Api.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc != IntPtr.Zero)
            {
                try
                {
                    if (Win32Api.QueryFullProcessImageNameW(hProc, 0, sb, ref capacity))
                    {
                        return sb.ToString();
                    }
                }
                finally
                {
                    Win32Api.CloseHandle(hProc);
                }
            }
        }
        catch
        {
            // Caller decides on a fallback
        }
        return null;
    }

    public static string NormalizeProcessName(string name)
    {
        string trimmed = name.Trim();
        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? trimmed[..^4]
            : trimmed;
    }
}
