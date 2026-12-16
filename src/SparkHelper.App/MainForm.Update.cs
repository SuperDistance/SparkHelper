using System.Diagnostics;
using SparkHelper.Core.Config;
using SparkHelper.Core.Update;

namespace SparkHelper.App;

// Updates: a look at GitHub's latest release at start and once a day, an "Update" button and tray entry when a newer
// release exists, and the restart after one was installed.
internal sealed partial class MainForm
{
    readonly System.Windows.Forms.Timer _updateTimer = new() { Interval = 2 * 60 * 1000 };
    FlatButton _updateButton = null!;
    ToolStripMenuItem _trayUpdate = null!;
    UpdateForm? _updateForm;
    UpdateCheck? _update;
    Task<UpdateCheck>? _updateChecking;
    DateTime _lastUpdateCheck, _updateBalloonAt;

    void StartUpdates(bool afterUpdate)
    {
        // An earlier update left the files it replaced and its download behind.
        _ = Task.Run(() => UpdateInstaller.CleanUp(AppContext.BaseDirectory));
        if (afterUpdate) Status($"Updated to SparkHelper {UpdateClient.InstalledVersion?.ToString() ?? "the new version"}.");
        _tray.BalloonTipClicked += (_, _) => { if (DateTime.UtcNow - _updateBalloonAt < TimeSpan.FromSeconds(30)) OpenUpdate(); };
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Interval = 30 * 60 * 1000;   // the first look comes two minutes after start
            if (_exiting || IsDisposed || !Cfg.CheckForUpdates) return;
            if (DateTime.UtcNow - _lastUpdateCheck < TimeSpan.FromHours(24)) return;
            await CheckForUpdateAsync(announce: true);
        };
        _updateTimer.Start();
    }

    /// <summary>Asks GitHub for the latest release and shows the result on the dashboard and in the tray menu.</summary>
    internal Task<UpdateCheck> CheckForUpdateAsync(bool announce = false)
    {
        // One request at a time: the update window and the daily look may ask together.
        return _updateChecking ??= Run();

        async Task<UpdateCheck> Run()
        {
            try
            {
                using var client = new UpdateClient();
                var check = await client.CheckAsync(UpdateClient.InstalledVersion);
                _lastUpdateCheck = DateTime.UtcNow;
                if (_exiting || IsDisposed) return check;
                // A look that failed does not hide an update found earlier.
                if (check.State != UpdateState.Unknown || _update is null) _update = check;
                ShowUpdateState();
                if (announce && check is { State: UpdateState.Available, Latest: { } latest } && Cfg.UpdateNotifiedVersion != latest.Version.ToString())
                {
                    // Each release is announced once; the button and the tray entry stay.
                    Cfg = AppConfig.Update(c => c.UpdateNotifiedVersion = latest.Version.ToString());
                    _updateBalloonAt = DateTime.UtcNow;
                    _tray.ShowBalloonTip(10_000, $"SparkHelper {latest.Version} is available",
                        "Click here, or choose the update in the tray menu, to see what is new and install it.", ToolTipIcon.Info);
                }
                return check;
            }
            finally { _updateChecking = null; }
        }
    }

    void ShowUpdateState()
    {
        bool available = _update is { State: UpdateState.Available, Latest: not null };
        string version = _update?.Latest?.Version.ToString() ?? "";
        _updateButton.Text = $"Update {version}";
        _updateButton.AccessibleName = $"Update to SparkHelper {version}";
        _updateButton.Visible = available;
        _trayUpdate.Text = available ? $"Update to {version}…" : "Check for updates…";
    }

    /// <summary>Opens the update window, which checks again unless a newer release is already known.</summary>
    internal void OpenUpdate()
    {
        if (_exiting || IsDisposed) return;
        if (_updateForm is { IsDisposed: false }) { Restore(_updateForm); return; }
        _updateForm = new UpdateForm(this, _update is { State: UpdateState.Available } ? _update : null) { TopMost = TopMost };
        _updateForm.Show();
        _updateForm.Activate();
    }

    /// <summary>Starts the copy that was just installed and leaves without restoring Windows defaults: the new copy carries on with the same profile.</summary>
    internal void RestartAfterUpdate()
    {
        try
        {
            using var started = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "SparkHelper.exe"),
                Visible ? Program.AfterUpdateArg : $"{Program.AfterUpdateArg} --tray") { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            Status($"The update is installed. Start SparkHelper again to use it ({e.Message}).");
            return;
        }
        _exiting = true;
        _allowClose = true;
        Close();
    }

    /// <summary>Opens a web page in the default browser.</summary>
    internal static void OpenUrl(string url)
    {
        try { using var process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Debug.WriteLine($"open {url}: {e.Message}"); }
    }
}
