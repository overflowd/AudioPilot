using SoundOutputInputChanger.Core.Models;
using SoundOutputInputChanger.Core.Services;

namespace SoundOutputInputChanger.Tests.Fakes;

public sealed class FakeAudioBackend : IAudioBackend
{
    private readonly Dictionary<string, AudioDeviceInfo> _devices = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(AudioFlow Flow, AudioRole Role), string?> _defaultDevices = new();
    private readonly Dictionary<AudioFlow, (int VolumePercent, bool Mute)> _masterVolumes = new();
    private readonly Dictionary<string, AudioSessionInfo> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<(int ProcessId, AudioFlow Flow, AudioRole Role), string?> _appEndpoints = new();

    public List<(string DeviceId, AudioRole Role)> SetDefaultDeviceCalls { get; } = [];
    public List<(AudioFlow Flow, int? VolumePercent, bool? Mute)> SetMasterVolumeCalls { get; } = [];
    public List<(string SessionInstanceId, int? VolumePercent, bool? Mute)> SetSessionVolumeCalls { get; } = [];
    public List<(int ProcessId, AudioFlow Flow, AudioRole Role, string? DeviceId)> SetAppDefaultEndpointCalls { get; } = [];

    public Func<string, AudioRole, Exception?>? OnSetDefaultDeviceThrow { get; set; }
    public Func<AudioFlow, int?, bool?, Exception?>? OnSetMasterVolumeThrow { get; set; }
    public Func<string, int?, bool?, Exception?>? OnSetSessionVolumeThrow { get; set; }
    public Func<int, AudioFlow, AudioRole, string?, Exception?>? OnSetAppDefaultEndpointThrow { get; set; }

    public event EventHandler<ExternalDeviceChangeEventArgs>? ExternalDefaultDeviceChanged;
    public event EventHandler<DeviceTopologyEventArgs>? DeviceTopologyChanged;
    public event EventHandler<AudioSessionInfo>? SessionCreated;
    public event EventHandler<AudioSessionStateEventArgs>? SessionStateChanged;
    public event EventHandler<ExternalSessionVolumeEventArgs>? ExternalSessionVolumeChanged;
    public event EventHandler<ExternalMasterVolumeEventArgs>? ExternalMasterVolumeChanged;

    public void AddDevice(AudioDeviceInfo device)
    {
        ArgumentNullException.ThrowIfNull(device);
        _devices[device.Id] = device;
    }

    public void SetDeviceActive(string deviceId, bool isActive)
    {
        if (_devices.TryGetValue(deviceId, out var existing))
        {
            _devices[deviceId] = existing with { IsActive = isActive };
        }
    }

    public void RemoveDevice(string deviceId)
    {
        _devices.Remove(deviceId);
    }

    public void SetInitialDefaultDevice(AudioFlow flow, AudioRole role, string? deviceId)
    {
        _defaultDevices[(flow, role)] = deviceId;
    }

    public void SetInitialDefaultDeviceAllRoles(AudioFlow flow, string? deviceId)
    {
        _defaultDevices[(flow, AudioRole.Console)] = deviceId;
        _defaultDevices[(flow, AudioRole.Multimedia)] = deviceId;
        _defaultDevices[(flow, AudioRole.Communications)] = deviceId;
    }

    public void SetInitialMasterVolume(AudioFlow flow, int volumePercent, bool mute)
    {
        _masterVolumes[flow] = (Math.Clamp(volumePercent, 0, 100), mute);
    }

    public void AddSession(AudioSessionInfo session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _sessions[session.SessionInstanceId] = session;
    }

    public void RemoveSession(string sessionInstanceId)
    {
        _sessions.Remove(sessionInstanceId);
    }

    public void RemoveSessionsForExe(string exeName)
    {
        var normalized = ExeNameNormalizer.Normalize(exeName);
        var toRemove = _sessions.Values
            .Where(s => ExeNameNormalizer.Normalize(s.ExeName) == normalized)
            .Select(s => s.SessionInstanceId)
            .ToList();

        foreach (var id in toRemove)
        {
            _sessions.Remove(id);
        }
    }

    public AudioSessionInfo? GetSession(string sessionInstanceId)
    {
        return _sessions.TryGetValue(sessionInstanceId, out var session) ? session : null;
    }

