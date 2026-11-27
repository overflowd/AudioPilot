using System.Text.Json.Serialization;

namespace SoundOutputInputChanger.Core.Models;

public sealed record DeviceFallbackEntry(string DeviceId, string FriendlyName);

public sealed class DeviceRoleTarget
{
    public DeviceTargetMode Mode { get; set; } = DeviceTargetMode.Unchanged;
    public RoleScope Scope { get; set; } = RoleScope.Both;
    public List<DeviceFallbackEntry> PrimaryDevices { get; set; } = [];
    public List<DeviceFallbackEntry> CommunicationsDevices { get; set; } = [];

    [JsonConstructor]
    public DeviceRoleTarget()
    {
    }

    public DeviceRoleTarget(
        DeviceTargetMode mode,
        RoleScope scope,
        List<DeviceFallbackEntry>? primaryDevices = null,
        List<DeviceFallbackEntry>? communicationsDevices = null)
    {
        Mode = mode;
        Scope = scope;
        PrimaryDevices = primaryDevices ?? [];
        CommunicationsDevices = communicationsDevices ?? [];
    }
}

public sealed class AppDeviceRoute
{
    public string ExeName { get; set; } = string.Empty;
    public bool ResetRenderToSystemDefault { get; set; }
    public List<DeviceFallbackEntry> RenderFallbackDevices { get; set; } = [];
    public bool ResetCaptureToSystemDefault { get; set; }
    public List<DeviceFallbackEntry> CaptureFallbackDevices { get; set; } = [];
}

public sealed class AppVolumeRule
{
    public string ExeName { get; set; } = string.Empty;
    public int VolumePercent { get; set; } = 100;
    public bool Mute { get; set; }

    [JsonConstructor]
    public AppVolumeRule()
    {
    }

    public AppVolumeRule(string exeName, int volumePercent, bool mute = false)
    {
        ExeName = exeName;
        VolumePercent = Math.Clamp(volumePercent, 0, 100);
        Mute = mute;
    }
}

public sealed class WildcardDuckingConfig
{
    public bool Enabled { get; set; }
    public int VolumePercent { get; set; } = 20;
    public bool Mute { get; set; }

    [JsonConstructor]
    public WildcardDuckingConfig()
    {
    }

    public WildcardDuckingConfig(bool enabled, int volumePercent, bool mute = false)
    {
        Enabled = enabled;
        VolumePercent = Math.Clamp(volumePercent, 0, 100);
        Mute = mute;
    }
}

public sealed class AudioProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public DeviceRoleTarget DefaultRenderTarget { get; set; } = new();
    public DeviceRoleTarget DefaultCaptureTarget { get; set; } = new();
    public int? MasterRenderVolume { get; set; }
    public bool? MasterRenderMute { get; set; }
    public int? MasterCaptureVolume { get; set; }
    public bool? MasterCaptureMute { get; set; }
    public List<AppDeviceRoute> AppDeviceRoutes { get; set; } = [];
    public List<AppVolumeRule> AppVolumeRules { get; set; } = [];
    public WildcardDuckingConfig WildcardDucking { get; set; } = new();
}
