using System.Text.RegularExpressions;
using System.Windows.Forms.Automation;
using SparkHelper.Core.Config;
using SparkHelper.Core.Update;

namespace SparkHelper.App;

/// <summary>
/// Shows the installed and the latest version with the release notes, and installs the latest release on a click:
/// download from GitHub, SHA-256 check, replace the files, restart.
/// </summary>
internal sealed class UpdateForm : Form
{
    readonly MainForm _main;
    readonly Label _headline = new() { Font = new Font("Segoe UI Semibold", 13f), AutoEllipsis = true, UseMnemonic = false };
    readonly Label _versions = new() { ForeColor = Theme.Dim, AutoEllipsis = true, UseMnemonic = false };
    readonly TextBox _notes = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, TabStop = false,
        BackColor = Theme.Card, ForeColor = Theme.Fg, AccessibleName = "Release notes",
    };
    readonly Label _what = new() { ForeColor = Theme.Dim, UseMnemonic = false };
    readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 1000, Visible = false, AccessibleName = "Download progress" };
    readonly Label _status = new() { UseMnemonic = false, LiveSetting = AutomationLiveSetting.Polite, AccessibleName = "Status" };
    readonly PillToggle _daily = new() { Text = "Check daily" };
    readonly FlatButton _install = new() { Primary = true, Text = "Download and install" };
    readonly FlatButton _page = new() { Text = "Release page" };
    readonly FlatButton _close = new() { Text = "Close" };
    readonly ToolTip _tips = Theme.NewToolTip();
    UpdateCheck? _check;
    CancellationTokenSource? _download;
    bool _busy, _loading, _installing;

    static string AppFolder => AppContext.BaseDirectory;
    /// <summary>
    /// A single-file build that carries its own .NET runtime has no file for the core library; the framework-dependent
    /// build loads it from the installed runtime. That the path is empty in a single file is the point here (IL3000).
    /// </summary>
#pragma warning disable IL3000
    static bool SelfContained => string.IsNullOrEmpty(typeof(object).Assembly.Location);
