using System.Diagnostics;
using System.Runtime.InteropServices;
using GamingModeSwitcher.Models;
using GamingModeSwitcher.Native;

namespace GamingModeSwitcher.Services;

public enum ServiceRuntimeState
{
    NotFound,
    Running,
    Stopped,
    Transitioning,
    AccessDenied
}

public sealed class ServiceControlService
{
    private static readonly HashSet<string> ProtectedServices = new(StringComparer.OrdinalIgnoreCase)
    {
        "Audiosrv", "AudioEndpointBuilder", "RpcSs", "DcomLaunch", "PlugPlay",
        "EventLog", "Winmgmt", "Schedule", "Dhcp", "Dnscache", "nsi", "Netman",
        "WlanSvc", "LanmanWorkstation", "BFE", "mpssvc", "WinDefend",
        "NVDisplay.ContainerLocalSystem", "NvContainerLocalSystem", "AMD External Events Utility",
        "XblAuthManager", "XblGameSave", "XboxGipSvc", "XboxNetApiSvc", "GamingServices"
    };

    public ServiceRuntimeState GetServiceState(string serviceName)
    {
        IntPtr scm = Win32Api.OpenSCManagerW(null, null, Win32Api.SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
        {
            return ServiceRuntimeState.AccessDenied;
        }

        try
        {
            IntPtr svc = Win32Api.OpenServiceW(scm, serviceName, Win32Api.SERVICE_QUERY_STATUS);
            if (svc == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                return err == 5 ? ServiceRuntimeState.AccessDenied : ServiceRuntimeState.NotFound;
            }

            try
            {
                if (!Win32Api.QueryServiceStatusEx(
                    svc,
                    Win32Api.SC_STATUS_PROCESS_INFO,
                    out Win32Api.SERVICE_STATUS_PROCESS ssp,
                    (uint)Marshal.SizeOf<Win32Api.SERVICE_STATUS_PROCESS>(),
                    out _))
                {
                    return ServiceRuntimeState.AccessDenied;
                }

                return ssp.dwCurrentState switch
                {
                    Win32Api.SERVICE_RUNNING => ServiceRuntimeState.Running,
                    Win32Api.SERVICE_STOPPED => ServiceRuntimeState.Stopped,
                    _ => ServiceRuntimeState.Transitioning
                };
            }
            finally
            {
                Win32Api.CloseServiceHandle(svc);
            }
        }
        finally
        {
            Win32Api.CloseServiceHandle(scm);
        }
    }

    public async Task<(List<string> StoppedServices, List<string> Logs)> StopConfiguredServicesAsync(
        IEnumerable<ServiceEntry> entries,
        CancellationToken ct = default)
    {
        var stopped = new List<string>();
        var logs = new List<string>();

        IntPtr scm = Win32Api.OpenSCManagerW(null, null, Win32Api.SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
        {
            logs.Add("Could not open Service Control Manager (admin rights required).");
            return (stopped, logs);
        }

        try
        {
            foreach (ServiceEntry entry in entries.Where(e => e.Enabled))
            {
                ct.ThrowIfCancellationRequested();

                if (ProtectedServices.Contains(entry.ServiceName))
                {
                    logs.Add($"Skipped protected service '{entry.ServiceName}'.");
                    continue;
                }

                IntPtr svc = Win32Api.OpenServiceW(
                    scm,
                    entry.ServiceName,
                    Win32Api.SERVICE_QUERY_STATUS | Win32Api.SERVICE_STOP);

                if (svc == IntPtr.Zero)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == 5)
                    {
                        logs.Add($"Skipped service '{entry.DisplayName}' ({entry.ServiceName}): access denied.");
                    }
                    continue;
                }

                try
                {
                    if (!TryQueryStatus(svc, out uint currentState))
                    {
                        continue;
                    }

                    if (currentState == Win32Api.SERVICE_STOPPED)
                    {
                        continue;
                    }

                    if (currentState == Win32Api.SERVICE_RUNNING)
                    {
                        if (!Win32Api.ControlService(svc, Win32Api.SERVICE_CONTROL_STOP, out _))
                        {
                            int err = Marshal.GetLastWin32Error();
                            logs.Add($"Could not stop '{entry.DisplayName}' ({entry.ServiceName}): Win32 error {err}.");
                            continue;
                        }

                        bool stoppedCleanly = await WaitForStateAsync(svc, Win32Api.SERVICE_STOPPED, TimeSpan.FromSeconds(5), ct);
                        if (stoppedCleanly)
                        {
                            stopped.Add(entry.ServiceName);
                            logs.Add($"Stopped service: {entry.DisplayName} ({entry.ServiceName}).");
                        }
                        else
                        {
                            // Still record if stop is pending so restore can ensure it returns cleanly
                            stopped.Add(entry.ServiceName);
                            logs.Add($"Stop requested for {entry.DisplayName} ({entry.ServiceName}) (still stopping).");
                        }
                    }
                }
                finally
                {
                    Win32Api.CloseServiceHandle(svc);
                }
            }
        }
        finally
        {
            Win32Api.CloseServiceHandle(scm);
        }

        return (stopped, logs);
    }

