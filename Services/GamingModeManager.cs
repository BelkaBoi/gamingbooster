using GamingModeSwitcher.Models;

namespace GamingModeSwitcher.Services;

public sealed class GamingModeManager : IDisposable
{
    private readonly SemaphoreSlim _transitionLock = new(1, 1);

    public AppConfig Config { get; private set; }
    public GamingSessionState State { get; private set; }

    public PowerPlanService PowerPlans { get; } = new();
    public ServiceControlService Services { get; } = new();
    public ProcessControlService Processes { get; } = new();
    public MemoryOptimizerService Memory { get; } = new();
    public VisualsAndGpuService VisualsAndGpu { get; } = new();
    public TimerResolutionService TimerResolution { get; } = new();
    public SystemMonitorService Monitor { get; }

    public bool IsActive => State.IsActive;
    public bool IsTransitioning { get; private set; }

    public event Action<string>? LogMessage;
    public event Action<bool>? StateChanged;

    public GamingModeManager()
    {
        Config = AppConfig.Load();
        State = GamingSessionState.Load();
        Monitor = new SystemMonitorService(PowerPlans, TimerResolution);

        if (State.IsActive)
        {
            EmitLog("Recovered an active Gaming Mode session from disk.");
            if (Config.BoostTimerResolution)
            {
                var (_, _, msg) = TimerResolution.EnableHighResolution();
                EmitLog(msg);
            }
        }
    }

    public void ReloadConfig()
    {
        Config = AppConfig.Load();
    }

    public void SaveConfig()
    {
        Config.Save();
    }

    public async Task ToggleAsync(CancellationToken ct = default)
    {
        if (IsActive)
        {
            await DisableAsync(ct);
        }
        else
        {
            await EnableAsync(ct);
        }
    }

    public async Task EnableAsync(CancellationToken ct = default)
    {
        await _transitionLock.WaitAsync(ct);
        try
        {
            if (State.IsActive)
            {
                EmitLog("Gaming Mode is already active.");
                return;
            }

            IsTransitioning = true;
            EmitLog("=== Enabling Gaming Mode ===");

            var session = new GamingSessionState
            {
                IsActive = true,
                EnabledAtUtc = DateTime.UtcNow,
                RamFreeBeforeBytes = Memory.GetAvailablePhysicalBytes()
            };
            session.Save();
            // Publish now: if a later step throws, Disable can still restore and a second Enable cannot overwrite the backup
            State = session;
            // Now rather than at the end: the dock has to collect tray icons before Explorer is suspended
            StateChanged?.Invoke(true);

            if (!PrivilegeHelper.IsAdministrator())
            {
                EmitLog("Warning: Running without Administrator rights. Service stops, standby purge, and HKLM tweaks may be skipped.");
            }

            // 1. Power plan
            if (Config.OptimizePowerPlan)
            {
                var (ok, prevGuid, activeName, msg) = await Task.Run(() => PowerPlans.SwitchToGamingPlan(), ct);
                if (ok)
                {
                    session.PreviousPowerSchemeGuid = prevGuid;
                    session.ActiveGamingPowerSchemeName = activeName;
                    session.Save();
                }
                EmitLog(msg);
            }

            // 2. Timer resolution
            if (Config.BoostTimerResolution)
            {
                var (_, _, msg) = TimerResolution.EnableHighResolution();
                EmitLog(msg);
            }

            // 3. GPU / Visuals / Notifications / Foreground priority
            if (Config.OptimizeGpuAndVisuals || Config.SuppressNotifications || Config.OptimizeForegroundPriority)
            {
                var logs = await Task.Run(() => VisualsAndGpu.ApplyOptimizations(
                    session,
                    Config.OptimizeGpuAndVisuals,
                    Config.SuppressNotifications,
                    Config.OptimizeForegroundPriority), ct);
                session.Save();
                foreach (string line in logs) EmitLog(line);
            }

            // 4a. Close configured background apps
            if (Config.CloseAndRelaunchBackgroundApps)
            {
                var (closedApps, logs) = await Processes.CloseConfiguredAppsAsync(Config.TargetApps, ct);
                session.ClosedApps = closedApps;
                session.Save();
                foreach (string line in logs) EmitLog(line);
            }

            // 4b. Optionally suspend Desktop Shell (explorer.exe) independently of background apps toggle
            if (Config.SuspendExplorerShell)
            {
                var (explorerSuspended, expLogs) = await Processes.StopExplorerShellAsync(session, VisualsAndGpu, ct);
                session.ExplorerWasSuspended = explorerSuspended;
                session.Save();
                foreach (string line in expLogs) EmitLog(line);
            }

            // 5. Stop non-essential Windows services
            if (Config.PauseNonEssentialServices)
            {
                var (stoppedServices, logs) = await Services.StopConfiguredServicesAsync(Config.TargetServices, ct);
                session.StoppedServices = stoppedServices;
                session.Save();
                foreach (string line in logs) EmitLog(line);
            }

            // 6. Trim working sets & purge standby list
            if (Config.TrimAndPurgeMemory)
            {
                var memResult = await Task.Run(() => Memory.OptimizeMemory(purgeStandbyList: true), ct);
                session.RamFreeAfterBytes = memResult.FreeAfterBytes;
                session.RamFreedByTrimBytes = memResult.FreeAfterBytes > session.RamFreeBeforeBytes
                    ? memResult.FreeAfterBytes - session.RamFreeBeforeBytes
                    : memResult.FreedBytes;
                session.Save();

                double freedMb = session.RamFreedByTrimBytes / (1024.0 * 1024.0);
                EmitLog($"Memory optimized: trimmed {memResult.TrimmedProcesses} processes{(memResult.StandbyPurged ? " + purged standby list" : "")}, total RAM freed: +{freedMb:0} MB.");
            }
            else
            {
                session.RamFreeAfterBytes = Memory.GetAvailablePhysicalBytes();
                session.Save();
            }

            EmitLog("=== Gaming Mode ACTIVE ===");
            StateChanged?.Invoke(true);
        }
        finally
        {
            IsTransitioning = false;
            _transitionLock.Release();
        }
    }