#pragma warning restore IL3000

    public UpdateForm(MainForm main, UpdateCheck? known)
    {
        _main = main;
        _check = known;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "SparkHelper — Update";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = true;
        ClientSize = new Size(540, 462);
        BackColor = Theme.Bg;
        ForeColor = Theme.Fg;
        Font = new Font("Segoe UI", 9f);
        Icon = main.Icon;

        const int P = 16, W = 540 - 2 * P;
        Place(_headline, P, 14, W, 28);
        Place(_versions, P, 44, W, 18);
        var frame = new Panel { BackColor = Theme.Card, Padding = new Padding(10, 8, 4, 8) };
        Place(frame, P, 70, W, 226);
        _notes.Dock = DockStyle.Fill;
        frame.Controls.Add(_notes);
        Place(_what, P, 304, W, 52);
        Place(_progress, P, 362, W, 8);
        Place(_status, P, 374, W, 34);
        Place(_daily, P, 416, 142, 30);
        Place(_close, P + W - 76, 416, 76, 30);
        Place(_page, P + W - 76 - 8 - 104, 416, 104, 30);
        Place(_install, P + W - 76 - 8 - 104 - 8 - 152, 416, 152, 30);

        _tips.SetToolTip(_daily, Theme.Wrap("Asks GitHub when SparkHelper starts and once a day whether a newer release exists, and tells you when one does. Nothing is downloaded or installed until you choose to."));
        _daily.AccessibleDescription = "Asks GitHub when SparkHelper starts and once a day whether a newer release exists. Nothing is downloaded or installed until you choose to.";
        _daily.CheckedChanged += (_, _) => { if (!_loading) { bool on = _daily.Checked; _main.Cfg = AppConfig.Update(c => c.CheckForUpdates = on); } };
        _close.Click += (_, _) => Close();
        _page.Click += (_, _) => MainForm.OpenUrl(_check?.Latest is { PageUrl.Length: > 0 } latest && latest.PageUrl.StartsWith(UpdateClient.ProjectUrl, StringComparison.Ordinal)
            ? latest.PageUrl : UpdateClient.ReleasesUrl);
        _install.Click += async (_, _) => await InstallOrCancelAsync();
        Shown += async (_, _) => { if (_check is null) await CheckAsync(); };
        FormClosing += (_, e) =>
        {
            // Closing during a download cancels it; the file swap itself is not interrupted.
            if (_installing) { e.Cancel = true; return; }
            _download?.Cancel();
        };

        _loading = true;
        _daily.Checked = main.Cfg.CheckForUpdates;
        _loading = false;
        Render();
        ResumeLayout(true);

        void Place(Control c, int x, int y, int w, int h)
        {
            c.SetBounds(x, y, w, h);
            if (c is Label label) { label.AutoSize = false; label.BackColor = Theme.Bg; }
            Controls.Add(c);
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (Theme.IsEscape(keyData)) { Close(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    async Task CheckAsync()
    {
        if (_busy) return;
        _busy = true;
        _check = null;
        Render();
        try { _check = await _main.CheckForUpdateAsync(); }
        finally { _busy = false; }
        if (!IsDisposed) Render();
    }

    /// <summary>Why this copy cannot replace itself, or null when it can.</summary>
    static string? CannotInstall(ReleaseInfo latest)
    {
        if (System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.Arm64)
            return "Releases are built for Windows on Arm64; this copy runs on another architecture.";
        if (UpdateClient.PickPackage(latest, SelfContained) is null) return "This release has no ZIP for this kind of install.";
        if (!UpdateInstaller.CanWrite(AppFolder)) return $"SparkHelper cannot write to {AppFolder.TrimEnd('\\')}.";
        return null;
    }

    void Render()
    {
        string installed = _check?.Installed?.ToString() ?? UpdateClient.InstalledVersion?.ToString() ?? "a development build";
        _progress.Visible = false;
        _status.ForeColor = Theme.Dim;
        _status.Text = "";
        if (_check is null)
        {
            _headline.Text = "Checking for updates…";
            _versions.Text = $"Installed: {installed}";
            _notes.Text = "";
            _what.Text = "";
            _install.Text = "Check again";
            _install.Enabled = false;
            return;
        }
        _install.Enabled = true;
        if (_check.Latest is not { } latest)
        {
            _headline.Text = "Could not check for updates";
            _versions.Text = $"Installed: {installed}";
            _notes.Text = (_check.Problem ?? "GitHub gave no answer.") + "\r\n\r\nThe release page lists every version and its files.";
            _what.Text = "";
            _install.Text = "Check again";
            return;
        }
        string released = latest.Published is { } at ? $", released {at.LocalDateTime:d MMM yyyy}" : "";
        _notes.Text = Plain(latest.Notes);
        _notes.Select(0, 0);
        if (_check.State != UpdateState.Available)
        {
            _headline.Text = "SparkHelper is up to date";
            _versions.Text = $"Installed: {installed}  ·  Latest release: {latest.Version}{released}";
            _what.Text = "";
            _install.Text = "Check again";
            return;
        }
        var package = UpdateClient.PickPackage(latest, SelfContained);
        string size = package is null ? "" : $"  ·  {package.Size / 1048576.0:0} MB download";
        _headline.Text = $"SparkHelper {latest.Version} is available";
        _versions.Text = $"Installed: {installed}  ·  New: {latest.Version}{released}{size}";
        if (CannotInstall(latest) is { } reason)
        {
            _what.Text = reason + " Download the ZIP from the release page.";
            _install.Text = "Download and install";
            _install.Enabled = false;
            return;
        }
        _what.Text = $"Downloads the ZIP from GitHub, checks its SHA-256 checksum, replaces the files in {AppFolder.TrimEnd('\\')} and restarts SparkHelper. " +
                     "Your settings and the active profile stay as they are.";
        _install.Text = $"Update to {latest.Version}";
    }

    async Task InstallOrCancelAsync()
    {
        if (_download is not null) { _download.Cancel(); return; }
        if (_busy) return;
        if (_check is not { State: UpdateState.Available, Latest: { } latest } || CannotInstall(latest) is not null) { await CheckAsync(); return; }
        var package = UpdateClient.PickPackage(latest, SelfContained)!;
        _busy = true;
        _download = new CancellationTokenSource();
        var ct = _download.Token;
        _install.Text = "Cancel";
        _page.Enabled = false;
        _progress.Value = 0;
        _progress.Visible = true;
        Say($"Downloading {package.Name}…");
        string work = UpdateInstaller.WorkFolder, zip = Path.Combine(work, package.Name), staging = Path.Combine(work, "unpacked");
        try
        {
            using var client = new UpdateClient();
            string? hash = await client.ExpectedHashAsync(latest, package, ct);
            if (hash is null) throw new InvalidDataException("The release states no SHA-256 checksum for its ZIP, so it was not downloaded.");
            long shown = -1;
            var progress = new Progress<(long Done, long Total)>(p =>
            {
                if (IsDisposed || p.Total <= 0) return;
                _progress.Value = (int)Math.Clamp(p.Done * 1000 / p.Total, 0, 1000);
                long mb = p.Done / 1048576;
                if (mb != shown) { shown = mb; Say($"Downloading {package.Name}: {mb} of {p.Total / 1048576} MB"); }
            });
            await client.DownloadAsync(package, hash, zip, progress, ct);
            // From here on the files are swapped: no cancelling half-way.
            _download.Dispose();
            _download = null;
            _installing = true;
            _install.Enabled = false;
            _close.Enabled = false;
            Say("Checksum matches. Installing…");
            await Task.Run(() =>
            {
                UpdateInstaller.Unpack(zip, staging);
                var replaced = UpdateInstaller.Apply(staging, AppFolder);
                UpdateInstaller.WriteManifest(replaced);
            }, CancellationToken.None);
            Say($"Installed {latest.Version}. Restarting…");
            _installing = false;
            _main.RestartAfterUpdate();
        }
        catch (OperationCanceledException) { Finish("The download was cancelled. Nothing was changed.", warning: false); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or HttpRequestException)
        {
            Finish($"The update was not installed: {e.Message}", warning: true);
        }

        void Finish(string text, bool warning)
        {
            _download?.Dispose();
            _download = null;
            _busy = false;
            _installing = false;
            if (IsDisposed) return;
            _page.Enabled = true;
            _close.Enabled = true;
            Render();
            Say(text, warning);
        }
    }

    void Say(string text, bool warning = false)
    {
        if (IsDisposed) return;
        _status.ForeColor = warning ? Theme.Warn : Theme.Dim;
        _status.Text = text;
        _tips.SetToolTip(_status, Theme.Wrap(text));
    }

    /// <summary>Release notes are Markdown; this shows them as plain text: no emphasis marks, link text without its address.</summary>
    internal static string Plain(string markdown)
    {
        string s = markdown.Replace("\r\n", "\n");
        s = Regex.Replace(s, @"!\[([^\]]*)\]\([^)]*\)", "$1");
        s = Regex.Replace(s, @"\[([^\]]+)\]\([^)]*\)", "$1");
        s = Regex.Replace(s, @"(\*\*|__)(.+?)\1", "$2");
        s = Regex.Replace(s, @"`([^`]*)`", "$1");
        s = Regex.Replace(s, @"(?m)^#{1,6}\s*", "");
        s = Regex.Replace(s, @"(?m)^(\s*)[-*]\s+", "$1•  ");
        return s.Trim().Replace("\n", "\r\n");
    }
}
