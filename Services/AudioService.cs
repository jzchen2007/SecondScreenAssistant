using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace SecondScreenAssistant.Services;

public sealed class AudioDeviceItem
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public bool IsDefault { get; init; }
}

public sealed class AppAudioSessionItem
{
    public string Id { get; init; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public float Volume { get; set; }
    public bool IsMuted { get; set; }
}

public sealed class AudioService : IDisposable
{
    private readonly MMDeviceEnumerator _enumerator = new();
    private MMDevice? _defaultDevice;

    public AudioService()
    {
        RefreshDefaultDevice();
    }

    public void RefreshDefaultDevice()
    {
        try
        {
            _defaultDevice = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        }
        catch
        {
            _defaultDevice = null;
        }
    }

    public float GetMasterVolume()
    {
        RefreshDefaultDevice();
        return _defaultDevice?.AudioEndpointVolume.MasterVolumeLevelScalar ?? 0f;
    }

    public void SetMasterVolume(float scalar)
    {
        RefreshDefaultDevice();
        if (_defaultDevice != null)
        {
            _defaultDevice.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(scalar, 0f, 1f);
        }
    }

    public bool GetMasterMute()
    {
        RefreshDefaultDevice();
        return _defaultDevice?.AudioEndpointVolume.Mute ?? false;
    }

    public void SetMasterMute(bool muted)
    {
        RefreshDefaultDevice();
        if (_defaultDevice != null)
        {
            _defaultDevice.AudioEndpointVolume.Mute = muted;
        }
    }

    public List<AudioDeviceItem> GetOutputDevices()
    {
        RefreshDefaultDevice();
        string defaultId = _defaultDevice?.ID ?? string.Empty;
        var result = new List<AudioDeviceItem>();

        foreach (var dev in _enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            result.Add(new AudioDeviceItem
            {
                Id = dev.ID,
                Name = dev.FriendlyName,
                IsDefault = dev.ID == defaultId
            });
        }

        return result;
    }

    public bool SetDefaultOutputDevice(string deviceId)
    {
        try
        {
            var policyConfig = (IPolicyConfig)new PolicyConfigClient();
            policyConfig.SetDefaultEndpoint(deviceId, ERole.eConsole);
            policyConfig.SetDefaultEndpoint(deviceId, ERole.eMultimedia);
            policyConfig.SetDefaultEndpoint(deviceId, ERole.eCommunications);
            RefreshDefaultDevice();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public List<AppAudioSessionItem> GetActiveAppSessions()
    {
        RefreshDefaultDevice();
        var items = new List<AppAudioSessionItem>();
        if (_defaultDevice == null) return items;

        var sessions = _defaultDevice.AudioSessionManager.Sessions;
        var seenIds = new HashSet<string>();

        for (int i = 0; i < sessions.Count; i++)
        {
            var session = sessions[i];
            if (session.State == AudioSessionState.AudioSessionStateExpired)
                continue;

            string id = session.GetSessionInstanceIdentifier ?? session.GetSessionIdentifier ?? i.ToString();
            if (!seenIds.Add(id))
                continue;

            string name = session.DisplayName;
            if (string.IsNullOrWhiteSpace(name))
            {
                try
                {
                    uint pid = session.GetProcessID;
                    if (pid == 0)
                    {
                        name = "系统音效";
                    }
                    else
                    {
                        using var proc = Process.GetProcessById((int)pid);
                        name = proc.ProcessName;
                    }
                }
                catch
                {
                    name = "应用音频";
                }
            }

            if (name.Contains("AudioSrv", StringComparison.OrdinalIgnoreCase))
                name = "系统音效";

            items.Add(new AppAudioSessionItem
            {
                Id = id,
                DisplayName = name,
                Volume = session.SimpleAudioVolume.Volume,
                IsMuted = session.SimpleAudioVolume.Mute
            });
        }

        return items;
    }

    public void SetSessionVolume(string sessionId, float scalar)
    {
        if (_defaultDevice == null) return;
        var sessions = _defaultDevice.AudioSessionManager.Sessions;
        for (int i = 0; i < sessions.Count; i++)
        {
            var s = sessions[i];
            string id = s.GetSessionInstanceIdentifier ?? s.GetSessionIdentifier ?? i.ToString();
            if (id == sessionId)
            {
                s.SimpleAudioVolume.Volume = Math.Clamp(scalar, 0f, 1f);
                break;
            }
        }
    }

    public void SetSessionMute(string sessionId, bool mute)
    {
        if (_defaultDevice == null) return;
        var sessions = _defaultDevice.AudioSessionManager.Sessions;
        for (int i = 0; i < sessions.Count; i++)
        {
            var s = sessions[i];
            string id = s.GetSessionInstanceIdentifier ?? s.GetSessionIdentifier ?? i.ToString();
            if (id == sessionId)
            {
                s.SimpleAudioVolume.Mute = mute;
                break;
            }
        }
    }

    public void Dispose()
    {
        _enumerator.Dispose();
    }

    #region Undocumented COM IPolicyConfig for Default Audio Device Switching

    private enum ERole
    {
        eConsole = 0,
        eMultimedia = 1,
        eCommunications = 2
    }

    [ComImport]
    [Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
    private class PolicyConfigClient
    {
    }

    [ComImport]
    [Guid("F8679F50-850A-41CF-9C72-430F290290C8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        int GetMixFormat(string pszDeviceName, IntPtr ppFormat);
        int GetDeviceFormat(string pszDeviceName, bool bDefault, IntPtr ppFormat);
        int ResetDeviceFormat(string pszDeviceName);
        int SetDeviceFormat(string pszDeviceName, IntPtr pEndpointFormat, IntPtr mixFormat);
        int GetProcessingPeriod(string pszDeviceName, bool bDefault, IntPtr pmftDefaultPeriod, IntPtr pmftMinimumPeriod);
        int SetProcessingPeriod(string pszDeviceName, IntPtr pmftPeriod);
        int GetShareMode(string pszDeviceName, IntPtr pMode);
        int SetShareMode(string pszDeviceName, IntPtr mode);
        int GetPropertyValue(string pszDeviceName, bool bFxStore, IntPtr key, IntPtr pv);
        int SetPropertyValue(string pszDeviceName, bool bFxStore, IntPtr key, IntPtr pv);
        int SetDefaultEndpoint(string pszDeviceName, ERole role);
        int SetEndpointVisibility(string pszDeviceName, bool bVisible);
    }

    #endregion
}
