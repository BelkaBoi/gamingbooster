using System.Drawing.Drawing2D;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using GamingModeSwitcher.Models;
using GamingModeSwitcher.Native;
using GamingModeSwitcher.Services;
using Microsoft.Win32;

namespace GamingModeSwitcher.UI;

/// <summary>Hides/restores the Windows taskbar. The original auto-hide state is kept on disk so a crash can be undone.</summary>
internal static class NativeTaskbar
{
    private static string StatePath => Path.Combine(AppConfig.AppDataDirectory, "taskbar_state");

    public static bool IsReplaced => File.Exists(StatePath);

    public static bool IsVisible => Win32Api.IsWindowVisible(Win32Api.FindShellTray());

    public static void Hide()
    {
        IntPtr tray = Win32Api.FindShellTray();
        if (tray == IntPtr.Zero) return;

        // First hide only: Explorer remembers auto-hide, and later app bar messages would go through the tray host
        if (!IsReplaced)
        {
            var data = NewData(tray);
            Directory.CreateDirectory(AppConfig.AppDataDirectory);
            File.WriteAllText(StatePath, Win32Api.SHAppBarMessage(Win32Api.ABM_GETSTATE, ref data).ToString());

            // Auto-hide releases the work area so maximized windows use the full screen
            data.lParam = Win32Api.ABS_AUTOHIDE;
            _ = Win32Api.SHAppBarMessage(Win32Api.ABM_SETSTATE, ref data);
        }
        SetVisible(false);
    }

    public static void Restore()
    {
        IntPtr tray = Win32Api.FindShellTray();
        if (tray == IntPtr.Zero || !File.Exists(StatePath)) return;

        var data = NewData(tray);
        _ = int.TryParse(File.ReadAllText(StatePath), out int original);
        data.lParam = original;
        _ = Win32Api.SHAppBarMessage(Win32Api.ABM_SETSTATE, ref data);
        SetVisible(true);
        File.Delete(StatePath);
    }

