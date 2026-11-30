using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using SecondScreenAssistant.Interop;

namespace SecondScreenAssistant.Services;

public sealed class SystemSnapshot
{
    public double CpuPercent { get; init; }
    public double MemoryPercent { get; init; }
    public double MemoryUsedGb { get; init; }
    public double MemoryTotalGb { get; init; }
    public double DownloadMbps { get; init; }
    public double UploadMbps { get; init; }
    public string WifiSsid { get; init; } = "未连接";
    public int BatteryPercent { get; init; } = 100;
    public bool IsCharging { get; init; }
}

public sealed class SystemMonitorService
{
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasCpuBaseline;

    private long _prevBytesReceived;
    private long _prevBytesSent;
    private DateTime _prevNetTime;
    private bool _hasNetBaseline;

    private string _cachedWifiSsid = "检测中...";
    private DateTime _lastWifiCheck = DateTime.MinValue;

    public SystemSnapshot Capture()
    {
        double cpu = ReadCpuUsage();
        (double memPct, double usedGb, double totalGb) = ReadMemory();
        (double downMbps, double upMbps) = ReadNetworkSpeed();
        string ssid = ReadWifiSsidCached();
        (int batPct, bool charging) = ReadBattery();

        return new SystemSnapshot
        {
            CpuPercent = cpu,
            MemoryPercent = memPct,
            MemoryUsedGb = usedGb,
            MemoryTotalGb = totalGb,
            DownloadMbps = downMbps,
            UploadMbps = upMbps,
            WifiSsid = ssid,
            BatteryPercent = batPct,
            IsCharging = charging
        };
    }

    private double ReadCpuUsage()
    {
        if (!NativeMethods.GetSystemTimes(out var idle, out var kernel, out var user))
            return 0;

        ulong idleVal = idle.ToUInt64();
        ulong kernelVal = kernel.ToUInt64();
        ulong userVal = user.ToUInt64();

        if (!_hasCpuBaseline)
        {
            _prevIdle = idleVal;
            _prevKernel = kernelVal;
            _prevUser = userVal;
            _hasCpuBaseline = true;
            return 0;
        }

        ulong idleDiff = idleVal - _prevIdle;
        ulong totalDiff = (kernelVal - _prevKernel) + (userVal - _prevUser);

        _prevIdle = idleVal;
        _prevKernel = kernelVal;
        _prevUser = userVal;

        if (totalDiff == 0) return 0;
        double busy = (double)(totalDiff - idleDiff) / totalDiff * 100.0;
        return Math.Clamp(busy, 0, 100);
    }

    private static (double percent, double usedGb, double totalGb) ReadMemory()
    {
        var mem = new NativeMethods.MEMORYSTATUSEX
        {
            dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>()
        };
        if (!NativeMethods.GlobalMemoryStatusEx(ref mem))
            return (0, 0, 0);

        double totalGb = mem.ullTotalPhys / (1024.0 * 1024 * 1024);
        double availGb = mem.ullAvailPhys / (1024.0 * 1024 * 1024);
        return (mem.dwMemoryLoad, totalGb - availGb, totalGb);
    }

    private (double downMbps, double upMbps) ReadNetworkSpeed()
    {
        long rx = 0, tx = 0;
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var stats = ni.GetIPv4Statistics();
            rx += stats.BytesReceived;
            tx += stats.BytesSent;
        }

        var now = DateTime.UtcNow;
        if (!_hasNetBaseline)
        {
            _prevBytesReceived = rx;
            _prevBytesSent = tx;
            _prevNetTime = now;
            _hasNetBaseline = true;
            return (0, 0);
        }

        double seconds = Math.Max((now - _prevNetTime).TotalSeconds, 0.1);
        double down = Math.Max(0, (rx - _prevBytesReceived) * 8.0 / (seconds * 1_000_000));
        double up = Math.Max(0, (tx - _prevBytesSent) * 8.0 / (seconds * 1_000_000));

        _prevBytesReceived = rx;
        _prevBytesSent = tx;
        _prevNetTime = now;

        return (down, up);
    }

    private string ReadWifiSsidCached()
    {
        if ((DateTime.UtcNow - _lastWifiCheck).TotalSeconds < 6)
            return _cachedWifiSsid;

        _lastWifiCheck = DateTime.UtcNow;
        try
        {
            var psi = new ProcessStartInfo("netsh", "wlan show interfaces")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            string output = proc?.StandardOutput.ReadToEnd() ?? string.Empty;
            proc?.WaitForExit(1000);

            var match = Regex.Match(output, @"^\s*SSID\s*:\s*(.+)$", RegexOptions.Multiline);
            if (match.Success)
            {
                _cachedWifiSsid = match.Groups[1].Value.Trim();
                return _cachedWifiSsid;
            }

            bool hasEthernet = NetworkInterface.GetAllNetworkInterfaces()
                .Any(n => n.OperationalStatus == OperationalStatus.Up &&
                          n.NetworkInterfaceType == NetworkInterfaceType.Ethernet);
            _cachedWifiSsid = hasEthernet ? "有线以太网" : "未连接";
        }
        catch
        {
            _cachedWifiSsid = "未知网络";
        }

        return _cachedWifiSsid;
    }

    private static (int percent, bool charging) ReadBattery()
    {
        if (!NativeMethods.GetSystemPowerStatus(out var status))
            return (100, true);

        int pct = status.BatteryLifePercent <= 100 ? status.BatteryLifePercent : 100;
        bool charging = status.ACLineStatus == 1;
        return (pct, charging);
    }

    public static void SetPreventSleep(bool enable)
    {
        if (enable)
        {
            NativeMethods.SetThreadExecutionState(
                NativeMethods.EXECUTION_STATE.ES_CONTINUOUS |
                NativeMethods.EXECUTION_STATE.ES_DISPLAY_REQUIRED |
                NativeMethods.EXECUTION_STATE.ES_SYSTEM_REQUIRED);
        }
        else
        {
            NativeMethods.SetThreadExecutionState(NativeMethods.EXECUTION_STATE.ES_CONTINUOUS);
        }
    }
}
