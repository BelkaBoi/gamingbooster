# AGENTS.md — `Services/`

Guidance for the orchestration and system-control layer in `GamingModeSwitcher.Services`.

## Files

- [GamingModeManager.cs](GamingModeManager.cs) — Top-level stateful coordinator (`EnableAsync`, `DisableAsync`, `ToggleAsync`, `TrimRamNowAsync`, `TickForegroundBooster`) and crash-recovery loader.
- [PrivilegeHelper.cs](PrivilegeHelper.cs) — Admin detection, UAC `runas` relaunch, token privilege adjustment, and de-elevated launch (`StartAsDesktopUser`, `StartExplorerNonElevated`).
- [PowerPlanService.cs](PowerPlanService.cs) — Enumerates/switches power schemes via `powrprof.dll` with `powercfg.exe` fallback; prefers Ultimate Performance (duplicating from template GUID `e9a42b02-d5df-448d-aa00-03f14749eb61` if missing) then High Performance (`8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c`).
- [ServiceControlService.cs](ServiceControlService.cs) — Stops/restarts configured Windows services via SCM (`advapi32.dll`).
- [ProcessControlService.cs](ProcessControlService.cs) — Enumerates running user apps, gracefully closes/kills configured apps, suspends/restarts `explorer.exe`, and boosts fullscreen foreground games to `High` CPU priority.
- [MemoryOptimizerService.cs](MemoryOptimizerService.cs) — Trims non-protected process working sets (`EmptyWorkingSet`) and purges memory lists (`NtSetSystemInformation` with `SystemMemoryListInformation`).
- [VisualsAndGpuService.cs](VisualsAndGpuService.cs) — Applies/restores backed-up registry tweaks (`AutoGameModeEnabled`, `GameDVR_Enabled`, `AppCaptureEnabled`, `EnableTransparency`, `NOC_GLOBAL_SETTING_TOASTS_ENABLED`, `Win32PrioritySeparation`) and `SystemParametersInfo` visual flags.
- [TimerResolutionService.cs](TimerResolutionService.cs) — Requests `0.5 ms` (`NtSetTimerResolution`) + `1 ms` (`timeBeginPeriod`) and releases them cleanly on disable/dispose.
- [UpdateService.cs](UpdateService.cs) — Self-update from the `builds` branch, which `.github/workflows/build.yml` publishes on every push to `main`. Local builds have build number 0 and never update.
- [SystemMonitorService.cs](SystemMonitorService.cs) — Samples CPU (`GetSystemTimes`), RAM (`GlobalMemoryStatusEx`), GPU/VRAM (one `PerformanceCounterCategory.ReadCategory` per sample), active power plan, and timer resolution.

## Rules & Conventions

- **Transition serialization & order:** `GamingModeManager` guards transitions with `_transitionLock` (`SemaphoreSlim(1, 1)`) and `IsTransitioning`. Keep `EnableAsync` and `DisableAsync` ordered safely:
  - **Enable:** Power plan -> Timer resolution -> Visuals/GPU/Notifications/Priority -> Close apps -> Optional `explorer.exe` suspension -> Stop services -> Memory trim/standby purge.
  - **Disable:** Restore boosted foreground process -> Release timer resolution -> Restore power plan -> Restore registry/visuals -> Restart stopped services -> Start `explorer.exe` (if no shell window exists) *before* relaunching closed apps.
- **Incremental backup invariant:** Persist `GamingSessionState` (`session.Save()`) after each mutating step in `EnableAsync`, and check `alreadyBackedUp` in `VisualsAndGpuService.SetAndBackupDword` so the original pre-gaming value is never overwritten during an active session.
- **De-elevation on restore:** Never use plain elevated `Process.Start` directly for `explorer.exe` or user apps when running as Admin. Use `PrivilegeHelper.StartExplorerNonElevated` / `StartAsDesktopUser` (duplicates non-elevated desktop token from shell/desktop processes, falling back to `runas.exe /trustlevel:0x20000`).
- **Protected targets:**
  - `ProcessControlService.ProtectedProcessNames` guards OS, security, audio, GPU driver, and `GamingModeSwitcher` processes from closing, priority changes, and working-set trimming (`MemoryOptimizerService` checks this set too).
  - `ServiceControlService.ProtectedServices` guards audio, RPC/DCOM, networking, Defender, GPU containers, and Xbox/GamingServices.
- **Windows 11 SearchHost quirk:** When restarting `WSearch` or `explorer.exe`, kill `SearchHost` so Start menu search reconnects cleanly.
- **Service stop-pending edge case:** When restarting services, handle `Win32` error `1056` (`ERROR_SERVICE_ALREADY_RUNNING`) by checking for `SERVICE_STOP_PENDING`, waiting up to 15s for `SERVICE_STOPPED`, and retrying `StartServiceW`.
- **Resource disposal:** `GamingModeManager.Dispose()` must dispose `TimerResolution` (releasing timer resolution boost), and `_transitionLock`. All `Process` instances retrieved via `Process.GetProcesses*` must be disposed.
