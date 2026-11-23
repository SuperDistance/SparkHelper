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
}

/// <summary>Base for flicker-free, hover-aware custom controls.</summary>
internal abstract class SurfaceControl : Control
{
    protected bool Hover;
    protected SurfaceControl()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Theme.Bg; ForeColor = Theme.Fg;
        Cursor = Cursors.Hand;
    }
    protected override void OnMouseEnter(EventArgs e) { Hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { Hover = false; Invalidate(); base.OnMouseLeave(e); }
}

/// <summary>Profile card: colour bar, name, one-line description; selected = accent border.</summary>
internal sealed class ProfileCard : SurfaceControl
{
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public Color Accent { get; set; } = Theme.Accent;
    bool _selected;
    public bool Selected { get => _selected; set { _selected = value; Invalidate(); } }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Prep(g); g.Clear(BackColor);
        float s = Theme.S(this);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = Theme.Round(r, 9 * s);
        using (var bg = new SolidBrush(_selected ? Theme.CardSelected : Hover ? Theme.CardHover : Theme.Card)) g.FillPath(bg, path);
        using (var pen = new Pen(_selected ? Accent : Theme.Border, _selected ? 2f * s : 1f)) g.DrawPath(pen, path);
        // Spark glyph in the profile colour.
        var glyph = new RectangleF(10 * s, 11 * s, 16 * s, 16 * s);
        using (var sp = Branding.Spark(glyph, 0.45f)) using (var b = new SolidBrush(Accent)) g.FillPath(b, sp);
        using var tf = new Font("Segoe UI Semibold", 10.5f);
        using var sf = new Font("Segoe UI", 7.75f);
        using var fg = new SolidBrush(Theme.Fg);
        using var dim = new SolidBrush(Theme.Dim);
        g.DrawString(Title, tf, fg, 31 * s, 8 * s);
        var subRect = new RectangleF(10 * s, 32 * s, Width - 18 * s, Height - 36 * s);
        g.DrawString(Subtitle, sf, dim, subRect, new StringFormat { Trimming = StringTrimming.EllipsisWord });
    }
}

/// <summary>Stat tile: small caption, big value, one sub line.</summary>
internal sealed class StatTile : SurfaceControl
{
    public string Caption { get; set; } = "";
    public string Value { get; set; } = "–";
    public string Unit { get; set; } = "";
    public string Sub { get; set; } = "";
    public Color ValueColor { get; set; } = Theme.Fg;
    public StatTile() { Cursor = Cursors.Default; }

    public void Set(string value, string unit, string sub, Color? color = null)
    {
        if (value == Value && unit == Unit && sub == Sub && (color ?? Theme.Fg) == ValueColor) return;
        Value = value; Unit = unit; Sub = sub; ValueColor = color ?? Theme.Fg; Invalidate();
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
        using var vb = new SolidBrush(ValueColor);
        g.DrawString(Caption.ToUpperInvariant(), cf, dim, 10 * s, 6 * s);
        var typo = StringFormat.GenericTypographic;
        g.DrawString(Value, vf, vb, 10 * s, 21 * s, typo);
        float vw = g.MeasureString(Value, vf, int.MaxValue, typo).Width;
        g.DrawString(Unit, uf, dim, 10 * s + vw + 3 * s, 28 * s, typo);
        g.DrawString(Sub, cf, dim, new RectangleF(10 * s, Height - 19 * s, Width - 14 * s, 16 * s), new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
    }
}

/// <summary>Pill toggle with a small switch.</summary>
internal sealed class PillToggle : SurfaceControl
{
    bool _checked;
    public bool Checked { get => _checked; set { if (_checked == value) return; _checked = value; Invalidate(); CheckedChanged?.Invoke(this, EventArgs.Empty); } }
    public event EventHandler? CheckedChanged;
    public Color Accent { get; set; } = Theme.Accent;
    /// <summary>Set without raising CheckedChanged (for loading state).</summary>
    public void SetQuiet(bool v) { _checked = v; Invalidate(); }

    protected override void OnClick(EventArgs e) { if (Enabled) Checked = !Checked; base.OnClick(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Prep(g); g.Clear(BackColor);
        float s = Theme.S(this);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var path = Theme.Round(r, r.Height / 2))
        using (var bg = new SolidBrush(Hover && Enabled ? Theme.CardHover : Theme.Card)) g.FillPath(bg, path);
        // switch
        float sw = 26 * s, sh = 14 * s, sx = 9 * s, sy = (Height - sh) / 2;
        using (var track = Theme.Round(new RectangleF(sx, sy, sw, sh), sh / 2))
        using (var tb = new SolidBrush(!Enabled ? Theme.Faint : _checked ? Accent : Theme.Border)) g.FillPath(tb, track);
        float k = sh - 4 * s, kx = _checked ? sx + sw - k - 2 * s : sx + 2 * s;
        using (var knob = new SolidBrush(Color.White)) g.FillEllipse(knob, kx, sy + 2 * s, k, k);
        using var f = new Font("Segoe UI", 8.75f);
        using var fg = new SolidBrush(Enabled ? Theme.Fg : Theme.Faint);
        g.DrawString(Text, f, fg, new RectangleF(sx + sw + 7 * s, 0, Width - sx - sw - 10 * s, Height),
            new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
    }
}

/// <summary>Flat rounded button.</summary>
internal sealed class FlatButton : SurfaceControl
{
    public bool Primary { get; set; }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Prep(g); g.Clear(BackColor);
        float s = Theme.S(this);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = Theme.Round(r, 7 * s);
        Color fill = Primary ? (Hover ? ControlPaint.Light(Theme.Accent, 0.1f) : Theme.Accent) : (Hover ? Theme.CardHover : Theme.Card);
        using (var bg = new SolidBrush(fill)) g.FillPath(bg, path);
        if (!Primary) using (var pen = new Pen(Theme.Border)) g.DrawPath(pen, path);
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
