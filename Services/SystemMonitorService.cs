using System.Diagnostics;
using System.Runtime.InteropServices;
using GamingModeSwitcher.Native;

namespace GamingModeSwitcher.Services;

public sealed record SystemTelemetrySnapshot(
    double CpuPercent,
    double RamUsedGb,
    double RamTotalGb,
    double RamFreeGb,
    uint RamLoadPercent,
    double? GpuPercent,
    double? DedicatedVramUsedMb,
    string PowerPlanName,
    double TimerResolutionMs);

public sealed class SystemMonitorService
{
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasCpuBaseline;

    private Dictionary<string, CounterSample> _prevGpu = [];
    private bool _gpuUnsupported;

    private readonly PowerPlanService _powerPlanService;
    private readonly TimerResolutionService _timerService;

    public SystemMonitorService(PowerPlanService powerPlanService, TimerResolutionService timerService)
    {
        _powerPlanService = powerPlanService;
        _timerService = timerService;
        _ = SampleCpuPercent();
    }

    public SystemTelemetrySnapshot CaptureSnapshot()
    {
        double cpu = SampleCpuPercent();
        var (usedGb, totalGb, freeGb, loadPct) = SampleMemory();
        var (gpuPct, vramMb) = SampleGpu();
        string planName = _powerPlanService.GetActiveScheme()?.Name ?? "Unknown";
        double timerMs = _timerService.CurrentResolutionMs;

        return new SystemTelemetrySnapshot(
            cpu,
            usedGb,
            totalGb,
            freeGb,
            loadPct,
            gpuPct,
            vramMb,
            planName,
            timerMs);
    }

    private double SampleCpuPercent()
    {
        if (!Win32Api.GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
        {
            return 0;
        }

        ulong idle = idleFt.ToUInt64();
        ulong kernel = kernelFt.ToUInt64();
        ulong user = userFt.ToUInt64();

        if (!_hasCpuBaseline)
        {
            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;
            _hasCpuBaseline = true;
            return 0;
        }

        ulong idleDelta = idle - _prevIdle;
        ulong kernelDelta = kernel - _prevKernel;
        ulong userDelta = user - _prevUser;

        _prevIdle = idle;
        _prevKernel = kernel;
        _prevUser = user;

        ulong total = kernelDelta + userDelta;
        if (total == 0)
        {
            return 0;
        }

        double busy = total > idleDelta ? (total - idleDelta) : 0;
        return Math.Clamp((busy / total) * 100.0, 0.0, 100.0);
    }

    private static (double UsedGb, double TotalGb, double FreeGb, uint LoadPct) SampleMemory()
    {
        var mem = new Win32Api.MEMORYSTATUSEX
        {
            dwLength = (uint)Marshal.SizeOf<Win32Api.MEMORYSTATUSEX>()
        };
        if (!Win32Api.GlobalMemoryStatusEx(ref mem))
        {
            return (0, 0, 0, 0);
        }

        const double gb = 1024.0 * 1024.0 * 1024.0;
        double total = mem.ullTotalPhys / gb;
        double free = mem.ullAvailPhys / gb;
        double used = Math.Max(0, total - free);
        return (used, total, free, mem.dwMemoryLoad);
    }

    private (double? GpuPercent, double? DedicatedVramMb) SampleGpu()
    {
        if (_gpuUnsupported)
        {
            return (null, null);
        }

        try
        {
            var current = new Dictionary<string, CounterSample>();
            double sum = 0;
            foreach (InstanceData d in ReadCounter("GPU Engine", "Utilization Percentage"))
            {
                if (!d.InstanceName.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase) &&
                    !d.InstanceName.Contains("engtype_Graphics", StringComparison.OrdinalIgnoreCase)) continue;

                current[d.InstanceName] = d.Sample;
                if (_prevGpu.TryGetValue(d.InstanceName, out CounterSample prev))
                {
                    sum += CounterSample.Calculate(prev, d.Sample);
                }
            }
            double? gpuPct = _prevGpu.Count > 0 && current.Count > 0 ? Math.Clamp(sum, 0.0, 100.0) : null;
            _prevGpu = current;

            return (gpuPct, ReadVramUsedMb());
        }
        catch
        {
            _gpuUnsupported = true;
            return (null, null);
        }
    }

    public static double? ReadVramUsedMb()
    {
        double bytes = 0;
        foreach (InstanceData d in ReadCounter("GPU Adapter Memory", "Dedicated Usage")) bytes += d.RawValue;
        return bytes > 0 ? bytes / (1024.0 * 1024.0) : null;
    }

    private static System.Collections.ICollection ReadCounter(string category, string counter) =>
        new PerformanceCounterCategory(category).ReadCategory()[counter]?.Values ?? Array.Empty<InstanceData>();

}
