using GamingModeSwitcher.Services;

namespace GamingModeSwitcher.UI;

internal sealed class AddRunningAppDialog : Form
{
    private readonly ListView _listView;
    private readonly TextBox _filterBox;
    private readonly List<RunningAppSummary> _allApps;

    public List<RunningAppSummary> SelectedApps { get; } = [];

    public AddRunningAppDialog(List<RunningAppSummary> runningApps)
    {
        _allApps = runningApps;

        Text = "Add Running Background App";
        Size = new Size(620, 480);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        BackColor = DarkTheme.BgRoot;
        ForeColor = DarkTheme.TextPrimary;
        Font = new Font("Segoe UI", 9.5f);

        var header = new Label
        {
            Text = "Select running apps to close when Gaming Mode activates (and auto-relaunch on disable):",
            Dock = DockStyle.Top,
            Height = 36,
            Padding = new Padding(12, 10, 12, 0),
            ForeColor = DarkTheme.TextMuted
        };

        var filterPanel = new Panel
        {
            Dock = DockStyle.Top,
            Height = 42,
            Padding = new Padding(12, 6, 12, 6)
        };
        _filterBox = new TextBox
        {
            Dock = DockStyle.Fill,
            BackColor = DarkTheme.BgCard,
            ForeColor = DarkTheme.TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            PlaceholderText = "Filter by process or app name..."
        };
        _filterBox.TextChanged += (_, _) => PopulateList(_filterBox.Text);
        filterPanel.Controls.Add(_filterBox);

        _listView = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            CheckBoxes = true,
            BackColor = DarkTheme.BgCard,
            ForeColor = DarkTheme.TextPrimary,
            BorderStyle = BorderStyle.None
        };
        _listView.Columns.Add("App / Window", 270);
        _listView.Columns.Add("Process", 140);
        _listView.Columns.Add("Procs", 65);
        _listView.Columns.Add("RAM (MB)", 95, HorizontalAlignment.Right);

        var bottomBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 52,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(12, 10, 12, 10),
            BackColor = DarkTheme.BgRoot
        };

        var addBtn = new Button { Text = "Add Selected", Width = 120, Height = 32 };
        DarkTheme.StyleButton(addBtn, DarkTheme.GamingGreenDark, Color.FromArgb(10, 15, 12));
        addBtn.Click += (_, _) =>
        {
            foreach (ListViewItem item in _listView.CheckedItems)
            {
                if (item.Tag is RunningAppSummary summary)
                {
                    SelectedApps.Add(summary);
                }
            }
            DialogResult = DialogResult.OK;
            Close();
        };

        var cancelBtn = new Button { Text = "Cancel", Width = 96, Height = 32 };
        DarkTheme.StyleButton(cancelBtn, DarkTheme.BgCardElevated, DarkTheme.TextPrimary, DarkTheme.Border);
        cancelBtn.Click += (_, _) =>
        {
            DialogResult = DialogResult.Cancel;
            Close();
        };

        bottomBar.Controls.Add(addBtn);
        bottomBar.Controls.Add(cancelBtn);

        Controls.Add(_listView);
        Controls.Add(filterPanel);
        Controls.Add(header);
        Controls.Add(bottomBar);

        HandleCreated += (_, _) => DarkTheme.EnableDarkTitleBar(Handle);
        PopulateList(string.Empty);
    }

    private void PopulateList(string filter)
    {
        _listView.BeginUpdate();
        _listView.Items.Clear();

        foreach (RunningAppSummary app in _allApps)
        {
            if (!string.IsNullOrWhiteSpace(filter) &&
                !app.ProcessName.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                !app.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var item = new ListViewItem(app.DisplayName) { Tag = app };
            item.SubItems.Add(app.ProcessName);
            item.SubItems.Add(app.InstanceCount.ToString());
            item.SubItems.Add($"{app.TotalMemoryMb:0.0}");
            _listView.Items.Add(item);
        }

        _listView.EndUpdate();
    }
}

internal sealed class TextPromptDialog : Form
{
    public string PrimaryValue => _primaryBox.Text.Trim();
    public string SecondaryValue => _secondaryBox.Text.Trim();

    private readonly TextBox _primaryBox;
    private readonly TextBox _secondaryBox;

    public TextPromptDialog(string title, string primaryLabel, string primaryPlaceholder, string secondaryLabel, string secondaryPlaceholder)
    {
        Text = title;
        Size = new Size(420, 220);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        BackColor = DarkTheme.BgRoot;
        ForeColor = DarkTheme.TextPrimary;
        Font = new Font("Segoe UI", 9.5f);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(14),
            RowCount = 5,
            ColumnCount = 1
        };

        layout.Controls.Add(new Label { Text = primaryLabel, AutoSize = true, ForeColor = DarkTheme.TextMuted });
        _primaryBox = new TextBox
        {
            Dock = DockStyle.Fill,
            BackColor = DarkTheme.BgCard,
            ForeColor = DarkTheme.TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            PlaceholderText = primaryPlaceholder
        };
        layout.Controls.Add(_primaryBox);

        layout.Controls.Add(new Label { Text = secondaryLabel, AutoSize = true, ForeColor = DarkTheme.TextMuted, Padding = new Padding(0, 8, 0, 0) });
        _secondaryBox = new TextBox
        {
            Dock = DockStyle.Fill,
            BackColor = DarkTheme.BgCard,
            ForeColor = DarkTheme.TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            PlaceholderText = secondaryPlaceholder
        };
        layout.Controls.Add(_secondaryBox);

        var btnPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(0, 8, 0, 0)
        };
        var okBtn = new Button { Text = "Add", Width = 90, Height = 30 };
        DarkTheme.StyleButton(okBtn, DarkTheme.GamingGreenDark, Color.FromArgb(10, 15, 12));
        okBtn.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(PrimaryValue))
            {
                return;
            }
            DialogResult = DialogResult.OK;
            Close();
        };
        var cancelBtn = new Button { Text = "Cancel", Width = 90, Height = 30 };
        DarkTheme.StyleButton(cancelBtn, DarkTheme.BgCardElevated, DarkTheme.TextPrimary, DarkTheme.Border);
        cancelBtn.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };

        btnPanel.Controls.Add(okBtn);
        btnPanel.Controls.Add(cancelBtn);
        layout.Controls.Add(btnPanel);

        Controls.Add(layout);
        HandleCreated += (_, _) => DarkTheme.EnableDarkTitleBar(Handle);
    }
}
