using System.Management;
using SecondScreenAssistant.Interop;

namespace SecondScreenAssistant.Services;

public static class BrightnessService
{
    public static int? GetInternalDisplayBrightness()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
            foreach (ManagementObject obj in searcher.Get())
            {
                return Convert.ToInt32(obj["CurrentBrightness"]);
            }
        }
        catch
        {
            // 部分台式机或外接模式不支持 WMI 亮度接口
        }
        return null;
    }

    public static void SetInternalDisplayBrightness(int brightness)
    {
        int clamped = Math.Clamp(brightness, 0, 100);
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods");
            foreach (ManagementObject obj in searcher.Get())
            {
                obj.InvokeMethod("WmiSetBrightness", new object[] { 1, (byte)clamped });
            }
        }
        catch
        {
        }
    }

    public static int? GetMonitorDdcBrightness(IntPtr hMonitor)
    {
        if (hMonitor == IntPtr.Zero) return null;
        if (!NativeMethods.GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0)
            return null;

        var monitors = new NativeMethods.PHYSICAL_MONITOR[count];
        if (!NativeMethods.GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
            return null;

        try
        {
            if (NativeMethods.GetMonitorBrightness(monitors[0].hPhysicalMonitor, out uint min, out uint cur, out uint max))
            {
                if (max > min)
                    return (int)Math.Round((cur - min) * 100.0 / (max - min));
            }
        }
        catch
        {
        }
        finally
        {
            NativeMethods.DestroyPhysicalMonitors(count, monitors);
        }

        return null;
    }

    public static bool SetMonitorDdcBrightness(IntPtr hMonitor, int percent)
    {
        if (hMonitor == IntPtr.Zero) return false;
        int clamped = Math.Clamp(percent, 0, 100);

        if (!NativeMethods.GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0)
            return false;

        var monitors = new NativeMethods.PHYSICAL_MONITOR[count];
        if (!NativeMethods.GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
            return false;

        try
        {
            if (NativeMethods.GetMonitorBrightness(monitors[0].hPhysicalMonitor, out uint min, out _, out uint max))
            {
                uint target = (uint)Math.Round(min + (max - min) * (clamped / 100.0));
                return NativeMethods.SetMonitorBrightness(monitors[0].hPhysicalMonitor, target);
            }
        }
        catch
        {
        }
        finally
        {
            NativeMethods.DestroyPhysicalMonitors(count, monitors);
        }

        return false;
    }
}