    private static void SetVisible(bool visible)
    {
        int cmd = visible ? Win32Api.SW_SHOWNA : Win32Api.SW_HIDE;
        _ = Win32Api.ShowWindowAsync(Win32Api.FindShellTray(), cmd);

        IntPtr secondary = IntPtr.Zero;
        while ((secondary = Win32Api.FindWindowExW(IntPtr.Zero, secondary, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
        {
            _ = Win32Api.ShowWindowAsync(secondary, cmd);
        }
    }

    private static Win32Api.APPBARDATA NewData(IntPtr tray) => new()
    {
        cbSize = (uint)Marshal.SizeOf<Win32Api.APPBARDATA>(),
        hWnd = tray
    };
}

/// <summary>
/// macOS-style dock. While hidden it has no visible window (so it never overlays a game);
/// the only idle cost is one cursor check per poll tick.
/// ponytail: primary monitor only, one instance per screen if multi-monitor docks are wanted.
/// </summary>
internal sealed class TaskbarDock : Form
{
    private enum Kind { Start, App, Gaming, More, Tray, Quick, Clock }

    private sealed class Item
    {
        public Kind Kind = Kind.App;
        public string Name = string.Empty;
        public string Exe = string.Empty;
        public string Args = string.Empty;
        public string Link = string.Empty;
        public string IconPath = string.Empty;
        public int IconIndex;
        public readonly List<IntPtr> Windows = [];
        public TrayIcon? Tray;
        public Rectangle Bounds;
    }

    private const int PollMs = 120;
    private const int HideAfterTicks = 4;
    private const int RefreshEveryTicks = 8;
    private const int SlideMs = 170;

    private static readonly string PinsDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
    private static readonly string ExplorerPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    private readonly Func<bool> _isGaming;
    private readonly Action _toggleGaming;
    private readonly Action _openDashboard;
    private readonly Action _turnOff;

    private readonly System.Windows.Forms.Timer _poll = new() { Interval = PollMs };
    private readonly System.Windows.Forms.Timer _slide = new() { Interval = 15 };
    private readonly ToolTip _tip = new() { InitialDelay = 250 };
    private readonly Dictionary<string, Bitmap?> _icons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Font _clockFont = new("Segoe UI Semibold", 10f);
    private readonly Font _dateFont = new("Segoe UI", 8f);
    private readonly Font _glyphFont = new("Segoe MDL2 Assets", 11f);
    private readonly TrayHost _tray = new();
    private List<string> _promoted = [];
    private string _networkGlyph = string.Empty;
    private bool _showHidden;

    private List<Item> _pins = [];
    private DateTime _pinsStamp;
    private List<Item> _items = [];
    private Item? _hover;
    private ContextMenuStrip? _menu;
    private bool _shown;
    private int _ticks;
    private int _awayTicks;
    private long _slideStart;
    private int _slideFrom;

    public TaskbarDock(Func<bool> isGaming, Action toggleGaming, Action openDashboard, Action turnOff, bool attach = true)
    {
        _isGaming = isGaming;
        _toggleGaming = toggleGaming;
        _openDashboard = openDashboard;
        _turnOff = turnOff;

        Text = AccessibleName = "Gaming Mode Dock";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = DarkTheme.BgCard;
        DoubleBuffered = true;

        _poll.Tick += (_, _) => Poll();
        _slide.Tick += (_, _) => SlideStep();

        if (attach)
        {
            _ = Handle;
            NativeTaskbar.Hide();
            _poll.Start();
        }
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= (int)(Win32Api.WS_EX_NOACTIVATE | Win32Api.WS_EX_TOOLWINDOW | Win32Api.WS_EX_TOPMOST);
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = Win32Api.DWMWCP_ROUND;
        _ = Win32Api.DwmSetWindowAttribute(Handle, Win32Api.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
    }

    private static Rectangle ScreenBounds => Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);

    private int Px(int value) => value * DeviceDpi / 96;

    private int ShownTop => ScreenBounds.Bottom - Height - Px(8);

    // --- Reveal / hide -------------------------------------------------------

    private void Poll()
    {
        _ticks++;

        // Explorer re-shows its taskbar when it restarts or when Start opens
        if (NativeTaskbar.IsVisible)
        {
            NativeTaskbar.Hide();
        }
        if (NativeTaskbar.IsReplaced) _tray.Tick();

        if (!Win32Api.GetCursorPos(out Point cursor)) return;
        Rectangle screen = ScreenBounds;

        if (!_shown)
        {
            if (screen.Contains(cursor) && cursor.Y >= screen.Bottom - 1 &&
                MouseButtons == MouseButtons.None &&
                !ProcessControlService.IsForegroundFullscreen())
            {
                Reveal();
            }
            return;
        }

        if (_ticks % RefreshEveryTicks == 0) RefreshItems();

        var keepOpen = new Rectangle(Left, ShownTop, Width, screen.Bottom - ShownTop);
        keepOpen.Inflate(Px(12), Px(12));
        _awayTicks = _menu is { Visible: true } || keepOpen.Contains(cursor) ? 0 : _awayTicks + 1;
        if (_awayTicks >= HideAfterTicks) StartSlide(show: false);
    }

    private void Reveal()
    {
        _promoted = LoadPromotedPaths();
        _networkGlyph = NetworkGlyph();
        RefreshItems();
        if (!Visible)
        {
            Top = ScreenBounds.Bottom;
            Show();
        }
        StartSlide(show: true);
    }

    private void StartSlide(bool show)
    {
        _shown = show;
        _awayTicks = 0;
        _slideFrom = Top;
        _slideStart = Environment.TickCount64;
        _slide.Start();
    }

    private void SlideStep()
    {
        double t = Math.Min(1, (Environment.TickCount64 - _slideStart) / (double)SlideMs);
        double eased = 1 - Math.Pow(1 - t, 3);
        int target = _shown ? ShownTop : ScreenBounds.Bottom;
        Top = _slideFrom + (int)((target - _slideFrom) * eased);
        if (t < 1) return;

        _slide.Stop();
        if (!_shown)
        {
            SetHover(null);
            _showHidden = false;
            Hide();
        }
    }

    // --- Model ---------------------------------------------------------------

    public void RefreshItems()
    {
        LoadPins();
        foreach (Item pin in _pins) pin.Windows.Clear();

        var apps = new List<Item>(_pins);
        foreach (IntPtr hwnd in GetTaskWindows())
        {
            _ = Win32Api.GetWindowThreadProcessId(hwnd, out uint pid);
            string exe = ProcessControlService.GetExecutablePath(pid) ?? string.Empty;

            // ponytail: Store apps share one host exe, so each gets its own generic-icon entry
            bool storeApp = exe.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);
            Item? owner = storeApp || exe.Length == 0 ? null : apps.Find(a => Owns(a.Exe, exe));
            if (owner is null)
            {
                owner = new Item
                {
                    Name = storeApp || exe.Length == 0 ? GetTitle(hwnd) : Path.GetFileNameWithoutExtension(exe),
                    Exe = storeApp ? string.Empty : exe,
                    IconPath = exe
                };
                apps.Add(owner);
            }
            owner.Windows.Add(hwnd);
        }

        string? hoverKey = _hover is null ? null : _hover.Kind + _hover.Exe + _hover.Name;
        _items =
        [
            new Item { Kind = Kind.Start, Name = "Start" },
            .. apps,
            new Item { Kind = Kind.Gaming, Name = _isGaming() ? "Gaming Mode: ON" : "Gaming Mode: OFF" },
            .. TrayItems(),
            new Item { Kind = Kind.Quick, Name = "Network, volume & quick settings" },
            new Item { Kind = Kind.Clock, Name = "Notifications & calendar" }
        ];
        _hover = _items.Find(i => i.Kind + i.Exe + i.Name == hoverKey);
        LayoutItems();
        Invalidate();
    }

    private List<Item> TrayItems()
    {
        _tray.Icons.RemoveAll(i => !Win32Api.IsWindow(i.Window));
        var hidden = new List<Item>();
        var pinned = new List<Item>();
        foreach (TrayIcon icon in _tray.Icons)
        {
            if (icon.Hidden) continue;
            string app = Path.GetFileNameWithoutExtension(icon.Exe);
            var item = new Item
            {
                Kind = Kind.Tray,
                Name = icon.Tip.Length > 0 ? icon.Tip : app,
                Exe = $"{icon.Window}:{icon.Id}",
                Tray = icon
            };
            (_promoted.Exists(p => SameApp(p, icon.Exe)) ? pinned : hidden).Add(item);
        }

        var result = new List<Item>();
        if (hidden.Count > 0) result.Add(new Item { Kind = Kind.More, Name = _showHidden ? "Hide" : "Show hidden icons" });
        if (_showHidden) result.AddRange(hidden);
        result.AddRange(pinned);
        return result;
    }

    /// <summary>Apps the user chose to always show in Windows' own tray settings.</summary>
    private static List<string> LoadPromotedPaths()
    {
        var paths = new List<string>();
        using RegistryKey? root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
        foreach (string name in root?.GetSubKeyNames() ?? [])
        {
            using RegistryKey? key = root!.OpenSubKey(name);
            if (key?.GetValue("IsPromoted") is 1 && key.GetValue("ExecutablePath") is string path) paths.Add(path);
        }
        return paths;
    }

    /// <summary>Compares a stored path, which may start with a known-folder GUID, with a real one.</summary>
    internal static bool SameApp(string stored, string exe)
    {
        int guidEnd = stored.StartsWith('{') ? stored.IndexOf('}') : -1;
        return guidEnd > 0
            ? exe.EndsWith(stored[(guidEnd + 1)..], StringComparison.OrdinalIgnoreCase)
            : exe.Equals(stored, StringComparison.OrdinalIgnoreCase);
    }

    private static string NetworkGlyph()
    {
        if (!NetworkInterface.GetIsNetworkAvailable()) return "\uF384";
        bool wifi = Array.Exists(NetworkInterface.GetAllNetworkInterfaces(), n =>
            n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 && n.OperationalStatus == OperationalStatus.Up);
        return wifi ? "\uE701" : "\uE839";
    }

    /// <summary>True when a window of <paramref name="running"/> belongs to the pinned/grouped app <paramref name="owner"/>.</summary>
    internal static bool Owns(string owner, string running)
    {
        if (owner.Length == 0) return false;
        if (owner.Equals(running, StringComparison.OrdinalIgnoreCase)) return true;

        // Squirrel apps (Discord, Slack) pin Update.exe but run app-x.y.z\App.exe beneath it
        return Path.GetFileName(owner).Equals("Update.exe", StringComparison.OrdinalIgnoreCase) &&
               running.StartsWith(Path.GetDirectoryName(owner) + @"\", StringComparison.OrdinalIgnoreCase);
    }

    private void LoadPins()
    {
        if (!Directory.Exists(PinsDirectory)) return;
        DateTime stamp = Directory.GetLastWriteTimeUtc(PinsDirectory);
        if (stamp == _pinsStamp) return;
        _pinsStamp = stamp;

        var pins = new List<Item>();
        object? shell = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!);
            foreach (string link in Directory.GetFiles(PinsDirectory, "*.lnk"))
            {
                pins.Add(ReadLink(shell!, link));
            }
        }
        catch
        {
            // Shortcut reading unavailable: running windows are still shown
        }
        finally
        {
            if (shell is not null) Marshal.ReleaseComObject(shell);
        }
        _pins = pins;
    }

    private static Item ReadLink(object shell, string path)
    {
        object link = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, [path])!;
        try
        {
            string Get(string name) => link.GetType().InvokeMember(name, BindingFlags.GetProperty, null, link, null) as string ?? string.Empty;

            string name = Path.GetFileNameWithoutExtension(path);
            string exe = Get("TargetPath");
            if (exe.Length == 0 && name == "File Explorer") exe = ExplorerPath;

            string iconLocation = Environment.ExpandEnvironmentVariables(Get("IconLocation"));
            int comma = iconLocation.LastIndexOf(',');
            string iconPath = comma > 0 ? iconLocation[..comma] : string.Empty;
            bool hasIcon = File.Exists(iconPath);
            _ = int.TryParse(iconLocation[(comma + 1)..], out int index);

            return new Item
            {
                Name = name,
                Exe = exe,
                Args = Get("Arguments"),
                Link = path,
                IconPath = hasIcon ? iconPath : exe,
                IconIndex = hasIcon ? index : 0
            };
        }
        finally
        {
            Marshal.ReleaseComObject(link);
        }
    }

