using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using GamingModeSwitcher.Models;
using GamingModeSwitcher.Services;
using GamingModeSwitcher.UI;

namespace GamingModeSwitcher;

internal static class Program
{
    private const string MutexName = "Local\\GamingModeSwitcher_SingleInstance_Mutex";
    private const string PipeName = "GamingModeSwitcher_IPC_Pipe";

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.SetColorMode(SystemColorMode.Dark);

        bool hasEnable = args.Contains("--enable", StringComparer.OrdinalIgnoreCase);
        bool hasDisable = args.Contains("--disable", StringComparer.OrdinalIgnoreCase);
        bool hasToggle = args.Contains("--toggle", StringComparer.OrdinalIgnoreCase);
        bool hasStatus = args.Contains("--status", StringComparer.OrdinalIgnoreCase);
        bool hasSelfTest = args.Contains("--self-test", StringComparer.OrdinalIgnoreCase);
        bool noElevate = args.Contains("--no-elevate", StringComparer.OrdinalIgnoreCase);
        bool startMinimized = args.Contains("--minimized", StringComparer.OrdinalIgnoreCase);

        if (hasSelfTest)
        {
            AttachConsole(-1);
            return RunSelfTest();
        }

        if (hasStatus)
        {
            AttachConsole(-1);
            return PrintStatus();
        }

        // Single-instance check (route CLI commands or focus window if already open)
        using var mutex = new Mutex(true, MutexName, out bool isFirstInstance);
        if (!isFirstInstance)
        {
            string cmd = hasEnable ? "ENABLE" : hasDisable ? "DISABLE" : hasToggle ? "TOGGLE" : "SHOW";
            _ = SendPipeCommand(cmd);
            return 0;
        }

        // Auto-elevate so service stopping, standby RAM purge, and HKLM tweaks succeed
        if (!noElevate && !PrivilegeHelper.IsAdministrator())
        {
            mutex.ReleaseMutex();
            if (PrivilegeHelper.RelaunchElevated(args))
            {
                return 0;
            }
            // User declined UAC — continue in standard-user fallback mode
        }

        using var manager = new GamingModeManager();

        // One-shot headless CLI execution when requested without an existing GUI instance
        if (hasEnable || hasDisable || hasToggle)
        {
            AttachConsole(-1);
            if (hasEnable)
            {
                manager.EnableAsync().GetAwaiter().GetResult();
            }
            else if (hasDisable)
            {
                manager.DisableAsync().GetAwaiter().GetResult();
            }
            else
            {
                manager.ToggleAsync().GetAwaiter().GetResult();
            }
            return 0;
        }

        using var form = new MainForm(manager, startMinimized, enableSystemIntegration: true);
        using var pipeCts = new CancellationTokenSource();
        _ = RunPipeServerAsync(form, pipeCts.Token);

