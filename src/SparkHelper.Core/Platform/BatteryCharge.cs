namespace SparkHelper.Core.Platform;

/// <summary>
/// Power flowing into the battery, from Windows' battery status (root\wmi BatteryStatus.ChargeRate, mW). Readable
/// without administrator rights.
///
/// Why it matters on the HP N1X: the charger's output is shared between the battery and the system. Measured on
/// 2026-11-27 after two hours on battery (60 % charge): the pack took 35 W, and a game held the GPU at 9–20 W, P8/P4,
/// 0.8–1.3 GHz, NVML reason 0x400 in every busy sample. Three thermal-profile re-sends changed nothing. In a fully
/// charged state the same laptop gives the GPU 50–59 W. The 2026-11-24 "deeper ~17 W floor" also came right after
/// charger dropouts.
/// </summary>
public static class BatteryCharge
{
    /// <summary>Charge rate in W (0 when not charging), or null when Windows does not report it.</summary>
    public static double? ReadW()
    {
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher(@"root\wmi", "SELECT Charging, ChargeRate FROM BatteryStatus");
            foreach (System.Management.ManagementObject o in searcher.Get())
                using (o)
                {
                    if (o["Charging"] is bool charging && !charging) return 0;
                    if (o["ChargeRate"] is not null) return Convert.ToDouble(o["ChargeRate"]) / 1000.0;
                }
        }
        catch (Exception e) when (e is System.Management.ManagementException or UnauthorizedAccessException
                                    or InvalidOperationException or System.Runtime.InteropServices.COMException or InvalidCastException)
        {
        }
        return null;
    }
}
