using System.IO;
using SoundOutputInputChanger.Core.Models;
using SoundOutputInputChanger.Core.Services;

namespace SoundOutputInputChanger.Tests.Core;

public class JsonConfigStoreTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "SOIC_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, true);
        }
    }

    [Fact]
    public void Load_WhenMissing_CreatesDefaultConfigWithDefaultProfile()
    {
        var store = new JsonConfigStore(Path.Combine(_tempDir, "config.json"));
        var cfg = store.Load();

        Assert.Single(cfg.Profiles);
        Assert.Equal("Default", cfg.Profiles[0].Name);
        Assert.Equal(cfg.Profiles[0].Id, cfg.Settings.DefaultProfileId);
        Assert.Equal(RevertMode.DefaultProfile, cfg.Settings.RevertMode);
        Assert.Equal(400, cfg.Settings.ForegroundDebounceMs);
        Assert.True(cfg.Settings.ShowToastNotifications);
        Assert.False(cfg.Settings.StartWithWindows);
        Assert.True(cfg.Settings.MinimizeToTrayOnClose);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsProfilesRulesAndPendingResets()
    {
        var path = Path.Combine(_tempDir, "config.json");
        var store = new JsonConfigStore(path);
        var cfg = store.Load();

        cfg.Profiles[0].AppDeviceRoutes.Add(new AppDeviceRoute
        {
            ExeName = @"C:\Music\Spotify.EXE",
            RenderFallbackDevices = [new DeviceFallbackEntry("dev-1", "Speakers")]
        });
        cfg.Profiles[0].AppVolumeRules.Add(new AppVolumeRule(@"C:\Chat\Discord.EXE", 45, false));
        cfg.Profiles[0].WildcardDucking = new WildcardDuckingConfig(true, 20, false);

        cfg.Rules.Add(new AutomationRule
        {
            Name = "Meeting",
            TargetExeName = @"C:\Apps\Zoom.EXE",
            TriggerMode = TriggerMode.ActiveAudioSession,
            ProfileId = cfg.Profiles[0].Id
        });
        cfg.PendingRouteResets.Add(new PendingRouteReset("SPOTIFY.EXE", AudioFlow.Render, null));

        store.Save(cfg);

        // Overwrite existing file to exercise the atomic File.Replace branch as well.
        cfg.Settings.ForegroundDebounceMs = 250;
        store.Save(cfg);

        var reloaded = store.Load();
        Assert.Equal(250, reloaded.Settings.ForegroundDebounceMs);
        Assert.Single(reloaded.Rules);
        Assert.Equal("zoom.exe", reloaded.Rules[0].TargetExeName);
        Assert.Single(reloaded.Profiles[0].AppDeviceRoutes);
        Assert.Equal("spotify.exe", reloaded.Profiles[0].AppDeviceRoutes[0].ExeName);
        Assert.Single(reloaded.Profiles[0].AppVolumeRules);
        Assert.Equal("discord.exe", reloaded.Profiles[0].AppVolumeRules[0].ExeName);
        Assert.Equal(45, reloaded.Profiles[0].AppVolumeRules[0].VolumePercent);
        Assert.True(reloaded.Profiles[0].WildcardDucking.Enabled);
        Assert.Equal(20, reloaded.Profiles[0].WildcardDucking.VolumePercent);
        Assert.Single(reloaded.PendingRouteResets);
        Assert.Equal("spotify.exe", reloaded.PendingRouteResets[0].ExeName);
        Assert.Equal(AudioFlow.Render, reloaded.PendingRouteResets[0].Flow);
        Assert.Null(reloaded.PendingRouteResets[0].RestoreDeviceId);
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
    }

    [Fact]
    public void Load_WhenJsonCorrupted_BacksUpCorruptFileAndReturnsDefaults()
    {
        Directory.CreateDirectory(_tempDir);
        var path = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(path, "{ invalid json truncated");
        var store = new JsonConfigStore(path);

        var cfg = store.Load();

        Assert.Single(cfg.Profiles);
        Assert.Equal(cfg.Profiles[0].Id, cfg.Settings.DefaultProfileId);
        Assert.Single(Directory.GetFiles(_tempDir, "config.json.corrupt.*"));
    }
}