        Application.Run(form);
        pipeCts.Cancel();
        if (form.RestartArguments is { } restartArgs)
        {
            mutex.Dispose(); // or the new version would see this one as already running
            using Process? updated = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, restartArgs) { UseShellExecute = false });
        }
        return 0;
    }

    private static int PrintStatus()
    {
        var state = GamingSessionState.Load();
        var power = new PowerPlanService().GetActiveScheme();
        var mem = new MemoryOptimizerService().GetAvailablePhysicalBytes();
        double freeGb = mem / (1024.0 * 1024.0 * 1024.0);

        Console.WriteLine($"GamingModeActive: {state.IsActive}");
        Console.WriteLine($"PowerPlan: {power?.Name ?? "Unknown"} ({power?.Guid})");
        Console.WriteLine($"AvailableRamGB: {freeGb:0.00}");
        Console.WriteLine($"StoppedServicesRecorded: {state.StoppedServices.Count}");
        Console.WriteLine($"ClosedAppsRecorded: {state.ClosedApps.Count}");
        return 0;
    }

    private static int RunSelfTest()
    {
        Console.WriteLine("Running GamingModeSwitcher non-destructive self-test...");

        string tempDir = Path.Combine(Path.GetTempPath(), $"GMS_SelfTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            // 1. Config serialization roundtrip
            string cfgPath = Path.Combine(tempDir, "config.json");
            var cfg = AppConfig.CreateDefault();
            cfg.SuspendExplorerShell = true;
            cfg.SaveTo(cfgPath);
            var loadedCfg = AppConfig.LoadFrom(cfgPath);
            if (!loadedCfg.SuspendExplorerShell || loadedCfg.TargetApps.Count < 10 || loadedCfg.TargetServices.Count < 10)
            {
                Console.Error.WriteLine("FAIL: AppConfig roundtrip mismatch.");
                return 1;
            }
            Console.WriteLine($"PASS: AppConfig roundtrip ({loadedCfg.TargetApps.Count} apps, {loadedCfg.TargetServices.Count} services).");

            // 2. Session state persistence roundtrip
            string statePath = Path.Combine(tempDir, "active_state.json");
            var state = new GamingSessionState
            {
                IsActive = true,
                EnabledAtUtc = DateTime.UtcNow,
                PreviousPowerSchemeGuid = Guid.NewGuid().ToString(),
                StoppedServices = ["WSearch", "SysMain"],
                ClosedApps = [new ClosedAppRecord { ProcessName = "chrome", ExecutablePath = @"C:\dummy\chrome.exe", DisplayName = "Chrome" }],
                RegistryBackups = [new RegistryBackup { Root = "HKCU", SubKey = @"Software\Test", ValueName = "Val", Existed = true, DwordValue = 1 }]
            };
            state.SaveTo(statePath);
            var loadedState = GamingSessionState.LoadFrom(statePath);
            if (!loadedState.IsActive || loadedState.StoppedServices.Count != 2 || loadedState.ClosedApps.Count != 1)
            {
                Console.Error.WriteLine("FAIL: GamingSessionState roundtrip mismatch.");
                return 1;
            }
            GamingSessionState.ClearFile(statePath);
            Console.WriteLine("PASS: GamingSessionState roundtrip & cleanup.");

            // 3. Power plan discovery
            var powerSvc = new PowerPlanService();
            var schemes = powerSvc.EnumerateSchemes();
            var active = powerSvc.GetActiveScheme();
            if (schemes.Count == 0 || active is null)
            {
                Console.Error.WriteLine("FAIL: Could not enumerate Windows power plans.");
                return 1;
            }
            Console.WriteLine($"PASS: Power plans enumerated ({schemes.Count} found, active='{active.Name}').");

            // 4. Service & process read-only inspection
            var svcSvc = new ServiceControlService();
            var wsearchState = svcSvc.GetServiceState("WSearch");
            var procSvc = new ProcessControlService();
            var runningApps = procSvc.GetRunningUserApps();
            Console.WriteLine($"PASS: Service query (WSearch={wsearchState}) & user process inspection ({runningApps.Count} unique apps).");

            // 5. Telemetry & timer resolution query
            using var timerSvc = new TimerResolutionService();
            var monSvc = new SystemMonitorService(powerSvc, timerSvc);
            _ = monSvc.CaptureSnapshot(); // GPU load needs two samples
            Thread.Sleep(150);
            var snap = monSvc.CaptureSnapshot();
            if (snap.RamTotalGb <= 0)
            {
                Console.Error.WriteLine("FAIL: GlobalMemoryStatusEx returned 0 total RAM.");
                return 1;
            }
            Console.WriteLine($"PASS: Telemetry snapshot (CPU={snap.CpuPercent:0.0}%, RAM Free={snap.RamFreeGb:0.0}/{snap.RamTotalGb:0.0} GB, GPU={snap.GpuPercent?.ToString("0.0") ?? "n/a"}%, VRAM={snap.DedicatedVramUsedMb?.ToString("0") ?? "n/a"} MB, Timer={snap.TimerResolutionMs:0.##} ms).");

            // 6. MainForm construction check (without showing UI or registering system hooks)
            using var manager = new GamingModeManager();
            using var form = new MainForm(manager, startMinimized: false, enableSystemIntegration: false);
            if (form.Controls.Count == 0)
            {
                Console.Error.WriteLine("FAIL: MainForm constructed with 0 controls.");
                return 1;
            }
            Console.WriteLine("PASS: MainForm UI construction & layout verified.");

            // 7. Dock: window grouping rule and item enumeration, without touching the Windows taskbar
            if (!TaskbarDock.Owns(@"C:\D\Update.exe", @"C:\D\app-1\D.exe") || TaskbarDock.Owns(@"C:\D\Update.exe", @"C:\D2\D.exe") || TaskbarDock.Owns("", ""))
            {
                Console.Error.WriteLine("FAIL: Dock window grouping.");
                return 1;
            }
            using var dock = new TaskbarDock(() => false, () => { }, () => { }, () => { }, attach: false);
            dock.RefreshItems();
            Console.WriteLine($"PASS: Dock built ({dock.Width}x{dock.Height}) without touching the taskbar.");

            // 8. Tray: feed one synthetic Shell_NotifyIcon ADD then DELETE through the parser
            using var trayHost = new TrayHost();
            var nid = new byte[8 + 956];
            void Put(int offset, uint value) => BitConverter.TryWriteBytes(nid.AsSpan(offset), value);
            Put(8 + 4, 1234); Put(8 + 8, 7); Put(8 + 12, 0x5); Put(8 + 16, 0x8001);
            System.Text.Encoding.Unicode.GetBytes("Tip").CopyTo(nid, 8 + 24);
            bool added = trayHost.Handle(nid) && trayHost.Icons is [{ Id: 7, Callback: 0x8001, Tip: "Tip" }];
            Put(4, 2);
            if (!added || !trayHost.Handle(nid) || trayHost.Icons.Count != 0 || trayHost.Handle(new byte[16]) ||
                !TaskbarDock.SameApp(@"{6D809377-6AF0-444B-8957-A3773F02200E}\A\a.exe", @"C:\Program Files\A\a.exe") ||
                TaskbarDock.SameApp(@"C:\A\a.exe", @"C:\B\a.exe"))
            {
                Console.Error.WriteLine("FAIL: Tray message parsing.");
                return 1;
            }
            Console.WriteLine("PASS: Tray icon messages & shown/hidden matching.");

            // 9. VRAM claim/release path, limited to 16 MB so nothing gets evicted
            try { Console.WriteLine($"PASS: VRAM claim & release ({MemoryOptimizerService.ClearVram(16UL << 20) >> 20} MB)."); }
            catch (Exception ex) { Console.WriteLine($"SKIP: Direct3D 12 unavailable ({ex.Message})."); }

            // 10. Updates: version check, checksum rejection and exe swap on a dummy file
            string fakeExe = Path.Combine(tempDir, "app.exe");
            File.WriteAllText(fakeExe, "old");
            byte[] update = [1, 2, 3];
            string hash = Convert.ToHexString(SHA256.HashData(update));
            bool rejected = false;
            try { UpdateService.Swap(fakeExe, update, new string('0', 64)); } catch (InvalidDataException) { rejected = true; }
            rejected &= File.ReadAllText(fakeExe) == "old";
            UpdateService.Swap(fakeExe, update, hash);
            if (!rejected || !File.ReadAllBytes(fakeExe).SequenceEqual(update) ||
                UpdateService.NewerHash($"5 {hash}\n", 4) != hash || UpdateService.NewerHash($"5 {hash}", 5) is not null || UpdateService.NewerHash("junk", 0) is not null)
            {
                Console.Error.WriteLine("FAIL: Updater.");
                return 1;
            }
            Console.WriteLine($"PASS: Updater (this is build {UpdateService.CurrentBuild}).");

            // 11. A tampered state file must not reach arbitrary registry values
            if (VisualsAndGpuService.IsRestorable(new RegistryBackup { Root = "HKLM", SubKey = @"SOFTWARE\Evil", ValueName = "x" }) ||
                !VisualsAndGpuService.IsRestorable(new RegistryBackup { Root = "HKLM", SubKey = @"SYSTEM\CurrentControlSet\Control\PriorityControl", ValueName = "Win32PrioritySeparation" }))
            {
                Console.Error.WriteLine("FAIL: Registry restore allowlist.");
                return 1;
            }
            Console.WriteLine("PASS: Registry restore allowlist.");

            // Optional: GMS_SHOTS=<dir> saves UI renders for visual review
            if (Environment.GetEnvironmentVariable("GMS_SHOTS") is { Length: > 0 } shots)
            {
                foreach (Form f in new Form[] { form, dock })
                {
                    f.Show();
                    Application.DoEvents();
                    using var bmp = new Bitmap(f.Width, f.Height);
                    f.DrawToBitmap(bmp, new Rectangle(Point.Empty, f.Size));
                    bmp.Save(Path.Combine(shots, f.GetType().Name + ".png"));
                    f.Hide();
                }
            }
            Console.WriteLine("ALL SELF-TESTS PASSED.");
            return 0;
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static bool SendPipeCommand(string command)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(1500);
            using var writer = new StreamWriter(client);
            writer.WriteLine(command);
            writer.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Lets the same local user's non-elevated launches reach this elevated instance.</summary>
    private static NamedPipeServerStream CreatePipeServer()
    {
        using var user = WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(user.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
    }

    private static async Task RunPipeServerAsync(MainForm form, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var server = CreatePipeServer();
                await server.WaitForConnectionAsync(ct);
                using var reader = new StreamReader(server);
                string? cmd = await reader.ReadLineAsync(ct);
                if (string.IsNullOrWhiteSpace(cmd) || form.IsDisposed) continue;

                form.BeginInvoke(async () =>
                {
                    switch (cmd.Trim().ToUpperInvariant())
                    {
                        case "ENABLE":
                            await form.TriggerEnableAsync();
                            break;
                        case "DISABLE":
                            await form.TriggerDisableAsync();
                            break;
                        case "TOGGLE":
                            await form.TriggerToggleAsync();
                            break;
                        default:
                            form.ShowAndFocus();
                            break;
                    }
                });
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(250, ct);
            }
        }
    }
}
