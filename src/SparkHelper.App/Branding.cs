using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace SparkHelper.App;

/// <summary>
/// SparkHelper brand: a four-point spark (with a small companion sparkle) on a dark rounded tile.
/// All icons are drawn from the same vector geometry, so the .ico, tray glyphs, window icon and README art match and
/// stay crisp at any DPI. Palette is mint → teal (deliberately not NVIDIA green).
/// </summary>
internal static class Branding
{
    public static readonly Color Mint = Color.FromArgb(0x3F, 0xE0, 0xA8);      // brand accent
    public static readonly Color MintLight = Color.FromArgb(0x9C, 0xF7, 0xC6);
    public static readonly Color Teal = Color.FromArgb(0x14, 0xA9, 0x9A);
    public static readonly Color Ember = Color.FromArgb(0xFF, 0x6B, 0x4A);     // Performance
    public static readonly Color Sky = Color.FromArgb(0x5A, 0xA9, 0xFF);       // Battery Saver
    public static readonly Color Slate = Color.FromArgb(0xA0, 0xA4, 0xAA);     // Windows defaults / custom
    static readonly Color TileTop = Color.FromArgb(0x23, 0x28, 0x30), TileBottom = Color.FromArgb(0x0E, 0x10, 0x13), TileEdge = Color.FromArgb(0x34, 0x3B, 0x45);

    public static Color ProfileColor(string? profile) => (profile ?? "").ToLowerInvariant() switch
    {
        "performance" => Ember,
        "efficient" => Mint,
        "battery saver" => Sky,
        _ => Slate,
    };

    /// <summary>
    /// Four-point star with concave sides inside <paramref name="r"/>. <paramref name="pinch"/> controls how thin the
    /// arms are (0.0 = diamond, ~0.85 = needle-like).
    /// </summary>
    public static GraphicsPath Spark(RectangleF r, float pinch = 0.62f)
    {
        float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, hw = r.Width / 2, hh = r.Height / 2;
        PointF top = new(cx, r.Top), right = new(r.Right, cy), bottom = new(cx, r.Bottom), left = new(r.Left, cy);
        // Control points pulled toward the centre give the concave "sparkle" sides.
        float k = pinch;
        PointF C(float dx, float dy) => new(cx + dx, cy + dy);
        var p = new GraphicsPath();
        p.AddBezier(top, C(hw * (1 - k) * 0.35f, -hh * (1 - k)), C(hw * (1 - k), -hh * (1 - k) * 0.35f), right);
        p.AddBezier(right, C(hw * (1 - k), hh * (1 - k) * 0.35f), C(hw * (1 - k) * 0.35f, hh * (1 - k)), bottom);
        p.AddBezier(bottom, C(-hw * (1 - k) * 0.35f, hh * (1 - k)), C(-hw * (1 - k), hh * (1 - k) * 0.35f), left);
        p.AddBezier(left, C(-hw * (1 - k), -hh * (1 - k) * 0.35f), C(-hw * (1 - k) * 0.35f, -hh * (1 - k)), top);
        p.CloseFigure();
        return p;
    }

    static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        float d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    static Graphics Hq(Bitmap b)
    {
        var g = Graphics.FromImage(b);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(Color.Transparent);
        return g;
    }

    /// <summary>App icon: dark tile + gradient spark + companion sparkle (dropped below 24 px for legibility).</summary>
    public static Bitmap RenderAppIcon(int size, Color? accent = null)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Hq(bmp);
        float s = size;
        float inset = size <= 20 ? 0.5f : s * 0.04f;
        var tile = new RectangleF(inset, inset, s - inset * 2 - (size <= 20 ? 0 : 0.5f), s - inset * 2 - (size <= 20 ? 0 : 0.5f));
        using (var tp = RoundedRect(tile, s * 0.22f))
        {
            using var tb = new LinearGradientBrush(tile, TileTop, TileBottom, LinearGradientMode.Vertical);
            g.FillPath(tb, tp);
            if (size >= 24) { using var edge = new Pen(TileEdge, Math.Max(1f, s / 128f)); g.DrawPath(edge, tp); }
        }

        Color a = accent ?? Mint;
        Color light = accent is null ? MintLight : Blend(a, Color.White, 0.45f), dark = accent is null ? Teal : Blend(a, Color.Black, 0.25f);
        bool tiny = size < 24;
        if (tiny)
        {
            // 16-20 px: the spark alone, as big and fat as possible.
            var r0 = new RectangleF(s * 0.12f, s * 0.12f, s * 0.76f, s * 0.76f);
            using var sp0 = Spark(r0, 0.42f);
            using var f0 = new LinearGradientBrush(r0, light, dark, 45f);
            g.FillPath(f0, sp0);
            return bmp;
        }

