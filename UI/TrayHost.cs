using System.Runtime.InteropServices;
using GamingModeSwitcher.Native;
using GamingModeSwitcher.Services;

namespace GamingModeSwitcher.UI;

internal sealed class TrayIcon
{
    public IntPtr Window;
    public uint Id;
    public Guid Guid;
    public uint Callback;
    public uint Version;
    public bool Hidden;
    public string Tip = string.Empty;
    public string Exe = string.Empty;
    public Bitmap? Image;

    /// <summary>Reports a mouse message to the owning app the way the Windows tray does.</summary>
    public void Send(uint mouseMessage)
    {
        if (Callback == 0) return;
        _ = Win32Api.GetWindowThreadProcessId(Window, out uint pid);
        _ = Win32Api.AllowSetForegroundWindow(pid);
        Post(mouseMessage);
        if (Version >= 3 && mouseMessage == Win32Api.WM_LBUTTONUP) Post(Win32Api.NIN_SELECT);
        if (Version >= 3 && mouseMessage == Win32Api.WM_RBUTTONUP) Post(Win32Api.WM_CONTEXTMENU);
    }

    private void Post(uint message)
    {
        Point p = Cursor.Position;
        (IntPtr w, IntPtr l) = Version >= 4
            ? ((p.Y << 16) | (p.X & 0xFFFF), (IntPtr)(int)((Id << 16) | message))
            : ((IntPtr)Id, (IntPtr)message);
        _ = Win32Api.PostMessageW(Window, Callback, w, l);
    }
}

/// <summary>
/// Receives Shell_NotifyIcon traffic by keeping a hidden "Shell_TrayWnd" above Explorer's, and passes
/// everything on, so the Windows taskbar is already complete when the dock is turned off.
/// </summary>
internal sealed class TrayHost : IDisposable
{
    private const string ClassName = "Shell_TrayWnd";
    private const int NidOffset = 8;           // SHELLTRAYDATA: signature, message, NOTIFYICONDATA (32-bit layout)
    private const int MinLength = NidOffset + 288;

    // Volume, network and battery: the dock draws its own
    private static readonly HashSet<Guid> SystemIcons =
    [
        new("7820ae73-23e3-4229-82c1-e41cb67d5b9c"),
        new("7820ae74-23e3-4229-82c1-e41cb67d5b9c"),
        new("7820ae75-23e3-4229-82c1-e41cb67d5b9c")
    ];

    private readonly Win32Api.WndProc _wndProc; // must outlive the window class
    private IntPtr _hwnd;

    public List<TrayIcon> Icons { get; } = [];

    public TrayHost() => _wndProc = WndProc;

    /// <summary>Keeps the host first in z-order, which is what FindWindow (and so Shell_NotifyIcon) goes by.</summary>
    public void Tick()
    {
        // While Explorer is suspended the host steps aside, so a restarting Explorer finds no other tray.
        // Known icons are kept and stay clickable.
        if (Win32Api.FindShellTray() == IntPtr.Zero)
        {
            DestroyWindow();
            return;
        }

        if (!Win32Api.IsWindow(_hwnd))
        {
            CreateWindow();
        }
        else if (Win32Api.FindWindowW(ClassName, null) != _hwnd)
        {
            _ = Win32Api.SetWindowPos(_hwnd, Win32Api.HWND_TOPMOST, 0, 0, 0, 0,
                Win32Api.SWP_NOSIZE | Win32Api.SWP_NOMOVE | Win32Api.SWP_NOACTIVATE);
        }
    }

    private void CreateWindow()
    {
        DestroyWindow();
        IntPtr instance = Win32Api.GetModuleHandleW(null);
        var wc = new Win32Api.WNDCLASSW { lpfnWndProc = _wndProc, hInstance = instance, lpszClassName = ClassName };
        _ = Win32Api.RegisterClassW(ref wc);
        _hwnd = Win32Api.CreateWindowExW(
            (uint)(Win32Api.WS_EX_TOPMOST | Win32Api.WS_EX_TOOLWINDOW | Win32Api.WS_EX_NOACTIVATE),
            ClassName, null, Win32Api.WS_POPUP, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero) return;

        // We run elevated; without this, icons from normal apps would be blocked
        _ = Win32Api.ChangeWindowMessageFilterEx(_hwnd, Win32Api.WM_COPYDATA, Win32Api.MSGFLT_ALLOW, IntPtr.Zero);

        // Asks every app to register its icon again
        _ = Win32Api.SendNotifyMessageW(Win32Api.HWND_BROADCAST, Win32Api.RegisterWindowMessageW("TaskbarCreated"), IntPtr.Zero, IntPtr.Zero);
    }

