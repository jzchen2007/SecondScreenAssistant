using HidSharp;

namespace SecondScreenAssistant.Services;

public sealed class AtkMouseStatus
{
    public bool IsConnected { get; init; }
    public string DeviceName { get; init; } = "未检测到 ATK 设备";
    public int CurrentProfileIndex { get; init; } = -1;
    public int BatteryPercent { get; init; } = -1;
    public bool IsCharging { get; init; }
    public string StatusText { get; init; } = "未检测到 ATK 设备";
    public string Diagnostics { get; init; } = string.Empty;
}

/// <summary>
/// CompX / ATK 无线 2.4G 与有线鼠标直连 USB HID 服务（适配 VID_373B / VID_3554 等设备）。
/// </summary>
public sealed class AtkMouseService : IDisposable
{
    private const int VidCompxAtk = 0x373B; // 14139
    private const int VidCompxLegacy = 0x3554; // 13652
    private const uint VendorUsageFF04_02 = 0xFF040002;

    private const byte ReportId = 0x08;
    private const int PacketLength = 17; // 1 字节 ReportID + 16 字节报文

    private const byte CmdGetBatteryLevel = 0x04;
    private const byte CmdReportMouseStatus = 0x0A;
    private const byte CmdGetCurrentConfig = 0x0E;
    private const byte CmdSetCurrentConfig = 0x0F;

    private readonly SemaphoreSlim _ioLock = new(1, 1);

