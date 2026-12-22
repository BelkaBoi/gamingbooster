# AGENTS.md — GamingModeSwitcher (`GamingBooster`)

Guide for AI coding agents working in this repository.

## Project Overview

`GamingModeSwitcher` is a native Windows 10/11 desktop and system-tray utility built on **.NET 10 WinForms** (`net10.0-windows`) with **zero external NuGet dependencies** (`NuGet.Config` clears package sources). It applies reversible system optimizations for gaming (power plan, memory trim/standby purge, background services, background apps, GPU/Game DVR/visual tweaks, notifications, timer resolution, foreground CPU priority, and optional `explorer.exe` suspension) and restores the exact prior state on disable or after an unexpected reboot/crash.

## Build, Run, and Verification

> **Offline / Zero-NuGet setup:** [NuGet.Config](NuGet.Config) clears all package sources. Build from the workspace root:

```powershell
dotnet build -c Release
```

- **Sandboxed / offline environments:** If `%AppData%\NuGet\NuGet.Config` is inaccessible, run `dotnet build -c Release --no-restore` (when `obj/` is already restored).
- **Locked Release binary:** If `GamingModeSwitcher.exe` is currently running in the system tray, building `-c Release` will fail to overwrite `bin\Release\net10.0-windows\GamingModeSwitcher.exe`. Build `-c Debug` for compile checks or close the running tray instance first.
- **Non-destructive verification (safe to run anytime):**
  ```powershell
  dotnet run --no-build -c Release -- --self-test --no-elevate
  ```
  `--self-test` exercises `AppConfig` and `GamingSessionState` JSON roundtrips in a temp folder, power plan enumeration, read-only service/process inspection, telemetry/timer sampling, and `MainForm` construction (`enableSystemIntegration: false`) without mutating system state.
- **Read-only status check:** `--status` prints `GamingModeActive`, active `PowerPlan`, `AvailableRamGB`, `StoppedServicesRecorded`, and `ClosedAppsRecorded`.
- **Host-mutating CLI flags (do NOT run unless testing live system changes):** `--enable`, `--disable`, `--toggle`, `--minimized`, `--no-elevate`.

## Architecture & Module Map

- [Program.cs](Program.cs) — Entry point, CLI argument parsing, single-instance `Mutex` (`Local\GamingModeSwitcher_SingleInstance_Mutex`), Named Pipe IPC (`GamingModeSwitcher_IPC_Pipe`), UAC auto-elevation (`--no-elevate` opt-out), headless CLI execution, and WinForms startup.
- [Models/](Models/AGENTS.md) — `AppConfig` and `GamingSessionState` JSON persistence in `%LocalAppData%\GamingModeSwitcher\`.
- [Native/](Native/AGENTS.md) — Centralized Win32 P/Invoke declarations, structs, and constants (`Win32Api`).
- [Services/](Services/AGENTS.md) — `GamingModeManager` orchestrator, subsystem services, telemetry, and elevation/de-elevation helpers.
- [UI/](UI/AGENTS.md) — Dark-themed WinForms dashboard, custom controls, dialogs, system tray integration, and global hotkey (`Ctrl + Alt + G` by default).

## Critical Invariants (Do Not Break)

1. **Crash-safe state persistence before/during mutation:** `GamingModeManager.EnableAsync` creates and saves `GamingSessionState` (`active_state.json`) immediately and re-saves after each subsystem step. Never clear `active_state.json` until `DisableAsync` completes restoration.
2. **Never launch restored user apps elevated:** The main process auto-elevates for SCM/HKLM/memory privileges, so relaunching `explorer.exe` and closed user apps **must** go through `PrivilegeHelper.StartExplorerNonElevated` / `PrivilegeHelper.StartAsDesktopUser` to avoid inheriting Admin tokens.
3. **Respect protected lists:** Never bypass `ProcessControlService.ProtectedProcessNames` or `ServiceControlService.ProtectedServices` (audio, GPU, Xbox/GamePass, Defender, core OS, networking, and `GamingModeSwitcher` itself).
4. **Zero NuGet dependencies:** Do not add `<PackageReference>` items without explicit user approval; use .NET BCL and `Native\Win32Api.cs`.
5. **Preserve path-parameterized testability:** Keep `LoadFrom(string)` / `SaveTo(string)` / `ClearFile(string)` on models and `enableSystemIntegration: false` on `MainForm` working so `--self-test` remains non-destructive.