    private void DestroyWindow()
    {
        if (_hwnd == IntPtr.Zero) return;
        _ = Win32Api.DestroyWindow(_hwnd);
        _ = Win32Api.UnregisterClassW(ClassName, Win32Api.GetModuleHandleW(null));
        _hwnd = IntPtr.Zero;
    }

    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr w, IntPtr l)
    {
        if (msg == Win32Api.WM_COPYDATA)
        {
            bool handled = false;
            try
            {
                var cds = Marshal.PtrToStructure<Win32Api.COPYDATASTRUCT>(l);
                if (cds.dwData == 1 && cds.cbData is >= MinLength and < 65536)
                {
                    var data = new byte[cds.cbData];
                    Marshal.Copy(cds.lpData, data, 0, data.Length);
                    handled = Handle(data);
                }
            }
            catch
            {
                // A malformed message must not take the app down; Explorer still gets it below
            }

            _ = Win32Api.SendMessageTimeoutW(Win32Api.FindShellTray(), msg, w, l, Win32Api.SMTO_ABORTIFHUNG, 1000, out IntPtr result);
            return handled ? 1 : result;
        }

        if (msg is Win32Api.WM_COMMAND or >= Win32Api.WM_USER)
        {
            _ = Win32Api.PostMessageW(Win32Api.FindShellTray(), msg, w, l);
        }
        return Win32Api.DefWindowProcW(hwnd, msg, w, l);
    }

    /// <summary>Applies one Shell_NotifyIcon message. Returns false when it is not one we track.</summary>
    internal bool Handle(byte[] data)
    {
        if (data.Length < MinLength) return false;
        uint U32(int offset) => BitConverter.ToUInt32(data, NidOffset + offset);

        uint message = BitConverter.ToUInt32(data, 4);
        var window = (IntPtr)(int)U32(4);
        uint id = U32(8), flags = U32(12);
        Guid guid = (flags & Win32Api.NIF_GUID) != 0 && data.Length >= NidOffset + 952
            ? new Guid(data.AsSpan(NidOffset + 936, 16))
            : Guid.Empty;
        if (SystemIcons.Contains(guid)) return false;

        TrayIcon? icon = Icons.Find(i => guid != Guid.Empty ? i.Guid == guid : i.Window == window && i.Id == id);
        switch (message)
        {
            case Win32Api.NIM_DELETE:
                return icon is not null && Icons.Remove(icon);

            case Win32Api.NIM_SETVERSION:
                if (icon is null || data.Length < NidOffset + 804) return false;
                icon.Version = U32(800);
                return true;

            // An unknown icon in MODIFY belongs to an app that ignored TaskbarCreated
            case Win32Api.NIM_ADD or Win32Api.NIM_MODIFY:
                if (icon is null)
                {
                    _ = Win32Api.GetWindowThreadProcessId(window, out uint pid);
                    icon = new TrayIcon { Guid = guid, Exe = ProcessControlService.GetExecutablePath(pid) ?? string.Empty };
                    Icons.Add(icon);
                }
                icon.Window = window;
                icon.Id = id;
                if ((flags & Win32Api.NIF_MESSAGE) != 0) icon.Callback = U32(16);
                if ((flags & Win32Api.NIF_TIP) != 0)
                {
                    icon.Tip = MemoryMarshal.Cast<byte, char>(data.AsSpan(NidOffset + 24, 256)).ToString().Split('\0')[0];
                }
                if ((flags & Win32Api.NIF_STATE) != 0 && (U32(284) & Win32Api.NIS_HIDDEN) != 0)
                {
                    icon.Hidden = (U32(280) & Win32Api.NIS_HIDDEN) != 0;
                }
                if ((flags & Win32Api.NIF_ICON) != 0)
                {
                    // The old bitmap may still be on screen in the open menu, so it is left to the GC
                    var handle = (IntPtr)(int)U32(20);
                    try { icon.Image = handle == IntPtr.Zero ? null : Icon.FromHandle(handle).ToBitmap(); }
                    catch { icon.Image = null; }
                }
                return true;

            default:
                return false;
        }
    }

    public void Dispose()
    {
        DestroyWindow();
        Icons.Clear();
    }
}
