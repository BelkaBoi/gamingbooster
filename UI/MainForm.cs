using System.Diagnostics;
using GamingModeSwitcher.Models;
using GamingModeSwitcher.Native;
using GamingModeSwitcher.Services;

namespace GamingModeSwitcher.UI;

internal sealed class MainForm : Form
{
    private const int HotkeyId = 0x474D; // "GM"

    private readonly GamingModeManager _manager;
    private readonly bool _startMinimized;
    private readonly bool _enableSystemIntegration;

    private HeroToggleButton _heroButton = null!;
    private Label _statusBadge = null!;
    private Label _statusSubtitle = null!;
    private Label _hotkeyLabel = null!;
    private Label _adminBadge = null!;

    private Label _cpuValueLabel = null!;
    private Label _cpuSubLabel = null!;
    private Label _ramValueLabel = null!;
    private Label _ramSubLabel = null!;
    private Label _gpuValueLabel = null!;
    private Label _gpuSubLabel = null!;
    private Label _powerValueLabel = null!;
    private Label _powerSubLabel = null!;

    private TabControl _tabs = null!;
    private CheckBox _chkPowerPlan = null!;
    private CheckBox _chkMemory = null!;
    private CheckBox _chkServices = null!;
    private CheckBox _chkApps = null!;
    private CheckBox _chkVisuals = null!;
    private CheckBox _chkNotifications = null!;
    private CheckBox _chkTimer = null!;
    private CheckBox _chkForeground = null!;
    private CheckBox _chkExplorer = null!;
    private CheckBox _chkAutoRestore = null!;
    private CheckBox _chkMinToTray = null!;
    private CheckBox _chkDock = null!;
    private readonly List<Button> _navButtons = [];
    private TaskbarDock? _dock;

    private ListView _appsListView = null!;
    private ListView _servicesListView = null!;
    private TextBox _logBox = null!;

    private NotifyIcon? _trayIcon;
    private ToolStripMenuItem? _trayToggleItem;
    private Icon? _standbyIcon;
    private Icon? _activeIcon;

    private System.Windows.Forms.Timer? _telemetryTimer;
    private System.Windows.Forms.Timer? _boosterTimer;
    private bool _suppressChecks;
    private bool _isExiting;
    private bool _hotkeyRegistered;
    private readonly uint _taskbarCreatedMsg;
    private bool _polling;
    private System.Windows.Forms.Timer? _updateTimer;
    private bool _updateInstalled;

    /// <summary>Arguments to relaunch with once this instance has fully exited, or null.</summary>
    public string? RestartArguments { get; private set; }