    public async Task<(int RestoredCount, List<string> Logs)> RestoreServicesAsync(
        IEnumerable<string> stoppedServices,
        CancellationToken ct = default)
    {
        int restored = 0;
        var logs = new List<string>();
        var list = stoppedServices.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count == 0)
        {
            return (0, logs);
        }

        IntPtr scm = Win32Api.OpenSCManagerW(null, null, Win32Api.SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
        {
            logs.Add("Could not open Service Control Manager to restore services.");
            return (0, logs);
        }

        try
        {
            foreach (string serviceName in list)
            {
                ct.ThrowIfCancellationRequested();

                IntPtr svc = Win32Api.OpenServiceW(
                    scm,
                    serviceName,
                    Win32Api.SERVICE_QUERY_STATUS | Win32Api.SERVICE_START);

                if (svc == IntPtr.Zero)
                {
                    logs.Add($"Could not open service '{serviceName}' to restart.");
                    continue;
                }

                try
                {
                    if (TryQueryStatus(svc, out uint currentState))
                    {
                        if (currentState == Win32Api.SERVICE_RUNNING)
                        {
                            restored++;
                            continue;
                        }

                        if (currentState == Win32Api.SERVICE_START_PENDING)
                        {
                            await WaitForStateAsync(svc, Win32Api.SERVICE_RUNNING, TimeSpan.FromSeconds(5), ct);
                            restored++;
                            continue;
                        }

                        if (currentState == Win32Api.SERVICE_STOP_PENDING)
                        {
                            await WaitForStateAsync(svc, Win32Api.SERVICE_STOPPED, TimeSpan.FromSeconds(15), ct);
                        }
                    }

                    bool started = Win32Api.StartServiceW(svc, 0, IntPtr.Zero);
                    if (!started)
                    {
                        int err = Marshal.GetLastWin32Error();
                        if (err == 1056) // ERROR_SERVICE_ALREADY_RUNNING (also returned during STOP_PENDING)
                        {
                            if (TryQueryStatus(svc, out uint recheck))
                            {
                                if (recheck == Win32Api.SERVICE_STOP_PENDING)
                                {
                                    await WaitForStateAsync(svc, Win32Api.SERVICE_STOPPED, TimeSpan.FromSeconds(15), ct);
                                    started = Win32Api.StartServiceW(svc, 0, IntPtr.Zero);
                                }
                                else if (recheck == Win32Api.SERVICE_RUNNING || recheck == Win32Api.SERVICE_START_PENDING)
                                {
                                    restored++;
                                    continue;
                                }
                            }
                        }

                        if (!started)
                        {
                            int finalErr = Marshal.GetLastWin32Error();
                            logs.Add($"Could not restart service '{serviceName}': Win32 error {finalErr}.");
                            continue;
                        }
                    }

                    await WaitForStateAsync(svc, Win32Api.SERVICE_RUNNING, TimeSpan.FromSeconds(5), ct);
                    restored++;
                    logs.Add($"Restarted service: {serviceName}.");

                    if (serviceName.Equals("WSearch", StringComparison.OrdinalIgnoreCase))
                    {
                        RefreshWindowsSearchHost(logs);
                    }
                }
                finally
                {
                    Win32Api.CloseServiceHandle(svc);
                }
            }
        }
        finally
        {
            Win32Api.CloseServiceHandle(scm);
        }

        return (restored, logs);
    }

    private static void RefreshWindowsSearchHost(List<string> logs)
    {
        try
        {
            Process[] searchHosts = Process.GetProcessesByName("SearchHost");
            if (searchHosts.Length == 0)
            {
                return;
            }

            foreach (Process p in searchHosts)
            {
                try
                {
                    if (!p.HasExited)
                    {
                        p.Kill();
                    }
                }
                catch
                {
                    // Ignore inaccessible or already exited host
                }
                finally
                {
                    p.Dispose();
                }
            }

            logs.Add("Refreshed Windows SearchHost so Start menu search reconnects to WSearch.");
        }
        catch
        {
            // Non-fatal
        }
    }

    private static bool TryQueryStatus(IntPtr svc, out uint currentState)
    {
        currentState = 0;
        if (!Win32Api.QueryServiceStatusEx(
            svc,
            Win32Api.SC_STATUS_PROCESS_INFO,
            out Win32Api.SERVICE_STATUS_PROCESS ssp,
            (uint)Marshal.SizeOf<Win32Api.SERVICE_STATUS_PROCESS>(),
            out _))
        {
            return false;
        }
        currentState = ssp.dwCurrentState;
        return true;
    }

    private static async Task<bool> WaitForStateAsync(IntPtr svc, uint desiredState, TimeSpan timeout, CancellationToken ct)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (TryQueryStatus(svc, out uint state) && state == desiredState)
            {
                return true;
            }
            await Task.Delay(150, ct);
        }
        return TryQueryStatus(svc, out uint finalState) && finalState == desiredState;
    }
}
