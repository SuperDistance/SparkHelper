using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace SparkHelper.App;

/// <summary>Shared colours and drawing helpers for the custom-drawn UI.</summary>
internal static class Theme
{
    public static readonly Color Bg = Color.FromArgb(22, 23, 26), Card = Color.FromArgb(34, 36, 41), CardHover = Color.FromArgb(42, 45, 51),
        CardSelected = Color.FromArgb(38, 46, 44), Border = Color.FromArgb(52, 56, 63), Fg = Color.FromArgb(236, 238, 241),
        Dim = Color.FromArgb(146, 151, 160), Faint = Color.FromArgb(96, 101, 110), Warn = Color.FromArgb(240, 168, 72);
    public static Color Accent => Branding.Mint;

    public static GraphicsPath Round(RectangleF r, float radius)
    {
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void Prep(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
    }

    public static float S(Control c) => c.DeviceDpi / 96f;

    public static void StyleAction(ButtonBase button)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.BackColor = Bg;
        button.ForeColor = Fg;
        button.Cursor = Cursors.Hand;
        button.UseMnemonic = false;
    }

    public static bool Hovered(Control c) => c.Enabled && c.ClientRectangle.Contains(c.PointToClient(Control.MousePosition));

    public static void DrawFocus(Graphics g, Control c, RectangleF bounds, float radius)
    {
        if (!c.Focused) return;
        float scale = S(c);
        bounds.Inflate(-3.5f * scale, -3.5f * scale);
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        using var outline = Round(bounds, Math.Max(radius - 3.5f * scale, scale));
        using var shadow = new Pen(Bg, 3.5f * scale);
        using var highlight = new Pen(Fg, 1.5f * scale);
        g.DrawPath(shadow, outline);
        g.DrawPath(highlight, outline);
    }
}

/// <summary>Profile card: colour bar, name, one-line description; selected = accent border.</summary>
internal sealed class ProfileCard : Button
{
    public string Title { get => Text; set => Text = value; }
    public string Subtitle { get => AccessibleDescription ?? ""; set { AccessibleDescription = value; Invalidate(); } }
    public Color Accent { get; set; } = Theme.Accent;
    bool _selected;
    public bool Selected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            Invalidate();
            AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
        }
    }

    public ProfileCard()
    {
        Theme.StyleAction(this);
        AccessibleRole = AccessibleRole.PushButton;
        AccessibleDefaultActionDescription = "Switch profile";
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new ProfileAccessibleObject(this);

    sealed class ProfileAccessibleObject(ProfileCard card) : ButtonBaseAccessibleObject(card)
    {
        public override AccessibleStates State => base.State |
            (Owner is ProfileCard { Selected: true } ? AccessibleStates.Selected : AccessibleStates.None);

        public override string? Description => Owner is ProfileCard { Selected: true }
            ? $"Current profile. {base.Description}".TrimEnd()
            : base.Description;

        public override void DoDefaultAction()
        {
            if (Owner is ProfileCard { Enabled: true } profile) profile.PerformClick();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Prep(g); g.Clear(BackColor);
        float s = Theme.S(this);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = Theme.Round(r, 9 * s);
        using (var bg = new SolidBrush(_selected ? Theme.CardSelected : Theme.Hovered(this) ? Theme.CardHover : Theme.Card)) g.FillPath(bg, path);
        using (var pen = new Pen(_selected ? Accent : Theme.Border, _selected ? 2f * s : 1f)) g.DrawPath(pen, path);
        Theme.DrawFocus(g, this, r, 9 * s);
        // Spark glyph in the profile colour.
        var glyph = new RectangleF(10 * s, 11 * s, 16 * s, 16 * s);
        using (var sp = Branding.Spark(glyph, 0.45f)) using (var b = new SolidBrush(Accent)) g.FillPath(b, sp);
        using var tf = new Font("Segoe UI Semibold", 10.5f);
        using var sf = new Font("Segoe UI", 7.75f);
        using var fg = new SolidBrush(Enabled ? Theme.Fg : Theme.Dim);
        using var dim = new SolidBrush(Enabled ? Theme.Dim : Theme.Faint);
        g.DrawString(Title, tf, fg, 31 * s, 8 * s);
        var subRect = new RectangleF(10 * s, 32 * s, Width - 18 * s, Height - 36 * s);
        g.DrawString(Subtitle, sf, dim, subRect, new StringFormat { Trimming = StringTrimming.EllipsisWord });
    }
}

/// <summary>Stat tile: small caption, big value, one sub line.</summary>
internal sealed class StatTile : Label
{
    string _caption = "";
    public string Caption
    {
        get => _caption;
        set
        {
            if (_caption == value) return;
            _caption = value;
            UpdateText();
        }
    }
    string _value = "–", _unit = "", _sub = "";
    Color _valueColor = Theme.Fg;

    public StatTile()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg;
        UseMnemonic = false;
        TabStop = false;
        AccessibleRole = AccessibleRole.StaticText;
    }

    public void Set(string value, string unit, string sub, Color? color = null)
    {
        if (value == _value && unit == _unit && sub == _sub && (color ?? Theme.Fg) == _valueColor) return;
        _value = value; _unit = unit; _sub = sub; _valueColor = color ?? Theme.Fg;
        UpdateText();
    }

    void UpdateText()
    {
        Text = string.Join(". ", new[] { Caption, $"{_value} {_unit}".TrimEnd(), _sub }.Where(s => s.Length > 0));
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Prep(g); g.Clear(BackColor);
        float s = Theme.S(this);
        using (var path = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 9 * s))
        using (var bg = new SolidBrush(Theme.Card)) g.FillPath(bg, path);
        using var cf = new Font("Segoe UI", 7.75f);
        using var vf = new Font("Segoe UI Semibold", 15f);
        using var uf = new Font("Segoe UI", 9f);
        using var dim = new SolidBrush(Theme.Dim);
        using var vb = new SolidBrush(_valueColor);
        g.DrawString(Caption.ToUpperInvariant(), cf, dim, 10 * s, 6 * s);
        var typo = StringFormat.GenericTypographic;
        g.DrawString(_value, vf, vb, 10 * s, 21 * s, typo);
        float vw = g.MeasureString(_value, vf, int.MaxValue, typo).Width;
        g.DrawString(_unit, uf, dim, 10 * s + vw + 3 * s, 28 * s, typo);
        g.DrawString(_sub, cf, dim, new RectangleF(10 * s, Height - 19 * s, Width - 14 * s, 16 * s), new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
    }
}

