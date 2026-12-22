# AGENTS.md — `Models/`

Guidance for working with configuration and session backup models in `GamingModeSwitcher.Models`.

## Files

- [AppConfig.cs](AppConfig.cs) — User settings (`AppConfig`), `AppEntry`, and `ServiceEntry`. Stored at `%LocalAppData%\GamingModeSwitcher\config.json`.
- [GamingSessionState.cs](GamingSessionState.cs) — Crash-recovery state (`GamingSessionState`), `ClosedAppRecord`, `RegistryBackup`, and `VisualEffectsBackup`. Stored at `%LocalAppData%\GamingModeSwitcher\active_state.json`.

## Rules & Conventions

- **Keep temp-path overloads:** Both `AppConfig` and `GamingSessionState` expose `LoadFrom(string path)`, `SaveTo(string path)`, and (`GamingSessionState.ClearFile(string path)`). `Program.RunSelfTest()` relies on these to test serialization in `%TEMP%` without touching `%LocalAppData%\GamingModeSwitcher\`.
- **Null-safe deserialization:** `LoadFrom` methods normalize nullable collections (`TargetApps`, `TargetServices`, `StoppedServices`, `ClosedApps`, `RegistryBackups`, `VisualEffectsBackup`) to non-null defaults so older or partially written JSON files do not throw `NullReferenceException`. Maintain backward compatibility when adding fields.
- **Default target safety:** In `AppConfig.CreateDefault()`, interactive communication/editor apps (`Discord`, `Telegram`, `Notion`, `Obsidian`, `Code`) and `WSearch` (Windows Search) intentionally default to `Enabled = false`, and `SuspendExplorerShell` defaults to `false`. Do not flip these to `true` by default.
- **UI & Manager wiring:** Any new property added to `AppConfig` must also be wired into:
  1. `UI\MainForm.cs` (`BuildOptimizationsTab`, `LoadConfigIntoControls`, `SaveControlsToConfig`)
  2. `Services\GamingModeManager.cs` (`EnableAsync` / `DisableAsync` / `TickForegroundBooster`)
- **Registry backup fidelity:** `RegistryBackup` distinguishes `Existed = true` vs `false` and `Kind` (`"DWord"` / `"String"`). Never drop `Existed` handling—restoring a key that did not previously exist means deleting the value, not writing `0`.
