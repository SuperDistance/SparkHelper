using System.ComponentModel;
using SparkHelper.Core.Config;
using SparkHelper.Core.Memory;

namespace SparkHelper.App;

/// <summary>Plan a GPU memory allocation and compare the available splits before changing it in the NVIDIA app.</summary>
internal sealed class MemoryPlannerForm : Form
{
    readonly MemoryReport _m;
    readonly AllocationView _fw;
    readonly ToolTip _tips = Theme.NewToolTip();
    readonly ComboBox _preset = new() { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Workload" };
    readonly NumericUpDown _custom = new() { Minimum = 1, Maximum = 128, Value = 24, AccessibleName = "GPU memory to plan for (GB)" };
    readonly NumericUpDown _os = new() { Minimum = 4, Maximum = 64, Value = 16, AccessibleName = "Keep for Windows (GB)" };
    /// <summary>Set while the GPU memory field follows the selected workload, so that does not count as a custom entry.</summary>
    bool _following;
    readonly Label _recommended = new() { Font = new Font("Segoe UI Semibold", 17f) };
    readonly Label _shared = new(), _current = new(), _pending = new(), _notes = new();
    readonly DataGridView _options = new()
    {
        AccessibleName = "Alternative memory splits",
        AccessibleDescription = "The GPU can borrow Windows memory minus 16 GB, within 50–80% of Windows memory.",
        Dock = DockStyle.Fill,
        Margin = Padding.Empty,
        ReadOnly = true,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        RowHeadersVisible = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells,
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
        EnableHeadersVisualStyles = false,
        MultiSelect = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        BackgroundColor = Theme.Card,
        GridColor = Theme.Border,
        BorderStyle = BorderStyle.None
    };

    public MemoryPlannerForm(AppConfig cfg)
    {
        _m = UnifiedMemory.Read();
        _fw = AllocationStore.Get(cfg, _m);
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "SparkHelper — Memory planner";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(700, 550);
        MinimumSize = new Size(650, 580);
        MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = Theme.Bg;
        ForeColor = Theme.Fg;
        Font = new Font("Segoe UI", 9.5f);
        BuildUi();

        _preset.SelectedIndexChanged += (_, _) => Recalc();
        _custom.ValueChanged += (_, _) =>
        {
            if (_following) return;
            int custom = _preset.Items.Count - 1;
            if (_preset.SelectedIndex == custom) Recalc();
            else _preset.SelectedIndex = custom;
        };
        _os.ValueChanged += (_, _) => Recalc();
        Recalc();
        ResumeLayout(true);
    }

    protected override void Dispose(bool disposing)
    {
        // The planner is created for each opening: its tooltip is not owned by any container, so release it here.
        if (disposing) _tips.Dispose();
        base.Dispose(disposing);
    }

    void BuildUi()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 1, RowCount = 4 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 3; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(layout);

        var inputs = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, RowCount = 2, Margin = new Padding(0, 0, 0, 14) };
        inputs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
        inputs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28));
        inputs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 26));
        inputs.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        inputs.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        foreach (var (label, control, column) in new (string, Control, int)[]
        {
            ("&Workload", _preset, 0),
            ("&GPU memory (GB)", _custom, 1),
            ("&Keep for Windows (GB)", _os, 2)
        })
        {
            var title = new Label { Text = label, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 8, 3), TabIndex = column * 2 };
            control.Dock = DockStyle.Fill;
            control.BackColor = Theme.Card;
            control.ForeColor = Theme.Fg;
            control.Margin = new Padding(0, 0, column == 2 ? 0 : 12, 0);
            control.TabIndex = title.TabIndex + 1;
            inputs.Controls.Add(title, column, 0);
            inputs.Controls.Add(control, column, 1);
        }
        // Each workload shows the dedicated memory it is planned with on this machine: games and desktop work scale
        // with the installed memory, models have a fixed size.
        double installed = Math.Round(_m.InstalledGB);
        foreach (var p in MemoryPlanner.Presets)
            _preset.Items.Add(p.GpuGB >= MemoryPlanner.Maximum ? p.Name : $"{p.Name}  ·  {p.GpuGBFor(installed):0.#} GB");
        _preset.Items.Add("Custom");
        _preset.SelectedIndex = 0;
        _os.Value = Math.Clamp((decimal)MemoryPlanner.DefaultOsReserveGB(installed), _os.Minimum, _os.Maximum);
        _tips.SetToolTip(_custom, Theme.Wrap(
            "Dedicated GPU memory to plan for. It follows the selected workload; type a value to plan for your own."));
        layout.Controls.Add(inputs, 0, 0);

        var result = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1,
            Padding = new Padding(14, 12, 14, 12), Margin = new Padding(0, 0, 0, 16), BackColor = Theme.Card
        };
        result.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.Controls.Add(result, 0, 1);
        var heading = new Label { Text = "Recommended split", Font = new Font("Segoe UI Semibold", 10f) };
        AddLine(result, heading);
        AddLine(result, _recommended);
        AddLine(result, _shared, bottom: 10);
        AddLine(result, _current);
        AddLine(result, _pending);
        AddLine(result, _notes, bottom: 8);
        var open = new FlatButton
        {
            Text = "Open NVIDIA app…", AccessibleDescription = "Opens the NVIDIA app to change GPU Memory Allocation.",
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Left, Margin = Padding.Empty, MinimumSize = new Size(0, 30),
            Padding = new Padding(12, 0, 12, 0)
        };
        open.Click += (_, _) =>
        {
            try
            {
                if (UnifiedMemory.OpenNvidiaApp()) return;
                MessageBox.Show(this, "Install the NVIDIA app to change GPU Memory Allocation.", "NVIDIA app unavailable",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Win32Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Could not open the NVIDIA app", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        result.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        result.Controls.Add(open, 0, result.RowCount++);

        var alternatives = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, Margin = Padding.Empty };
        alternatives.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.Controls.Add(alternatives, 0, 2);
        AddLine(alternatives, new Label { Text = "Alternative splits", Font = new Font("Segoe UI Semibold", 10f) });
        var f = _fw.Info;
        AddLine(alternatives, new Label
        {
            Text = $"Firmware range {f.MinMiB / 1024.0:0.#}–{f.MaxMiB / 1024.0:0.#} GB in {f.StepMiB} MiB steps · {_fw.SourceText}",
            ForeColor = Theme.Dim
        }, bottom: 6);

        _options.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Theme.Card, ForeColor = Theme.Fg, SelectionBackColor = Theme.CardSelected, SelectionForeColor = Theme.Accent
        };
        _options.ColumnHeadersDefaultCellStyle.BackColor = Theme.CardHover;
        _options.ColumnHeadersDefaultCellStyle.ForeColor = Theme.Fg;
        _options.ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.CardHover;
        _options.ColumnHeadersDefaultCellStyle.SelectionForeColor = Theme.Fg;
        foreach (var (name, weight) in new (string, float)[]
        {
            ("Dedicated GPU", 100), ("Windows", 65), ("GPU can borrow", 88), ("CPU-only", 65), ("GPU total", 65), ("Allocation", 100)
        })
            _options.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = name, FillWeight = weight, SortMode = DataGridViewColumnSortMode.NotSortable,
                DefaultCellStyle = new DataGridViewCellStyle { WrapMode = DataGridViewTriState.True }
            });
        layout.Controls.Add(_options, 0, 3);
    }

    /// <summary>Esc closes the planner.</summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (Theme.IsEscape(keyData) && ActiveControl is not ComboBox { DroppedDown: true }) { Close(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    static void AddLine(TableLayoutPanel panel, Label label, int bottom = 4)
    {
        int row = panel.RowCount++;
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        label.AutoSize = true;
        label.Dock = DockStyle.Fill;
        label.UseMnemonic = false;
        label.Margin = new Padding(0, 0, 0, bottom);
        panel.Controls.Add(label, 0, row);
    }

    void Recalc()
    {
        int i = _preset.SelectedIndex;
        bool preset = i >= 0 && i < MemoryPlanner.Presets.Count;
        double need = preset ? MemoryPlanner.Presets[i].GpuGBFor(Math.Round(_m.InstalledGB)) : (double)_custom.Value;
        if (preset && need < MemoryPlanner.Maximum)
        {
            _following = true;
            _custom.Value = Math.Clamp((decimal)need, _custom.Minimum, _custom.Maximum);
            _following = false;
        }
        var f = _fw.Info;
        var plan = MemoryPlanner.Plan(_m, f, need, (double)_os.Value);
        var split = plan.Split;
        bool hasActive = _fw.Source != AllocationSource.Estimated || _m.CarveoutGB.HasValue;
        bool belowTarget = split.OsVisibleGB < plan.MinOsGB || (!plan.Fits && need < MemoryPlanner.Maximum);

        _recommended.Text = $"{split.CarveoutGB:0.#} GB dedicated GPU  ·  {split.OsVisibleGB:0.#} GB Windows";
        _recommended.ForeColor = belowTarget ? Theme.Warn : Theme.Accent;
        _shared.Text = $"{plan.RecommendedMiB:N0} MiB dedicated  ·  GPU can borrow {split.SharedGB:0.#} GB  ·  {split.CpuOnlyGB:0.#} GB CPU-only";
        string active = hasActive ? $"{f.ActiveMiB / 1024.0:0.#} GB dedicated GPU" : "dedicated GPU unavailable";
        _current.Text = $"Current split · {active}  ·  {_m.OsVisibleGB:0.#} GB Windows  ·  {_m.InstalledGB:0.#} GB installed";
        _pending.Visible = f.RestartPending;
        _pending.ForeColor = Theme.Warn;
        _pending.Text = f.RestartPending ? $"Restart pending · {f.CurrentMiB / 1024.0:0.#} GB dedicated GPU selected in the NVIDIA app." : "";

        var notes = new List<string>(plan.Notes);
        if (f.RestartPending || !hasActive)
            notes.RemoveAll(note => note.StartsWith("Your current ", StringComparison.Ordinal));
        if (split.OsVisibleGB < plan.MinOsGB)
            notes.Insert(0, $"This split leaves Windows below the requested {plan.MinOsGB:0.#} GB.");
        if (plan.IsCurrent && (f.RestartPending || !hasActive))
            notes.Add($"Confirm {plan.RecommendedMiB} MiB in NVIDIA app › System › Advanced › GPU Memory Allocation. Restart to apply a change.");
        else if (plan.IsCurrent)
            notes.Add("To change the split, use NVIDIA app › System › Advanced › GPU Memory Allocation, then restart.");
        _notes.Text = string.Join(Environment.NewLine, notes);

        _options.Rows.Clear();
        _recommendedRow = -1;
        foreach (var p in UnifiedMemory.ProjectOptions(_m, f).Append(split).DistinctBy(p => p.CarveoutGB).OrderBy(p => p.CarveoutGB))
        {
            int mib = (int)Math.Round(p.CarveoutGB * 1024);
            bool current = hasActive && mib == f.ActiveMiB;
            bool recommended = mib == plan.RecommendedMiB;
            string allocation = (current, recommended) switch
            {
                (true, true) => "Current, recommended",
                (true, false) => "Current",
                (false, true) => "Recommended",
                _ when f.RestartPending && mib == f.CurrentMiB => "Pending restart",
                _ => ""
            };
            int row = _options.Rows.Add($"{p.CarveoutGB:0.#} GB ({mib:N0} MiB)", $"{p.OsVisibleGB:0.#} GB",
                $"{p.SharedGB:0.#} GB", $"{p.CpuOnlyGB:0.#} GB", $"{p.GpuTotalGB:0.#} GB", allocation);
            // The recommended row carries the accent colour.
            if (recommended) { _options.Rows[row].DefaultCellStyle.ForeColor = Theme.Accent; _recommendedRow = row; }
        }
        ShowRecommendedRow();
    }

    int _recommendedRow = -1;

    /// <summary>No row is selected (a selection would read as a choice), and the recommended row is scrolled into view.</summary>
    void ShowRecommendedRow()
    {
        try
        {
            _options.CurrentCell = null;
            _options.ClearSelection();
            if (_recommendedRow >= 0 && _recommendedRow < _options.Rows.Count && IsHandleCreated)
                _options.FirstDisplayedScrollingRowIndex = Math.Max(0, _recommendedRow - 2);
        }
        catch (InvalidOperationException) { }   // the grid has no room for a row yet
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        ShowRecommendedRow();
    }
}
