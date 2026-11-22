namespace SparkHelper.App;

/// <summary>Small non-activating on-screen notice (profile changes), bottom-centre above the taskbar.</summary>
internal sealed class OsdForm : Form
{
    readonly System.Windows.Forms.Timer _hide = new() { Interval = 1600 };
    readonly Label _title = new() { AutoSize = false, TextAlign = ContentAlignment.MiddleCenter, Dock = DockStyle.Top, ForeColor = Color.White };
    readonly Label _sub = new() { AutoSize = false, TextAlign = ContentAlignment.MiddleCenter, Dock = DockStyle.Fill, ForeColor = Color.FromArgb(170, 170, 175) };

    public OsdForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(28, 28, 30);
        Opacity = 0.94;
        float s = DeviceDpi / 96f;
        Size = new Size((int)(260 * s), (int)(64 * s));
        _title.Font = new Font("Segoe UI Semibold", 13f);
        _title.Height = (int)(34 * s);
        _sub.Font = new Font("Segoe UI", 8.5f);
        Controls.Add(_sub); Controls.Add(_title);
        _hide.Tick += (_, _) => { _hide.Stop(); Hide(); };
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 /* WS_EX_NOACTIVATE */ | 0x00000080 /* WS_EX_TOOLWINDOW */ | 0x00000008 /* WS_EX_TOPMOST */;
            return cp;
        }
    }

    public void ShowMessage(string title, string subtitle, Color accent)
    {
        _title.Text = title;
        _title.ForeColor = accent;
        _sub.Text = subtitle;
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 800);
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Bottom - Height - (int)(48 * DeviceDpi / 96f));
        Show();
        _hide.Stop(); _hide.Start();
    }
}