/// <summary>Pill toggle with a small switch.</summary>
internal sealed class PillToggle : CheckBox
{
    bool _settingQuietly;
    public new event EventHandler? CheckedChanged;
    public Color Accent { get; set; } = Theme.Accent;

    public PillToggle() => Theme.StyleAction(this);

    /// <summary>Set without raising CheckedChanged (for loading state).</summary>
    public void SetQuiet(bool value)
    {
        _settingQuietly = true;
        try { Checked = value; }
        finally { _settingQuietly = false; }
    }

    protected override void OnCheckedChanged(EventArgs e)
    {
        // Preserve the WinForms checkbox's accessibility notifications on a quiet update.
        base.OnCheckedChanged(e);
        if (!_settingQuietly) CheckedChanged?.Invoke(this, e);
    }

    protected override bool IsInputKey(Keys keyData) => keyData == Keys.Enter || base.IsInputKey(keyData);

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        if (e.KeyChar == '\r') e.Handled = true;
        base.OnKeyPress(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.KeyData != Keys.Enter || e.Handled || !Enabled || !Focused) return;
        e.Handled = true;
        OnClick(EventArgs.Empty);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Prep(g); g.Clear(BackColor);
        float s = Theme.S(this);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var path = Theme.Round(r, r.Height / 2))
        using (var bg = new SolidBrush(Theme.Hovered(this) ? Theme.CardHover : Theme.Card)) g.FillPath(bg, path);
        Theme.DrawFocus(g, this, r, r.Height / 2);
        // switch
        float sw = 26 * s, sh = 14 * s, sx = 9 * s, sy = (Height - sh) / 2;
        using (var track = Theme.Round(new RectangleF(sx, sy, sw, sh), sh / 2))
        using (var tb = new SolidBrush(!Enabled ? Theme.Faint : Checked ? Accent : Theme.Border)) g.FillPath(tb, track);
        float k = sh - 4 * s, kx = Checked ? sx + sw - k - 2 * s : sx + 2 * s;
        using (var knob = new SolidBrush(Color.White)) g.FillEllipse(knob, kx, sy + 2 * s, k, k);
        using var f = new Font("Segoe UI", 8.75f);
        using var fg = new SolidBrush(Enabled ? Theme.Fg : Theme.Faint);
        g.DrawString(Text, f, fg, new RectangleF(sx + sw + 7 * s, 0, Width - sx - sw - 10 * s, Height),
            new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
    }
}

/// <summary>Flat rounded button.</summary>
internal sealed class FlatButton : Button
{
    public bool Primary { get; set; }
    public FlatButton() => Theme.StyleAction(this);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Prep(g); g.Clear(BackColor);
        float s = Theme.S(this);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = Theme.Round(r, 7 * s);
        bool hover = Theme.Hovered(this);
        Color fill = Primary && Enabled ? (hover ? ControlPaint.Light(Theme.Accent, 0.1f) : Theme.Accent) : (hover ? Theme.CardHover : Theme.Card);
        using (var bg = new SolidBrush(fill)) g.FillPath(bg, path);
        if (!Primary) using (var pen = new Pen(Theme.Border)) g.DrawPath(pen, path);
        Theme.DrawFocus(g, this, r, 7 * s);
        using var f = new Font("Segoe UI", 8.75f, Primary ? FontStyle.Bold : FontStyle.Regular);
        using var fg = new SolidBrush(!Enabled ? Theme.Faint : Primary ? Color.FromArgb(10, 30, 22) : Theme.Fg);
        g.DrawString(Text, f, fg, r, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
    }
}

/// <summary>Section caption.</summary>
internal sealed class Caption : Label
{
    public Caption(string text)
    {
        UseMnemonic = false;   // keep literal '&' ("Display & fan")
        Text = text.ToUpperInvariant(); AutoSize = true; ForeColor = Theme.Dim; BackColor = Theme.Bg;
        Font = new Font("Segoe UI Semibold", 7.75f);
    }
}
