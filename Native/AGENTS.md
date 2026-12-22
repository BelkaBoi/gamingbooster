# AGENTS.md — `Native/`

Guidance for Win32 interop in `GamingModeSwitcher.Native`.

## Files

- [Win32Api.cs](Win32Api.cs) — `internal static class Win32Api` containing all P/Invoke signatures, structs, and constants (`kernel32.dll`, `psapi.dll`, `ntdll.dll`, `winmm.dll`, `powrprof.dll`, `advapi32.dll`, `user32.dll`, `dwmapi.dll`).

## Rules & Conventions

- **Centralize P/Invoke here:** Add all new native structs, constants, and `[DllImport]` methods in `Win32Api` rather than scattering them across `Services/` or `UI/`. (Note: `Program.cs` currently declares `AttachConsole`; avoid adding further inline P/Invoke outside `Native/`.)
- **Use Unicode (`W`) entry points & explicit `CharSet`:** Prefer `*W` Win32 functions with `CharSet = CharSet.Unicode` for string parameters/structs (`MONITORINFO`, `STARTUPINFOW`, `OpenSCManagerW`, `OpenServiceW`, `StartServiceW`, `LookupPrivilegeValueW`, `CreateProcessWithTokenW`, `QueryFullProcessImageNameW`, `FindWindowW`, `RegisterWindowMessageW`, `PowerReadFriendlyName`).
- **Preserve `SetLastError = true`:** Keep `SetLastError = true` on APIs where callers inspect `Marshal.GetLastWin32Error()` (e.g., `AdjustTokenPrivileges`, `OpenServiceW`, `ControlService`, `StartServiceW`).
- **Handle & memory ownership:** Every native handle or buffer returned through `Win32Api` must be freed in a `finally` block by its caller:
  - Process/token/thread handles -> `CloseHandle`
  - Service/SCM handles -> `CloseServiceHandle`
  - `PowerGetActiveScheme` `Guid*` -> `LocalFree`
  - GDI `Bitmap.GetHicon()` -> `DestroyIcon`
  - `Marshal.AllocHGlobal` -> `Marshal.FreeHGlobal`
- **Boolean marshaling:** Keep `[return: MarshalAs(UnmanagedType.Bool)]` on Win32 `BOOL` returns so 4-byte Win32 `BOOL` values marshal accurately.
- **No external packages:** Do not replace `Win32Api` with third-party P/Invoke NuGet packages (e.g., CsWin32 / Vanara); the project is intentionally dependency-free.
