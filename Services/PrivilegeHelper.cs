using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using GamingModeSwitcher.Native;

namespace GamingModeSwitcher.Services;

public static class PrivilegeHelper
{
    public static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static bool RelaunchElevated(string[] args)
    {
        try
        {
            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exePath))
            {
                return false;
            }

            string argLine = string.Join(" ", args.Select(QuoteArg));
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = argLine,
                UseShellExecute = true,
                Verb = "runas"
            };
            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool EnablePrivilege(string privilegeName)
    {
        IntPtr tokenHandle = IntPtr.Zero;
        try
        {
            using var current = Process.GetCurrentProcess();
            if (!Win32Api.OpenProcessToken(current.Handle, Win32Api.TOKEN_ADJUST_PRIVILEGES | Win32Api.TOKEN_QUERY, out tokenHandle))
            {
                return false;
            }

            if (!Win32Api.LookupPrivilegeValueW(null, privilegeName, out Win32Api.LUID luid))
            {
                return false;
            }

            var tp = new Win32Api.TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Privileges = new Win32Api.LUID_AND_ATTRIBUTES
                {
                    Luid = luid,
                    Attributes = Win32Api.SE_PRIVILEGE_ENABLED
                }
            };

            if (!Win32Api.AdjustTokenPrivileges(tokenHandle, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero))
            {
                return false;
            }

            return Marshal.GetLastWin32Error() == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (tokenHandle != IntPtr.Zero)
            {
                Win32Api.CloseHandle(tokenHandle);
            }
        }
    }

    /// <summary>
    /// Launches an executable under the desktop shell's non-elevated user token when available,
    /// falling back to runas /trustlevel. Fails rather than starting the app elevated.
    /// </summary>
    public static bool StartAsDesktopUser(string executablePath, string? workingDirectory = null, string? arguments = null)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            return false;
        }

        string? workDir = !string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory)
            ? workingDirectory
            : Path.GetDirectoryName(executablePath);

        if (IsAdministrator())
        {
            if (TryStartWithNonElevatedUserToken(executablePath, workDir, arguments))
            {
                return true;
            }

            // Never fall through to a plain start: the app would inherit our admin token
            return TryStartWithRunAsMediumTrust(executablePath, workDir, arguments);
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = executablePath,
                Arguments = arguments ?? string.Empty,
                WorkingDirectory = workDir ?? string.Empty,
                UseShellExecute = true
            };
            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Restarts explorer.exe strictly non-elevated (Medium Integrity) so Windows 11 SearchHost,
    /// Start menu indexing, and shell-launched apps do not inherit Admin elevation.
    /// </summary>
    public static bool StartExplorerNonElevated(string explorerPath)
    {
        if (string.IsNullOrWhiteSpace(explorerPath) || !File.Exists(explorerPath))
        {
            return false;
        }

        string? workDir = Path.GetDirectoryName(explorerPath);

        if (IsAdministrator())
        {
            if (TryStartWithNonElevatedUserToken(explorerPath, workDir))
            {
                return true;
            }

            if (TryStartWithRunAsMediumTrust(explorerPath, workDir))
            {
                return true;
            }
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = explorerPath,
                WorkingDirectory = workDir ?? string.Empty,
                UseShellExecute = false
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryStartWithRunAsMediumTrust(string executablePath, string? workDir, string? arguments = null)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "runas.exe"),
                Arguments = string.IsNullOrEmpty(arguments)
                    ? $"/trustlevel:0x20000 \"{executablePath}\""
                    : $"/trustlevel:0x20000 \"\\\"{executablePath}\\\" {arguments.Replace("\"", "\\\"")}\"",
                WorkingDirectory = workDir ?? string.Empty,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using Process? p = Process.Start(psi);
            return p is not null;
        }
        catch
        {
            return false;
        }
    }

    private static uint FindNonElevatedDesktopPid()
    {
        IntPtr shellHwnd = Win32Api.GetShellWindow();
        if (shellHwnd != IntPtr.Zero)
        {
            _ = Win32Api.GetWindowThreadProcessId(shellHwnd, out uint shellPid);
            if (shellPid != 0)
            {
                return shellPid;
            }
        }

        int currentSessionId;
        try
        {
            currentSessionId = Process.GetCurrentProcess().SessionId;
        }
        catch
        {
            return 0;
        }

        string[] candidates = ["sihost", "taskhostw", "ctfmon"];
        foreach (string procName in candidates)
        {
            foreach (Process p in Process.GetProcessesByName(procName))
            {
                try
                {
                    if (p.SessionId == currentSessionId && !p.HasExited)
                    {
                        return (uint)p.Id;
                    }
                }
                catch
                {
                    // Ignore protected/exited
                }
                finally
                {
                    p.Dispose();
                }
            }
        }

        return 0;
    }

    private static bool TryStartWithNonElevatedUserToken(string executablePath, string? workDir, string? arguments = null)
    {
        IntPtr shellProcess = IntPtr.Zero;
        IntPtr shellToken = IntPtr.Zero;
        IntPtr primaryToken = IntPtr.Zero;

        try
        {
            uint desktopPid = FindNonElevatedDesktopPid();
            if (desktopPid == 0)
            {
                return false;
            }

            EnablePrivilege("SeIncreaseQuotaPrivilege");
            EnablePrivilege("SeAssignPrimaryTokenPrivilege");

            shellProcess = Win32Api.OpenProcess(Win32Api.PROCESS_QUERY_INFORMATION, false, desktopPid);
            if (shellProcess == IntPtr.Zero)
            {
                return false;
            }

            if (!Win32Api.OpenProcessToken(shellProcess, Win32Api.TOKEN_DUPLICATE, out shellToken))
            {
                return false;
            }

            const uint desiredAccess =
                Win32Api.TOKEN_QUERY |
                Win32Api.TOKEN_ASSIGN_PRIMARY |
                Win32Api.TOKEN_DUPLICATE |
                Win32Api.TOKEN_ADJUST_DEFAULT |
                Win32Api.TOKEN_ADJUST_SESSIONID;

            // SecurityImpersonation = 2, TokenPrimary = 1
            if (!Win32Api.DuplicateTokenEx(shellToken, desiredAccess, IntPtr.Zero, 2, 1, out primaryToken))
            {
                return false;
            }

            var si = new Win32Api.STARTUPINFOW
            {
                cb = (uint)Marshal.SizeOf<Win32Api.STARTUPINFOW>(),
                lpDesktop = @"winsta0\default"
            };

            bool ok = Win32Api.CreateProcessWithTokenW(
                primaryToken,
                0,
                executablePath,
                $"\"{executablePath}\" {arguments}".TrimEnd(),
                0,
                IntPtr.Zero,
                workDir,
                ref si,
                out Win32Api.PROCESS_INFORMATION pi);

            if (ok)
            {
                if (pi.hThread != IntPtr.Zero) Win32Api.CloseHandle(pi.hThread);
                if (pi.hProcess != IntPtr.Zero) Win32Api.CloseHandle(pi.hProcess);
                return true;
            }

            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (primaryToken != IntPtr.Zero) Win32Api.CloseHandle(primaryToken);
            if (shellToken != IntPtr.Zero) Win32Api.CloseHandle(shellToken);
            if (shellProcess != IntPtr.Zero) Win32Api.CloseHandle(shellProcess);
        }
    }

    private static string QuoteArg(string arg)
    {
        if (string.IsNullOrEmpty(arg)) return "\"\"";
        return arg.Contains(' ') || arg.Contains('"')
            ? "\"" + arg.Replace("\"", "\\\"") + "\""
            : arg;
    }
}
