using System.Globalization;
using SparkHelper.Core.Config;
using SparkHelper.Core.Memory;

namespace SparkHelper.App;

/// <summary>Pick a workload, get a recommended RAM/VRAM split within the firmware's limits, plus the full what-if table.</summary>
internal sealed class MemoryPlannerForm : Form
{
    readonly MemoryReport _m;
    readonly AllocationView _fw;
    readonly ComboBox _preset = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
    readonly NumericUpDown _custom = new() { Minimum = 1, Maximum = 128, DecimalPlaces = 0, Value = 24, Width = 70 };
    readonly NumericUpDown _os = new() { Minimum = 8, Maximum = 64, Value = 16, Width = 70 };
    readonly TextBox _out = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Consolas", 9f) };

    public MemoryPlannerForm(AppConfig cfg)
    {
        _m = UnifiedMemory.Read();
        _fw = AllocationStore.Get(cfg, _m);
        Text = "Memory planner — RAM / VRAM split";
        StartPosition = FormStartPosition.CenterParent;
        float s = DeviceDpi / 96f;
        Size = new Size((int)(640 * s), (int)(560 * s));
        MinimizeBox = false; MaximizeBox = false;
        BackColor = Color.FromArgb(28, 28, 30); ForeColor = Color.FromArgb(235, 235, 235);
        Font = new Font("Segoe UI", 9.5f);
        _out.BackColor = Color.FromArgb(40, 40, 44); _out.ForeColor = ForeColor; _out.BorderStyle = BorderStyle.None;

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(10), WrapContents = true };
        top.Controls.Add(new Label { Text = "Workload", AutoSize = true, Margin = new Padding(0, 6, 6, 0) });
        foreach (var p in MemoryPlanner.Presets) _preset.Items.Add(p.Name);
        _preset.Items.Add("Custom GPU memory (GB) →");
        _preset.SelectedIndex = 0;
        top.Controls.Add(_preset);
        top.Controls.Add(_custom);
        top.Controls.Add(new Label { Text = "Keep for Windows (GB)", AutoSize = true, Margin = new Padding(12, 6, 6, 0) });
        top.Controls.Add(_os);
        var open = new Button { Text = "Open NVIDIA app…", AutoSize = true, FlatStyle = FlatStyle.Flat };
        open.Click += (_, _) => UnifiedMemory.OpenNvidiaApp();
        top.Controls.Add(open);
        Controls.Add(_out);
        Controls.Add(top);

        _preset.SelectedIndexChanged += (_, _) => Recalc();
        _custom.ValueChanged += (_, _) => { _preset.SelectedIndex = _preset.Items.Count - 1; Recalc(); };
        _os.ValueChanged += (_, _) => Recalc();
        Recalc();
    }

    void Recalc()
    {
        int i = _preset.SelectedIndex;
        double need = i < MemoryPlanner.Presets.Count ? MemoryPlanner.Presets[i].GpuGB : (double)_custom.Value;
        var plan = MemoryPlanner.Plan(_m, _fw.Info, need, (double)_os.Value);
        var f = _fw.Info;
        var lines = new List<string>
        {
            $"Installed {_m.InstalledGB:0} GB · now: GPU {f.ActiveMiB / 1024.0:0.#} GB dedicated, Windows {_m.OsVisibleGB:0.#} GB" + (f.RestartPending ? $" · RESTART PENDING → {f.CurrentMiB / 1024.0:0.#} GB" : ""),
            $"Firmware: {f.MinMiB / 1024.0:0.#}–{f.MaxMiB / 1024.0:0.#} GB in {f.StepMiB} MiB steps  [{_fw.SourceText}]",
            "",
            $"Needs  : {(need >= 999 ? "maximum" : $"{need:0.#} GB")} GPU, ≥ {_os.Value} GB for Windows",
            $"Plan   : GPU {plan.RecommendedMiB} MiB ({plan.Split.CarveoutGB:0.#} GB) · Windows {plan.Split.OsVisibleGB:0.#} GB · GPU may borrow {plan.Split.SharedGB:0.#} GB · CPU-only {plan.Split.CpuOnlyGB:0.#} GB",
        };
        lines.AddRange(plan.Notes.Select(n => "  • " + n));
        lines.Add("");
        lines.Add("What-if (NVIDIA rule: GPU may borrow Windows RAM − 16 GB, clamped to 50–80 %)");
        lines.Add("  GPU dedicated        Windows   GPU can borrow   CPU-only   GPU total");
        foreach (var p in UnifiedMemory.ProjectOptions(_m, f))
        {
            int mib = (int)Math.Round(p.CarveoutGB * 1024);
            string tag = Math.Abs(mib - f.ActiveMiB) < f.StepMiB ? "  ← now" : mib == plan.RecommendedMiB ? "  ← plan" : "";
            lines.Add(string.Format(CultureInfo.InvariantCulture, "  {0,6:0.#} GB ({1,6})  {2,6:0} GB   {3,9:0.0} GB   {4,6:0.0} GB   {5,6:0.0} GB{6}",
                p.CarveoutGB, mib, p.OsVisibleGB, p.SharedGB, p.CpuOnlyGB, p.GpuTotalGB, tag));
        }
        lines.Add("");
        lines.Add("SparkHelper cannot write the split itself: only NVIDIA's signed, elevated component may (see docs/RESEARCH.md).");
        _out.Text = string.Join(Environment.NewLine, lines);
    }
}
