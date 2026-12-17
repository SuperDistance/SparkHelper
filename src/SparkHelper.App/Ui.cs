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

    /// <summary>
    /// The "i" in a circle that marks a setting whose description shows on hover. The letter is drawn as a dot and a
    /// stem around the circle's centre: as text it sat wherever the font's side bearings put it, visibly off-centre.
    /// </summary>
    public static void DrawInfo(Graphics g, RectangleF r, Color color, float s)
    {
        using var pen = new Pen(color, 1.1f * s);
        g.DrawEllipse(pen, r);
        using var brush = new SolidBrush(color);
        float d = r.Width, cx = r.X + d / 2, cy = r.Y + d / 2;
        float stem = Math.Max(1.2f * s, d * 0.11f), dot = stem * 1.25f;
        // The letter spans 0.30 d above and below the centre: dot on top, a gap, then the stem.
        g.FillEllipse(brush, cx - dot / 2, cy - d * 0.30f, dot, dot);
        g.FillRectangle(brush, cx - stem / 2, cy - d * 0.30f + dot + d * 0.07f, stem, d * 0.60f - dot - d * 0.07f);
    }

    public static void StyleAction(ButtonBase button)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.BackColor = Bg;
        button.ForeColor = Fg;
        button.Cursor = Cursors.Hand;
        button.UseMnemonic = false;
    }

    public static bool Hovered(Control c) => c.Enabled && c.ClientRectangle.Contains(c.PointToClient(Control.MousePosition));

    /// <summary>
    /// Shows every control's <see cref="Control.AccessibleDescription"/> as its tooltip too (unless it already has one),
    /// so the explanation a screen reader gets is also there for the mouse.
    /// </summary>
    public static void DescribeAll(ToolTip tips, Control root)
    {
        foreach (Control c in root.Controls)
        {
            if (!string.IsNullOrWhiteSpace(c.AccessibleDescription) && string.IsNullOrEmpty(tips.GetToolTip(c)) && c is not ProfileCard)
                tips.SetToolTip(c, Wrap(c.AccessibleDescription));
            if (c.HasChildren) DescribeAll(tips, c);
        }
    }

    /// <summary>Tooltips long enough to read: 20 s on screen, wrapped at a readable width by the caller's text.</summary>
    public static ToolTip NewToolTip() => new() { AutoPopDelay = 20000, InitialDelay = 400, ReshowDelay = 100 };

    /// <summary>Wraps tooltip text at about <paramref name="width"/> characters (Windows shows tooltips on one line otherwise).</summary>
    public static string Wrap(string text, int width = 64)
    {
        var lines = new List<string>();
        foreach (string paragraph in text.Split('\n'))
        {
            var line = new System.Text.StringBuilder();
            foreach (string word in paragraph.Split(' '))
            {
                if (line.Length > 0 && line.Length + 1 + word.Length > width) { lines.Add(line.ToString()); line.Clear(); }
                if (line.Length > 0) line.Append(' ');
                line.Append(word);
            }
            lines.Add(line.ToString());
        }
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Controller reasons start in lower case ("charger at its limit: …") because the CLI joins them into a line. On their own they are sentences.</summary>
    public static string Sentence(string text) => text.Length > 0 && char.IsLower(text[0]) ? char.ToUpperInvariant(text[0]) + text[1..] : text;

    /// <summary>Esc closes (or hides) a tool window, like every other dialog.</summary>
    public static bool IsEscape(Keys keyData) => keyData == Keys.Escape;

    /// <summary>Keeps a window inside the working area of its screen: shrinks it if needed and moves it back on screen.</summary>
    public static void FitToScreen(Form form)
    {
        var area = Screen.FromControl(form).WorkingArea;
        form.Size = new Size(Math.Min(form.Width, area.Width), Math.Min(form.Height, area.Height));
        form.Location = new Point(Math.Clamp(form.Left, area.Left, Math.Max(area.Left, area.Right - form.Width)),
            Math.Clamp(form.Top, area.Top, Math.Max(area.Top, area.Bottom - form.Height)));
    }

    /// <summary>
    /// True while the keyboard is being used to move around. Focus rings are drawn only then, as Windows does: a window
    /// opened with the mouse no longer shows a white outline around whichever control happens to be first.
    /// </summary>
    public static bool KeyboardCues { get; private set; }

    /// <summary>Watches input for <see cref="KeyboardCues"/>: Tab, arrows, Space and Enter turn the rings on, a mouse click turns them off.</summary>
    public sealed class FocusCueFilter : IMessageFilter
    {
        const int WmKeyDown = 0x0100, WmSysKeyDown = 0x0104, WmLButtonDown = 0x0201, WmRButtonDown = 0x0204;

        public bool PreFilterMessage(ref Message m)
        {
            bool? cues = m.Msg switch
            {
                WmKeyDown => (Keys)(int)m.WParam is Keys.Tab or Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Space or Keys.Enter ? true : null,
                WmSysKeyDown => true,   // Alt: access keys
                WmLButtonDown or WmRButtonDown => false,
                _ => null,
            };
            if (cues is bool on && on != KeyboardCues)
            {
                KeyboardCues = on;
                foreach (Form form in Application.OpenForms) form.ActiveControl?.Invalidate();
            }
            return false;
        }
    }

    public static void DrawFocus(Graphics g, Control c, RectangleF bounds, float radius)
    {
        if (!c.Focused || !KeyboardCues) return;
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
    /// <summary>Draws an "i" at the right end: the toggle has a description, and hovering shows it.</summary>
    public bool ShowInfo { get; set; }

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
        // Off is Faint, not Border: Border on a card is 1.3:1 and the switch all but disappeared.
        using (var tb = new SolidBrush(!Enabled ? Theme.Border : Checked ? Accent : Theme.Faint)) g.FillPath(tb, track);
        float k = sh - 4 * s, kx = Checked ? sx + sw - k - 2 * s : sx + 2 * s;
        using (var knob = new SolidBrush(Enabled ? Color.White : Theme.Dim)) g.FillEllipse(knob, kx, sy + 2 * s, k, k);
        using var f = new Font("Segoe UI", 8.75f);
        using var fg = new SolidBrush(Enabled ? Theme.Fg : Theme.Dim);
        float info = ShowInfo ? 13 * s : 0;
        if (ShowInfo)
            Theme.DrawInfo(g, new RectangleF(Width - 9 * s - info, (Height - info) / 2, info, info), Enabled && Theme.Hovered(this) ? Theme.Fg : Theme.Dim, s);
        g.DrawString(Text, f, fg, new RectangleF(sx + sw + 7 * s, 0, Width - sx - sw - 10 * s - (ShowInfo ? info + 5 * s : 0), Height),
            new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
    }
}

/// <summary>
/// A small "i" after a setting's label. Hovering or clicking it shows the setting's description, so the explanation
/// does not depend on guessing that the control itself has a tooltip.
/// </summary>
internal sealed class InfoDot : Control
{
    public InfoDot()
    {
        SetStyle(ControlStyles.Selectable, false);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        TabStop = false;
        BackColor = Theme.Bg;
        Cursor = Cursors.Help;
        AccessibleRole = AccessibleRole.StaticText;
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Prep(g); g.Clear(BackColor);
        float s = Theme.S(this), d = Math.Min(Width, Height) - 2 * s;
        Theme.DrawInfo(g, new RectangleF((Width - d) / 2, (Height - d) / 2, d, d), Theme.Hovered(this) ? Theme.Fg : Theme.Dim, s);
    }
}

/// <summary>
/// Flat rounded button. <see cref="Selected"/> marks the active choice in a group (accent border). A caller can colour
/// the border through <c>FlatAppearance.BorderColor</c> (the warning-coloured Emergency stop).
/// </summary>
internal sealed class FlatButton : Button
{
    public bool Primary { get; set; }
    /// <summary>A shape drawn in place of the text (the text stays as the accessible name), given the square to draw in.</summary>
    public Func<RectangleF, GraphicsPath>? Glyph { get; set; }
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

    public FlatButton() => Theme.StyleAction(this);

    protected override AccessibleObject CreateAccessibilityInstance() => new FlatAccessibleObject(this);

    sealed class FlatAccessibleObject(FlatButton button) : ButtonBaseAccessibleObject(button)
    {
        public override AccessibleStates State => base.State |
            (Owner is FlatButton { Selected: true } ? AccessibleStates.Checked : AccessibleStates.None);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        // The corners outside the rounded shape take the colour of whatever the button sits on (window or card).
        var g = e.Graphics; Theme.Prep(g); g.Clear(Parent?.BackColor ?? BackColor);
        float s = Theme.S(this);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = Theme.Round(r, 7 * s);
        bool hover = Theme.Hovered(this);
        Color fill = Primary && Enabled ? (hover ? ControlPaint.Light(Theme.Accent, 0.1f) : Theme.Accent)
            : _selected ? Theme.CardSelected : hover ? Theme.CardHover : Theme.Card;
        using (var bg = new SolidBrush(fill)) g.FillPath(bg, path);
        Color border = _selected ? Theme.Accent : FlatAppearance.BorderColor.IsEmpty ? Theme.Border : FlatAppearance.BorderColor;
        if (!Primary) using (var pen = new Pen(Enabled ? border : Theme.Border, _selected ? 1.5f * s : 1f)) g.DrawPath(pen, path);
        Theme.DrawFocus(g, this, r, 7 * s);
        using var fg = new SolidBrush(!Enabled ? Theme.Faint : Primary ? Color.FromArgb(10, 30, 22) : Theme.Fg);
        if (Glyph is not null)
        {
            float side = Math.Min(Width, Height) - 10 * s;
            using var glyph = Glyph(new RectangleF((Width - side) / 2f, (Height - side) / 2f, side, side));
            g.FillPath(fg, glyph);
            return;
        }
        using var f = new Font("Segoe UI", 8.75f, Primary ? FontStyle.Bold : FontStyle.Regular);
        g.DrawString(Text, f, fg, r, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
    }
}

/// <summary>Full-width row that opens another window: a label on the left, that window's live state on the right.</summary>
internal sealed class NavRow : Button
{
    string _state = "";
    Color _stateColor = Theme.Dim;

    public NavRow()
    {
        Theme.StyleAction(this);
        AccessibleRole = AccessibleRole.PushButton;
    }

    public void SetState(string state, Color? color = null)
    {
        if (state == _state && (color ?? Theme.Dim) == _stateColor) return;
        _state = state; _stateColor = color ?? Theme.Dim;
        AccessibleDescription = state;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Prep(g); g.Clear(Parent?.BackColor ?? BackColor);
        float s = Theme.S(this);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var path = Theme.Round(r, r.Height / 2))
        using (var bg = new SolidBrush(Theme.Hovered(this) ? Theme.CardHover : Theme.Card)) g.FillPath(bg, path);
        Theme.DrawFocus(g, this, r, r.Height / 2);
        using var f = new Font("Segoe UI", 8.75f);
        using var fg = new SolidBrush(Enabled ? Theme.Fg : Theme.Faint);
        using var dim = new SolidBrush(Theme.Dim);
        using var state = new SolidBrush(_stateColor);
        var middle = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        float labelW = g.MeasureString(Text, f).Width, chevronW = 16 * s;
        g.DrawString(Text, f, fg, new RectangleF(12 * s, 0, labelW + 2, Height), middle);
        g.DrawString("›", f, dim, new RectangleF(Width - chevronW - 6 * s, -1 * s, chevronW, Height), middle);
        var right = new StringFormat(middle) { Alignment = StringAlignment.Far };
        float stateX = 12 * s + labelW + 10 * s;
        g.DrawString(_state, f, state, new RectangleF(stateX, 0, Width - chevronW - 8 * s - stateX, Height), right);
    }
}

/// <summary>Section caption, always shown in capitals (also when its text changes later).</summary>
internal sealed class Caption : Label
{
    public Caption(string text)
    {
        UseMnemonic = false;   // keep literal '&' ("Display & fan")
        Text = text; AutoSize = true; ForeColor = Theme.Dim; BackColor = Theme.Bg;
        Font = new Font("Segoe UI Semibold", 7.75f);
    }

    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string Text { get => base.Text; set => base.Text = value?.ToUpperInvariant() ?? ""; }
}
