using System.Runtime.InteropServices;
using SecondScreenAssistant.Interop;

namespace SecondScreenAssistant.Services;

public sealed class DisplayMonitorInfo
{
    public IntPtr Handle { get; init; }
    public string DeviceName { get; init; } = string.Empty;
    public bool IsPrimary { get; init; }
    public NativeMethods.RECT Bounds { get; init; }
    public NativeMethods.RECT WorkArea { get; init; }

    public int Width => Bounds.Width;
    public int Height => Bounds.Height;
    public bool IsPortrait => Height > Width;

    public string DisplayLabel =>
        $"{(IsPrimary ? "[主屏]" : "[副屏]")} {Width}×{Height} {(IsPortrait ? "竖屏" : "横屏")}";
}

public static class MonitorService
{
    public static List<DisplayMonitorInfo> GetMonitors()
    {
        var list = new List<DisplayMonitorInfo>();
        NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero,
            (IntPtr hMonitor, IntPtr hdcMonitor, ref NativeMethods.RECT lprcMonitor, IntPtr dwData) =>
            {
                var info = new NativeMethods.MONITORINFOEX
                {
                    cbSize = Marshal.SizeOf<NativeMethods.MONITORINFOEX>()
                };
                if (NativeMethods.GetMonitorInfo(hMonitor, ref info))
                {
                    const uint MONITORINFOF_PRIMARY = 1;
                    list.Add(new DisplayMonitorInfo
                    {
                        Handle = hMonitor,
                        DeviceName = info.szDevice,
                        IsPrimary = (info.dwFlags & MONITORINFOF_PRIMARY) != 0,
                        Bounds = info.rcMonitor,
                        WorkArea = info.rcWork
                    });
                }
                return true;
            }, IntPtr.Zero);

        return list;
    }

    /// <summary>
    /// 优先选择竖屏副屏，其次选择任意非主屏，最后回退到主屏。
    /// </summary>
    public static DisplayMonitorInfo? GetPreferredSecondaryMonitor()
    {
        var monitors = GetMonitors();
        return monitors.FirstOrDefault(m => !m.IsPrimary && m.IsPortrait)
            ?? monitors.FirstOrDefault(m => !m.IsPrimary)
            ?? monitors.FirstOrDefault();
    }
}