    public async Task<AtkMouseStatus> QueryStatusAsync()
    {
        await _ioLock.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(QueryStatusInternal).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<AtkMouseStatus> SwitchProfileAsync(int profileIndex)
    {
        if (profileIndex < 0 || profileIndex > 3)
        {
            return new AtkMouseStatus
            {
                IsConnected = false,
                StatusText = $"无效板载槽位: {profileIndex}"
            };
        }

        await _ioLock.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() => SwitchProfileInternal(profileIndex)).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private AtkMouseStatus QueryStatusInternal()
    {
        var diag = new System.Text.StringBuilder();
        try
        {
            var all373b = DeviceList.Local.GetHidDevices()
                .Where(d => d.VendorID is VidCompxAtk or VidCompxLegacy)
                .ToList();
            foreach (var d in all373b)
            {
                string usages = "";
                try
                {
                    usages = string.Join(",", d.GetReportDescriptor().DeviceItems
                        .SelectMany(i => i.Usages.GetAllValues().Select(u => $"0x{u:X8}")));
                }
                catch { usages = "no-desc"; }
                diag.AppendLine($"DEV PID=0x{d.ProductID:X4} In={d.GetMaxInputReportLength()} Out={d.GetMaxOutputReportLength()} Feat={d.GetMaxFeatureReportLength()} Usages=[{usages}]");
            }

            var device = FindVendorHidDevice();
            if (device == null)
            {
                return new AtkMouseStatus
                {
                    IsConnected = false,
                    StatusText = "未检测到 ATK 2.4G/有线设备",
                    Diagnostics = diag.ToString()
                };
            }

            string devName = GetFriendlyDeviceName(device);
            var openConfig = new OpenConfiguration();
            openConfig.SetOption(OpenOption.Exclusive, false);

            if (!device.TryOpen(openConfig, out var stream))
            {
                return new AtkMouseStatus
                {
                    IsConnected = false,
                    DeviceName = devName,
                    StatusText = "HID 接口被占用，请关闭独占工具",
                    Diagnostics = diag.ToString()
                };
            }

            using (stream)
            {
                stream.ReadTimeout = 1000;
                stream.WriteTimeout = 1000;

                int outLen = Math.Max(PacketLength, device.GetMaxOutputReportLength());
                diag.AppendLine($"Selected OutLen={outLen} InLen={device.GetMaxInputReportLength()}");

                var cfgRx = SendAndReceive(stream, BuildPacket(CmdGetCurrentConfig, outLen), CmdGetCurrentConfig, diag);
                if (cfgRx == null)
                {
                    return new AtkMouseStatus
                    {
                        IsConnected = false,
                        DeviceName = devName,
                        StatusText = "鼠标休眠或未响应（轻动鼠标后刷新）",
                        Diagnostics = diag.ToString()
                    };
                }

                int profileIdx = cfgRx[6];
                if (profileIdx > 3) profileIdx = -1;

                var batRx = SendAndReceive(stream, BuildPacket(CmdGetBatteryLevel, outLen), CmdGetBatteryLevel, diag);
                int battery = -1;
                bool charging = false;
                if (batRx != null)
                {
                    battery = Math.Clamp((int)batRx[6], 0, 100);
                    charging = batRx[7] != 0;
                }

                string batPart = battery >= 0
                    ? (charging ? $"电量 {battery}% (充电中)" : $"电量 {battery}%")
                    : "电量未知";

                return new AtkMouseStatus
                {
                    IsConnected = true,
                    DeviceName = devName,
                    CurrentProfileIndex = profileIdx,
                    BatteryPercent = battery,
                    IsCharging = charging,
                    StatusText = $"2.4G/有线已连接 · {batPart}",
                    Diagnostics = diag.ToString()
                };
            }
        }
        catch (Exception ex)
        {
            diag.AppendLine($"Exception: {ex}");
            return new AtkMouseStatus
            {
                IsConnected = false,
                StatusText = $"检测异常: {ex.Message}",
                Diagnostics = diag.ToString()
            };
        }
    }

    private AtkMouseStatus SwitchProfileInternal(int profileIndex)
    {
        try
        {
            var device = FindVendorHidDevice();
            if (device == null)
            {
                return new AtkMouseStatus
                {
                    IsConnected = false,
                    StatusText = "未检测到 ATK 2.4G/有线设备"
                };
            }

            string devName = GetFriendlyDeviceName(device);
            var openConfig = new OpenConfiguration();
            openConfig.SetOption(OpenOption.Exclusive, false);

            if (!device.TryOpen(openConfig, out var stream))
            {
                return new AtkMouseStatus
                {
                    IsConnected = false,
                    DeviceName = devName,
                    StatusText = "HID 接口被占用，无法切换"
                };
            }

            using (stream)
            {
                stream.ReadTimeout = 1000;
                stream.WriteTimeout = 1000;

                int outLen = Math.Max(PacketLength, device.GetMaxOutputReportLength());
                var tx = BuildPacket(CmdSetCurrentConfig, outLen, dataValidLen: 1, payload0: (byte)profileIndex);
                var setRx = SendAndReceive(stream, tx, CmdSetCurrentConfig);
                if (setRx == null)
                {
                    return new AtkMouseStatus
                    {
                        IsConnected = false,
                        DeviceName = devName,
                        StatusText = "切换超时（请确认鼠标已唤醒）"
                    };
                }
            }

            // 等待鼠标 MCU 切换并重载板载 EEPROM 配置（与 ATK HUB 节流逻辑一致）
            Thread.Sleep(850);
            var refreshed = QueryStatusInternal();
            if (refreshed.IsConnected && refreshed.CurrentProfileIndex < 0)
            {
                return new AtkMouseStatus
                {
                    IsConnected = true,
                    DeviceName = refreshed.DeviceName,
                    CurrentProfileIndex = profileIndex,
                    BatteryPercent = refreshed.BatteryPercent,
                    IsCharging = refreshed.IsCharging,
                    StatusText = refreshed.StatusText
                };
            }

            return refreshed;
        }
        catch (Exception ex)
        {
            return new AtkMouseStatus
            {
                IsConnected = false,
                StatusText = $"切换异常: {ex.Message}"
            };
        }
    }

    private static HidDevice? FindVendorHidDevice()
    {
        var candidates = DeviceList.Local.GetHidDevices()
            .Where(d => d.VendorID is VidCompxAtk or VidCompxLegacy)
            .Where(d => d.GetMaxOutputReportLength() >= PacketLength && d.GetMaxInputReportLength() >= PacketLength)
            .ToList();

        if (candidates.Count == 0)
            return null;

        // 1. 精确匹配声明了 ReportID == 0x08 的 OutputReport 接口
        foreach (var dev in candidates)
        {
            try
            {
                var desc = dev.GetReportDescriptor();
                if (desc.OutputReports.Any(r => r.ReportID == ReportId))
                {
                    return dev;
                }
            }
            catch
            {
            }
        }

        // 2. 匹配 UsagePage 0xFF04, Usage 0x02 (0xFF040002)
        foreach (var dev in candidates)
        {
            try
            {
                var desc = dev.GetReportDescriptor();
                foreach (var item in desc.DeviceItems)
                {
                    if (item.Usages.GetAllValues().Contains(VendorUsageFF04_02))
                    {
                        return dev;
                    }
                }
            }
            catch
            {
            }
        }

        // 3. 匹配恰好为 17 字节的自定义接口
        var exact17 = candidates.FirstOrDefault(d => d.GetMaxOutputReportLength() == PacketLength);
        if (exact17 != null)
            return exact17;

        return candidates[0];
    }

    private static string GetFriendlyDeviceName(HidDevice device)
    {
        try
        {
            string product = device.GetProductName();
            if (!string.IsNullOrWhiteSpace(product))
                return product.Trim();
        }
        catch
        {
        }
        return $"ATK ({device.VendorID:X4}:{device.ProductID:X4})";
    }

    private static byte[] BuildPacket(byte commandId, int totalLen = PacketLength, byte dataValidLen = 0, byte payload0 = 0)
    {
        var buf = new byte[Math.Max(PacketLength, totalLen)];
        buf[0] = ReportId;
        buf[1] = commandId;
        buf[2] = 0x00; // commandStatus
        buf[3] = 0x00; // eepromAddress high
        buf[4] = 0x00; // eepromAddress low
        buf[5] = dataValidLen;
        buf[6] = payload0;

        int sum = ReportId;
        for (int i = 1; i <= 15; i++)
        {
            sum += buf[i];
        }
        buf[16] = (byte)((0x55 - (sum & 0xFF)) & 0xFF);
        return buf;
    }

    private static byte[]? SendAndReceive(HidStream stream, byte[] tx, byte expectedCmdId, System.Text.StringBuilder? diag = null, int timeoutMs = 1200)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                stream.Write(tx);
                var deadline = Environment.TickCount64 + timeoutMs;
                var rx = new byte[Math.Max(PacketLength, stream.Device.GetMaxInputReportLength())];

                while (Environment.TickCount64 < deadline)
                {
                    int n;
                    try
                    {
                        n = stream.Read(rx, 0, rx.Length);
                    }
                    catch (TimeoutException)
                    {
                        diag?.AppendLine($"Attempt {attempt}: Read timeout");
                        break;
                    }

                    diag?.AppendLine($"Attempt {attempt}: RX len={n} hex={BitConverter.ToString(rx, 0, Math.Min(n, 17))}");

                    if (n < PacketLength)
                        continue;

                    if (rx[0] != ReportId)
                        continue;

                    // 忽略鼠标主动推送的状态变化报告 (0x0A)
                    if (rx[1] == CmdReportMouseStatus && expectedCmdId != CmdReportMouseStatus)
                        continue;

                    if (rx[1] == expectedCmdId)
                    {
                        return rx;
                    }
                }
            }
            catch (Exception ex)
            {
                diag?.AppendLine($"Attempt {attempt}: IOEx={ex.GetType().Name}: {ex.Message}");
            }
        }

        return null;
    }

    public void Dispose()
    {
        _ioLock.Dispose();
    }
}
