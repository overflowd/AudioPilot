namespace SoundOutputInputChanger.Core.Models;

public sealed record AudioDeviceInfo(
    string Id,
    string FriendlyName,
    AudioFlow Flow,
    bool IsActive = true,
    bool IsDefaultMultimedia = false,
    bool IsDefaultCommunications = false);

public sealed record AudioSessionInfo(
    string SessionInstanceId,
    int ProcessId,
    string ExeName,
    string DisplayName,
    AudioFlow Flow,
    string DeviceId,
    bool IsActive,
    int VolumePercent,
    bool Mute,
    string? IconPath = null);

public sealed record LiveAudioState(
    IReadOnlyList<AudioDeviceInfo> RenderDevices,
    IReadOnlyList<AudioDeviceInfo> CaptureDevices,
    string? DefaultRenderMultimediaId,
    string? DefaultRenderCommunicationsId,
    string? DefaultCaptureMultimediaId,
    string? DefaultCaptureCommunicationsId,
    int? MasterRenderVolume,
    bool? MasterRenderMute,
    int? MasterCaptureVolume,
    bool? MasterCaptureMute,
    IReadOnlyList<AudioSessionInfo> Sessions,
    IReadOnlyDictionary<string, string?>? AppRenderRoutes = null,
    IReadOnlyDictionary<string, string?>? AppCaptureRoutes = null);

public enum ActivityLogLevel
{
    Info,
    Warning
}

public sealed record ActivityLogEntry(
    DateTimeOffset Timestamp,
    ActivityLogLevel Level,
    string Message);
