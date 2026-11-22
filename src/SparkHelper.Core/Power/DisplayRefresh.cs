using System.Runtime.InteropServices;

namespace SparkHelper.Core.Power;

/// <summary>
/// Primary display refresh rate (vendor-neutral, ChangeDisplaySettingsEx). Like G-Helper's auto refresh: max Hz when
/// plugged in, 60 Hz in Battery Saver. Opt-in: on RTX Spark every display mode change is a display-driver transition,
/// and those are when the driver's black-screen stalls happen (see `spark events`).
/// </summary>
public static class DisplayRefresh
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency, dmICMMethod, dmICMIntent,
                   dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettings(string? device, int mode, ref DevMode dm);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettingsEx(string? device, ref DevMode dm, IntPtr hwnd, int flags, IntPtr param);

    const int ENUM_CURRENT_SETTINGS = -1, DM_DISPLAYFREQUENCY = 0x400000, CDS_UPDATEREGISTRY = 1;

    static DevMode Current()
    {
        var dm = new DevMode { dmSize = (short)Marshal.SizeOf<DevMode>() };
        EnumDisplaySettings(null, ENUM_CURRENT_SETTINGS, ref dm);
        return dm;
    }

    public static int CurrentHz => Current().dmDisplayFrequency;

    /// <summary>Refresh rates available at the current resolution and colour depth.</summary>
    public static IReadOnlyList<int> AvailableHz()
    {
        var cur = Current();
        var set = new SortedSet<int>();
        var dm = new DevMode { dmSize = cur.dmSize };
        for (int i = 0; EnumDisplaySettings(null, i, ref dm); i++)
            if (dm.dmPelsWidth == cur.dmPelsWidth && dm.dmPelsHeight == cur.dmPelsHeight && dm.dmBitsPerPel == cur.dmBitsPerPel)
                set.Add(dm.dmDisplayFrequency);
        return set.ToList();
    }

    /// <summary>"max", "60" or a number; returns a log line. No-op when already at that rate.</summary>
    public static string Apply(string target) => ApplyWithResult(target).Message;

    internal static ProfileApplyStep ApplyWithResult(string target)
    {
        const string setting = "autoRefreshRate";
        var rates = AvailableHz();
        if (rates.Count == 0) return new(setting, ProfileStepStatus.Skipped, "refresh rate: no modes");
        int want = target.Equals("max", StringComparison.OrdinalIgnoreCase) ? rates.Max()
                 : int.TryParse(target, out int n) ? rates.Where(r => r <= n).DefaultIfEmpty(rates.Min()).Max() : rates.Max();
        var cur = Current();
        if (cur.dmDisplayFrequency == want) return new(setting, ProfileStepStatus.Applied, $"refresh rate {want} Hz: already set");
        cur.dmDisplayFrequency = want;
        cur.dmFields = DM_DISPLAYFREQUENCY;
        int rc = ChangeDisplaySettingsEx(null, ref cur, IntPtr.Zero, CDS_UPDATEREGISTRY, IntPtr.Zero);
        return new(setting, rc == 0 ? ProfileStepStatus.Applied : ProfileStepStatus.Failed,
            $"refresh rate -> {want} Hz: {(rc == 0 ? "OK" : $"failed ({rc})")}");
    }
}
