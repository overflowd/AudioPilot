using System.Runtime.InteropServices;
using SoundOutputInputChanger.Core.Engine;
using SoundOutputInputChanger.Core.Models;
using SoundOutputInputChanger.Core.Services;
using SoundOutputInputChanger.Tests.Fakes;

namespace SoundOutputInputChanger.Tests.Core;

public class ProfileExecutionEngineTests
{
    private static readonly IReadOnlySet<string> EmptySet = new HashSet<string>(StringComparer.Ordinal);

    private static FakeAudioBackend CreateStandardBackend()
    {
        var backend = new FakeAudioBackend();
        backend.AddDevice(new AudioDeviceInfo("dev-headset", "Headset", AudioFlow.Render, IsActive: true));
        backend.AddDevice(new AudioDeviceInfo("dev-speakers", "Speakers", AudioFlow.Render, IsActive: true));
        backend.AddDevice(new AudioDeviceInfo("dev-monitor", "Monitor", AudioFlow.Render, IsActive: true));
        backend.AddDevice(new AudioDeviceInfo("dev-mic-a", "Desk Mic", AudioFlow.Capture, IsActive: true));
        backend.AddDevice(new AudioDeviceInfo("dev-mic-b", "Headset Mic", AudioFlow.Capture, IsActive: true));

        backend.SetInitialDefaultDeviceAllRoles(AudioFlow.Render, "dev-speakers");
        backend.SetInitialDefaultDeviceAllRoles(AudioFlow.Capture, "dev-mic-a");
        backend.SetInitialMasterVolume(AudioFlow.Render, 75, false);
        backend.SetInitialMasterVolume(AudioFlow.Capture, 80, false);
        return backend;
    }