        // Gauge: a 270° arc open at the bottom (a tuning dial) with a bright tip; the spark sits at its centre.
        float cx = s * 0.5f, cy = s * 0.52f, rad = s * 0.315f, stroke = Math.Max(2f, s * 0.06f);
        var ring = new RectangleF(cx - rad, cy - rad, rad * 2, rad * 2);
        using (var track = new Pen(Color.FromArgb(38, 200, 215, 225), stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(track, ring, 135, 270);
        // Brush area must cover the whole stroke, otherwise the gradient tiles and leaves a light sliver at the edge.
        var arcArea = Inflate(ring, stroke);
        using (var arcBrush = new LinearGradientBrush(arcArea, dark, light, 0f) { WrapMode = WrapMode.TileFlipX })
        using (var level = new Pen(arcBrush, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(level, ring, 135, 205);   // ~76 % "level"
        double tipAngle = (135 + 205) * Math.PI / 180;
        float tx = cx + rad * (float)Math.Cos(tipAngle), ty = cy + rad * (float)Math.Sin(tipAngle), dot = stroke * 1.15f;
        if (size >= 48)
        {
            using var tipGlowPath = new GraphicsPath();
            tipGlowPath.AddEllipse(tx - dot * 1.4f, ty - dot * 1.4f, dot * 2.8f, dot * 2.8f);
            using var tipGlow = new PathGradientBrush(tipGlowPath) { CenterColor = Color.FromArgb(110, light), SurroundColors = new[] { Color.FromArgb(0, light) } };
            g.FillPath(tipGlow, tipGlowPath);
        }
        using (var tipBrush = new SolidBrush(Blend(light, Color.White, 0.5f)))
            g.FillEllipse(tipBrush, tx - dot / 2, ty - dot / 2, dot, dot);

        var main = new RectangleF(cx - s * 0.20f, cy - s * 0.215f, s * 0.40f, s * 0.43f);
        using (var sp = Spark(main, 0.6f))
        {
            if (size >= 48)
            {
                using var glowPath = Spark(Inflate(main, s * 0.045f), 0.5f);
                using var glow = new PathGradientBrush(glowPath) { CenterColor = Color.FromArgb(110, a), SurroundColors = new[] { Color.FromArgb(0, a) } };
                g.FillPath(glow, glowPath);
            }
            using var fill = new LinearGradientBrush(main, light, dark, 45f);
            g.FillPath(fill, sp);
        }
        return bmp;
    }

    // GitHub's mark in a 16-unit box, from GitHub's Octicons: a first absolute cubic segment from (8, 0), then relative
    // ones up to the outer circle, which an arc and one last segment close.
    static readonly float[] GitHubCubics = System.Text.RegularExpressions.Regex.Matches(
        "3.58 0 0 3.58 0 8 0 3.54 2.29 6.53 5.47 7.59.4.07.55-.17.55-.38 0-.19-.01-.82-.01-1.49-2.01.37-2.53-.49-2.69-.94-.09-.23-.48-.94-.82-1.13" +
        "-.28-.15-.68-.52-.01-.53.63-.01 1.08.58 1.23.82.72 1.21 1.87.87 2.33.66.07-.52.28-.87.51-1.07-1.78-.2-3.64-.89-3.64-3.95 0-.87.31-1.59.82-2.15" +
        "-.08-.2-.36-1.02.08-2.12 0 0 .67-.21 2.2.82.64-.18 1.32-.27 2-.27.68 0 1.36.09 2 .27 1.53-1.04 2.2-.82 2.2-.82.44 1.1.16 1.92.08 2.12.51.56.82 1.27.82 2.15" +
        " 0 3.07-1.87 3.75-3.65 3.95.29.25.54.73.54 1.48 0 1.07-.01 1.93-.01 2.2 0 .21.15.46.55.38",
        @"[-+]?(?:\d+\.?\d*|\.\d+)").Select(m => float.Parse(m.Value, System.Globalization.CultureInfo.InvariantCulture)).ToArray();

    /// <summary>GitHub's mark scaled into the square <paramref name="r"/>. It is used only on the button that opens the project's GitHub page.</summary>
    public static GraphicsPath GitHubMark(RectangleF r)
    {
        float k = Math.Min(r.Width, r.Height) / 16f, ox = r.X + (r.Width - 16 * k) / 2, oy = r.Y + (r.Height - 16 * k) / 2;
        PointF P(float x, float y) => new(ox + x * k, oy + y * k);
        var path = new GraphicsPath();
        float x = 8, y = 0;
        for (int i = 0; i + 5 < GitHubCubics.Length; i += 6)
        {
            // The first segment's numbers are absolute, the rest are offsets from the segment's start.
            float bx = i == 0 ? 0 : x, by = i == 0 ? 0 : y;
            float ex = bx + GitHubCubics[i + 4], ey = by + GitHubCubics[i + 5];
            path.AddBezier(P(x, y), P(bx + GitHubCubics[i], by + GitHubCubics[i + 1]), P(bx + GitHubCubics[i + 2], by + GitHubCubics[i + 3]), P(ex, ey));
            x = ex; y = ey;
        }
        // Along the outer circle (centre 8,8, radius 8) back to its rightmost point, then the top-right quarter.
        float start = (float)(Math.Atan2(y - 8, x - 8) * 180 / Math.PI);
        path.AddArc(ox, oy, 16 * k, 16 * k, start, -start);
        path.AddBezier(P(16, 8), P(16, 3.58f), P(12.42f, 0), P(8, 0));
        path.CloseFigure();
        return path;
    }

    /// <summary>
    /// Tray glyph: no tile (the taskbar is the background), spark in the profile colour with a thin dark rim so it
    /// reads on both light and dark taskbars. Rendered at the exact pixel size Windows asks for.
    /// </summary>
    public static Bitmap RenderTrayGlyph(int size, Color color)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Hq(bmp);
        float s = size, pad = Math.Max(0.75f, s * 0.04f);
        var r = new RectangleF(pad, pad, s - pad * 2, s - pad * 2);
        // Fatter arms at small sizes so the shape survives 16-20 px.
        using var sp = Spark(r, size <= 20 ? 0.36f : 0.44f);
        using (var rim = new Pen(Color.FromArgb(170, 10, 12, 14), Math.Max(1f, s / 16f)) { LineJoin = LineJoin.Round })
            g.DrawPath(rim, sp);
        using (var fill = new LinearGradientBrush(r, Blend(color, Color.White, 0.30f), Blend(color, Color.Black, 0.10f), 45f))
            g.FillPath(fill, sp);
        return bmp;
    }

    /// <summary>GitHub social preview (1280×640): icon + wordmark + tagline.</summary>
    public static Bitmap RenderSocialPreview()
    {
        const int W = 1280, H = 640;
        var bmp = new Bitmap(W, H, PixelFormat.Format32bppArgb);
        // Background and glow are computed per pixel and dithered. A brush gradient this dark and this wide has only
        // a few dozen 8-bit levels to cross hundreds of pixels, which shows as rings.
        var top = Color.FromArgb(0x15, 0x18, 0x1D); var bottom = Color.FromArgb(0x0A, 0x0B, 0x0D);
        var px = new byte[W * H * 4];
        var noise = new Random(20261217);
        for (int y = 0; y < H; y++)
        {
            float t = y / (H - 1f);
            for (int x = 0; x < W; x++)
            {
                // Elliptical glow behind the icon: centre (260, 320), radii 380 × 280, smooth falloff to nothing.
                float dx = (x - 260) / 380f, dy = (y - 320) / 280f, d = MathF.Min(1, MathF.Sqrt(dx * dx + dy * dy));
                float glow = 0.22f * (1 - d) * (1 - d) * (3 - 2 * (1 - d));
                float n = (float)noise.NextDouble() - 0.5f;
                int i = (y * W + x) * 4;
                px[i] = Level(bottom.B + (top.B - bottom.B) * (1 - t), Mint.B, glow, n);
                px[i + 1] = Level(bottom.G + (top.G - bottom.G) * (1 - t), Mint.G, glow, n);
                px[i + 2] = Level(bottom.R + (top.R - bottom.R) * (1 - t), Mint.R, glow, n);
                px[i + 3] = 255;
            }
        }
        using var g = Hq(bmp);   // clears the bitmap, so the background goes in through a second one
        using (var back = new Bitmap(W, H, PixelFormat.Format32bppArgb))
        {
            var data = back.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            System.Runtime.InteropServices.Marshal.Copy(px, 0, data.Scan0, px.Length);
            back.UnlockBits(data);
            g.DrawImageUnscaled(back, 0, 0);
        }
        using (var icon = RenderAppIcon(300)) g.DrawImage(icon, 110, 170, 300, 300);
        using var title = new Font("Segoe UI Semibold", 92, GraphicsUnit.Pixel);
        using var white = new SolidBrush(Color.FromArgb(240, 242, 245));
        using var mint = new SolidBrush(Mint);
        using var dim = new SolidBrush(Color.FromArgb(150, 156, 165));
        var typo = StringFormat.GenericTypographic;   // no GDI+ padding, so the two halves of the wordmark touch
        g.DrawString("Spark", title, white, 476, 186, typo);
        float w = g.MeasureString("Spark", title, int.MaxValue, typo).Width;
        g.DrawString("Helper", title, mint, 476 + w + 2, 186, typo);
        // The lines below start under the wordmark's descender ("p") and never run past the right margin.
        Line("Your RTX Spark laptop as a 24/7 local AI node", 34, white, 330);
        Line("Sustained performance · three power profiles · live watts", 26, dim, 390);
        Line("Windows on Arm · native Arm64 · no driver · no Windows service", 26, dim, 428);
        return bmp;

        static byte Level(float background, byte accent, float glow, float n) =>
            (byte)Math.Clamp((int)MathF.Round(background + (accent - background) * glow + n), 0, 255);

        void Line(string text, float size, Brush brush, float y)
        {
            const float Left = 478, MaxWidth = W - Left - 64;
            for (; size > 12; size -= 1)
            {
                using var probe = new Font("Segoe UI", size, GraphicsUnit.Pixel);
                if (g.MeasureString(text, probe, int.MaxValue, typo).Width <= MaxWidth) break;
            }
            using var font = new Font("Segoe UI", size, GraphicsUnit.Pixel);
            g.DrawString(text, font, brush, Left, y, typo);
        }
    }

    /// <summary>Writes a multi-resolution .ico with PNG-compressed entries (supported since Windows Vista).</summary>
    public static void WriteIco(string path, IEnumerable<Bitmap> images)
    {
        var pngs = images.Select(b => { using var ms = new MemoryStream(); b.Save(ms, ImageFormat.Png); return (b.Width, Data: ms.ToArray()); }).ToList();
        using var fs = File.Create(path);
        using var w = new BinaryWriter(fs);
        w.Write((short)0); w.Write((short)1); w.Write((short)pngs.Count);
        int offset = 6 + 16 * pngs.Count;
        foreach (var (size, data) in pngs)
        {
            w.Write((byte)(size >= 256 ? 0 : size)); w.Write((byte)(size >= 256 ? 0 : size));
            w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
            w.Write(data.Length); w.Write(offset);
            offset += data.Length;
        }
        foreach (var (_, data) in pngs) w.Write(data);
    }

    public static readonly int[] IcoSizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };

    /// <summary>Hidden: <c>SparkHelper.exe --export-brand &lt;dir&gt;</c> regenerates all brand assets.</summary>
    public static void ExportAll(string dir)
    {
        Directory.CreateDirectory(dir);
        var icons = IcoSizes.Select(s => RenderAppIcon(s)).ToList();
        WriteIco(Path.Combine(dir, "app.ico"), icons);
        foreach (var b in icons) b.Dispose();
        using (var logo = RenderAppIcon(512)) logo.Save(Path.Combine(dir, "logo-512.png"), ImageFormat.Png);
        using (var social = RenderSocialPreview()) social.Save(Path.Combine(dir, "social-preview.png"), ImageFormat.Png);
        // Tray glyph preview sheet: profiles × sizes, on dark and light taskbar backgrounds.
        int[] sizes = { 16, 20, 24, 28, 32 };
        var profiles = new[] { "Performance", "Efficient", "Battery Saver", "Windows" };
        using var sheet = new Bitmap(40 + sizes.Length * 48, 20 + profiles.Length * 2 * 44, PixelFormat.Format32bppArgb);
        using (var g = Hq(sheet))
        {
            for (int pi = 0; pi < profiles.Length; pi++)
                for (int band = 0; band < 2; band++)
                {
                    int y = 10 + (pi * 2 + band) * 44;
                    using var bg = new SolidBrush(band == 0 ? Color.FromArgb(32, 32, 32) : Color.FromArgb(243, 243, 243));
                    g.FillRectangle(bg, 0, y - 6, sheet.Width, 44);
                    for (int si = 0; si < sizes.Length; si++)
                    {
                        using var gl = RenderTrayGlyph(sizes[si], ProfileColor(profiles[pi]));
                        g.DrawImageUnscaled(gl, 20 + si * 48, y + (32 - sizes[si]) / 2);
                    }
                }
        }
        sheet.Save(Path.Combine(dir, "tray-preview.png"), ImageFormat.Png);
    }

    // ---- helpers
    static RectangleF Inflate(RectangleF r, float d) => new(r.X - d, r.Y - d, r.Width + 2 * d, r.Height + 2 * d);
    static Color Blend(Color a, Color b, float t) => Color.FromArgb(a.A, (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

    /// <summary>Creates an Icon from a bitmap; dispose the returned owner to free the native handle.</summary>
    public static IconHandle ToIcon(Bitmap b) => new(b.GetHicon());

    public sealed class IconHandle : IDisposable
    {
        readonly IntPtr _h;
        public Icon Icon { get; }
        public IconHandle(IntPtr h) { _h = h; Icon = Icon.FromHandle(h); }
        public void Dispose() { Icon.Dispose(); DestroyIcon(_h); }
    }
}
