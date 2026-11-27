using SoundOutputInputChanger.Core.Models;

namespace SoundOutputInputChanger.Core.Services;

public sealed record ExternalDeviceChangeEventArgs(
    AudioFlow Flow,
    AudioRole Role,
    string? NewDeviceId);

public sealed record DeviceTopologyEventArgs(
    string DeviceId,
    AudioFlow Flow,
    bool IsActive);

public sealed record AudioSessionStateEventArgs(
    string SessionInstanceId,
    int ProcessId,
    string ExeName,
    AudioFlow Flow,
    bool IsActive);

public sealed record ExternalSessionVolumeEventArgs(
    string SessionInstanceId,
    int ProcessId,
    string ExeName,
    int VolumePercent,
    bool Mute);

public sealed record ExternalMasterVolumeEventArgs(
    AudioFlow Flow,
    int VolumePercent,
    bool Mute);

public interface IAudioBackend
{
    IReadOnlyList<AudioDeviceInfo> GetDevices(AudioFlow flow);
    string? GetDefaultDeviceId(AudioFlow flow, AudioRole role);
    void SetDefaultDevice(string deviceId, AudioRole role);
    (int VolumePercent, bool Mute)? GetMasterVolume(AudioFlow flow);
    void SetMasterVolume(AudioFlow flow, int? volumePercent, bool? mute);
    IReadOnlyList<AudioSessionInfo> GetAudioSessions();
    void SetSessionVolume(string sessionInstanceId, int? volumePercent, bool? mute);
    string? GetAppDefaultEndpoint(int processId, AudioFlow flow, AudioRole role);
    void SetAppDefaultEndpoint(int processId, AudioFlow flow, AudioRole role, string? deviceId);
    LiveAudioState CaptureLiveState();

    event EventHandler<ExternalDeviceChangeEventArgs>? ExternalDefaultDeviceChanged;
    event EventHandler<DeviceTopologyEventArgs>? DeviceTopologyChanged;
    event EventHandler<AudioSessionInfo>? SessionCreated;
    event EventHandler<AudioSessionStateEventArgs>? SessionStateChanged;
    event EventHandler<ExternalSessionVolumeEventArgs>? ExternalSessionVolumeChanged;
    event EventHandler<ExternalMasterVolumeEventArgs>? ExternalMasterVolumeChanged;
}
