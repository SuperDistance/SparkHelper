using SparkHelper.Core.Config;

namespace SparkHelper.App;

// The first launch: one dialog that says what to click, where the optional helper is and how to undo everything.
internal sealed partial class MainForm
{
    internal const string WelcomeArg = "--welcome";

    /// <summary>
    /// Shown once, on the launch that created the config (or on demand with <see cref="WelcomeArg"/>). The flag is
    /// cleared before the dialog opens, so closing it with Esc or ending the app does not bring it back.
    /// </summary>
    void ShowWelcome()
    {
        if (Cfg.ShowWelcome)
        {
            try { Cfg = AppConfig.Update(c => c.ShowWelcome = false); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        bool startsWithWindows = false;
        try { startsWithWindows = Startup.IsEnabled; } catch { }
        var startup = new TaskDialogVerificationCheckBox("Start SparkHelper when I sign in to Windows", startsWithWindows);
        var settings = new TaskDialogButton("Open tuning settings");
        var page = new TaskDialogPage
        {
            Caption = "SparkHelper",
            Heading = "Welcome. Three things to know",
            Text =
                "1.  Pick a profile. Click Performance, Efficient or Battery Saver. Auto-switch can change the profile " +
                "when you plug in or unplug.\n\n" +
                "2.  GPU clock caps and firmware fan modes need the tuning helper. It is optional and asks for " +
                "administrator approval once: Tuning & settings… → GPU → Install helper.\n\n" +
                "3.  Closing the window keeps SparkHelper in the notification area. Restore Windows defaults puts back " +
                "the power settings Windows had before SparkHelper.",
            Footnote = new TaskDialogFootnote("In Tuning & settings, the small \"i\" next to an option says what it does."),
            Verification = startup,
            Buttons = { settings, TaskDialogButton.Close },
            DefaultButton = TaskDialogButton.Close,
            AllowCancel = true,
        };
        var chosen = TaskDialog.ShowDialog(this, page, TaskDialogStartupLocation.CenterOwner);

        if (startup.Checked != startsWithWindows)
        {
            try
            {
                Startup.Set(startup.Checked);
                Status(startup.Checked ? "SparkHelper will start at the next Windows sign-in." : "Automatic start at Windows sign-in is off.");
            }
            catch (Exception e) { Status(e.Message); }
        }
        if (chosen == settings) OpenAdvanced();
    }
}