    public void SetInitialAppDefaultEndpoint(int processId, AudioFlow flow, AudioRole role, string? deviceId)
    {
        _appEndpoints[(processId, flow, role)] = deviceId;
    }

    public void ClearCallHistory()
    {
        SetDefaultDeviceCalls.Clear();
        SetMasterVolumeCalls.Clear();
        SetSessionVolumeCalls.Clear();
        SetAppDefaultEndpointCalls.Clear();
    }

    public IReadOnlyList<AudioDeviceInfo> GetDevices(AudioFlow flow)
    {
        var defaultMultimedia = GetDefaultDeviceId(flow, AudioRole.Multimedia);
        var defaultComms = GetDefaultDeviceId(flow, AudioRole.Communications);

        return _devices.Values
            .Where(d => d.Flow == flow)
            .Select(d => d with
            {
                IsDefaultMultimedia = string.Equals(d.Id, defaultMultimedia, StringComparison.OrdinalIgnoreCase),
                IsDefaultCommunications = string.Equals(d.Id, defaultComms, StringComparison.OrdinalIgnoreCase)
            })
            .ToList();
    }

    public string? GetDefaultDeviceId(AudioFlow flow, AudioRole role)
    {
        return _defaultDevices.TryGetValue((flow, role), out var deviceId) ? deviceId : null;
    }

    public void SetDefaultDevice(string deviceId, AudioRole role)
    {
        if (OnSetDefaultDeviceThrow?.Invoke(deviceId, role) is Exception ex)
        {
            throw ex;
        }

        SetDefaultDeviceCalls.Add((deviceId, role));

        var flow = _devices.TryGetValue(deviceId, out var device) ? device.Flow : AudioFlow.Render;
        _defaultDevices[(flow, role)] = deviceId;
    }

    public (int VolumePercent, bool Mute)? GetMasterVolume(AudioFlow flow)
    {
        return _masterVolumes.TryGetValue(flow, out var value) ? value : null;
    }

    public void SetMasterVolume(AudioFlow flow, int? volumePercent, bool? mute)
    {
        if (OnSetMasterVolumeThrow?.Invoke(flow, volumePercent, mute) is Exception ex)
        {
            throw ex;
        }

        SetMasterVolumeCalls.Add((flow, volumePercent, mute));

        var current = _masterVolumes.TryGetValue(flow, out var existing)
            ? existing
            : (VolumePercent: 100, Mute: false);
        var nextVol = volumePercent.HasValue ? Math.Clamp(volumePercent.Value, 0, 100) : current.VolumePercent;
        var nextMute = mute ?? current.Mute;
        _masterVolumes[flow] = (nextVol, nextMute);
    }

    public IReadOnlyList<AudioSessionInfo> GetAudioSessions()
    {
        return _sessions.Values.ToList();
    }

    public void SetSessionVolume(string sessionInstanceId, int? volumePercent, bool? mute)
    {
        if (OnSetSessionVolumeThrow?.Invoke(sessionInstanceId, volumePercent, mute) is Exception ex)
        {
            throw ex;
        }

        SetSessionVolumeCalls.Add((sessionInstanceId, volumePercent, mute));

        if (_sessions.TryGetValue(sessionInstanceId, out var session))
        {
            var nextVol = volumePercent.HasValue ? Math.Clamp(volumePercent.Value, 0, 100) : session.VolumePercent;
            var nextMute = mute ?? session.Mute;
            _sessions[sessionInstanceId] = session with { VolumePercent = nextVol, Mute = nextMute };
        }
    }

    public string? GetAppDefaultEndpoint(int processId, AudioFlow flow, AudioRole role)
    {
        return _appEndpoints.TryGetValue((processId, flow, role), out var deviceId) ? deviceId : null;
    }

    public void SetAppDefaultEndpoint(int processId, AudioFlow flow, AudioRole role, string? deviceId)
    {
        if (OnSetAppDefaultEndpointThrow?.Invoke(processId, flow, role, deviceId) is Exception ex)
        {
            throw ex;
        }

        SetAppDefaultEndpointCalls.Add((processId, flow, role, deviceId));
        _appEndpoints[(processId, flow, role)] = deviceId;
    }