    private static List<IntPtr> GetTaskWindows()
    {
        var result = new List<IntPtr>();
        _ = Win32Api.EnumWindows((hwnd, _) =>
        {
            if (!Win32Api.IsWindowVisible(hwnd) || Win32Api.GetWindowTextLengthW(hwnd) == 0) return true;

            long ex = Win32Api.GetWindowLongPtrW(hwnd, Win32Api.GWL_EXSTYLE);
            bool forced = (ex & Win32Api.WS_EX_APPWINDOW) != 0;
            if (!forced && ((ex & (Win32Api.WS_EX_TOOLWINDOW | Win32Api.WS_EX_NOACTIVATE)) != 0 ||
                            Win32Api.GetWindow(hwnd, Win32Api.GW_OWNER) != IntPtr.Zero)) return true;
            if (hwnd == Win32Api.GetShellWindow()) return true;

            // Cloaked = suspended Store app or window on another virtual desktop
            if (Win32Api.DwmGetWindowAttribute(hwnd, Win32Api.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;

            result.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        return result;
    }

    private static string GetTitle(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        _ = Win32Api.GetWindowTextW(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    // --- Layout & paint ------------------------------------------------------

    private void LayoutItems()
    {
        Rectangle screen = ScreenBounds;
        int pad = Px(8), height = Px(64);
        int FixedWidth(Kind kind) => kind switch
        {
            Kind.Clock => Px(84),
            Kind.Quick => Px(56),
            Kind.Tray or Kind.More => Px(30),
            _ => 0
        };
        int cell = Math.Min(Px(56), (screen.Width - pad * 6 - _items.Sum(i => FixedWidth(i.Kind))) / _items.Count(i => FixedWidth(i.Kind) == 0));

        int x = pad;
        foreach (Item item in _items)
        {
            int width = FixedWidth(item.Kind) is > 0 and var w ? w : cell;
            item.Bounds = new Rectangle(x, 0, width, height);
            x += width;
        }

        var size = new Size(x + pad, height);
        int left = screen.Left + (screen.Width - size.Width) / 2;
        if (Size != size || Left != left) SetBounds(left, Top, size.Width, size.Height);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        IntPtr foreground = Win32Api.GetForegroundWindow();

        foreach (Item item in _items)
        {
            bool hovered = item == _hover;
            int size = Math.Min(item.Bounds.Width - Px(8), Px(hovered ? 46 : 38));
            var box = new Rectangle(
                item.Bounds.X + (item.Bounds.Width - size) / 2,
                (item.Bounds.Height - size) / 2 - Px(2), size, size);

            switch (item.Kind)
            {
                case Kind.Start:
                    using (var brush = new SolidBrush(hovered ? DarkTheme.TextPrimary : DarkTheme.StandbyCyan))
                    {
                        int gap = Px(2), s = (size * 6 / 10 - gap) / 2, ox = box.X + (size - s * 2 - gap) / 2, oy = box.Y + (size - s * 2 - gap) / 2;
                        for (int i = 0; i < 4; i++) g.FillRectangle(brush, ox + i % 2 * (s + gap), oy + i / 2 * (s + gap), s, s);
                    }
                    break;

                case Kind.More:
                case Kind.Quick:
                    string glyph = item.Kind == Kind.Quick ? _networkGlyph + " \uE767" : _showHidden ? "\uE76C" : "\uE76B";
                    TextRenderer.DrawText(g, glyph, _glyphFont, item.Bounds, hovered ? DarkTheme.StandbyCyan : DarkTheme.TextPrimary,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    break;

                case Kind.Tray:
                    int t = Px(hovered ? 22 : 18);
                    var spot = new Rectangle(item.Bounds.X + (item.Bounds.Width - t) / 2, (item.Bounds.Height - t) / 2, t, t);
                    if (item.Tray!.Image is { } image) g.DrawImage(image, spot);
                    else TextRenderer.DrawText(g, item.Name.Length > 0 ? item.Name[..1].ToUpperInvariant() : "?", _clockFont, item.Bounds, DarkTheme.TextPrimary);
                    break;

                case Kind.Clock:
                    DateTime now = DateTime.Now;
                    var top = new Rectangle(item.Bounds.X, Px(12), item.Bounds.Width, Px(22));
                    var bottom = new Rectangle(item.Bounds.X, Px(33), item.Bounds.Width, Px(18));
                    TextRenderer.DrawText(g, now.ToString("HH:mm"), _clockFont, top, hovered ? DarkTheme.StandbyCyan : DarkTheme.TextPrimary);
                    TextRenderer.DrawText(g, now.ToString("ddd d MMM"), _dateFont, bottom, DarkTheme.TextMuted);
                    break;

                default:
                    Bitmap? icon = item.Kind == Kind.Gaming ? GamingIcon() : AppIcon(item);
                    if (icon is not null)
                    {
                        g.DrawImage(icon, box);
                    }
                    else
                    {
                        using var tile = RoundedCardPanel.CreateRoundRect(box, Px(8));
                        using var brush = new SolidBrush(DarkTheme.BgCardElevated);
                        g.FillPath(brush, tile);
                        TextRenderer.DrawText(g, item.Name.Length > 0 ? item.Name[..1].ToUpperInvariant() : "?", _clockFont, box, DarkTheme.TextPrimary);
                    }

                    if (item.Windows.Count > 0)
                    {
                        bool active = item.Windows.Contains(foreground);
                        int w = Px(active ? 16 : 5), h = Px(4);
                        using var brush = new SolidBrush(active ? DarkTheme.StandbyCyan : DarkTheme.TextMuted);
                        g.FillRectangle(brush, item.Bounds.X + (item.Bounds.Width - w) / 2, item.Bounds.Bottom - Px(7), w, h);
                    }
                    break;
            }
        }
    }

    private Bitmap? AppIcon(Item item)
    {
        if (item.IconPath.Length == 0) return null;
        string key = $"{item.IconPath},{item.IconIndex}";
        if (_icons.TryGetValue(key, out Bitmap? cached)) return cached;

        Bitmap? bmp = null;
        try
        {
            using Icon? icon = item.IconPath.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)
                ? new Icon(item.IconPath, 48, 48)
                : Icon.ExtractIcon(item.IconPath, item.IconIndex, Px(48));
            bmp = icon?.ToBitmap();
        }
        catch
        {
            // Unreadable icon: letter tile is drawn instead
        }
        return _icons[key] = bmp;
    }

    private Bitmap? GamingIcon()
    {
        string key = _isGaming() ? "*on" : "*off";
        if (_icons.TryGetValue(key, out Bitmap? cached)) return cached;
        using Icon icon = DarkTheme.CreateTrayIcon(_isGaming());
        return _icons[key] = icon.ToBitmap();
    }

    // --- Input ---------------------------------------------------------------

    private void SetHover(Item? item)
    {
        if (item == _hover) return;
        _hover = item;
        _tip.SetToolTip(this, item?.Name ?? string.Empty);
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e) => SetHover(_items.Find(i => i.Bounds.Contains(e.Location)));

    protected override void OnMouseLeave(EventArgs e) => SetHover(null);

    protected override void OnMouseDown(MouseEventArgs e)
    {
        TrayIcon? tray = _items.Find(i => i.Bounds.Contains(e.Location))?.Tray;
        if (e.Button == MouseButtons.Left) tray?.Send(e.Clicks == 2 ? Win32Api.WM_LBUTTONDBLCLK : Win32Api.WM_LBUTTONDOWN);
        else if (e.Button == MouseButtons.Right) tray?.Send(Win32Api.WM_RBUTTONDOWN);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        Item? item = _items.Find(i => i.Bounds.Contains(e.Location));
        if (item?.Tray is { } tray)
        {
            if (e.Button == MouseButtons.Left) tray.Send(Win32Api.WM_LBUTTONUP);
            else if (e.Button == MouseButtons.Right) tray.Send(Win32Api.WM_RBUTTONUP);
        }
        else if (e.Button == MouseButtons.Right) ShowMenu(item, e.Location);
        else if (e.Button == MouseButtons.Middle && item?.Kind == Kind.App) Launch(item);
        else if (e.Button == MouseButtons.Left && item is not null) ActivateItem(item);
    }

    private void ActivateItem(Item item)
    {
        switch (item.Kind)
        {
            case Kind.Start: SendWinKey(); break;
            case Kind.Clock: SendWinKey(Keys.N); break;
            case Kind.Quick: SendWinKey(Keys.A); break;
            case Kind.More:
                _showHidden = !_showHidden;
                RefreshItems();
                break;
            case Kind.Gaming: _toggleGaming(); break;
            default:
                if (item.Windows.Count == 0)
                {
                    Launch(item);
                    break;
                }
                int current = item.Windows.IndexOf(Win32Api.GetForegroundWindow());
                if (current >= 0 && item.Windows.Count == 1) _ = Win32Api.ShowWindowAsync(item.Windows[0], Win32Api.SW_MINIMIZE);
                // EnumWindows is z-ordered, so taking the last window cycles through all of them
                else ActivateWindow(current >= 0 ? item.Windows[^1] : item.Windows[0]);
                break;
        }
        Invalidate();
    }

    private static void ActivateWindow(IntPtr hwnd)
    {
        if (Win32Api.IsIconic(hwnd)) _ = Win32Api.ShowWindowAsync(hwnd, Win32Api.SW_RESTORE);
        _ = Win32Api.SetForegroundWindow(hwnd);
    }

    private static void Launch(Item item)
    {
        bool shellRunning = Win32Api.GetShellWindow() != IntPtr.Zero;
        bool isExplorer = item.Exe.Equals(ExplorerPath, StringComparison.OrdinalIgnoreCase);

        // Starting explorer.exe while the shell is suspended would bring the whole shell back
        if (isExplorer && !shellRunning) return;

        // The running shell opens links as the desktop user, never with our admin token
        if (item.Link.Length > 0 && shellRunning)
            _ = PrivilegeHelper.StartAsDesktopUser(ExplorerPath, null, $"\"{item.Link}\"");
        else if (item.Exe.Length > 0)
            _ = PrivilegeHelper.StartAsDesktopUser(item.Exe, null, item.Args);
    }

    private static void SendWinKey(Keys? with = null)
    {
        const byte win = (byte)Keys.LWin;
        Win32Api.keybd_event(win, 0, 0, UIntPtr.Zero);
        if (with is { } key)
        {
            Win32Api.keybd_event((byte)key, 0, 0, UIntPtr.Zero);
            Win32Api.keybd_event((byte)key, 0, Win32Api.KEYEVENTF_KEYUP, UIntPtr.Zero);
        }
        Win32Api.keybd_event(win, 0, Win32Api.KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    private void ShowMenu(Item? item, Point location)
    {
        _menu?.Dispose();
        _menu = new ContextMenuStrip();

        if (item?.Kind == Kind.App)
        {
            foreach (IntPtr hwnd in item.Windows)
            {
                string title = GetTitle(hwnd).Replace("&", "&&");
                _menu.Items.Add(title.Length > 60 ? title[..60] + "…" : title, null, (_, _) => ActivateWindow(hwnd));
            }
            if (item.Windows.Count > 0) _menu.Items.Add(new ToolStripSeparator());
            if (item.Exe.Length > 0 || item.Link.Length > 0) _menu.Items.Add("Open new window", null, (_, _) => Launch(item));
            if (item.Windows.Count > 0)
            {
                IntPtr[] windows = [.. item.Windows];
                _menu.Items.Add(windows.Length == 1 ? "Close window" : "Close all windows", null, (_, _) =>
                {
                    foreach (IntPtr hwnd in windows) _ = Win32Api.PostMessageW(hwnd, Win32Api.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                });
            }
        }
        else
        {
            _menu.Items.Add("Open Gaming Mode dashboard", null, (_, _) => _openDashboard());
            _menu.Items.Add("Show desktop", null, (_, _) => SendWinKey(Keys.D));
            _menu.Items.Add("Quick settings (volume, network)", null, (_, _) => SendWinKey(Keys.A));
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add("Turn off dock", null, (_, _) => BeginInvoke(_turnOff));
        }

        // Without foreground ownership the menu would not close on an outside click
        _ = Win32Api.SetForegroundWindow(Handle);
        _menu.Show(this, location, ToolStripDropDownDirection.AboveRight);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            bool attached = _poll.Enabled;
            _poll.Dispose();
            _tray.Dispose(); // before Restore, so app bar messages reach Explorer directly
            if (attached) NativeTaskbar.Restore();
            _slide.Dispose();
            _tip.Dispose();
            _menu?.Dispose();
            _clockFont.Dispose();
            _dateFont.Dispose();
            _glyphFont.Dispose();
            foreach (Bitmap? bmp in _icons.Values) bmp?.Dispose();
        }
        base.Dispose(disposing);
    }
}
