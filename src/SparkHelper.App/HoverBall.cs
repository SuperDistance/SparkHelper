using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using SparkHelper.Core.Config;
using SparkHelper.Core.Sensors;

namespace SparkHelper.App;

/// <summary>
/// Floating live-stats ball (per-pixel-alpha layered window, never steals focus).
/// All view: total watts (system draw on battery, CPU+GPU+NPU on AC) with CPU and GPU watts below. Cycle view: one big
/// reading rotating total → CPU → GPU. Ring: SoC temperature (0–100 °C) in the profile colour.
/// Click = open SparkHelper · drag = move (snaps to screen edges) · right-click = profiles and display options.
/// </summary>
internal sealed class HoverBall : Form
{
    static readonly Color CpuColor = Color.FromArgb(124, 192, 255), GpuColor = Color.FromArgb(118, 226, 160);
    static readonly TimeSpan CycleEvery = TimeSpan.FromSeconds(3);

    readonly MainForm _main;
    // ShowAlways: the ball never becomes the active window, and a tooltip otherwise shows only on active windows.
    readonly ToolTip _tip = new() { InitialDelay = 400, ReshowDelay = 200, AutoPopDelay = 20000, ShowAlways = true };
    string? _tipText;
    readonly System.Windows.Forms.Timer _cycleTimer = new() { Interval = (int)CycleEvery.TotalMilliseconds };
    Color _accent = Branding.Mint;
    BallReadings _r = new(null, "cpu+gpu", null, null, null);
    HoverBallView _view;
    int _cycle;    // 0 total, 1 CPU, 2 GPU
    float _ring;   // 0..1
    bool _warn;
    Point _down;
    bool _dragging;
    readonly ToolStripMenuItem _viewMenu = new("Show");

    int D => (int)Math.Round((_view == HoverBallView.All ? 74 : 64) * DeviceDpi / 96f);

