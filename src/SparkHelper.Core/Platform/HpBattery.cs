namespace SparkHelper.Core.Platform;

/// <summary>
/// Battery pack temperature from HP BIOS WMI command 0x07 (read). On the OmniBook X N1X the handler
/// (\_SB.WMID.GBIF) reads the EC's battery temperature word (deci-Kelvin, EC 0x39D) and returns it in whole °C as
/// bytes 10-11 of the 128-byte answer. Windows' own battery interface does not report temperature on this model
/// (IOCTL_BATTERY_QUERY_INFORMATION / BatteryTemperature is rejected). Read-only; needs administrator rights, so the
/// tuning helper reads it.
/// </summary>
public static class HpBattery
{
    const uint BatteryQuery = 0x07, Read = 1;

    /// <summary>°C, or null when the firmware does not answer or the value is implausible.</summary>
    public static double? ReadTemperatureC()
    {
        try
        {
            var (rc, data) = HpThermalProfile.Query(BatteryQuery, "hpqBIOSInt128", Read, [0, 0, 0, 0]);
            return rc == 0 ? ParseTemperatureC(data) : null;
        }
        catch (Exception e) when (e is System.Management.ManagementException or UnauthorizedAccessException
                                    or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    /// <summary>Bytes 10-11 (little-endian, whole °C); implausible values (no pack, sensor fault) are null.</summary>
    public static double? ParseTemperatureC(byte[]? data)
    {
        if (data is not { Length: >= 12 }) return null;
        int c = data[10] | data[11] << 8;
        return c is > 0 and < 90 ? c : null;
    }
}
