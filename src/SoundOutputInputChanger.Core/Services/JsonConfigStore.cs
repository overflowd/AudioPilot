using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using SoundOutputInputChanger.Core.Models;

namespace SoundOutputInputChanger.Core.Services;

public interface IConfigStore
{
    AppConfig Load();
    void Save(AppConfig config);
}

public sealed class JsonConfigStore : IConfigStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public string ConfigPath { get; }

    public JsonConfigStore(string? configPath = null)
    {
        ConfigPath = string.IsNullOrWhiteSpace(configPath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SoundOutputInputChanger",
                "config.json")
            : configPath;
    }

    public AppConfig Load()
    {
        if (!File.Exists(ConfigPath))
        {
            return CreateDefaultConfig();
        }

        try
        {
            var json = File.ReadAllText(ConfigPath);
            var config = JsonSerializer.Deserialize<AppConfig>(json, SerializerOptions);
            if (config is null)
            {
                BackupCorruptFile();
                return CreateDefaultConfig();
            }

            NormalizeConfig(config);
            return config;
        }
        catch (JsonException)
        {
            BackupCorruptFile();
            return CreateDefaultConfig();
        }
    }

    public void Save(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        NormalizeConfig(config);

        var directory = Path.GetDirectoryName(ConfigPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = ConfigPath + ".tmp";
        try
        {
            var json = JsonSerializer.Serialize(config, SerializerOptions);
            using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(json);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(ConfigPath))
            {
                File.Replace(tempPath, ConfigPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(tempPath, ConfigPath);
            }
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Best-effort cleanup of temporary file if replace/move failed.
                }
            }
        }
    }

    private static AppConfig CreateDefaultConfig()
    {
        var defaultProfile = new AudioProfile
        {
            Name = "Default"
        };

        var settings = new AppSettings
        {
            DefaultProfileId = defaultProfile.Id
        };

        return new AppConfig(
            profiles: [defaultProfile],
            rules: [],
            settings: settings,
            pendingRouteResets: []);
    }

    private static void NormalizeConfig(AppConfig config)
    {
        config.Profiles ??= [];
        config.Rules ??= [];
        config.Settings ??= new AppSettings();
        config.PendingRouteResets ??= [];

        if (config.Profiles.Count == 0)
        {
            config.Profiles.Add(new AudioProfile { Name = "Default" });
        }

        if (config.Settings.DefaultProfileId == Guid.Empty ||
            !config.Profiles.Any(p => p.Id == config.Settings.DefaultProfileId))
        {
            config.Settings.DefaultProfileId = config.Profiles[0].Id;
        }

        if (config.Settings.ForegroundDebounceMs < 0)
        {
            config.Settings.ForegroundDebounceMs = 0;
        }

        foreach (var profile in config.Profiles)
        {
            profile.DefaultRenderTarget ??= new DeviceRoleTarget();
            profile.DefaultRenderTarget.PrimaryDevices ??= [];
            profile.DefaultRenderTarget.CommunicationsDevices ??= [];

            profile.DefaultCaptureTarget ??= new DeviceRoleTarget();
            profile.DefaultCaptureTarget.PrimaryDevices ??= [];
            profile.DefaultCaptureTarget.CommunicationsDevices ??= [];

            if (profile.MasterRenderVolume.HasValue)
            {
                profile.MasterRenderVolume = Math.Clamp(profile.MasterRenderVolume.Value, 0, 100);
            }

            if (profile.MasterCaptureVolume.HasValue)
            {
                profile.MasterCaptureVolume = Math.Clamp(profile.MasterCaptureVolume.Value, 0, 100);
            }

            profile.AppDeviceRoutes ??= [];
            foreach (var route in profile.AppDeviceRoutes)
            {
                route.ExeName = ExeNameNormalizer.Normalize(route.ExeName);
                route.RenderFallbackDevices ??= [];
                route.CaptureFallbackDevices ??= [];
            }

            profile.AppVolumeRules ??= [];
            foreach (var volumeRule in profile.AppVolumeRules)
            {
                volumeRule.ExeName = ExeNameNormalizer.Normalize(volumeRule.ExeName);
                volumeRule.VolumePercent = Math.Clamp(volumeRule.VolumePercent, 0, 100);
            }

            profile.WildcardDucking ??= new WildcardDuckingConfig();
            profile.WildcardDucking.VolumePercent = Math.Clamp(profile.WildcardDucking.VolumePercent, 0, 100);
        }

        foreach (var rule in config.Rules)
        {
            rule.TargetExeName = ExeNameNormalizer.Normalize(rule.TargetExeName);
        }

        var normalizedResets = new List<PendingRouteReset>(config.PendingRouteResets.Count);
        foreach (var reset in config.PendingRouteResets)
        {
            var exe = ExeNameNormalizer.Normalize(reset.ExeName);
            if (!string.IsNullOrEmpty(exe))
            {
                normalizedResets.Add(reset with { ExeName = exe });
            }
        }

        config.PendingRouteResets = normalizedResets;
    }

    private void BackupCorruptFile()
    {
        var timestamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        var backupPath = $"{ConfigPath}.corrupt.{timestamp}";
        var suffix = 1;
        while (File.Exists(backupPath))
        {
            backupPath = $"{ConfigPath}.corrupt.{timestamp}.{suffix++}";
        }

        File.Copy(ConfigPath, backupPath, overwrite: false);
    }
}
