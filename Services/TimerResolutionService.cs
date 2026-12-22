using GamingModeSwitcher.Native;

namespace GamingModeSwitcher.Services;

public sealed class TimerResolutionService : IDisposable
{
    private const uint DesiredNtResolution100Ns = 5000; // 0.5 ms
    private bool _ntActive;
    private bool _winmmActive;

    public bool IsBoosted => _ntActive || _winmmActive;

    public double CurrentResolutionMs
    {
        get
        {
            if (Win32Api.NtQueryTimerResolution(out _, out _, out uint current) == 0 && current > 0)
            {
                return current / 10000.0;
            }
            return 15.625;
        }
    }

    public (bool Success, double ResolutionMs, string Message) EnableHighResolution()
    {
        if (!_winmmActive)
        {
            _winmmActive = Win32Api.timeBeginPeriod(1) == 0;
        }

        if (!_ntActive)
        {
            int status = Win32Api.NtSetTimerResolution(DesiredNtResolution100Ns, true, out uint current);
            if (status == 0)
            {
                _ntActive = true;
                double ms = current / 10000.0;
                return (true, ms, $"Timer resolution boosted to {ms:0.##} ms.");
            }
        }

        double curMs = CurrentResolutionMs;
        return (_winmmActive || _ntActive, curMs, $"Timer resolution active at {curMs:0.##} ms.");
    }

    public string DisableHighResolution()
    {
        if (_ntActive)
        {
            _ = Win32Api.NtSetTimerResolution(DesiredNtResolution100Ns, false, out _);
            _ntActive = false;
        }

        if (_winmmActive)
        {
            _ = Win32Api.timeEndPeriod(1);
            _winmmActive = false;
        }

        double curMs = CurrentResolutionMs;
        return $"Restored Windows timer resolution (now {curMs:0.##} ms).";
    }

    public void Dispose()
    {
        if (IsBoosted)
        {
            _ = DisableHighResolution();
        }
    }
}
