# Gaming Mode Switcher

A native Windows 10/11 desktop & system tray utility (.NET 10 WinForms, zero external NuGet dependencies) that turns your PC into a dedicated gaming machine when enabled — freeing RAM, CPU, and GPU overhead — and cleanly restores everything back to normal when disabled.

## What It Does When Enabled (and Restores When Disabled)

| Subsystem | When Gaming Mode Turns ON | When Gaming Mode Turns OFF |
| --- | --- | --- |
| **Power Plan** | Saves current plan GUID and switches to **Ultimate Performance** (or duplicates/falls back to **High Performance**). | Switches back to your exact previous power plan GUID. |
| **RAM & Standby Cache** | Trims working sets across non-critical processes and purges Windows standby/modified memory lists via `NtSetSystemInformation`. | Memory naturally repopulates as restored apps launch. |
| **Background Services** | Stops only currently running checked non-essential services (`WSearch`, `SysMain`, `DiagTrack`, `wuauserv`, `UsoSvc`, `BITS`, `Spooler`, etc.). Audio, GPU, Xbox/GamePass, and network services are protected. | Restarts **only** the exact services that were running and stopped by Gaming Mode. |
| **Background Apps** | Gracefully closes checked apps (browsers, OneDrive, Spotify, Teams, Wallpaper Engine, etc.) so tabs/state are preserved, deduplicating multi-process apps by executable path. | Relaunches closed apps **de-elevated** as your desktop user (never as Admin). |
| **GPU & Visuals** | Enables Windows Game Mode (`AutoGameModeEnabled=1`), disables Game DVR background capture, disables UI transparency, and disables desktop animations & drop shadows. | Restores every exact prior registry value (or deletes created keys) and restores prior `SystemParametersInfo` visual flags. |
| **Notifications** | Suppresses Windows toast notifications (Do Not Disturb). | Restores previous toast notification state. |
| **CPU & Timer** | Boosts Windows timer resolution to `0.5 ms`–`1 ms`, tunes `Win32PrioritySeparation` (`0x26`), and automatically elevates fullscreen foreground game windows to `High` CPU priority. | Releases timer resolution, restores `Win32PrioritySeparation`, and reverts boosted process priority. |
| **Desktop Shell (Optional)** | Off by default. Can optionally suspend `explorer.exe` for maximum RAM/CPU savings. | Always starts `explorer.exe` if no desktop is running, before relaunching apps. |

## Usage

- **Install:** Download `GamingModeSwitcher.exe` from [Releases](https://github.com/BelkaBoi/gamingbooster/releases/latest) and run it. It is the whole app in one file and needs the [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0).
- **Updates:** Every push to `main` is built and self-tested by GitHub Actions. The app checks at startup and hourly, verifies the checksum, replaces its own exe and restarts. It never updates while Gaming Mode is on. Local builds do not update themselves.
- **Global Hotkey:** Press `Ctrl + Alt + G` anytime (even while in a game or minimized to the system tray) to toggle Gaming Mode.
- **System Tray:** Closing the window minimizes to the tray by default; right-click the tray icon to Toggle, Open Dashboard, Trim RAM Now, or Restore & Exit.

- **Dock (optional, off by default):** Turn on *Replace Windows taskbar with slide-up dock*. It runs only while Gaming Mode is on; move the cursor to the bottom edge of the primary screen. Left-click opens, switches or minimizes; middle-click opens a new window; right-click shows windows and quick settings. Tray icons sit on the right, following your Windows "always show" choices; the arrow opens the hidden ones. It stays hidden over fullscreen games. Turning Gaming Mode off brings the Windows taskbar back.

- **Clear VRAM:** Briefly claims most of the GPU's memory so Windows moves idle apps' data to RAM, then releases it. A running game may stutter for a moment.

### CLI Flags
- `--enable` — Enable Gaming Mode (routes to running tray instance if open, otherwise applies headless).
- `--disable` — Disable Gaming Mode and restore everything.
- `--toggle` — Toggle Gaming Mode.
- `--status` — Print current Gaming Mode status, active power plan, and free RAM.
- `--minimized` — Start directly in the system tray.
- `--no-elevate` — Run without prompting for UAC elevation (limited to HKCU/user-level tweaks).
- `--self-test` — Run non-destructive verification checks without mutating system state.

## Crash-Safe State & Config Paths

All configuration and active session backups are stored in `%LocalAppData%\GamingModeSwitcher\`:
- `config.json` — Your enabled optimizations, custom background apps list, and services list.
- `active_state.json` — Incremental backup of your previous power scheme, registry values, visual flags, stopped services, and closed app paths. If your PC reboots or the app closes unexpectedly while Gaming Mode is active, launching the app again recovers the session so one click restores everything.

## Building from Source

```powershell
dotnet build -c Release
```