    public HoverBall(MainForm main)
    {
        _main = main;
        Text = "SparkHelper hover ball";
        Cursor = Cursors.Hand;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        var cfg = main.Cfg;
        _view = cfg.HoverBallView;
        Size = new Size(D, D);
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 800);
        var pos = cfg.HoverBallX == -1 && cfg.HoverBallY == -1
            ? new Point(area.Right - D - 24, area.Top + area.Height / 3) : new Point(cfg.HoverBallX, cfg.HoverBallY);
        Location = Clamp(pos);
        var menu = new ContextMenuStrip();
        // The profile entries sit above the first separator; they are rebuilt each time the menu opens, so added and
        // deleted profiles show and an entry never applies a profile that has since been changed.
        var profiles = new List<ToolStripMenuItem>();
        void FillProfiles()
        {
            foreach (var old in profiles)
            {
                menu.Items.Remove(old);
                old.Dispose();
            }
            profiles.Clear();
            foreach (var m in _main.Cfg.Modes)
            {
                var item = new ToolStripMenuItem(m.Name.Replace("&", "&&"), null, async (_, _) => await _main.ApplyModeAsync(m)) { Tag = m.Name };
                menu.Items.Insert(profiles.Count, item);
                profiles.Add(item);
            }
        }
        menu.Items.Add(new ToolStripSeparator());
        foreach (var (v, label) in new[] { (HoverBallView.All, "Total + CPU + GPU"), (HoverBallView.Cycle, "Cycle every 3 s"),
                     (HoverBallView.Total, "Total only"), (HoverBallView.Cpu, "CPU only"), (HoverBallView.Gpu, "GPU only") })
        {
            var item = new ToolStripMenuItem(label) { Tag = v };
            item.Click += (_, _) => { _main.Cfg = Core.Config.AppConfig.Update(c => c.HoverBallView = v); SetView(v); };
            _viewMenu.DropDownItems.Add(item);
        }
        menu.Items.Add(_viewMenu);
        menu.Items.Add("Sustained performance…", null, (_, _) => _main.OpenSustained());
        menu.Items.Add("Open SparkHelper", null, (_, _) => _main.ShowWindow());
        menu.Items.Add("Hide ball", null, (_, _) => _main.ShowBall(false));
        menu.Opening += (_, _) =>
        {
            _main.Interactive();
            FillProfiles();
            foreach (ToolStripMenuItem i in _viewMenu.DropDownItems) i.Checked = (HoverBallView)i.Tag! == _view;
            var now = _main.Cfg;
            foreach (var item in profiles)
                item.Checked = !now.Suspended && string.Equals(item.Tag as string, now.CurrentMode, StringComparison.OrdinalIgnoreCase);
        };
        ContextMenuStrip = menu;
        // Undocking a monitor or changing its scaling can leave the ball outside every screen: bring it back.
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        _cycleTimer.Tick += (_, _) => { _cycle = (_cycle + 1) % 3; Render(); };
        if (_view == HoverBallView.Cycle) _cycleTimer.Start();
    }

    /// <summary>Switch what the ball shows (keeps the ball's centre where it was).</summary>
    public void SetView(HoverBallView view)
    {
        if (view == _view) return;
        var centre = new Point(Left + Width / 2, Top + Height / 2);
        _view = view;
        _cycle = 0;
        if (view == HoverBallView.Cycle) _cycleTimer.Start(); else _cycleTimer.Stop();
        Size = new Size(D, D);
        Location = Clamp(new Point(centre.X - D / 2, centre.Y - D / 2));
        Render();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
            _cycleTimer.Dispose(); _tip.Dispose();
        }
        base.Dispose(disposing);
    }

    void OnDisplayChanged(object? sender, EventArgs e)
    {
        if (IsDisposed || !IsHandleCreated) return;
        BeginInvoke(Refit);
    }

    /// <summary>Right size for this screen's scaling, and inside a screen.</summary>
    void Refit()
    {
        if (IsDisposed) return;
        Size = new Size(D, D);
        Location = Clamp(Location);
        Render();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (!_dragging) BeginInvoke(Refit); else Size = new Size(D, D);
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

    /// <param name="profile">The profile in effect, or null while Windows defaults are restored (grey ring).</param>
    public void SetProfile(string? profile) { _accent = Branding.ProfileColor(profile); Render(); }

    public void Update(SensorSnapshot s)
    {
        var b = s.Battery;
        _r = BallReadings.From(s);
        double t = s.MaxThermalC ?? 0;
        _ring = (float)Math.Clamp(t / 100.0, 0, 1);
        _warn = t >= 90;
        string tip =
            $"{_main.Cfg.CurrentMode}\n{_r.Describe()}\n" +
            $"\nCPU {BallReadings.Format(_r.CpuW)} W · {s.Cpu.UtilPct:0}% · {s.Cpu.FreqMHz:0} MHz" +
            $"\nGPU {BallReadings.Format(_r.GpuW)} W · {s.Gpu?.ClockMHz} MHz · {s.Gpu?.UtilPct}%\nSoC {t:0} °C" +
            (b is null ? "" : $"\nBattery {b.Percent:0}%{(b.Charging ? " (charging)" : b.Discharging ? "" : " (on AC)")}") +
            "\n\nClick: open SparkHelper · drag: move · right-click: profiles and display options";
        // Setting the same text again closes a tooltip that is open: only when it changed, and not while one is read.
        if (tip != _tipText && !Bounds.Contains(Cursor.Position)) { _tipText = tip; _tip.SetToolTip(this, tip); }
        else if (_tipText is null) { _tipText = tip; _tip.SetToolTip(this, tip); }
        // Drawing the ball is most of a tray tick: skip it when it would come out the same picture.
        string picture = $"{_view}|{_cycle}|{_warn}|{(int)(_ring * 540)}|{BallReadings.Format(_r.TotalW)}|{_r.TotalLabel}|" +
            $"{BallReadings.Format(_r.CpuW)}|{BallReadings.Format(_r.GpuW)}|{Temp}|{_accent.ToArgb()}|{D}";
        if (picture == _picture) return;
        _picture = picture;
        Render();
    }

    string? _picture;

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
            // The ring is always the active profile's colour (as on the profile cards and the tray icon). A hot SoC
            // shows in the temperature number, which turns amber: an amber ring looked like another profile.
            using (var arc = new Pen(_accent, ringW) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                if (_ring > 0.01f) g.DrawArc(arc, ring, 135, 270 * _ring);
            if (_view == HoverBallView.All) DrawAll(g, d, s); else DrawOne(g, d, s);
        }
        SetBitmap(bmp);
    }

    // Fonts are sized in pixels for this DPI (points on a 96-dpi bitmap came out too small on scaled displays).
    static Font Px(string face, float pt, float s, FontStyle style = FontStyle.Regular) => new(face, pt * 96f / 72f * s, style, GraphicsUnit.Pixel);
    static readonly StringFormat Centre = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
    static readonly Color Fg = Color.FromArgb(240, 242, 245), Dim = Color.FromArgb(160, 166, 175);
    string Temp => _r.TempC is double t ? $"{t:0}°" : "";

    void DrawAll(Graphics g, int d, float s)
    {
        using var big = Px("Segoe UI Semibold", 14f, s);
        using var small = Px("Segoe UI Semibold", 7f, s);
        using var tiny = Px("Segoe UI", 5.6f, s);
        using var fg = new SolidBrush(Fg);
        using var dim = new SolidBrush(Dim);
        using var cpu = new SolidBrush(CpuColor);
        using var gpu = new SolidBrush(GpuColor);
        using var temp = new SolidBrush(_warn ? Theme.Warn : _accent);
        g.DrawString(BallReadings.Format(_r.TotalW), big, fg, new RectangleF(0, d * 0.15f, d, d * 0.31f), Centre);
        g.DrawString($"W {_r.TotalLabel}", tiny, dim, new RectangleF(0, d * 0.45f, d, d * 0.11f), Centre);
        // CPU | GPU on one row, each centred in its half, with a thin divider.
        float row = d * 0.565f, h = d * 0.14f;
        g.DrawString(BallReadings.Format(_r.CpuW), small, cpu, new RectangleF(d * 0.17f, row, d * 0.33f, h), Centre);
        g.DrawString(BallReadings.Format(_r.GpuW), small, gpu, new RectangleF(d * 0.50f, row, d * 0.33f, h), Centre);
        using (var sep = new Pen(Color.FromArgb(70, 200, 210, 220), Math.Max(1f, s * 0.8f))) g.DrawLine(sep, d * 0.5f, row + h * 0.2f, d * 0.5f, row + h * 0.8f);
        g.DrawString("cpu", tiny, cpu, new RectangleF(d * 0.17f, row + h * 0.82f, d * 0.33f, d * 0.09f), Centre);
        g.DrawString("gpu", tiny, gpu, new RectangleF(d * 0.50f, row + h * 0.82f, d * 0.33f, d * 0.09f), Centre);
        g.DrawString(Temp, tiny, temp, new RectangleF(0, d * 0.80f, d, d * 0.10f), Centre);
    }

    void DrawOne(Graphics g, int d, float s)
    {
        int which = _view switch { HoverBallView.Cpu => 1, HoverBallView.Gpu => 2, HoverBallView.Cycle => _cycle, _ => 0 };
        var (value, unit, color) = which switch
        {
            1 => (_r.CpuW, "W cpu", CpuColor),
            2 => (_r.GpuW, "W gpu", GpuColor),
            _ => (_r.TotalW, $"W {_r.TotalLabel}", Fg),
        };
        using var big = Px("Segoe UI Semibold", 13f, s);
        using var tiny = Px("Segoe UI", 6f, s);
        using var vb = new SolidBrush(Fg);
        using var ub = new SolidBrush(which == 0 ? Dim : color);
        using var temp = new SolidBrush(_warn ? Theme.Warn : _accent);
        g.DrawString(BallReadings.Format(value), big, vb, new RectangleF(0, d * 0.18f, d, d * 0.38f), Centre);
        g.DrawString(unit, tiny, ub, new RectangleF(0, d * 0.54f, d, d * 0.13f), Centre);
        if (_view == HoverBallView.Cycle)
        {
            // Three dots: which reading is showing.
            float r = 1.6f * s, gap = 6f * s, y = d * 0.705f;
            for (int i = 0; i < 3; i++)
            {
                var c = i == 1 ? CpuColor : i == 2 ? GpuColor : Fg;
                using var dot = new SolidBrush(i == _cycle ? c : Color.FromArgb(70, c));
                g.FillEllipse(dot, d / 2f + (i - 1) * gap - r, y - r, 2 * r, 2 * r);
            }
        }
        g.DrawString(Temp, tiny, temp, new RectangleF(0, d * 0.75f, d, d * 0.13f), Centre);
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
        _main.Interactive();
        if (e.Button == MouseButtons.Left) { _down = e.Location; _dragging = false; Capture = true; }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (e.Button != MouseButtons.Left) return;
        var drag = SystemInformation.DragSize;
        if (!_dragging && (Math.Abs(e.X - _down.X) > drag.Width / 2 || Math.Abs(e.Y - _down.Y) > drag.Height / 2)) _dragging = true;
        if (_dragging) { Location = new Point(Cursor.Position.X - _down.X, Cursor.Position.Y - _down.Y); Render(); }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        Capture = false;
        if (_dragging)
        {
            _dragging = false;
            Location = Snap(Location);
            Render();
            int x = Left, y = Top; _main.Cfg = Core.Config.AppConfig.Update(c => { c.HoverBallX = x; c.HoverBallY = y; });
            return;
        }
        _main.ShowWindow();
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
