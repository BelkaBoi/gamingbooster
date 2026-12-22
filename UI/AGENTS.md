# AGENTS.md — `UI/`

Guidance for the Windows Forms UI layer in `GamingModeSwitcher.UI`.

## Files

- [MainForm.cs](MainForm.cs) — Main dashboard window, hero status/toggle header, 4 live telemetry cards, 4 tabs (`Optimizations`, `Background Apps`, `Services`, `Activity Log`), system tray `NotifyIcon` & context menu, global hotkey (`WM_HOTKEY`), and lifecycle handling.
- [DarkTheme.cs](DarkTheme.cs) — Color palette, DWM immersive dark title bar helper (`EnableDarkTitleBar`), dynamic GDI tray icon generator (`CreateTrayIcon`), `RoundedCardPanel`, `ToggleSwitch`, `HeaderlessTabControl`, and `HeroToggleButton`.
- [TaskbarDock.cs](TaskbarDock.cs) — `TaskbarDock` (slide-up dock) and `NativeTaskbar` (hides/restores the Windows taskbar; the original auto-hide state is kept in `%LocalAppData%\GamingModeSwitcher\taskbar_state` until restored).
- [TrayHost.cs](TrayHost.cs) — Receives `Shell_NotifyIcon` messages for the dock and forwards them to Explorer. It owns a second `Shell_TrayWnd`, so use `Win32Api.FindShellTray()` to find Explorer's.
- [AddRunningAppDialog.cs](AddRunningAppDialog.cs) — Contains `AddRunningAppDialog` (filterable running-process picker) and `TextPromptDialog` (generic 2-field modal prompt used for custom apps and services).

## Rules & Conventions

- **Headless / self-test safety (`enableSystemIntegration`):** `MainForm(GamingModeManager manager, bool startMinimized = false, bool enableSystemIntegration = true)` must remain safe to construct with `enableSystemIntegration: false` (skips `NotifyIcon`, polling timers, and `RegisterHotKey`) because `Program.RunSelfTest()` constructs and disposes `MainForm` without running an application message loop.
- **Suppress change events during programmatic refresh:** Wrap control/list population in `_suppressChecks = true ... false` inside `LoadConfigIntoControls()`, `RefreshAppsList()`, and `RefreshServicesList()` so `CheckedChanged` / `ItemChecked` handlers do not fire redundant `SaveConfig()` writes.
- **UI thread marshaling:** Events from `GamingModeManager` (`LogMessage`, `StateChanged`) and IPC pipe commands (`Program.RunPipeServerAsync`) can arrive from background threads. Always check `IsDisposed` and marshal via `InvokeRequired` / `BeginInvoke`.
- **Explorer-suspended close behavior:** In `OnFormClosing`, if `MinimizeToTrayOnClose` is enabled while `State.ExplorerWasSuspended` is `true`, minimize to the taskbar (`WindowState = FormWindowState.Minimized`) instead of calling `Hide()`—otherwise the app becomes unreachable when the system tray is gone.
- **Tray icon recovery:** Keep the `TaskbarCreated` message check in `WndProc` so `_trayIcon` re-registers automatically after `explorer.exe` restarts.
- **GDI & native handle cleanup:** Dispose `_standbyIcon`, `_activeIcon`, `_trayIcon`, timers, `_dock` (restores the Windows taskbar), and unregister the global hotkey in `CleanupResources()`. Keep `Win32Api.DestroyIcon(hIcon)` in `DarkTheme.CreateTrayIcon` after cloning the `Icon`.
- **Designer attribute on custom properties:** Custom control properties on `RoundedCardPanel` and `HeroToggleButton` use `[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]` to avoid WinForms analyzer/serialization warnings.