    public MainForm(GamingModeManager manager, bool startMinimized = false, bool enableSystemIntegration = true)
    {
        _manager = manager;
        _startMinimized = startMinimized;
        _enableSystemIntegration = enableSystemIntegration;
        _taskbarCreatedMsg = Win32Api.RegisterWindowMessageW("TaskbarCreated");

        Text = "Gaming Mode Switcher";
        Size = new Size(920, 680);
        MinimumSize = new Size(820, 600);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = DarkTheme.BgRoot;
        ForeColor = DarkTheme.TextPrimary;
        Font = new Font("Segoe UI", 9.5f);

        _standbyIcon = DarkTheme.CreateTrayIcon(false);
        _activeIcon = DarkTheme.CreateTrayIcon(true);
        Icon = _manager.IsActive ? _activeIcon : _standbyIcon;

        BuildLayout();
        LoadConfigIntoControls();
        UpdateStatusUi(_manager.IsActive);

        _manager.LogMessage += OnManagerLog;
        _manager.StateChanged += OnManagerStateChanged;

        if (_enableSystemIntegration)
        {
            SetupTray();
            SetupTimers();
            ApplyDock();
            Load += async (_, _) => await CheckForUpdateAsync();
        }

        HandleCreated += (_, _) =>
        {
            DarkTheme.EnableDarkTitleBar(Handle);
            if (_enableSystemIntegration)
            {
                RegisterGlobalHotkey();
                // Elevated windows do not get this broadcast from Explorer unless allowed
                _ = Win32Api.ChangeWindowMessageFilterEx(Handle, _taskbarCreatedMsg, Win32Api.MSGFLT_ALLOW, IntPtr.Zero);
            }
        };

        // ShowInTaskbar changes (hide to tray / restore) recreate the window handle,
        // which silently drops the hotkey bound to the previous one.
        HandleDestroyed += (_, _) => _hotkeyRegistered = false;

        FormClosing += OnFormClosing;

        if (_startMinimized)
        {
            WindowState = FormWindowState.Minimized;
            ShowInTaskbar = false;
        }
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(16),
            ColumnCount = 1,
            RowCount = 3,
            BackColor = DarkTheme.BgRoot
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 112));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 108));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        root.Controls.Add(BuildHeroHeader(), 0, 0);
        root.Controls.Add(BuildMetricsRow(), 0, 1);
        root.Controls.Add(BuildTabs(), 0, 2);

        Controls.Add(root);
    }

    private Control BuildHeroHeader()
    {
        var card = new RoundedCardPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(18, 14, 18, 14),
            Margin = new Padding(0, 0, 0, 12)
        };

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 290));

        var leftStack = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = Color.Transparent
        };

        var titleRow = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(0, 0, 0, 4)
        };

        var title = new Label
        {
            Text = "Gaming Mode Switcher",
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 15f, FontStyle.Bold),
            ForeColor = DarkTheme.TextPrimary,
            Margin = new Padding(0, 0, 12, 0)
        };

        _statusBadge = new Label
        {
            Text = "STANDBY",
            AutoSize = true,
            Padding = new Padding(8, 3, 8, 3),
            Font = new Font("Segoe UI Semibold", 8.5f, FontStyle.Bold),
            Margin = new Padding(0, 5, 8, 0)
        };

        _adminBadge = new Label
        {
            Text = PrivilegeHelper.IsAdministrator() ? "ADMIN" : "STANDARD USER",
            AutoSize = true,
            Padding = new Padding(7, 3, 7, 3),
            Font = new Font("Segoe UI", 8f, FontStyle.Bold),
            BackColor = PrivilegeHelper.IsAdministrator() ? Color.FromArgb(24, 48, 38) : Color.FromArgb(62, 42, 20),
            ForeColor = PrivilegeHelper.IsAdministrator() ? DarkTheme.GamingGreen : DarkTheme.WarningAmber,
            Margin = new Padding(0, 5, 0, 0)
        };

        titleRow.Controls.Add(title);
        titleRow.Controls.Add(_statusBadge);
        titleRow.Controls.Add(_adminBadge);

        _statusSubtitle = new Label
        {
            Text = "Ready to switch power plan, reclaim RAM, pause background services, and suspend configured apps.",
            AutoSize = true,
            ForeColor = DarkTheme.TextMuted,
            Margin = new Padding(0, 0, 0, 4)
        };

        _hotkeyLabel = new Label
        {
            Text = $"Global Hotkey: {_manager.Config.FormatHotkeyDisplay()}",
            AutoSize = true,
            ForeColor = DarkTheme.StandbyCyan,
            Font = new Font("Segoe UI", 8.75f)
        };

        leftStack.Controls.Add(titleRow);
        leftStack.Controls.Add(_statusSubtitle);
        leftStack.Controls.Add(_hotkeyLabel);

        var rightPanel = new Panel { Dock = DockStyle.Fill, BackColor = Color.Transparent };
        _heroButton = new HeroToggleButton { Anchor = AnchorStyles.Right };
        _heroButton.Location = new Point(rightPanel.Width - _heroButton.Width, (rightPanel.Height - _heroButton.Height) / 2);
        rightPanel.Resize += (_, _) =>
        {
            _heroButton.Location = new Point(Math.Max(0, rightPanel.Width - _heroButton.Width), Math.Max(0, (rightPanel.Height - _heroButton.Height) / 2));
        };
        _heroButton.Click += async (_, _) => await TriggerToggleAsync();
        rightPanel.Controls.Add(_heroButton);

        grid.Controls.Add(leftStack, 0, 0);
        grid.Controls.Add(rightPanel, 1, 0);
        card.Controls.Add(grid);
        return card;
    }

    private Control BuildMetricsRow()
    {
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, 12),
            BackColor = DarkTheme.BgRoot
        };
        for (int i = 0; i < 4; i++)
        {
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
        }

        row.Controls.Add(CreateMetricCard("CPU LOAD", out _cpuValueLabel, out _cpuSubLabel, new Padding(0, 0, 8, 0)), 0, 0);
        row.Controls.Add(CreateMetricCard("MEMORY (RAM)", out _ramValueLabel, out _ramSubLabel, new Padding(4, 0, 8, 0)), 1, 0);
        row.Controls.Add(CreateMetricCard("GPU / VRAM", out _gpuValueLabel, out _gpuSubLabel, new Padding(4, 0, 8, 0)), 2, 0);
        row.Controls.Add(CreateMetricCard("POWER & TIMER", out _powerValueLabel, out _powerSubLabel, new Padding(4, 0, 0, 0)), 3, 0);

        return row;
    }

    private static Control CreateMetricCard(string heading, out Label valueLbl, out Label subLbl, Padding margin)
    {
        var card = new RoundedCardPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(14, 10, 14, 10),
            Margin = margin
        };

        var title = new Label
        {
            Text = heading,
            Dock = DockStyle.Top,
            Height = 18,
            Font = new Font("Segoe UI Semibold", 8f, FontStyle.Bold),
            ForeColor = DarkTheme.TextMuted
        };

        valueLbl = new Label
        {
            Text = "—",
            Dock = DockStyle.Top,
            Height = 32,
            Font = new Font("Segoe UI Semibold", 14.5f, FontStyle.Bold),
            ForeColor = DarkTheme.TextPrimary
        };

        subLbl = new Label
        {
            Text = "Sampling...",
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 8.25f),
            ForeColor = DarkTheme.TextMuted
        };

        card.Controls.Add(subLbl);
        card.Controls.Add(valueLbl);
        card.Controls.Add(title);
        return card;
    }

    private Control BuildTabs()
    {
        _tabs = new HeaderlessTabControl { Dock = DockStyle.Fill };
        _tabs.TabPages.Add(BuildOptimizationsTab());
        _tabs.TabPages.Add(BuildAppsTab());
        _tabs.TabPages.Add(BuildServicesTab());
        _tabs.TabPages.Add(BuildLogTab());

        var nav = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 42, WrapContents = false };
        for (int i = 0; i < _tabs.TabCount; i++)
        {
            int index = i;
            var btn = new Button { Text = _tabs.TabPages[i].Text, Width = 150, Height = 34, Margin = new Padding(0, 0, 6, 0) };
            btn.Click += (_, _) => _tabs.SelectedIndex = index;
            _navButtons.Add(btn);
            nav.Controls.Add(btn);
        }
        _tabs.SelectedIndexChanged += (_, _) =>
        {
            UpdateNav();
            RefreshVisibleList();
        };

        var host = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        host.Controls.Add(_tabs);
        host.Controls.Add(nav);
        return host;
    }

    private void UpdateNav()
    {
        Color accent = _manager.IsActive ? DarkTheme.GamingGreen : DarkTheme.StandbyCyan;
        for (int i = 0; i < _navButtons.Count; i++)
        {
            bool selected = i == _tabs.SelectedIndex;
            DarkTheme.StyleButton(_navButtons[i], selected ? DarkTheme.BgCardElevated : DarkTheme.BgRoot, selected ? accent : DarkTheme.TextMuted);
        }
    }

    /// <summary>Process and service queries are only worth running for the list on screen.</summary>
    private void RefreshVisibleList()
    {
        if (_tabs.SelectedIndex == 1) RefreshAppsList();
        else if (_tabs.SelectedIndex == 2) RefreshServicesList();
    }

    private void ApplyDock()
    {
        if (!_enableSystemIntegration) return;

        if (!_manager.Config.ReplaceTaskbar || !_manager.IsActive)
        {
            _dock?.Dispose();
            _dock = null;
            NativeTaskbar.Restore(); // also undoes a hide left behind by a crash
        }
        else
        {
            _dock ??= new TaskbarDock(() => _manager.IsActive, () => _ = TriggerToggleAsync(), ShowAndFocus, () => _chkDock.Checked = false);
        }
    }

    private TabPage BuildOptimizationsTab()
    {
        var page = new TabPage("Optimizations")
        {
            BackColor = DarkTheme.BgCard,
            ForeColor = DarkTheme.TextPrimary,
            Padding = new Padding(16)
        };

        var outer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 2,
            BackColor = DarkTheme.BgCard
        };
        outer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        outer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        outer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        outer.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));

        var leftPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true
        };

        leftPanel.Controls.Add(CreateSectionHeader("PERFORMANCE & RESOURCE FREEING"));
        _chkPowerPlan = CreateOptionCheck("Switch to Ultimate / High Performance power plan");
        _chkMemory = CreateOptionCheck("Trim process working sets & purge standby RAM cache");
        _chkServices = CreateOptionCheck("Pause non-essential Windows background services");
        _chkApps = CreateOptionCheck("Close selected background apps (auto-relaunch on disable)");
        _chkVisuals = CreateOptionCheck("Enable Windows Game Mode, disable Game DVR & UI animations");
        _chkNotifications = CreateOptionCheck("Suppress toast notifications (Do Not Disturb)");
        _chkTimer = CreateOptionCheck("Boost Windows timer resolution (0.5 ms - 1 ms)");
        _chkForeground = CreateOptionCheck("Boost foreground CPU priority & fullscreen game to High");

        leftPanel.Controls.Add(_chkPowerPlan);
        leftPanel.Controls.Add(_chkMemory);
        leftPanel.Controls.Add(_chkServices);
        leftPanel.Controls.Add(_chkApps);
        leftPanel.Controls.Add(_chkVisuals);
        leftPanel.Controls.Add(_chkNotifications);
        leftPanel.Controls.Add(_chkTimer);
        leftPanel.Controls.Add(_chkForeground);

        var rightPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Padding = new Padding(14, 0, 0, 0)
        };

        rightPanel.Controls.Add(CreateSectionHeader("EXTREME & BEHAVIOR"));
        _chkExplorer = CreateOptionCheck("Suspend Desktop Shell (explorer.exe) while gaming");
        _chkExplorer.ForeColor = DarkTheme.WarningAmber;
        var explorerNote = new Label
        {
            Text = "Hides taskbar/desktop while active for maximum RAM savings. Automatically restarted when Gaming Mode turns off.",
            MaximumSize = new Size(320, 0),
            AutoSize = true,
            ForeColor = DarkTheme.TextMuted,
            Font = new Font("Segoe UI", 8.25f),
            Margin = new Padding(44, 0, 0, 8)
        };

        _chkAutoRestore = CreateOptionCheck("Automatically restore PC when exiting app");
        _chkMinToTray = CreateOptionCheck("Minimize to system tray when closing window");

        rightPanel.Controls.Add(_chkExplorer);
        rightPanel.Controls.Add(explorerNote);
        rightPanel.Controls.Add(_chkAutoRestore);
        rightPanel.Controls.Add(_chkMinToTray);

        _chkDock = CreateOptionCheck("Replace Windows taskbar with slide-up dock");
        rightPanel.Controls.Add(_chkDock);
        rightPanel.Controls.Add(new Label
        {
            Text = "Runs only while Gaming Mode is on. Move the cursor to the bottom edge to open it. Stays out of fullscreen games. Tray icons sit on the right; the arrow opens the hidden ones.",
            MaximumSize = new Size(320, 0),
            AutoSize = true,
            ForeColor = DarkTheme.TextMuted,
            Font = new Font("Segoe UI", 8.25f),
            Margin = new Padding(44, 0, 0, 0)
        });

        var actionsBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(0, 8, 0, 0)
        };

        var trimNowBtn = new Button { Text = "Trim RAM Now", Width = 140, Height = 34, Margin = new Padding(0, 0, 10, 0) };
        DarkTheme.StyleButton(trimNowBtn, DarkTheme.BgCardElevated, DarkTheme.StandbyCyan, DarkTheme.Border);
        trimNowBtn.Click += async (_, _) =>
        {
            trimNowBtn.Enabled = false;
            await _manager.TrimRamNowAsync();
            trimNowBtn.Enabled = true;
        };

        var openFolderBtn = new Button { Text = "Open Config Folder", Width = 160, Height = 34, Margin = new Padding(0, 0, 10, 0) };
        DarkTheme.StyleButton(openFolderBtn, DarkTheme.BgCardElevated, DarkTheme.TextPrimary, DarkTheme.Border);
        openFolderBtn.Click += (_, _) =>
        {
            Directory.CreateDirectory(AppConfig.AppDataDirectory);
            Process.Start(new ProcessStartInfo { FileName = AppConfig.AppDataDirectory, UseShellExecute = true });
        };

        var resetCfgBtn = new Button { Text = "Reset Defaults", Width = 135, Height = 34 };
        DarkTheme.StyleButton(resetCfgBtn, DarkTheme.BgCardElevated, DarkTheme.TextMuted, DarkTheme.Border);
        resetCfgBtn.Click += (_, _) =>
        {
            if (MessageBox.Show("Reset all settings, app list, and service list to defaults?", "Reset Defaults", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                var def = AppConfig.CreateDefault();
                def.Save();
                _manager.ReloadConfig();
                LoadConfigIntoControls();
                ApplyDock();
                RefreshVisibleList();
            }
        };

        var clearVramBtn = new Button { Text = "Clear VRAM", Width = 140, Height = 34, Margin = new Padding(0, 0, 10, 0) };
        DarkTheme.StyleButton(clearVramBtn, DarkTheme.BgCardElevated, DarkTheme.StandbyCyan, DarkTheme.Border);
        clearVramBtn.Click += async (_, _) =>
        {
            clearVramBtn.Enabled = false;
            clearVramBtn.Text = "Clearing...";
            double? freed = await _manager.ClearVramAsync();
            clearVramBtn.Text = freed is null ? "See Activity Log" : $"Freed {freed:0} MB";
            clearVramBtn.Enabled = true;
            await Task.Delay(4000);
            if (clearVramBtn.Enabled) clearVramBtn.Text = "Clear VRAM";
        };

        actionsBar.Controls.Add(trimNowBtn);
        actionsBar.Controls.Add(clearVramBtn);
        actionsBar.Controls.Add(openFolderBtn);
        actionsBar.Controls.Add(resetCfgBtn);

        outer.Controls.Add(leftPanel, 0, 0);
        outer.Controls.Add(rightPanel, 1, 0);
        outer.Controls.Add(actionsBar, 0, 1);
        outer.SetColumnSpan(actionsBar, 2);

        page.Controls.Add(outer);
        return page;
    }

    private TabPage BuildAppsTab()
    {
        var page = new TabPage("Background Apps")
        {
            BackColor = DarkTheme.BgCard,
            ForeColor = DarkTheme.TextPrimary,
            Padding = new Padding(12)
        };

        var info = new Label
        {
            Text = "Checked apps will be gracefully closed when Gaming Mode turns ON, and automatically relaunched when Gaming Mode turns OFF.",
            Dock = DockStyle.Top,
            Height = 28,
            ForeColor = DarkTheme.TextMuted
        };

        _appsListView = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            CheckBoxes = true,
            BackColor = DarkTheme.BgRoot,
            ForeColor = DarkTheme.TextPrimary,
            BorderStyle = BorderStyle.FixedSingle
        };
        _appsListView.Columns.Add("Application", 260);
        _appsListView.Columns.Add("Process Name", 170);
        _appsListView.Columns.Add("Status", 130);
        _appsListView.Columns.Add("RAM (MB)", 110, HorizontalAlignment.Right);
        _appsListView.ItemChecked += (_, e) =>
        {
            if (_suppressChecks || e.Item.Tag is not AppEntry entry) return;
            entry.Enabled = e.Item.Checked;
            _manager.SaveConfig();
        };

        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 46,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(0, 8, 0, 0)
        };

        var addRunningBtn = new Button { Text = "Add Running App...", Width = 155, Height = 32, Margin = new Padding(0, 0, 8, 0) };
        DarkTheme.StyleButton(addRunningBtn, DarkTheme.GamingGreenDark, Color.FromArgb(10, 15, 12));
        addRunningBtn.Click += (_, _) =>
        {
            var running = _manager.Processes.GetRunningUserApps();
            using var dlg = new AddRunningAppDialog(running);
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                foreach (RunningAppSummary picked in dlg.SelectedApps)
                {
                    if (!_manager.Config.TargetApps.Any(a => a.ProcessName.Equals(picked.ProcessName, StringComparison.OrdinalIgnoreCase)))
                    {
                        _manager.Config.TargetApps.Add(new AppEntry
                        {
                            ProcessName = picked.ProcessName,
                            DisplayName = picked.DisplayName,
                            Enabled = true
                        });
                    }
                }
                _manager.SaveConfig();
                RefreshAppsList();
            }
        };

        var addCustomBtn = new Button { Text = "Add Custom...", Width = 125, Height = 32, Margin = new Padding(0, 0, 8, 0) };
        DarkTheme.StyleButton(addCustomBtn, DarkTheme.BgCardElevated, DarkTheme.TextPrimary, DarkTheme.Border);
        addCustomBtn.Click += (_, _) =>
        {
            using var dlg = new TextPromptDialog("Add Custom Process", "Process Name (without .exe):", "e.g. notion", "Display Name (optional):", "e.g. Notion");
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                string proc = ProcessControlService.NormalizeProcessName(dlg.PrimaryValue);
                if (!string.IsNullOrWhiteSpace(proc) &&
                    !_manager.Config.TargetApps.Any(a => a.ProcessName.Equals(proc, StringComparison.OrdinalIgnoreCase)))
                {
                    _manager.Config.TargetApps.Add(new AppEntry
                    {
                        ProcessName = proc,
                        DisplayName = string.IsNullOrWhiteSpace(dlg.SecondaryValue) ? proc : dlg.SecondaryValue,
                        Enabled = true
                    });
                    _manager.SaveConfig();
                    RefreshAppsList();
                }
            }
        };

        var removeBtn = new Button { Text = "Remove Selected", Width = 135, Height = 32, Margin = new Padding(0, 0, 8, 0) };
        DarkTheme.StyleButton(removeBtn, DarkTheme.BgCardElevated, DarkTheme.DangerRed, DarkTheme.Border);
        removeBtn.Click += (_, _) =>
        {
            foreach (ListViewItem item in _appsListView.SelectedItems)
            {
                if (item.Tag is AppEntry entry)
                {
                    _manager.Config.TargetApps.Remove(entry);
                }
            }
            _manager.SaveConfig();
            RefreshAppsList();
        };

        var refreshBtn = new Button { Text = "Refresh Status", Width = 120, Height = 32 };
        DarkTheme.StyleButton(refreshBtn, DarkTheme.BgCardElevated, DarkTheme.TextMuted, DarkTheme.Border);
        refreshBtn.Click += (_, _) => RefreshAppsList();

        bar.Controls.Add(addRunningBtn);
        bar.Controls.Add(addCustomBtn);
        bar.Controls.Add(removeBtn);
        bar.Controls.Add(refreshBtn);

        page.Controls.Add(_appsListView);
        page.Controls.Add(info);
        page.Controls.Add(bar);
        return page;
    }

    private TabPage BuildServicesTab()
    {
        var page = new TabPage("Services")
        {
            BackColor = DarkTheme.BgCard,
            ForeColor = DarkTheme.TextPrimary,
            Padding = new Padding(12)
        };

        var info = new Label
        {
            Text = "Checked services are stopped only if currently running when Gaming Mode enables, and restarted when disabled. Audio, GPU, Xbox & network services are protected.",
            Dock = DockStyle.Top,
            Height = 28,
            ForeColor = DarkTheme.TextMuted
        };

        _servicesListView = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            CheckBoxes = true,
            BackColor = DarkTheme.BgRoot,
            ForeColor = DarkTheme.TextPrimary,
            BorderStyle = BorderStyle.FixedSingle
        };
        _servicesListView.Columns.Add("Service", 230);
        _servicesListView.Columns.Add("Service ID", 130);
        _servicesListView.Columns.Add("State", 105);
        _servicesListView.Columns.Add("Purpose", 330);
        _servicesListView.ItemChecked += (_, e) =>
        {
            if (_suppressChecks || e.Item.Tag is not ServiceEntry entry) return;
            entry.Enabled = e.Item.Checked;
            _manager.SaveConfig();
        };

        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 46,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(0, 8, 0, 0)
        };

        var addSvcBtn = new Button { Text = "Add Custom Service...", Width = 160, Height = 32, Margin = new Padding(0, 0, 8, 0) };
        DarkTheme.StyleButton(addSvcBtn, DarkTheme.BgCardElevated, DarkTheme.TextPrimary, DarkTheme.Border);
        addSvcBtn.Click += (_, _) =>
        {
            using var dlg = new TextPromptDialog("Add Windows Service", "Service Name (short ID):", "e.g. AdobeARMservice", "Display Name (optional):", "e.g. Adobe Acrobat Update");
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                string svcId = dlg.PrimaryValue;
                if (!string.IsNullOrWhiteSpace(svcId) &&
                    !_manager.Config.TargetServices.Any(s => s.ServiceName.Equals(svcId, StringComparison.OrdinalIgnoreCase)))
                {
                    _manager.Config.TargetServices.Add(new ServiceEntry
                    {
                        ServiceName = svcId,
                        DisplayName = string.IsNullOrWhiteSpace(dlg.SecondaryValue) ? svcId : dlg.SecondaryValue,
                        Description = "User-added service",
                        Enabled = true
                    });
                    _manager.SaveConfig();
                    RefreshServicesList();
                }
            }
        };

        var removeSvcBtn = new Button { Text = "Remove Selected", Width = 135, Height = 32, Margin = new Padding(0, 0, 8, 0) };
        DarkTheme.StyleButton(removeSvcBtn, DarkTheme.BgCardElevated, DarkTheme.DangerRed, DarkTheme.Border);
        removeSvcBtn.Click += (_, _) =>
        {
            foreach (ListViewItem item in _servicesListView.SelectedItems)
            {
                if (item.Tag is ServiceEntry entry)
                {
                    _manager.Config.TargetServices.Remove(entry);
                }
            }
            _manager.SaveConfig();
            RefreshServicesList();
        };

        var refreshBtn = new Button { Text = "Refresh Status", Width = 120, Height = 32 };
        DarkTheme.StyleButton(refreshBtn, DarkTheme.BgCardElevated, DarkTheme.TextMuted, DarkTheme.Border);
        refreshBtn.Click += (_, _) => RefreshServicesList();

        bar.Controls.Add(addSvcBtn);
        bar.Controls.Add(removeSvcBtn);
        bar.Controls.Add(refreshBtn);

        page.Controls.Add(_servicesListView);
        page.Controls.Add(info);
        page.Controls.Add(bar);
        return page;
    }

    private TabPage BuildLogTab()
    {
        var page = new TabPage("Activity Log")
        {
            BackColor = DarkTheme.BgCard,
            ForeColor = DarkTheme.TextPrimary,
            Padding = new Padding(12)
        };

        _logBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = DarkTheme.BgRoot,
            ForeColor = DarkTheme.TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Consolas", 9.25f)
        };

        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 44,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(0, 8, 0, 0)
        };

        var copyBtn = new Button { Text = "Copy Log", Width = 110, Height = 32, Margin = new Padding(0, 0, 8, 0) };
        DarkTheme.StyleButton(copyBtn, DarkTheme.BgCardElevated, DarkTheme.TextPrimary, DarkTheme.Border);
        copyBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(_logBox.Text))
            {
                Clipboard.SetText(_logBox.Text);
            }
        };

        var clearBtn = new Button { Text = "Clear", Width = 90, Height = 32 };
        DarkTheme.StyleButton(clearBtn, DarkTheme.BgCardElevated, DarkTheme.TextMuted, DarkTheme.Border);
        clearBtn.Click += (_, _) => _logBox.Clear();

        bar.Controls.Add(copyBtn);
        bar.Controls.Add(clearBtn);

        page.Controls.Add(_logBox);
        page.Controls.Add(bar);
        return page;
    }

    private static Label CreateSectionHeader(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Font = new Font("Segoe UI Semibold", 8.25f, FontStyle.Bold),
        ForeColor = DarkTheme.StandbyCyan,
        Margin = new Padding(0, 2, 0, 8)
    };

    private CheckBox CreateOptionCheck(string text)
    {
        var chk = new ToggleSwitch
        {
            Text = text,
            AutoSize = true,
            ForeColor = DarkTheme.TextPrimary,
            Margin = new Padding(0, 1, 0, 3)
        };
        chk.CheckedChanged += (_, _) =>
        {
            if (_suppressChecks) return;
            SaveControlsToConfig();
        };
        return chk;
    }

    private void LoadConfigIntoControls()
    {
        _suppressChecks = true;
        AppConfig c = _manager.Config;
        _chkPowerPlan.Checked = c.OptimizePowerPlan;
        _chkMemory.Checked = c.TrimAndPurgeMemory;
        _chkServices.Checked = c.PauseNonEssentialServices;
        _chkApps.Checked = c.CloseAndRelaunchBackgroundApps;
        _chkVisuals.Checked = c.OptimizeGpuAndVisuals;
        _chkNotifications.Checked = c.SuppressNotifications;
        _chkTimer.Checked = c.BoostTimerResolution;
        _chkForeground.Checked = c.OptimizeForegroundPriority;
        _chkExplorer.Checked = c.SuspendExplorerShell;
        _chkAutoRestore.Checked = c.AutoRestoreOnExit;
        _chkMinToTray.Checked = c.MinimizeToTrayOnClose;
        _chkDock.Checked = c.ReplaceTaskbar;
        _suppressChecks = false;
    }

    private void SaveControlsToConfig()
    {
        AppConfig c = _manager.Config;
        c.OptimizePowerPlan = _chkPowerPlan.Checked;
        c.TrimAndPurgeMemory = _chkMemory.Checked;
        c.PauseNonEssentialServices = _chkServices.Checked;
        c.CloseAndRelaunchBackgroundApps = _chkApps.Checked;
        c.OptimizeGpuAndVisuals = _chkVisuals.Checked;
        c.SuppressNotifications = _chkNotifications.Checked;
        c.BoostTimerResolution = _chkTimer.Checked;
        c.OptimizeForegroundPriority = _chkForeground.Checked;
        c.SuspendExplorerShell = _chkExplorer.Checked;
        c.AutoRestoreOnExit = _chkAutoRestore.Checked;
        c.MinimizeToTrayOnClose = _chkMinToTray.Checked;
        c.ReplaceTaskbar = _chkDock.Checked;
        _manager.SaveConfig();
        ApplyDock();
    }

    public void RefreshAppsList()
    {
        _suppressChecks = true;
        _appsListView.BeginUpdate();
        _appsListView.Items.Clear();

        // One process snapshot for all rows instead of one per row
        var usage = new Dictionary<string, (int Count, long Bytes)>(StringComparer.OrdinalIgnoreCase);
        foreach (Process p in Process.GetProcesses())
        {
            using (p)
            {
                (int count, long bytes) = usage.GetValueOrDefault(p.ProcessName);
                usage[p.ProcessName] = (count + 1, bytes + p.WorkingSet64);
            }
        }

        foreach (AppEntry entry in _manager.Config.TargetApps)
        {
            string norm = ProcessControlService.NormalizeProcessName(entry.ProcessName);
            (int running, long totalBytes) = usage.GetValueOrDefault(norm);

            var item = new ListViewItem(entry.DisplayName)
            {
                Checked = entry.Enabled,
                Tag = entry
            };
            item.SubItems.Add(norm);
            item.SubItems.Add(running > 0 ? $"Running ({running})" : "Idle");
            item.SubItems.Add(running > 0 ? $"{totalBytes / (1024.0 * 1024.0):0.0}" : "—");
            _appsListView.Items.Add(item);
        }

        _appsListView.EndUpdate();
        _suppressChecks = false;
    }

    public void RefreshServicesList()
    {
        _suppressChecks = true;
        _servicesListView.BeginUpdate();
        _servicesListView.Items.Clear();

        foreach (ServiceEntry entry in _manager.Config.TargetServices)
        {
            ServiceRuntimeState state = _manager.Services.GetServiceState(entry.ServiceName);
            string stateText = state switch
            {
                ServiceRuntimeState.Running => "Running",
                ServiceRuntimeState.Stopped => "Stopped",
                ServiceRuntimeState.Transitioning => "Transitioning",
                ServiceRuntimeState.AccessDenied => "Access Denied",
                _ => "Not Installed"
            };

            var item = new ListViewItem(entry.DisplayName)
            {
                Checked = entry.Enabled,
                Tag = entry
            };
            item.SubItems.Add(entry.ServiceName);
            item.SubItems.Add(stateText);
            item.SubItems.Add(entry.Description);
            _servicesListView.Items.Add(item);
        }

        _servicesListView.EndUpdate();
        _suppressChecks = false;
    }

    private void SetupTray()
    {
        var menu = new ContextMenuStrip();
        _trayToggleItem = new ToolStripMenuItem("Enable Gaming Mode", null, async (_, _) => await TriggerToggleAsync());
        var openItem = new ToolStripMenuItem("Open Dashboard", null, (_, _) => ShowAndFocus());
        var trimItem = new ToolStripMenuItem("Trim RAM Now", null, async (_, _) => await _manager.TrimRamNowAsync());
        var exitItem = new ToolStripMenuItem("Restore & Exit", null, async (_, _) => await ExitApplicationAsync());

        menu.Items.Add(_trayToggleItem);
        menu.Items.Add(openItem);
        menu.Items.Add(trimItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);

        _trayIcon = new NotifyIcon
        {
            Icon = _manager.IsActive ? _activeIcon : _standbyIcon,
            Text = _manager.IsActive ? "Gaming Mode: ACTIVE" : "Gaming Mode: Standby",
            Visible = true,
            ContextMenuStrip = menu
        };
        _trayIcon.DoubleClick += (_, _) => ShowAndFocus();
    }

    private void SetupTimers()
    {
        _telemetryTimer = new System.Windows.Forms.Timer { Interval = 1500 };
        _telemetryTimer.Tick += async (_, _) => await PollTelemetryAsync();
        _boosterTimer = new System.Windows.Forms.Timer { Interval = 4500 };
        _boosterTimer.Tick += (_, _) => _manager.TickForegroundBooster();
        _boosterTimer.Enabled = _manager.IsActive;
        _updateTimer = new System.Windows.Forms.Timer { Interval = 60 * 60 * 1000, Enabled = true };
        _updateTimer.Tick += async (_, _) => await CheckForUpdateAsync();

        // No sampling while the dashboard is hidden or minimized
        VisibleChanged += (_, _) => UpdateTelemetryTimer();
        Resize += (_, _) => UpdateTelemetryTimer();
    }

    /// <summary>Runs at startup and hourly, never during a gaming session.</summary>
    private async Task CheckForUpdateAsync()
    {
        bool Busy() => _isExiting || _manager.IsActive || _manager.IsTransitioning;
        if (Busy()) return;
        try
        {
            _updateInstalled = _updateInstalled || await UpdateService.TryInstallAsync();
        }
        catch (Exception ex)
        {
            if (!_isExiting) OnManagerLog($"[{DateTime.Now:HH:mm:ss}] Update check failed: {ex.Message}");
        }
        if (!_updateInstalled || Busy()) return;

        bool hidden = !Visible || WindowState == FormWindowState.Minimized;
        RestartArguments = (hidden ? "--minimized " : "") + (PrivilegeHelper.IsAdministrator() ? "" : "--no-elevate");
        await ExitApplicationAsync();
    }

    private void UpdateTelemetryTimer()
    {
        bool run = Visible && WindowState != FormWindowState.Minimized;
        if (_isExiting || _telemetryTimer is null || _telemetryTimer.Enabled == run) return;
        _telemetryTimer.Enabled = run;
        if (run) _ = PollTelemetryAsync();
    }

    private async Task PollTelemetryAsync()
    {
        if (IsDisposed || _polling) return;
        _polling = true;

        try
        {
            SystemTelemetrySnapshot snap = await Task.Run(() => _manager.Monitor.CaptureSnapshot());
            if (IsDisposed) return;

            _cpuValueLabel.Text = $"{snap.CpuPercent:0.0}%";
            _cpuSubLabel.Text = _manager.IsActive && _manager.Config.OptimizeForegroundPriority
                ? "Foreground High Priority Boost ON"
                : "Normal CPU scheduling";

            _ramValueLabel.Text = $"{snap.RamFreeGb:0.0} GB Free";
            double freedMb = _manager.State.RamFreedByTrimBytes / (1024.0 * 1024.0);
            _ramSubLabel.Text = _manager.IsActive && freedMb > 0
                ? $"{snap.RamUsedGb:0.0}/{snap.RamTotalGb:0.0} GB used (+{freedMb:0} MB freed)"
                : $"{snap.RamUsedGb:0.0} / {snap.RamTotalGb:0.0} GB used ({snap.RamLoadPercent}%)";

            _gpuValueLabel.Text = snap.GpuPercent.HasValue ? $"{snap.GpuPercent.Value:0.0}%" : "Ready";
            _gpuSubLabel.Text = snap.DedicatedVramUsedMb.HasValue
                ? $"Dedicated VRAM: {snap.DedicatedVramUsedMb.Value:0} MB"
                : (_manager.Config.OptimizeGpuAndVisuals && _manager.IsActive ? "Game Mode ON / DVR OFF" : "Game Mode telemetry standby");

            _powerValueLabel.Text = snap.PowerPlanName;
            _powerSubLabel.Text = $"Timer Resolution: {snap.TimerResolutionMs:0.##} ms";
        }
        catch
        {
            // Skip a failed sample; the next tick retries
        }
        finally
        {
            _polling = false;
        }
    }

    public async Task TriggerToggleAsync()
    {
        if (_manager.IsTransitioning) return;

        _heroButton.IsBusy = true;
        try
        {
            await _manager.ToggleAsync();
            RefreshVisibleList();
        }
        finally
        {
            _heroButton.IsBusy = false;
            UpdateStatusUi(_manager.IsActive);
        }
    }

    public async Task TriggerEnableAsync()
    {
        if (_manager.IsTransitioning || _manager.IsActive) return;
        _heroButton.IsBusy = true;
        try
        {
            await _manager.EnableAsync();
            RefreshVisibleList();
        }
        finally
        {
            _heroButton.IsBusy = false;
            UpdateStatusUi(_manager.IsActive);
        }
    }

    public async Task TriggerDisableAsync()
    {
        if (_manager.IsTransitioning || !_manager.IsActive) return;
        _heroButton.IsBusy = true;
        try
        {
            await _manager.DisableAsync();
            RefreshVisibleList();
        }
        finally
        {
            _heroButton.IsBusy = false;
            UpdateStatusUi(_manager.IsActive);
        }
    }

    private void UpdateStatusUi(bool active)
    {
        _heroButton.IsActive = active;
        _statusBadge.Text = active ? "GAMING MODE ACTIVE" : "STANDBY";
        _statusBadge.BackColor = active ? Color.FromArgb(14, 54, 34) : Color.FromArgb(21, 41, 56);
        _statusBadge.ForeColor = active ? DarkTheme.GamingGreen : DarkTheme.StandbyCyan;

        if (active)
        {
            int appsClosed = _manager.State.ClosedApps.Count;
            int svcsStopped = _manager.State.StoppedServices.Count;
            double freedMb = _manager.State.RamFreedByTrimBytes / (1024.0 * 1024.0);
            _statusSubtitle.Text = $"Active: {svcsStopped} service(s) paused, {appsClosed} app(s) suspended, +{freedMb:0} MB RAM reclaimed.";
        }
        else
        {
            _statusSubtitle.Text = "Ready to switch power plan, reclaim RAM, pause background services, and suspend configured apps.";
        }

        Icon = active ? _activeIcon : _standbyIcon;
        if (_trayIcon is not null)
        {
            _trayIcon.Icon = Icon;
            _trayIcon.Text = active ? "Gaming Mode: ACTIVE" : "Gaming Mode: Standby";
        }
        if (_trayToggleItem is not null)
        {
            _trayToggleItem.Text = active ? "Disable Gaming Mode & Restore" : "Enable Gaming Mode";
        }

        if (_boosterTimer is not null && !_isExiting) _boosterTimer.Enabled = active;
        UpdateNav();
        ApplyDock();
    }

    private void OnManagerLog(string line)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            BeginInvoke(() => AppendLogLine(line));
        }
        else
        {
            AppendLogLine(line);
        }
    }

    private void AppendLogLine(string line)
    {
        if (_logBox.TextLength > 60_000) _logBox.Text = _logBox.Text[^30_000..];
        _logBox.AppendText(line + Environment.NewLine);
    }

    private void OnManagerStateChanged(bool active)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            BeginInvoke(() => UpdateStatusUi(active));
        }
        else
        {
            UpdateStatusUi(active);
        }
    }

    public void ShowAndFocus()
    {
        Show();
        ShowInTaskbar = true;
        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }
        Activate();
    }

    private void RegisterGlobalHotkey()
    {
        if (!_manager.Config.EnableGlobalHotkey || !IsHandleCreated) return;

        if (_hotkeyRegistered)
        {
            _ = Win32Api.UnregisterHotKey(Handle, HotkeyId);
            _hotkeyRegistered = false;
        }

        uint mods = _manager.Config.HotkeyModifiers | Win32Api.MOD_NOREPEAT;
        _hotkeyRegistered = Win32Api.RegisterHotKey(Handle, HotkeyId, mods, (uint)_manager.Config.HotkeyKey);

        if (_hotkeyRegistered)
        {
            _hotkeyLabel.Text = $"Global Hotkey: {_manager.Config.FormatHotkeyDisplay()}";
            _hotkeyLabel.ForeColor = DarkTheme.StandbyCyan;
        }
        else
        {
            _hotkeyLabel.Text = $"Global Hotkey ({_manager.Config.FormatHotkeyDisplay()}): unavailable (in use by another app)";
            _hotkeyLabel.ForeColor = DarkTheme.WarningAmber;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Win32Api.WM_HOTKEY && m.WParam.ToInt32() == HotkeyId)
        {
            _ = TriggerToggleAsync();
            return;
        }
        if (_taskbarCreatedMsg != 0 && unchecked((uint)m.Msg) == _taskbarCreatedMsg && _trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Visible = true;
            ApplyDock(); // finishes a taskbar restore that ran before Explorer was back
        }
        base.WndProc(ref m);
    }

    private async void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (!_isExiting && _enableSystemIntegration && _manager.Config.MinimizeToTrayOnClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            if (_manager.IsActive && _manager.State.ExplorerWasSuspended)
            {
                // Explorer/tray is suspended: keep window reachable via Alt+Tab instead of hiding to a missing tray
                WindowState = FormWindowState.Minimized;
                return;
            }
            Hide();
            ShowInTaskbar = false;
            _trayIcon?.ShowBalloonTip(1800, "Gaming Mode Switcher", $"Running in tray. Press {_manager.Config.FormatHotkeyDisplay()} to toggle.", ToolTipIcon.Info);
            return;
        }

        if (!_isExiting && _manager.IsActive && _manager.Config.AutoRestoreOnExit)
        {
            e.Cancel = true;
            await ExitApplicationAsync();
            return;
        }

        CleanupResources();
    }

    private async Task ExitApplicationAsync()
    {
        _isExiting = true;
        if (_manager.IsActive && _manager.Config.AutoRestoreOnExit)
        {
            await _manager.DisableAsync();
        }
        CleanupResources();
        Close();
        Application.Exit();
    }

    private void CleanupResources()
    {
        if (_hotkeyRegistered && IsHandleCreated)
        {
            _ = Win32Api.UnregisterHotKey(Handle, HotkeyId);
            _hotkeyRegistered = false;
        }
        _telemetryTimer?.Stop();
        _telemetryTimer?.Dispose();
        _boosterTimer?.Stop();
        _boosterTimer?.Dispose();
        _updateTimer?.Dispose();
        _dock?.Dispose();
        _dock = null;
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
        _standbyIcon?.Dispose();
        _activeIcon?.Dispose();
    }
}