    [Fact]
    public void ApplyProfile_SelectsFirstConnectedFallbackDeviceAndAppliesRoles()
    {
        var backend = CreateStandardBackend();
        backend.SetDeviceActive("dev-headset", false); // primary disconnected

        var log = new InMemoryActivityLog();
        var engine = new ProfileExecutionEngine(backend, log);

        // 1. MultimediaOnly -> sets Console + Multimedia to secondary ("dev-speakers"), leaves Communications unchanged
        backend.SetInitialDefaultDeviceAllRoles(AudioFlow.Render, "dev-monitor");
        var multimediaProfile = new AudioProfile
        {
            Name = "Media",
            DefaultRenderTarget = new DeviceRoleTarget(
                DeviceTargetMode.SetDevice,
                RoleScope.MultimediaOnly,
                primaryDevices:
                [
                    new DeviceFallbackEntry("dev-headset", "Headset"),
                    new DeviceFallbackEntry("dev-speakers", "Speakers")
                ])
        };

        var config = new AppConfig([multimediaProfile], [], new AppSettings(), []);
        var decision1 = new RuleDecision(Guid.NewGuid(), multimediaProfile.Id, "vlc.exe", TriggerMode.ProcessRunning, false, false);
        engine.ApplyTransition(TransitionKind.RuleActivated, RuleDecision.Idle, decision1, config, EmptySet, EmptySet);

        Assert.Equal("dev-speakers", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Console));
        Assert.Equal("dev-speakers", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));
        Assert.Equal("dev-monitor", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Communications));

        // 2. CommunicationsOnly -> sets only Communications
        var commsProfile = new AudioProfile
        {
            Name = "Comms",
            DefaultRenderTarget = new DeviceRoleTarget(
                DeviceTargetMode.SetDevice,
                RoleScope.CommunicationsOnly,
                communicationsDevices:
                [
                    new DeviceFallbackEntry("dev-headset", "Headset"),
                    new DeviceFallbackEntry("dev-speakers", "Speakers")
                ])
        };
        backend.SetInitialDefaultDeviceAllRoles(AudioFlow.Render, "dev-monitor");
        config.Profiles.Add(commsProfile);
        var decision2 = new RuleDecision(Guid.NewGuid(), commsProfile.Id, "discord.exe", TriggerMode.ProcessRunning, false, false);
        engine.ApplyTransition(TransitionKind.RuleSwitched, decision1, decision2, config, EmptySet, EmptySet);

        Assert.Equal("dev-monitor", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Console));
        Assert.Equal("dev-monitor", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));
        Assert.Equal("dev-speakers", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Communications));

        // 3. Both -> sets Console, Multimedia, and Communications
        var bothProfile = new AudioProfile
        {
            Name = "Both",
            DefaultRenderTarget = new DeviceRoleTarget(
                DeviceTargetMode.SetDevice,
                RoleScope.Both,
                primaryDevices:
                [
                    new DeviceFallbackEntry("dev-headset", "Headset"),
                    new DeviceFallbackEntry("dev-speakers", "Speakers")
                ])
        };
        backend.SetInitialDefaultDeviceAllRoles(AudioFlow.Render, "dev-monitor");
        config.Profiles.Add(bothProfile);
        var decision3 = new RuleDecision(Guid.NewGuid(), bothProfile.Id, "zoom.exe", TriggerMode.ProcessRunning, false, false);
        engine.ApplyTransition(TransitionKind.RuleSwitched, decision2, decision3, config, EmptySet, EmptySet);

        Assert.Equal("dev-speakers", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Console));
        Assert.Equal("dev-speakers", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));
        Assert.Equal("dev-speakers", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Communications));

        // 4. SeparatePerRole -> distinct devices for Multimedia vs Communications
        backend.SetDeviceActive("dev-headset", true);
        var separateProfile = new AudioProfile
        {
            Name = "Separate",
            DefaultRenderTarget = new DeviceRoleTarget(
                DeviceTargetMode.SetDevice,
                RoleScope.SeparatePerRole,
                primaryDevices: [new DeviceFallbackEntry("dev-speakers", "Speakers")],
                communicationsDevices: [new DeviceFallbackEntry("dev-headset", "Headset")])
        };
        config.Profiles.Add(separateProfile);
        var decision4 = new RuleDecision(Guid.NewGuid(), separateProfile.Id, "teams.exe", TriggerMode.ProcessRunning, false, false);
        engine.ApplyTransition(TransitionKind.RuleSwitched, decision3, decision4, config, EmptySet, EmptySet);

        Assert.Equal("dev-speakers", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Console));
        Assert.Equal("dev-speakers", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));
        Assert.Equal("dev-headset", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Communications));
    }

    [Fact]
    public void WildcardDucking_UsesCeilingSemantics_NeverBoostsQuieterOrUnmutesMuted()
    {
        var backend = CreateStandardBackend();
        backend.AddSession(new AudioSessionInfo("sess-spotify", 101, "spotify.exe", "Spotify", AudioFlow.Render, "dev-speakers", true, 80, false));
        backend.AddSession(new AudioSessionInfo("sess-browser", 102, "browser.exe", "Browser", AudioFlow.Render, "dev-speakers", true, 10, false));
        backend.AddSession(new AudioSessionInfo("sess-vlc", 103, "vlc.exe", "VLC", AudioFlow.Render, "dev-speakers", true, 60, true));
        backend.AddSession(new AudioSessionInfo("sess-zoom", 104, "zoom.exe", "Zoom", AudioFlow.Render, "dev-speakers", true, 100, false));
        backend.AddSession(new AudioSessionInfo("sess-discord", 105, "discord.exe", "Discord", AudioFlow.Render, "dev-speakers", true, 50, false));

        var meeting = new AudioProfile
        {
            Name = "Meeting",
            AppVolumeRules = [new AppVolumeRule("discord.exe", 90, mute: false)],
            WildcardDucking = new WildcardDuckingConfig(enabled: true, volumePercent: 20, mute: false)
        };

        var config = new AppConfig([meeting], [], new AppSettings(), []);
        var engine = new ProfileExecutionEngine(backend, new InMemoryActivityLog());
        var decision = new RuleDecision(Guid.NewGuid(), meeting.Id, "zoom.exe", TriggerMode.ActiveAudioSession, false, false);

        engine.ApplyTransition(TransitionKind.RuleActivated, RuleDecision.Idle, decision, config, EmptySet, EmptySet);

        var spotify = backend.GetSession("sess-spotify")!;
        Assert.Equal(20, spotify.VolumePercent);
        Assert.False(spotify.Mute);

        var browser = backend.GetSession("sess-browser")!;
        Assert.Equal(10, browser.VolumePercent);
        Assert.False(browser.Mute);

        var vlc = backend.GetSession("sess-vlc")!;
        Assert.Equal(20, vlc.VolumePercent);
        Assert.True(vlc.Mute);

        var zoom = backend.GetSession("sess-zoom")!;
        Assert.Equal(100, zoom.VolumePercent);
        Assert.False(zoom.Mute);

        var discord = backend.GetSession("sess-discord")!;
        Assert.Equal(90, discord.VolumePercent);
        Assert.False(discord.Mute);
    }

    [Fact]
    public void RevertToDefaultProfile_AutomaticallyUnwindsOutgoingAppVolumesAndRoutes()
    {
        var backend = CreateStandardBackend();
        backend.AddSession(new AudioSessionInfo("sess-spotify", 201, "spotify.exe", "Spotify", AudioFlow.Render, "dev-speakers", true, 80, false));
        backend.AddSession(new AudioSessionInfo("sess-chrome", 202, "chrome.exe", "Chrome", AudioFlow.Render, "dev-speakers", true, 70, false));

        var defaultProfile = new AudioProfile
        {
            Name = "Default",
            DefaultRenderTarget = new DeviceRoleTarget(
                DeviceTargetMode.SetDevice,
                RoleScope.Both,
                primaryDevices: [new DeviceFallbackEntry("dev-speakers", "Speakers")])
        };

        var meetingProfile = new AudioProfile
        {
            Name = "Meeting",
            DefaultRenderTarget = new DeviceRoleTarget(
                DeviceTargetMode.SetDevice,
                RoleScope.Both,
                primaryDevices: [new DeviceFallbackEntry("dev-headset", "Headset")]),
            AppDeviceRoutes =
            [
                new AppDeviceRoute
                {
                    ExeName = "spotify.exe",
                    RenderFallbackDevices = [new DeviceFallbackEntry("dev-speakers", "Speakers")]
                }
            ],
            WildcardDucking = new WildcardDuckingConfig(enabled: true, volumePercent: 20, mute: false)
        };

        var config = new AppConfig(
            [defaultProfile, meetingProfile],
            [],
            new AppSettings { RevertMode = RevertMode.DefaultProfile, DefaultProfileId = defaultProfile.Id },
            []);

        var engine = new ProfileExecutionEngine(backend, new InMemoryActivityLog());
        var meetingDecision = new RuleDecision(Guid.NewGuid(), meetingProfile.Id, "zoom.exe", TriggerMode.ActiveAudioSession, false, false);

        engine.ApplyTransition(TransitionKind.RuleActivated, RuleDecision.Idle, meetingDecision, config, EmptySet, EmptySet);

        Assert.Equal(20, backend.GetSession("sess-spotify")!.VolumePercent);
        Assert.Equal(20, backend.GetSession("sess-chrome")!.VolumePercent);
        Assert.Equal("dev-speakers", backend.GetAppDefaultEndpoint(201, AudioFlow.Render, AudioRole.Multimedia));

        // Simulate user manually overriding chrome.exe mid-profile to 65%
        backend.RaiseExternalSessionVolumeChanged("sess-chrome", 202, "chrome.exe", 65, false);
        var overriddenSessions = new HashSet<string>(StringComparer.Ordinal) { "sess-chrome" };

        engine.ApplyTransition(TransitionKind.RevertedToIdle, meetingDecision, RuleDecision.Idle, config, EmptySet, overriddenSessions);

        Assert.Equal(80, backend.GetSession("sess-spotify")!.VolumePercent);
        Assert.Null(backend.GetAppDefaultEndpoint(201, AudioFlow.Render, AudioRole.Multimedia));
        Assert.Equal(65, backend.GetSession("sess-chrome")!.VolumePercent);
        Assert.Equal("dev-speakers", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));
    }

    [Fact]
    public void ProfileAToProfileB_UnwindsProfileABeforeApplyingProfileB()
    {
        var backend = CreateStandardBackend();
        backend.AddSession(new AudioSessionInfo("sess-spotify", 301, "spotify.exe", "Spotify", AudioFlow.Render, "dev-speakers", true, 80, false));
        backend.AddSession(new AudioSessionInfo("sess-discord", 302, "discord.exe", "Discord", AudioFlow.Render, "dev-speakers", true, 90, false));

        var meetingProfile = new AudioProfile
        {
            Name = "Meeting",
            WildcardDucking = new WildcardDuckingConfig(enabled: true, volumePercent: 20, mute: false)
        };

        var gamingProfile = new AudioProfile
        {
            Name = "Gaming",
            AppVolumeRules = [new AppVolumeRule("discord.exe", 100, mute: false)],
            WildcardDucking = new WildcardDuckingConfig(enabled: false, volumePercent: 50, mute: false)
        };

        var config = new AppConfig([meetingProfile, gamingProfile], [], new AppSettings(), []);
        var engine = new ProfileExecutionEngine(backend, new InMemoryActivityLog());

        var meetingDecision = new RuleDecision(Guid.NewGuid(), meetingProfile.Id, "zoom.exe", TriggerMode.ActiveAudioSession, false, false);
        var gamingDecision = new RuleDecision(Guid.NewGuid(), gamingProfile.Id, "game.exe", TriggerMode.ProcessRunning, false, false);

        engine.ApplyTransition(TransitionKind.RuleActivated, RuleDecision.Idle, meetingDecision, config, EmptySet, EmptySet);
        Assert.Equal(20, backend.GetSession("sess-spotify")!.VolumePercent);
        Assert.Equal(20, backend.GetSession("sess-discord")!.VolumePercent);

        engine.ApplyTransition(TransitionKind.RuleSwitched, meetingDecision, gamingDecision, config, EmptySet, EmptySet);

        // Meeting-ducked spotify.exe restored to 80%, Gaming's discord.exe rule set to 100%
        Assert.Equal(80, backend.GetSession("sess-spotify")!.VolumePercent);
        Assert.Equal(100, backend.GetSession("sess-discord")!.VolumePercent);
    }

    [Fact]
    public void PreviousSnapshot_RestoresOnlyEngineTouchedFields_SkipsUnchangedAndManualOverrides()
    {
        var backend = CreateStandardBackend();
        // Initial state: Render=Speakers (all roles), Capture=MicA (all roles), MasterRender=75%, MasterCapture=80%
        var meetingProfile = new AudioProfile
        {
            Name = "Meeting",
            DefaultRenderTarget = new DeviceRoleTarget(
                DeviceTargetMode.SetDevice,
                RoleScope.Both,
                primaryDevices: [new DeviceFallbackEntry("dev-headset", "Headset")]),
            DefaultCaptureTarget = new DeviceRoleTarget(DeviceTargetMode.Unchanged, RoleScope.Both),
            MasterRenderVolume = null,
            MasterRenderMute = null,
            MasterCaptureVolume = null,
            MasterCaptureMute = null
        };

        var config = new AppConfig(
            [meetingProfile],
            [],
            new AppSettings { RevertMode = RevertMode.PreviousSnapshot },
            []);

        var engine = new ProfileExecutionEngine(backend, new InMemoryActivityLog());
        var decision = new RuleDecision(Guid.NewGuid(), meetingProfile.Id, "zoom.exe", TriggerMode.ActiveAudioSession, false, false);

        engine.ApplyTransition(TransitionKind.RuleActivated, RuleDecision.Idle, decision, config, EmptySet, EmptySet);
        Assert.Equal("dev-headset", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));
        Assert.Equal("dev-headset", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Communications));

        // User manually switches Render Multimedia to Monitor and changes Capture to MicB and Master Render to 55%
        backend.RaiseExternalDefaultDeviceChanged(AudioFlow.Render, AudioRole.Multimedia, "dev-monitor");
        backend.SetInitialDefaultDeviceAllRoles(AudioFlow.Capture, "dev-mic-b");
        backend.SetInitialMasterVolume(AudioFlow.Render, 55, false);

        backend.ClearCallHistory();
        var overriddenSlots = new HashSet<string>(StringComparer.Ordinal) { AudioSlotKeys.RenderMultimedia };

        engine.ApplyTransition(TransitionKind.RevertedToIdle, decision, RuleDecision.Idle, config, overriddenSlots, EmptySet);

        // RenderMultimedia was manually overridden -> stays Monitor
        Assert.Equal("dev-monitor", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));
        // RenderCommunications was engine-touched and NOT overridden -> restored to Speakers
        Assert.Equal("dev-speakers", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Communications));
        // Capture and MasterRender were never touched by profile -> untouched
        Assert.Equal("dev-mic-b", backend.GetDefaultDeviceId(AudioFlow.Capture, AudioRole.Multimedia));
        Assert.Equal((55, false), backend.GetMasterVolume(AudioFlow.Render));
        Assert.Empty(backend.SetMasterVolumeCalls);
        Assert.Single(backend.SetDefaultDeviceCalls);
        Assert.Equal(("dev-speakers", AudioRole.Communications), backend.SetDefaultDeviceCalls[0]);
    }

    [Fact]
    public void SharedProfileRuleSwitched_ReconcilesOnlyWildcardExemptionDelta()
    {
        var backend = CreateStandardBackend();
        backend.AddSession(new AudioSessionInfo("sess-zoom", 401, "zoom.exe", "Zoom", AudioFlow.Render, "dev-headset", true, 100, false));
        backend.AddSession(new AudioSessionInfo("sess-teams", 402, "teams.exe", "Teams", AudioFlow.Render, "dev-headset", true, 85, false));
        backend.AddSession(new AudioSessionInfo("sess-spotify", 403, "spotify.exe", "Spotify", AudioFlow.Render, "dev-headset", true, 80, false));

        var meetingProfile = new AudioProfile
        {
            Name = "Meeting",
            DefaultRenderTarget = new DeviceRoleTarget(
                DeviceTargetMode.SetDevice,
                RoleScope.Both,
                primaryDevices: [new DeviceFallbackEntry("dev-headset", "Headset")]),
            WildcardDucking = new WildcardDuckingConfig(enabled: true, volumePercent: 20, mute: false)
        };

        var config = new AppConfig([meetingProfile], [], new AppSettings(), []);
        var engine = new ProfileExecutionEngine(backend, new InMemoryActivityLog());

        var zoomDecision = new RuleDecision(Guid.NewGuid(), meetingProfile.Id, "zoom.exe", TriggerMode.ActiveAudioSession, false, false);
        var teamsDecision = new RuleDecision(Guid.NewGuid(), meetingProfile.Id, "teams.exe", TriggerMode.ActiveAudioSession, false, false);

        engine.ApplyTransition(TransitionKind.RuleActivated, RuleDecision.Idle, zoomDecision, config, EmptySet, EmptySet);
        Assert.Equal(100, backend.GetSession("sess-zoom")!.VolumePercent);
        Assert.Equal(20, backend.GetSession("sess-teams")!.VolumePercent);
        Assert.Equal(20, backend.GetSession("sess-spotify")!.VolumePercent);

        backend.ClearCallHistory();

        engine.ApplyTransition(TransitionKind.SharedProfileRuleSwitched, zoomDecision, teamsDecision, config, EmptySet, EmptySet);

        // Must NOT re-apply default devices
        Assert.Empty(backend.SetDefaultDeviceCalls);
        // teams.exe restored to its pre-duck baseline (85%); zoom.exe ducked down to 20%; spotify.exe stays 20%
        Assert.Equal(85, backend.GetSession("sess-teams")!.VolumePercent);
        Assert.Equal(20, backend.GetSession("sess-zoom")!.VolumePercent);
        Assert.Equal(20, backend.GetSession("sess-spotify")!.VolumePercent);
    }

    [Fact]
    public void LateStartingSession_AppliesExplicitVolumeOrWildcardAndPerAppRoute()
    {
        var backend = CreateStandardBackend();
        var defaultProfile = new AudioProfile { Name = "Default" };
        var meetingProfile = new AudioProfile
        {
            Name = "Meeting",
            AppDeviceRoutes =
            [
                new AppDeviceRoute
                {
                    ExeName = "spotify.exe",
                    RenderFallbackDevices = [new DeviceFallbackEntry("dev-speakers", "Speakers")]
                }
            ],
            AppVolumeRules = [new AppVolumeRule("spotify.exe", 35, mute: false)],
            WildcardDucking = new WildcardDuckingConfig(enabled: true, volumePercent: 20, mute: false)
        };

        var config = new AppConfig(
            [defaultProfile, meetingProfile],
            [],
            new AppSettings { RevertMode = RevertMode.DefaultProfile, DefaultProfileId = defaultProfile.Id },
            []);

        var engine = new ProfileExecutionEngine(backend, new InMemoryActivityLog());
        var meetingDecision = new RuleDecision(Guid.NewGuid(), meetingProfile.Id, "zoom.exe", TriggerMode.ActiveAudioSession, false, false);

        engine.ApplyTransition(TransitionKind.RuleActivated, RuleDecision.Idle, meetingDecision, config, EmptySet, EmptySet);

        // spotify.exe starts late mid-profile at 90%
        var lateSpotify = new AudioSessionInfo("sess-spotify-late", 501, "spotify.exe", "Spotify", AudioFlow.Render, "dev-headset", true, 90, false);
        backend.AddSession(lateSpotify);
        engine.ApplyToLateStartingSession(lateSpotify, meetingProfile, "zoom.exe", EmptySet);

        Assert.Equal(35, backend.GetSession("sess-spotify-late")!.VolumePercent);
        Assert.Equal("dev-speakers", backend.GetAppDefaultEndpoint(501, AudioFlow.Render, AudioRole.Multimedia));

        // Reverting must unwind the late-starting session back to its pre-modification baseline (90%, route null)
        engine.ApplyTransition(TransitionKind.RevertedToIdle, meetingDecision, RuleDecision.Idle, config, EmptySet, EmptySet);

        Assert.Equal(90, backend.GetSession("sess-spotify-late")!.VolumePercent);
        Assert.Null(backend.GetAppDefaultEndpoint(501, AudioFlow.Render, AudioRole.Multimedia));
    }

    [Fact]
    public void ExitedRoutedApp_QueuesPendingResetAndResetsOnNextLaunch()
    {
        var backend = CreateStandardBackend();
        backend.AddSession(new AudioSessionInfo("sess-spotify", 601, "spotify.exe", "Spotify", AudioFlow.Render, "dev-headset", true, 80, false));

        var defaultProfile = new AudioProfile { Name = "Default" };
        var meetingProfile = new AudioProfile
        {
            Name = "Meeting",
            AppDeviceRoutes =
            [
                new AppDeviceRoute
                {
                    ExeName = "spotify.exe",
                    RenderFallbackDevices = [new DeviceFallbackEntry("dev-speakers", "Speakers")]
                }
            ]
        };

        var config = new AppConfig(
            [defaultProfile, meetingProfile],
            [],
            new AppSettings { RevertMode = RevertMode.DefaultProfile, DefaultProfileId = defaultProfile.Id },
            []);

        var engine = new ProfileExecutionEngine(backend, new InMemoryActivityLog());
        var meetingDecision = new RuleDecision(Guid.NewGuid(), meetingProfile.Id, "zoom.exe", TriggerMode.ActiveAudioSession, false, false);

        engine.ApplyTransition(TransitionKind.RuleActivated, RuleDecision.Idle, meetingDecision, config, EmptySet, EmptySet);
        Assert.Equal("dev-speakers", backend.GetAppDefaultEndpoint(601, AudioFlow.Render, AudioRole.Multimedia));

        // spotify.exe exits before Meeting ends
        backend.RemoveSessionsForExe("spotify.exe");

        engine.ApplyTransition(TransitionKind.RevertedToIdle, meetingDecision, RuleDecision.Idle, config, EmptySet, EmptySet);

        var pending = Assert.Single(config.PendingRouteResets);
        Assert.Equal("spotify.exe", pending.ExeName);
        Assert.Equal(AudioFlow.Render, pending.Flow);
        Assert.Null(pending.RestoreDeviceId);

        // Later, spotify.exe launches with new PID 777 (still persisted to Speakers by Windows) while no profile routes it
        var relaunchedSpotify = new AudioSessionInfo("sess-spotify-new", 777, "spotify.exe", "Spotify", AudioFlow.Render, "dev-speakers", true, 80, false);
        backend.AddSession(relaunchedSpotify);
        backend.SetInitialAppDefaultEndpoint(777, AudioFlow.Render, AudioRole.Multimedia, "dev-speakers");

        var modified = engine.TryApplyPendingRouteResetsForSession(relaunchedSpotify, config, activeProfile: null);

        Assert.True(modified);
        Assert.Empty(config.PendingRouteResets);
        Assert.Null(backend.GetAppDefaultEndpoint(777, AudioFlow.Render, AudioRole.Multimedia));
    }

    [Fact]
    public void PartialComFailure_LogsWarningAndContinuesRemainingProfileActions()
    {
        var backend = CreateStandardBackend();
        backend.AddSession(new AudioSessionInfo("sess-spotify", 801, "spotify.exe", "Spotify", AudioFlow.Render, "dev-speakers", true, 80, false));
        backend.OnSetAppDefaultEndpointThrow = (_, _, _, _) => new COMException("Simulated IAudioPolicyConfigFactory failure", unchecked((int)0x80004002));

        var log = new InMemoryActivityLog();
        var meetingProfile = new AudioProfile
        {
            Name = "Meeting",
            DefaultRenderTarget = new DeviceRoleTarget(
                DeviceTargetMode.SetDevice,
                RoleScope.Both,
                primaryDevices: [new DeviceFallbackEntry("dev-headset", "Headset")]),
            AppDeviceRoutes =
            [
                new AppDeviceRoute
                {
                    ExeName = "spotify.exe",
                    RenderFallbackDevices = [new DeviceFallbackEntry("dev-speakers", "Speakers")]
                }
            ],
            WildcardDucking = new WildcardDuckingConfig(enabled: true, volumePercent: 20, mute: false)
        };

        var config = new AppConfig([meetingProfile], [], new AppSettings(), []);
        var engine = new ProfileExecutionEngine(backend, log);
        var decision = new RuleDecision(Guid.NewGuid(), meetingProfile.Id, "zoom.exe", TriggerMode.ActiveAudioSession, false, false);

        engine.ApplyTransition(TransitionKind.RuleActivated, RuleDecision.Idle, decision, config, EmptySet, EmptySet);

        // Warning logged for COM failure
        Assert.Contains(log.Entries, e => e.Level == ActivityLogLevel.Warning);
        // Default device switch and WildcardDucking still succeeded
        Assert.Equal("dev-headset", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));
        Assert.Equal(20, backend.GetSession("sess-spotify")!.VolumePercent);
    }

    [Fact]
    public void MultiProcessApp_AppliesAndUnwindsAcrossAllMatchingSessions()
    {
        var backend = CreateStandardBackend();
        backend.AddSession(new AudioSessionInfo("sess-chrome-1", 101, "chrome.exe", "Chrome Tab 1", AudioFlow.Render, "dev-speakers", true, 80, false));
        backend.AddSession(new AudioSessionInfo("sess-chrome-2", 102, "chrome.exe", "Chrome Tab 2", AudioFlow.Render, "dev-speakers", true, 60, false));

        var defaultProfile = new AudioProfile { Name = "Default" };
        var meetingProfile = new AudioProfile
        {
            Name = "Meeting",
            WildcardDucking = new WildcardDuckingConfig(enabled: true, volumePercent: 20, mute: false)
        };

        var config = new AppConfig(
            [defaultProfile, meetingProfile],
            [],
            new AppSettings { RevertMode = RevertMode.DefaultProfile, DefaultProfileId = defaultProfile.Id },
            []);

        var engine = new ProfileExecutionEngine(backend, new InMemoryActivityLog());
        var decision = new RuleDecision(Guid.NewGuid(), meetingProfile.Id, "zoom.exe", TriggerMode.ActiveAudioSession, false, false);

        engine.ApplyTransition(TransitionKind.RuleActivated, RuleDecision.Idle, decision, config, EmptySet, EmptySet);

        Assert.Equal(20, backend.GetSession("sess-chrome-1")!.VolumePercent);
        Assert.Equal(20, backend.GetSession("sess-chrome-2")!.VolumePercent);

        engine.ApplyTransition(TransitionKind.RevertedToIdle, decision, RuleDecision.Idle, config, EmptySet, EmptySet);

        Assert.Equal(80, backend.GetSession("sess-chrome-1")!.VolumePercent);
        Assert.Equal(60, backend.GetSession("sess-chrome-2")!.VolumePercent);
    }

    [Fact]
    public void ApplyHotplugFallbackForActiveProfile_UpgradesDowngradesAndRespectsManualOverride()
    {
        var backend = CreateStandardBackend();
        backend.SetDeviceActive("dev-headset", false);

        var profile = new AudioProfile
        {
            Name = "Meeting",
            DefaultRenderTarget = new DeviceRoleTarget(
                DeviceTargetMode.SetDevice,
                RoleScope.Both,
                primaryDevices:
                [
                    new DeviceFallbackEntry("dev-headset", "Headset"),
                    new DeviceFallbackEntry("dev-speakers", "Speakers")
                ])
        };

        var config = new AppConfig([profile], [], new AppSettings(), []);
        var engine = new ProfileExecutionEngine(backend, new InMemoryActivityLog());
        var decision = new RuleDecision(Guid.NewGuid(), profile.Id, "zoom.exe", TriggerMode.ActiveAudioSession, false, false);

        engine.ApplyTransition(TransitionKind.RuleActivated, RuleDecision.Idle, decision, config, EmptySet, EmptySet);
        Assert.Equal("dev-speakers", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));

        // Primary reconnects -> upgrades to Headset when not overridden
        backend.SetDeviceActive("dev-headset", true);
        var upgraded = engine.ApplyHotplugFallbackForActiveProfile(profile, AudioFlow.Render, EmptySet);
        Assert.True(upgraded);
        Assert.Equal("dev-headset", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));
        Assert.Equal("dev-headset", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Communications));

        // Headset disconnects while RenderMultimedia is manually overridden -> only Communications falls back
        backend.SetDeviceActive("dev-headset", false);
        backend.SetInitialDefaultDevice(AudioFlow.Render, AudioRole.Multimedia, "dev-monitor");
        backend.SetInitialDefaultDevice(AudioFlow.Render, AudioRole.Console, "dev-monitor");
        var overriddenSlots = new HashSet<string>(StringComparer.Ordinal) { AudioSlotKeys.RenderMultimedia };

        var fellBack = engine.ApplyHotplugFallbackForActiveProfile(profile, AudioFlow.Render, overriddenSlots);
        Assert.True(fellBack);
        Assert.Equal("dev-monitor", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));
        Assert.Equal("dev-speakers", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Communications));
    }

    [Fact]
    public void InMemoryActivityLog_EnforcesMaxCapacityAndRaisesEntryAdded()
    {
        var log = new InMemoryActivityLog(maxEntries: 2);
        var raised = new List<ActivityLogEntry>();
        log.EntryAdded += (_, entry) => raised.Add(entry);

        log.Info("First");
        log.Warn("Second");
        log.Info("Third");

        Assert.Equal(3, raised.Count);
        Assert.Equal(2, log.Entries.Count);
        Assert.Equal("Second", log.Entries[0].Message);
        Assert.Equal(ActivityLogLevel.Warning, log.Entries[0].Level);
        Assert.Equal("Third", log.Entries[1].Message);

        log.Clear();
        Assert.Empty(log.Entries);
    }

    [Fact]
    public void ExitedRoutedApp_RelaunchUnderActiveRoutingProfile_AdoptsOriginalBaselineAndUnwindsToNull()
    {
        var backend = CreateStandardBackend();
        backend.AddSession(new AudioSessionInfo("sess-spotify-1", 701, "spotify.exe", "Spotify", AudioFlow.Render, "dev-headset", true, 80, false));

        var defaultProfile = new AudioProfile { Name = "Default" };
        var meetingProfile = new AudioProfile
        {
            Name = "Meeting",
            AppDeviceRoutes =
            [
                new AppDeviceRoute
                {
                    ExeName = "spotify.exe",
                    RenderFallbackDevices = [new DeviceFallbackEntry("dev-speakers", "Speakers")]
                }
            ]
        };

        var config = new AppConfig(
            [defaultProfile, meetingProfile],
            [],
            new AppSettings { RevertMode = RevertMode.DefaultProfile, DefaultProfileId = defaultProfile.Id },
            []);

        var engine = new ProfileExecutionEngine(backend, new InMemoryActivityLog());
        var meetingDecision = new RuleDecision(Guid.NewGuid(), meetingProfile.Id, "zoom.exe", TriggerMode.ActiveAudioSession, false, false);

        // 1. Meeting activates and routes spotify.exe (baseline was null) -> dev-speakers
        engine.ApplyTransition(TransitionKind.RuleActivated, RuleDecision.Idle, meetingDecision, config, EmptySet, EmptySet);
        Assert.Equal("dev-speakers", backend.GetAppDefaultEndpoint(701, AudioFlow.Render, AudioRole.Multimedia));

        // 2. spotify.exe exits before revert -> PendingRouteReset(spotify.exe, Render, null) queued
        backend.RemoveSessionsForExe("spotify.exe");
        engine.ApplyTransition(TransitionKind.RevertedToIdle, meetingDecision, RuleDecision.Idle, config, EmptySet, EmptySet);
        Assert.Single(config.PendingRouteResets);

        // 3. Meeting activates again; then spotify.exe launches with Windows' stale persisted route ("dev-speakers")
        engine.ApplyTransition(TransitionKind.RuleActivated, RuleDecision.Idle, meetingDecision, config, EmptySet, EmptySet);
        var relaunched1 = new AudioSessionInfo("sess-spotify-2", 702, "spotify.exe", "Spotify", AudioFlow.Render, "dev-speakers", true, 80, false);
        backend.AddSession(relaunched1);
        backend.SetInitialAppDefaultEndpoint(702, AudioFlow.Render, AudioRole.Multimedia, "dev-speakers");
        backend.ClearCallHistory();

        var modified = engine.TryApplyPendingRouteResetsForSession(relaunched1, config, meetingProfile);
        Assert.True(modified);
        Assert.Empty(config.PendingRouteResets);
        Assert.Empty(backend.SetAppDefaultEndpointCalls);

        engine.ApplyToLateStartingSession(relaunched1, meetingProfile, "zoom.exe", EmptySet);
        Assert.Equal("dev-speakers", backend.GetAppDefaultEndpoint(702, AudioFlow.Render, AudioRole.Multimedia));

        // 4. Meeting reverts -> must restore original null baseline (not stale "dev-speakers")
        engine.ApplyTransition(TransitionKind.RevertedToIdle, meetingDecision, RuleDecision.Idle, config, EmptySet, EmptySet);
        Assert.Null(backend.GetAppDefaultEndpoint(702, AudioFlow.Render, AudioRole.Multimedia));

        // 5. Also verify direct ApplyTransition adoption when spotify.exe is already running with a queued PendingRouteReset
        backend.RemoveSessionsForExe("spotify.exe");
        var relaunched2 = new AudioSessionInfo("sess-spotify-3", 703, "spotify.exe", "Spotify", AudioFlow.Render, "dev-speakers", true, 80, false);
        backend.AddSession(relaunched2);
        backend.SetInitialAppDefaultEndpoint(703, AudioFlow.Render, AudioRole.Multimedia, "dev-speakers");
        config.PendingRouteResets.Add(new PendingRouteReset("spotify.exe", AudioFlow.Render, null));

        engine.ApplyTransition(TransitionKind.RuleActivated, RuleDecision.Idle, meetingDecision, config, EmptySet, EmptySet);
        Assert.Empty(config.PendingRouteResets);
        Assert.Equal("dev-speakers", backend.GetAppDefaultEndpoint(703, AudioFlow.Render, AudioRole.Multimedia));

        engine.ApplyTransition(TransitionKind.RevertedToIdle, meetingDecision, RuleDecision.Idle, config, EmptySet, EmptySet);
        Assert.Null(backend.GetAppDefaultEndpoint(703, AudioFlow.Render, AudioRole.Multimedia));
    }

    [Fact]
    public void FailedRouteUnwindOnRunningPid_QueuesPendingResetForLaterRecovery()
    {
        var backend = CreateStandardBackend();
        backend.AddSession(new AudioSessionInfo("sess-spotify", 802, "spotify.exe", "Spotify", AudioFlow.Render, "dev-headset", true, 80, false));

        var defaultProfile = new AudioProfile { Name = "Default" };
        var meetingProfile = new AudioProfile
        {
            Name = "Meeting",
            AppDeviceRoutes =
            [
                new AppDeviceRoute
                {
                    ExeName = "spotify.exe",
                    RenderFallbackDevices = [new DeviceFallbackEntry("dev-speakers", "Speakers")]
                }
            ]
        };

        var config = new AppConfig(
            [defaultProfile, meetingProfile],
            [],
            new AppSettings { RevertMode = RevertMode.DefaultProfile, DefaultProfileId = defaultProfile.Id },
            []);

        var log = new InMemoryActivityLog();
        var engine = new ProfileExecutionEngine(backend, log);
        var meetingDecision = new RuleDecision(Guid.NewGuid(), meetingProfile.Id, "zoom.exe", TriggerMode.ActiveAudioSession, false, false);

        engine.ApplyTransition(TransitionKind.RuleActivated, RuleDecision.Idle, meetingDecision, config, EmptySet, EmptySet);
        Assert.Equal("dev-speakers", backend.GetAppDefaultEndpoint(802, AudioFlow.Render, AudioRole.Multimedia));

        // Simulate transient COM failure / exited PID race during unwind reset
        backend.OnSetAppDefaultEndpointThrow = (_, _, _, deviceId) =>
            deviceId is null ? new COMException("Process exited mid-unwind", unchecked((int)0x80070005)) : null;

        engine.ApplyTransition(TransitionKind.RevertedToIdle, meetingDecision, RuleDecision.Idle, config, EmptySet, EmptySet);

        Assert.Contains(log.Entries, e => e.Level == ActivityLogLevel.Warning);
        var pending = Assert.Single(config.PendingRouteResets);
        Assert.Equal("spotify.exe", pending.ExeName);
        Assert.Equal(AudioFlow.Render, pending.Flow);
        Assert.Null(pending.RestoreDeviceId);

        // Next launch recovers the route cleanly once backend calls succeed
        backend.OnSetAppDefaultEndpointThrow = null;
        var nextLaunch = new AudioSessionInfo("sess-spotify-next", 803, "spotify.exe", "Spotify", AudioFlow.Render, "dev-speakers", true, 80, false);
        backend.AddSession(nextLaunch);
        backend.SetInitialAppDefaultEndpoint(803, AudioFlow.Render, AudioRole.Multimedia, "dev-speakers");

        var modified = engine.TryApplyPendingRouteResetsForSession(nextLaunch, config, activeProfile: null);
        Assert.True(modified);
        Assert.Empty(config.PendingRouteResets);
        Assert.Null(backend.GetAppDefaultEndpoint(803, AudioFlow.Render, AudioRole.Multimedia));
    }
}
