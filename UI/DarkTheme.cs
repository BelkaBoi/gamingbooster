using System.ComponentModel;
using System.Drawing.Drawing2D;
using GamingModeSwitcher.Native;

namespace GamingModeSwitcher.UI;

internal static class DarkTheme
{
    public static readonly Color BgRoot = Color.FromArgb(15, 17, 23);         // #0F1117
    public static readonly Color BgCard = Color.FromArgb(23, 27, 36);         // #171B24
    public static readonly Color BgCardElevated = Color.FromArgb(30, 35, 47); // #1E232F
    public static readonly Color Border = Color.FromArgb(37, 43, 59);         // #252B3B
    public static readonly Color TextPrimary = Color.FromArgb(241, 245, 249);
    public static readonly Color TextMuted = Color.FromArgb(148, 163, 184);

    public static readonly Color GamingGreen = Color.FromArgb(0, 230, 118);   // #00E676
    public static readonly Color GamingGreenDark = Color.FromArgb(0, 178, 92);
    public static readonly Color StandbyCyan = Color.FromArgb(56, 189, 248);  // #38BDF8
    public static readonly Color DangerRed = Color.FromArgb(239, 68, 68);     // #EF4444
    public static readonly Color DangerRedDark = Color.FromArgb(185, 28, 28);
    public static readonly Color WarningAmber = Color.FromArgb(245, 158, 11);

    public static void EnableDarkTitleBar(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return;
        int useDark = 1;
        _ = Win32Api.DwmSetWindowAttribute(handle, Win32Api.DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));
    }

    public static Icon CreateTrayIcon(bool active)
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        Color ringColor = active ? GamingGreen : StandbyCyan;
        Color fillColor = active ? Color.FromArgb(12, 42, 28) : Color.FromArgb(19, 26, 40);

        using (var bgBrush = new SolidBrush(fillColor))
        {
            g.FillEllipse(bgBrush, 2, 2, 28, 28);
        }
        using (var pen = new Pen(ringColor, 2.5f))
        {
            g.DrawEllipse(pen, 2, 2, 28, 28);
        }

        // Lightning bolt glyph
        PointF[] bolt =
        [
            new(17.5f, 6.5f),
            new(10.5f, 17f),
            new(15.5f, 17f),
            new(13.5f, 25.5f),
            new(21.5f, 14.5f),
            new(16.5f, 14.5f)
        ];
        using (var boltBrush = new SolidBrush(ringColor))
        {
            g.FillPolygon(boltBrush, bolt);
        }

        IntPtr hIcon = bmp.GetHicon();
        using Icon temp = Icon.FromHandle(hIcon);
        Icon clone = (Icon)temp.Clone();
        _ = Win32Api.DestroyIcon(hIcon);
        return clone;
    }

    public static void StyleButton(Button btn, Color backColor, Color foreColor, Color? borderColor = null)
    {
        btn.FlatStyle = FlatStyle.Flat;
        btn.BackColor = backColor;
        btn.ForeColor = foreColor;
        btn.FlatAppearance.BorderSize = borderColor.HasValue ? 1 : 0;
        if (borderColor.HasValue)
        {
            btn.FlatAppearance.BorderColor = borderColor.Value;
        }
        btn.Cursor = Cursors.Hand;
    }
}

internal sealed class RoundedCardPanel : Panel
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color CardColor { get; set; } = DarkTheme.BgCard;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color BorderColor { get; set; } = DarkTheme.Border;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int CornerRadius { get; set; } = 12;

    public RoundedCardPanel()
    {
        DoubleBuffered = true;
        BackColor = Color.Transparent;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        Rectangle rect = new(0, 0, Width - 1, Height - 1);
        using GraphicsPath path = CreateRoundRect(rect, CornerRadius);
        using (var fill = new SolidBrush(CardColor))
        {
            e.Graphics.FillPath(fill, path);
        }
        using (var pen = new Pen(BorderColor, 1f))
        {
            e.Graphics.DrawPath(pen, path);
        }
    }

    public static GraphicsPath CreateRoundRect(Rectangle rect, int radius)
    {
        var path = new GraphicsPath();
        int d = radius * 2;
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

/// <summary>CheckBox drawn as a switch; keyboard and screen-reader behaviour stay native.</summary>
internal sealed class ToggleSwitch : CheckBox
{
    public override Size GetPreferredSize(Size proposedSize)
    {
        Size text = TextRenderer.MeasureText(Text, Font);
        return new Size(text.Width + 48, Math.Max(24, text.Height + 4));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(BackColor.A == 255 ? BackColor : DarkTheme.BgCard);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var track = new Rectangle(1, (Height - 18) / 2, 34, 18);
        using (GraphicsPath path = RoundedCardPanel.CreateRoundRect(track, 9))
        using (var fill = new SolidBrush(Checked ? DarkTheme.GamingGreenDark : DarkTheme.Border))
        {
            g.FillPath(fill, path);
        }
        using (var knob = new SolidBrush(Checked ? Color.White : DarkTheme.TextMuted))
        {
            g.FillEllipse(knob, Checked ? track.Right - 16 : track.X + 2, track.Y + 2, 14, 14);
        }

        var textBox = new Rectangle(44, 0, Width - 44, Height);
        TextRenderer.DrawText(g, Text, Font, textBox, ForeColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, textBox, DarkTheme.TextPrimary, DarkTheme.BgCard);
    }
}

/// <summary>TabControl without its native header strip and light border.</summary>
internal sealed class HeaderlessTabControl : TabControl
{
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Win32Api.TCM_ADJUSTRECT)
        {
            m.Result = 1;
            return;
        }
        base.WndProc(ref m);
    }
}

internal sealed class HeroToggleButton : Control
{
    private bool _hovered;
    private bool _isActive;
    private bool _isBusy;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsActive
    {
        get => _isActive;
        set { _isActive = value; Invalidate(); }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsBusy
    {
        get => _isBusy;
        set { _isBusy = value; Enabled = !value; Invalidate(); }
    }

    public HeroToggleButton()
    {
        DoubleBuffered = true;
        Cursor = Cursors.Hand;
        Size = new Size(270, 54);
        Font = new Font("Segoe UI Semibold", 11f, FontStyle.Bold);
    }

    protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        Rectangle rect = new(1, 1, Width - 3, Height - 3);
        using GraphicsPath path = RoundedCardPanel.CreateRoundRect(rect, 12);

        Color fill;
        Color textCol;
        if (_isBusy)
        {
            fill = DarkTheme.BgCardElevated;
            textCol = DarkTheme.TextMuted;
        }
        else if (_isActive)
        {
            fill = _hovered ? DarkTheme.DangerRed : DarkTheme.DangerRedDark;
            textCol = Color.White;
        }
        else
        {
            fill = _hovered ? DarkTheme.GamingGreen : DarkTheme.GamingGreenDark;
            textCol = Color.FromArgb(10, 15, 12);
        }

        using (var brush = new SolidBrush(fill))
        {
            e.Graphics.FillPath(brush, path);
        }

        string label = _isBusy
            ? (_isActive ? "RESTORING PC..." : "OPTIMIZING PC...")
            : (_isActive ? "DISABLE GAMING MODE" : "ENABLE GAMING MODE");

        TextRenderer.DrawText(
            e.Graphics,
            label,
            Font,
            rect,
            textCol,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}