    public LiveAudioState CaptureLiveState()
    {
        var masterRender = GetMasterVolume(AudioFlow.Render);
        var masterCapture = GetMasterVolume(AudioFlow.Capture);

        var appRenderRoutes = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var appCaptureRoutes = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var session in _sessions.Values)
        {
            if (session.ProcessId <= 0)
            {
                continue;
            }

            var exe = ExeNameNormalizer.Normalize(session.ExeName);
            if (string.IsNullOrEmpty(exe))
            {
                continue;
            }

            var renderRoute = GetAppDefaultEndpoint(session.ProcessId, AudioFlow.Render, AudioRole.Multimedia);
            if (renderRoute is not null)
            {
                appRenderRoutes[exe] = renderRoute;
            }

            var captureRoute = GetAppDefaultEndpoint(session.ProcessId, AudioFlow.Capture, AudioRole.Multimedia);
            if (captureRoute is not null)
            {
                appCaptureRoutes[exe] = captureRoute;
            }
        }

        return new LiveAudioState(
            GetDevices(AudioFlow.Render),
            GetDevices(AudioFlow.Capture),
            GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia),
            GetDefaultDeviceId(AudioFlow.Render, AudioRole.Communications),
            GetDefaultDeviceId(AudioFlow.Capture, AudioRole.Multimedia),
            GetDefaultDeviceId(AudioFlow.Capture, AudioRole.Communications),
            masterRender?.VolumePercent,
            masterRender?.Mute,
            masterCapture?.VolumePercent,
            masterCapture?.Mute,
            GetAudioSessions(),
            appRenderRoutes,
            appCaptureRoutes);
    }

    public void RaiseExternalDefaultDeviceChanged(AudioFlow flow, AudioRole role, string? newDeviceId, bool updateState = true)
    {
        if (updateState)
        {
            _defaultDevices[(flow, role)] = newDeviceId;
            if (role == AudioRole.Multimedia)
            {
                _defaultDevices[(flow, AudioRole.Console)] = newDeviceId;
            }
        }

        ExternalDefaultDeviceChanged?.Invoke(this, new ExternalDeviceChangeEventArgs(flow, role, newDeviceId));
    }

    public void RaiseDeviceTopologyChanged(string deviceId, AudioFlow flow, bool isActive, bool updateState = true)
    {
        if (updateState)
        {
            SetDeviceActive(deviceId, isActive);
        }

        DeviceTopologyChanged?.Invoke(this, new DeviceTopologyEventArgs(deviceId, flow, isActive));
    }

    public void RaiseSessionCreated(AudioSessionInfo session, bool addToSessions = true)
    {
        if (addToSessions)
        {
            AddSession(session);
        }

        SessionCreated?.Invoke(this, session);
    }

    public void RaiseSessionStateChanged(
        string sessionInstanceId,
        int processId,
        string exeName,
        AudioFlow flow,
        bool isActive,
        bool updateState = true)
    {
        if (updateState && _sessions.TryGetValue(sessionInstanceId, out var existing))
        {
            _sessions[sessionInstanceId] = existing with { IsActive = isActive };
        }

        SessionStateChanged?.Invoke(this, new AudioSessionStateEventArgs(sessionInstanceId, processId, exeName, flow, isActive));
    }

    public void RaiseExternalSessionVolumeChanged(
        string sessionInstanceId,
        int processId,
        string exeName,
        int volumePercent,
        bool mute,
        bool updateState = true)
    {
        if (updateState && _sessions.TryGetValue(sessionInstanceId, out var existing))
        {
            _sessions[sessionInstanceId] = existing with
            {
                VolumePercent = Math.Clamp(volumePercent, 0, 100),
                Mute = mute
            };
        }

        ExternalSessionVolumeChanged?.Invoke(
            this,
            new ExternalSessionVolumeEventArgs(sessionInstanceId, processId, exeName, volumePercent, mute));
    }

    public void RaiseExternalMasterVolumeChanged(AudioFlow flow, int volumePercent, bool mute, bool updateState = true)
    {
        if (updateState)
        {
            _masterVolumes[flow] = (Math.Clamp(volumePercent, 0, 100), mute);
        }

        ExternalMasterVolumeChanged?.Invoke(this, new ExternalMasterVolumeEventArgs(flow, volumePercent, mute));
    }
}
