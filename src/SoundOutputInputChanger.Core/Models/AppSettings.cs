using System.Text.Json.Serialization;

namespace SoundOutputInputChanger.Core.Models;

public sealed class AppSettings
{
    public RevertMode RevertMode { get; set; } = RevertMode.DefaultProfile;
    public Guid DefaultProfileId { get; set; }
    public int ForegroundDebounceMs { get; set; } = 400;
    public bool ShowToastNotifications { get; set; } = true;
    public bool StartWithWindows { get; set; } = false;
    public bool MinimizeToTrayOnClose { get; set; } = true;
}

public sealed record PendingRouteReset(string ExeName, AudioFlow Flow, string? RestoreDeviceId);

public sealed class AppConfig
{
    public List<AudioProfile> Profiles { get; set; } = [];
    public List<AutomationRule> Rules { get; set; } = [];
    public AppSettings Settings { get; set; } = new();
    public List<PendingRouteReset> PendingRouteResets { get; set; } = [];

    [JsonConstructor]
    public AppConfig()
    {
    }

    public AppConfig(
        List<AudioProfile> profiles,
        List<AutomationRule> rules,
        AppSettings settings,
        List<PendingRouteReset> pendingRouteResets)
    {
        Profiles = profiles ?? [];
        Rules = rules ?? [];
        Settings = settings ?? new();
        PendingRouteResets = pendingRouteResets ?? [];
    }
}