    public async Task DisableAsync(CancellationToken ct = default)
    {
        await _transitionLock.WaitAsync(ct);
        try
        {
            if (!State.IsActive)
            {
                EmitLog("Gaming Mode is already off.");
                return;
            }

            IsTransitioning = true;
            EmitLog("=== Disabling Gaming Mode & Restoring PC ===");

            // 1. Restore any boosted fullscreen game priority
            string? priorityMsg = Processes.RestoreBoostedProcess();
            if (!string.IsNullOrEmpty(priorityMsg))
            {
                EmitLog(priorityMsg);
            }

            // 2. Restore timer resolution
            if (TimerResolution.IsBoosted)
            {
                EmitLog(TimerResolution.DisableHighResolution());
            }

            // 3. Restore Power Plan
            if (!string.IsNullOrWhiteSpace(State.PreviousPowerSchemeGuid))
            {
                var (_, msg) = await Task.Run(() => PowerPlans.RestorePowerPlan(State.PreviousPowerSchemeGuid), ct);
                EmitLog(msg);
            }

            // 4. Restore Visuals / GPU / Notifications / Registry
            var visLogs = await Task.Run(() => VisualsAndGpu.RestoreAll(State), ct);
            foreach (string line in visLogs) EmitLog(line);

            // 5. Restart stopped Windows services
            if (State.StoppedServices.Count > 0)
            {
                var (_, svcLogs) = await Services.RestoreServicesAsync(State.StoppedServices, ct);
                foreach (string line in svcLogs) EmitLog(line);
            }

            // 6. Relaunch closed apps (and explorer if it is not running)
            var (_, appLogs) = await Processes.RestoreClosedAppsAsync(State.ClosedApps, ct);
            foreach (string line in appLogs) EmitLog(line);

            State = new GamingSessionState { IsActive = false };
            GamingSessionState.Clear();

            EmitLog("=== PC Fully Restored to Normal Mode ===");
            StateChanged?.Invoke(false);
        }
        finally
        {
            IsTransitioning = false;
            _transitionLock.Release();
        }
    }

    public async Task<MemoryOptimizeResult> TrimRamNowAsync(CancellationToken ct = default)
    {
        var result = await Task.Run(() => Memory.OptimizeMemory(purgeStandbyList: true), ct);
        double freedMb = result.FreedBytes / (1024.0 * 1024.0);
        EmitLog($"Manual RAM trim: trimmed {result.TrimmedProcesses} processes{(result.StandbyPurged ? " + purged standby list" : "")}, freed +{freedMb:0} MB.");
        return result;
    }

    /// <summary>Returns the MB of VRAM freed, or null when it could not be done or measured.</summary>
    public async Task<double?> ClearVramAsync()
    {
        try
        {
            double? freed = await Task.Run(async () =>
            {
                double? before = SystemMonitorService.ReadVramUsedMb();
                _ = MemoryOptimizerService.ClearVram();
                await Task.Delay(1000); // the usage counter lags behind the release
                return before - SystemMonitorService.ReadVramUsedMb();
            });
            if (freed is { } mb) freed = Math.Max(0, mb);
            EmitLog(freed is null ? "VRAM clear ran, but VRAM usage could not be read." : $"VRAM clear: freed {freed:0} MB (idle data moved to RAM).");
            return freed;
        }
        catch (Exception ex)
        {
            EmitLog($"VRAM clear failed: {ex.Message}");
            return null;
        }
    }

    public void TickForegroundBooster()
    {
        if (!State.IsActive || !Config.OptimizeForegroundPriority)
        {
            return;
        }

        string? msg = Processes.TickFullscreenGameBooster();
        if (!string.IsNullOrEmpty(msg))
        {
            EmitLog(msg);
        }
    }

    private void EmitLog(string message)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        LogMessage?.Invoke(line);
    }

    public void Dispose()
    {
        TimerResolution.Dispose();
        _transitionLock.Dispose();
    }
}
