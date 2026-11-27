namespace SparkHelper.Core.Platform;

/// <summary>Battery flow from Windows' battery status: W into the pack, W out of it, and the remaining capacity.</summary>
public sealed record BatteryFlow(double? ChargeW, double? DischargeW, double? RemainingMwh);

/// <summary>
/// Power flowing into and out of the battery, from Windows' battery status (root\wmi BatteryStatus: ChargeRate,
/// DischargeRate in mW, RemainingCapacity in mWh). Readable without administrator rights.
///
/// Why it matters on the HP N1X: the charger's output is shared between the battery and the system. Measured on
/// 2026-11-27 after two hours on battery (60 % charge): the pack took 35 W, and a game held the GPU at 9–20 W, P8/P4,
/// 0.8–1.3 GHz, NVML reason 0x400 in every busy sample; three thermal-profile re-sends changed nothing. When one then
/// raised the GPU to 60 W, the charger cut out eight times in 100 s and the pack lost ~18 W net between the cut-outs.
/// </summary>
public static class BatteryCharge
{
    public static BatteryFlow Read()
    {
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher(@"root\wmi",
                "SELECT Charging, ChargeRate, Discharging, DischargeRate, RemainingCapacity FROM BatteryStatus");
            foreach (System.Management.ManagementObject o in searcher.Get())
                using (o)
                {
                    static double? Mw(object? v) => v is null ? null : Convert.ToDouble(v) / 1000.0;
                    double? charge = o["Charging"] is false ? 0 : Mw(o["ChargeRate"]);
                    double? discharge = o["Discharging"] is false ? 0 : Mw(o["DischargeRate"]);
                    double? mwh = o["RemainingCapacity"] is null ? null : Convert.ToDouble(o["RemainingCapacity"]);
                    return new(charge, discharge, mwh);
                }
        }
        catch (Exception e) when (e is System.Management.ManagementException or UnauthorizedAccessException
                                    or InvalidOperationException or System.Runtime.InteropServices.COMException or InvalidCastException)
        {
        }
        return new(null, null, null);
    }

    /// <summary>Charge rate in W (0 when not charging), or null when Windows does not report it.</summary>
    public static double? ReadW() => Read().ChargeW;
}
