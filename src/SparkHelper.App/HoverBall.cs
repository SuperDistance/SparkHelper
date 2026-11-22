using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using SparkHelper.Core.Sensors;

namespace SparkHelper.App;

/// <summary>
/// Floating live-stats ball (per-pixel-alpha layered window, never steals focus).
/// Centre: system watts on battery, GPU watts on AC. Ring: SoC temperature (0–100 °C) in the profile colour.
/// Click = next profile · drag = move (snaps to screen edges) · double-click = open SparkHelper · right-click = menu.
/// </summary>
internal sealed class HoverBall : Form
{
    readonly MainForm _main;
    readonly ToolTip _tip = new() { InitialDelay = 400, ReshowDelay = 200 };
    Color _accent = Branding.Mint;
    string _value = "–", _unit = "W", _small = "";
    float _ring;   // 0..1
    bool _warn;
    Point _down; bool _dragging; DateTime _lastClick;

    int D => (int)Math.Round(64 * DeviceDpi / 96f);

    public HoverBall(MainForm main)
    {
        _main = main;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        Size = new Size(D, D);
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 800);
        var cfg = main.Cfg;
        var pos = cfg.HoverBallX >= 0 ? new Point(cfg.HoverBallX, cfg.HoverBallY) : new Point(area.Right - D - 24, area.Top + area.Height / 3);
        Location = Clamp(pos);
        var menu = new ContextMenuStrip();
        foreach (var m in cfg.Modes) menu.Items.Add(m.Name, null, async (_, _) => await _main.ApplyModeAsync(m));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Open SparkHelper", null, (_, _) => _main.ShowWindow());
        menu.Items.Add("Hide ball", null, (_, _) => _main.ShowBall(false));
        ContextMenuStrip = menu;
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x00080000 /* LAYERED */ | 0x00000080 /* TOOLWINDOW */ | 0x00000008 /* TOPMOST */ | 0x08000000 /* NOACTIVATE */;
            return cp;
        }
    }

    protected override void OnShown(EventArgs e) { base.OnShown(e); Render(); }

    public void SetProfile(string profile) { _accent = Branding.ProfileColor(profile); Render(); }

    public void Update(SensorSnapshot s)
    {
        var b = s.Battery;
        if (b?.SystemDrawW is double sys) { _value = sys.ToString(sys < 10 ? "0.0" : "0", CultureInfo.InvariantCulture); _unit = "W sys"; }
        else { _value = s.Gpu?.PowerW is double gw ? gw.ToString(gw < 10 ? "0.0" : "0", CultureInfo.InvariantCulture) : "–"; _unit = "W gpu"; }
        double t = s.MaxThermalC ?? 0;
        _ring = (float)Math.Clamp(t / 100.0, 0, 1);
        _warn = t >= 90;
        _small = $"{t:0}°";
        _tip.SetToolTip(this,
            $"{_main.Cfg.CurrentMode}\nCPU {s.Cpu.UtilPct:0}% · {s.Cpu.FreqMHz:0} MHz\nGPU {s.Gpu?.PowerW:0.0} W · {s.Gpu?.ClockMHz} MHz\nSoC {t:0} °C" +
            (s.Cpu.Power is { } power ? $"\n{power.Scope} {power.Watts:0.0} W · {power.Source}" : "") +
            (b?.SystemDrawW is double w ? $"\nSystem {w:0.0} W · {b.Percent:0}%" : b is null ? "" : $"\nBattery {b.Percent:0}%{(b.Charging ? " (charging)" : "")}") +
            "\n\nclick: next profile · drag: move · double-click: open");
        Render();
    }

    void Render()
    {
        if (!IsHandleCreated) return;
        int d = D;
        float s = DeviceDpi / 96f;
        using var bmp = new Bitmap(d, d, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);
            var outer = new RectangleF(1, 1, d - 2, d - 2);
            using (var shadow = new SolidBrush(Color.FromArgb(70, 0, 0, 0))) g.FillEllipse(shadow, outer);
            var disc = new RectangleF(2.5f * s, 2.5f * s, d - 5 * s, d - 5 * s);
            using (var bg = new LinearGradientBrush(disc, Color.FromArgb(236, 38, 42, 49), Color.FromArgb(236, 16, 18, 21), 90f)) g.FillEllipse(bg, disc);
            float ringW = 4.5f * s;
            var ring = new RectangleF(disc.X + ringW / 2 + 1, disc.Y + ringW / 2 + 1, disc.Width - ringW - 2, disc.Height - ringW - 2);
            using (var track = new Pen(Color.FromArgb(55, 200, 210, 220), ringW)) g.DrawArc(track, ring, 135, 270);
            using (var arc = new Pen(_warn ? Theme.Warn : _accent, ringW) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                if (_ring > 0.01f) g.DrawArc(arc, ring, 135, 270 * _ring);
            var center = new RectangleF(0, d * 0.20f, d, d * 0.42f);
            using var vf = new Font("Segoe UI Semibold", 13f * (64f / 64f), GraphicsUnit.Point);
            using var uf = new Font("Segoe UI", 6.5f);
            using var white = new SolidBrush(Color.FromArgb(240, 242, 245));
            using var dim = new SolidBrush(Color.FromArgb(160, 166, 175));
            var c = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(_value, vf, white, center, c);
            g.DrawString(_unit, uf, dim, new RectangleF(0, d * 0.56f, d, d * 0.14f), c);
            using var tf = new SolidBrush(_warn ? Theme.Warn : _accent);
            g.DrawString(_small, uf, tf, new RectangleF(0, d * 0.74f, d, d * 0.16f), c);
        }
        SetBitmap(bmp);
    }

    // ---- per-pixel alpha
    [StructLayout(LayoutKind.Sequential)] struct PointS { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct SizeS { public int W, H; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct Blend { public byte Op, Flags, Alpha, Format; }
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref PointS dst, ref SizeS size, IntPtr hdcSrc, ref PointS src, int key, ref Blend blend, int flags);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);

    void SetBitmap(Bitmap bmp)
    {
        IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen), hbmp = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            hbmp = bmp.GetHbitmap(Color.FromArgb(0));
            old = SelectObject(mem, hbmp);
            var size = new SizeS { W = bmp.Width, H = bmp.Height };
            var src = new PointS();
            var dst = new PointS { X = Left, Y = Top };
            var blend = new Blend { Op = 0, Flags = 0, Alpha = 255, Format = 1 /* AC_SRC_ALPHA */ };
            UpdateLayeredWindow(Handle, screen, ref dst, ref size, mem, ref src, 0, ref blend, 2 /* ULW_ALPHA */);
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screen);
            if (hbmp != IntPtr.Zero) { SelectObject(mem, old); DeleteObject(hbmp); }
            DeleteDC(mem);
        }
    }

    // ---- interaction
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left) { _down = e.Location; _dragging = false; Capture = true; }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (e.Button != MouseButtons.Left) return;
        if (!_dragging && (Math.Abs(e.X - _down.X) > 3 || Math.Abs(e.Y - _down.Y) > 3)) _dragging = true;
        if (_dragging) { Location = new Point(Cursor.Position.X - _down.X, Cursor.Position.Y - _down.Y); Render(); }
    }

    protected override async void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        Capture = false;
        if (_dragging)
        {
            Location = Snap(Location);
            Render();
            int x = Left, y = Top; _main.Cfg = Core.Config.AppConfig.Update(c => { c.HoverBallX = x; c.HoverBallY = y; });
            return;
        }
        if ((DateTime.Now - _lastClick).TotalMilliseconds < SystemInformation.DoubleClickTime) { _lastClick = DateTime.MinValue; _main.ShowWindow(); return; }
        _lastClick = DateTime.Now;
        await Task.Delay(SystemInformation.DoubleClickTime);
        if (_lastClick != DateTime.MinValue && (DateTime.Now - _lastClick).TotalMilliseconds >= SystemInformation.DoubleClickTime - 20)
            await _main.CycleProfileAsync();
    }

    Point Snap(Point p)
    {
        var a = Screen.FromPoint(p).WorkingArea;
        int edge = (int)(28 * DeviceDpi / 96f), m = (int)(6 * DeviceDpi / 96f);
        if (p.X - a.Left < edge) p.X = a.Left + m;
        if (a.Right - (p.X + Width) < edge) p.X = a.Right - Width - m;
        if (p.Y - a.Top < edge) p.Y = a.Top + m;
        if (a.Bottom - (p.Y + Height) < edge) p.Y = a.Bottom - Height - m;
        return Clamp(p);
    }

    Point Clamp(Point p)
    {
        var a = Screen.FromPoint(p).WorkingArea;
        return new Point(Math.Clamp(p.X, a.Left, a.Right - D), Math.Clamp(p.Y, a.Top, a.Bottom - D));
    }
}
