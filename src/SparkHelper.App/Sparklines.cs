using System.Drawing.Drawing2D;

namespace SparkHelper.App;

/// <summary>Four small live graphs (GPU W, SoC °C, CPU %, system W) with the latest value, last ~2 minutes.</summary>
internal sealed class Sparklines : Control
{
    const int Capacity = 120;
    readonly (string Label, string Unit, Color Color, float FixedMax, Queue<float?> Data)[] _series =
    {
        ("GPU", "W", Color.FromArgb(118, 185, 0), 0, new()),
        ("SoC", "°C", Color.FromArgb(255, 150, 60), 105, new()),
        ("CPU", "%", Color.FromArgb(80, 160, 255), 100, new()),
        ("System", "W", Color.FromArgb(200, 120, 255), 0, new()),
    };

    public Sparklines()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Height = 56;
    }

    /// <param name="fourthLabel">What the fourth graph shows: "System" (battery gauge) on battery, the metered sum on AC,
    /// where the laptop has no meter for its total draw. The graph restarts when this changes.</param>
    public void Add(double? gpuW, double? socC, double? cpuPct, double? sysW, string fourthLabel = "System")
    {
        if (_series[3].Label != fourthLabel)
        {
            _series[3].Label = fourthLabel;
            _series[3].Data.Clear();
        }
        var v = new[] { gpuW, socC, cpuPct, sysW };
        for (int i = 0; i < _series.Length; i++)
        {
            var q = _series[i].Data;
            q.Enqueue(v[i] is double d ? (float)d : null);
            while (q.Count > Capacity) q.Dequeue();
        }
        if (Visible) Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        float scale = DeviceDpi / 96f;
        int n = _series.Length, gap = (int)(6 * scale);
        float cellW = (Width - gap * (n - 1)) / (float)n;
        using var small = new Font(Font.FontFamily, 7.5f);
        using var dim = new SolidBrush(Color.FromArgb(150, 150, 155));
        for (int i = 0; i < n; i++)
        {
            var (label, unit, color, fixedMax, data) = _series[i];
            var r = new RectangleF(i * (cellW + gap), 0, cellW, Height - 1);
            using (var bg = new SolidBrush(Color.FromArgb(32, 32, 36))) g.FillRectangle(bg, r);
            var vals = data.ToArray();
            float? last = vals.LastOrDefault(v => v.HasValue);
            string head = last is float lv ? $"{label} {lv:0.#}{unit}" : $"{label} –";
            g.DrawString(head, small, dim, r.X + 3 * scale, r.Y + 2 * scale);
            float max = fixedMax > 0 ? fixedMax : Math.Max(5, vals.Where(v => v.HasValue).Select(v => v!.Value).DefaultIfEmpty(0).Max() * 1.15f);
            float top = r.Y + 16 * scale, h = r.Height - 18 * scale;   // scaled: the heading overlapped the graph at 150–200 %
            var pts = new List<PointF>();
            for (int k = 0; k < vals.Length; k++)
            {
                if (vals[k] is not float v) { if (pts.Count > 1) Draw(g, pts, color); pts.Clear(); continue; }
                float x = r.Right - (vals.Length - 1 - k) * (r.Width / (Capacity - 1));
                pts.Add(new PointF(x, top + h - Math.Clamp(v / max, 0, 1) * h));
            }
            if (pts.Count > 1) Draw(g, pts, color);
        }
    }

    static void Draw(Graphics g, List<PointF> pts, Color c)
    {
        using var pen = new Pen(c, 1.5f);
        g.DrawLines(pen, pts.ToArray());
    }
}
