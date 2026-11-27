using System.IO;
using SoundOutputInputChanger.Core.Engine;
using SoundOutputInputChanger.Core.Models;
using SoundOutputInputChanger.Core.Services;
using SoundOutputInputChanger.Tests.Fakes;

namespace SoundOutputInputChanger.Tests.Core;

public class AutomationCoordinatorTests
{
    private sealed class FakeConfigStore : IConfigStore
    {
        private AppConfig _config;

        public FakeConfigStore(AppConfig config)
        {
            _config = config;
        }

        public int LoadCount { get; private set; }
        public int SaveCount { get; private set; }
        public AppConfig? LastSavedConfig { get; private set; }
        public Exception? SaveException { get; set; }

        public AppConfig Load()
        {
            LoadCount++;
            return _config;
        }

        public void Save(AppConfig config)
        {
            SaveCount++;
            if (SaveException is not null)
            {
                throw SaveException;
            }

            LastSavedConfig = config;
            _config = config;
        }
    }

    private sealed class FakeForegroundWindowMonitor : IForegroundWindowMonitor
    {
        public string? CurrentExe { get; set; }
        public int StartCount { get; private set; }
        public int StopCount { get; private set; }
        public bool IsRunning { get; private set; }

        public event EventHandler<string?>? ForegroundExeChanged;

        public void Start()
        {
            StartCount++;
            IsRunning = true;
        }

        public void Stop()
        {
            StopCount++;
            IsRunning = false;
        }

        public string? GetCurrentForegroundExe() => CurrentExe;

        public void RaiseForegroundExeChanged(string? exeName)
        {
            CurrentExe = exeName;
            ForegroundExeChanged?.Invoke(this, exeName);
        }
    }

    private sealed class FakeProcessMonitor : IProcessMonitor
    {
        private HashSet<string> _runningExes = new(StringComparer.OrdinalIgnoreCase);

        public Exception? StartException { get; set; }
        public int StartCount { get; private set; }
        public int StopCount { get; private set; }
        public bool IsRunning { get; private set; }

        public event EventHandler<IReadOnlySet<string>>? RunningExesChanged;

        public void Start()
        {
            StartCount++;
            if (StartException is not null)
            {
                throw StartException;
            }

            IsRunning = true;
        }

        public void Stop()
        {
            StopCount++;
            IsRunning = false;
        }

        public IReadOnlySet<string> GetRunningExes() => _runningExes;

        public void SetRunningExes(params string[] exes)
        {
            _runningExes = new HashSet<string>(exes, StringComparer.OrdinalIgnoreCase);
        }

        public void RaiseRunningExesChanged(params string[] exes)
        {
            SetRunningExes(exes);
            RunningExesChanged?.Invoke(this, _runningExes);
        }
    }

    private sealed class FaultInjectingAudioBackend : IAudioBackend
    {
        private readonly FakeAudioBackend _inner;

        public FaultInjectingAudioBackend(FakeAudioBackend inner)
        {
            _inner = inner;
        }

        public Exception? GetAudioSessionsException { get; set; }

        public event EventHandler<ExternalDeviceChangeEventArgs>? ExternalDefaultDeviceChanged
        {
            add => _inner.ExternalDefaultDeviceChanged += value;
            remove => _inner.ExternalDefaultDeviceChanged -= value;
        }

        public event EventHandler<DeviceTopologyEventArgs>? DeviceTopologyChanged
        {
            add => _inner.DeviceTopologyChanged += value;
            remove => _inner.DeviceTopologyChanged -= value;
        }

        public event EventHandler<AudioSessionInfo>? SessionCreated
        {
            add => _inner.SessionCreated += value;
            remove => _inner.SessionCreated -= value;
        }

        public event EventHandler<AudioSessionStateEventArgs>? SessionStateChanged
        {
            add => _inner.SessionStateChanged += value;
            remove => _inner.SessionStateChanged -= value;
        }

        public event EventHandler<ExternalSessionVolumeEventArgs>? ExternalSessionVolumeChanged
        {
            add => _inner.ExternalSessionVolumeChanged += value;
            remove => _inner.ExternalSessionVolumeChanged -= value;
        }

        public event EventHandler<ExternalMasterVolumeEventArgs>? ExternalMasterVolumeChanged
        {
            add => _inner.ExternalMasterVolumeChanged += value;
            remove => _inner.ExternalMasterVolumeChanged -= value;
        }

        public IReadOnlyList<AudioDeviceInfo> GetDevices(AudioFlow flow) => _inner.GetDevices(flow);
        public string? GetDefaultDeviceId(AudioFlow flow, AudioRole role) => _inner.GetDefaultDeviceId(flow, role);
        public void SetDefaultDevice(string deviceId, AudioRole role) => _inner.SetDefaultDevice(deviceId, role);
        public (int VolumePercent, bool Mute)? GetMasterVolume(AudioFlow flow) => _inner.GetMasterVolume(flow);
        public void SetMasterVolume(AudioFlow flow, int? volumePercent, bool? mute) => _inner.SetMasterVolume(flow, volumePercent, mute);

        public IReadOnlyList<AudioSessionInfo> GetAudioSessions()
        {
            if (GetAudioSessionsException is not null)
            {
                throw GetAudioSessionsException;
            }

            return _inner.GetAudioSessions();
        }

        public void SetSessionVolume(string sessionInstanceId, int? volumePercent, bool? mute) => _inner.SetSessionVolume(sessionInstanceId, volumePercent, mute);
        public string? GetAppDefaultEndpoint(int processId, AudioFlow flow, AudioRole role) => _inner.GetAppDefaultEndpoint(processId, flow, role);
        public void SetAppDefaultEndpoint(int processId, AudioFlow flow, AudioRole role, string? deviceId) => _inner.SetAppDefaultEndpoint(processId, flow, role, deviceId);
        public LiveAudioState CaptureLiveState() => _inner.CaptureLiveState();
    }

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

    private static AudioProfile CreateDefaultProfile() => new()
    {
        Name = "Default",
        DefaultRenderTarget = new DeviceRoleTarget(
            DeviceTargetMode.SetDevice,
            RoleScope.Both,
            primaryDevices: [new DeviceFallbackEntry("dev-speakers", "Speakers")])
    };

    private static AudioProfile CreateMeetingProfile(RoleScope renderScope = RoleScope.Both) => new()
    {
        Name = "Meeting",
        DefaultRenderTarget = new DeviceRoleTarget(
            DeviceTargetMode.SetDevice,
            renderScope,
            primaryDevices:
            [
                new DeviceFallbackEntry("dev-headset", "Headset"),
                new DeviceFallbackEntry("dev-speakers", "Speakers")
            ]),
        WildcardDucking = new WildcardDuckingConfig(enabled: true, volumePercent: 20, mute: false)
    };

    private static AudioProfile CreateGamingProfile() => new()
    {
        Name = "Gaming",
        DefaultRenderTarget = new DeviceRoleTarget(
            DeviceTargetMode.SetDevice,
            RoleScope.Both,
            primaryDevices: [new DeviceFallbackEntry("dev-headset", "Headset")])
    };

    [Fact]
    public void Start_WhenNoRuleMatches_RemainsIdleAndDoesNotApplyDefaultProfile()
    {
        var defaultProfile = CreateDefaultProfile();
        var meetingProfile = CreateMeetingProfile();
        var zoomRule = new AutomationRule(
            Guid.NewGuid(),
            "Zoom Meeting",
            enabled: true,
            priorityOrder: 0,
            targetExeName: "zoom.exe",
            triggerMode: TriggerMode.ActiveAudioSession,
            profileId: meetingProfile.Id);

        var config = new AppConfig(
            [defaultProfile, meetingProfile],
            [zoomRule],
            new AppSettings { DefaultProfileId = defaultProfile.Id, RevertMode = RevertMode.DefaultProfile },
            []);

        var configStore = new FakeConfigStore(config);
        var backend = CreateStandardBackend();
        backend.SetInitialDefaultDeviceAllRoles(AudioFlow.Render, "dev-monitor");
        var fgMonitor = new FakeForegroundWindowMonitor { CurrentExe = "notepad.exe" };
        var procMonitor = new FakeProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        var switchedEvents = new List<ProfileSwitchedEventArgs>();
        coordinator.ProfileSwitched += (_, e) => switchedEvents.Add(e);

        coordinator.Start();

        Assert.Equal(RuleDecision.Idle, coordinator.CurrentDecision);
        Assert.Empty(backend.SetDefaultDeviceCalls);
        Assert.Equal("dev-monitor", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));
        Assert.Empty(switchedEvents);
    }

    [Fact]
    public void Start_WhenRuleMatches_AppliesProfileImmediatelyAndRaisesProfileSwitched()
    {
        var defaultProfile = CreateDefaultProfile();
        var meetingProfile = CreateMeetingProfile();
        var zoomRule = new AutomationRule(
            Guid.NewGuid(),
            "Zoom Meeting",
            enabled: true,
            priorityOrder: 0,
            targetExeName: "zoom.exe",
            triggerMode: TriggerMode.ActiveAudioSession,
            profileId: meetingProfile.Id);

        var config = new AppConfig(
            [defaultProfile, meetingProfile],
            [zoomRule],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            []);

        var configStore = new FakeConfigStore(config);
        var backend = CreateStandardBackend();
        backend.AddSession(new AudioSessionInfo("sess-zoom", 1001, "zoom.exe", "Zoom", AudioFlow.Render, "dev-speakers", IsActive: true, VolumePercent: 100, Mute: false));
        var fgMonitor = new FakeForegroundWindowMonitor();
        var procMonitor = new FakeProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        var switchedEvents = new List<ProfileSwitchedEventArgs>();
        coordinator.ProfileSwitched += (_, e) => switchedEvents.Add(e);

        coordinator.Start();

        Assert.Equal(meetingProfile.Id, coordinator.CurrentDecision.ProfileId);
        Assert.Equal(zoomRule.Id, coordinator.CurrentDecision.RuleId);
        Assert.Equal("dev-headset", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));
        Assert.Single(switchedEvents);
        Assert.Equal("Meeting", switchedEvents[0].ProfileName);
        Assert.Equal("zoom.exe", switchedEvents[0].TriggerExeName);
        Assert.Equal("Headset", switchedEvents[0].ActiveOutputFriendlyName);
    }

    [Fact]
    public void ForegroundDebounce_CancelsRapidAltTabFlicker()
    {
        var defaultProfile = CreateDefaultProfile();
        var gamingProfile = CreateGamingProfile();
        var gameRule = new AutomationRule(
            Guid.NewGuid(),
            "Game Foreground",
            enabled: true,
            priorityOrder: 0,
            targetExeName: "game.exe",
            triggerMode: TriggerMode.ForegroundWindow,
            profileId: gamingProfile.Id);

        var config = new AppConfig(
            [defaultProfile, gamingProfile],
            [gameRule],
            new AppSettings { DefaultProfileId = defaultProfile.Id, ForegroundDebounceMs = 400 },
            []);

        var configStore = new FakeConfigStore(config);
        var backend = CreateStandardBackend();
        var fgMonitor = new FakeForegroundWindowMonitor { CurrentExe = "notepad.exe" };
        var procMonitor = new FakeProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        fgMonitor.RaiseForegroundExeChanged("notepad.exe");
        fgMonitor.RaiseForegroundExeChanged("game.exe");
        fgMonitor.RaiseForegroundExeChanged("notepad.exe");

        Assert.Equal(TimeSpan.FromMilliseconds(400), debounce.LastDelay);
        Assert.True(debounce.HasPending);

        debounce.FirePending();

        Assert.Equal(1, debounce.FiredCount);
        Assert.Equal(RuleDecision.Idle, coordinator.CurrentDecision);
        Assert.Empty(backend.SetDefaultDeviceCalls);
    }

    [Fact]
    public void ExternalUserDeviceEdit_IsNeverOverwrittenAndBlocksHotplugOnThatSlot()
    {
        var defaultProfile = CreateDefaultProfile();
        var meetingProfile = CreateMeetingProfile(RoleScope.MultimediaOnly);
        var zoomRule = new AutomationRule(
            Guid.NewGuid(),
            "Zoom Meeting",
            enabled: true,
            priorityOrder: 0,
            targetExeName: "zoom.exe",
            triggerMode: TriggerMode.ActiveAudioSession,
            profileId: meetingProfile.Id);

        var config = new AppConfig(
            [defaultProfile, meetingProfile],
            [zoomRule],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            []);

        var configStore = new FakeConfigStore(config);
        var backend = CreateStandardBackend();
        backend.SetDeviceActive("dev-headset", false);
        backend.SetInitialDefaultDeviceAllRoles(AudioFlow.Render, "dev-monitor");
        backend.AddSession(new AudioSessionInfo("sess-zoom", 1001, "zoom.exe", "Zoom", AudioFlow.Render, "dev-speakers", IsActive: true, VolumePercent: 100, Mute: false));

        var fgMonitor = new FakeForegroundWindowMonitor();
        var procMonitor = new FakeProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        // Meeting picked fallback Speakers because Headset is disconnected
        Assert.Equal("dev-speakers", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));

        backend.ClearCallHistory();

        // User manually switches default render device to Monitor
        backend.RaiseExternalDefaultDeviceChanged(AudioFlow.Render, AudioRole.Multimedia, "dev-monitor");
        Assert.Equal("dev-monitor", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));

        // Headset reconnects -> coordinator must NOT overwrite user's Monitor choice
        backend.RaiseDeviceTopologyChanged("dev-headset", AudioFlow.Render, isActive: true);

        Assert.Empty(backend.SetDefaultDeviceCalls);
        Assert.Equal("dev-monitor", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));
        Assert.Equal("dev-monitor", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Console));
    }

    [Fact]
    public void ExternalUserSessionVolumeEdit_IsSkippedDuringRevertUnwind()
    {
        var defaultProfile = CreateDefaultProfile();
        var meetingProfile = CreateMeetingProfile();
        var zoomRule = new AutomationRule(
            Guid.NewGuid(),
            "Zoom Meeting",
            enabled: true,
            priorityOrder: 0,
            targetExeName: "zoom.exe",
            triggerMode: TriggerMode.ActiveAudioSession,
            profileId: meetingProfile.Id);

        var config = new AppConfig(
            [defaultProfile, meetingProfile],
            [zoomRule],
            new AppSettings { DefaultProfileId = defaultProfile.Id, RevertMode = RevertMode.DefaultProfile },
            []);

        var configStore = new FakeConfigStore(config);
        var backend = CreateStandardBackend();
        backend.AddSession(new AudioSessionInfo("sess-zoom", 1001, "zoom.exe", "Zoom", AudioFlow.Render, "dev-speakers", IsActive: true, VolumePercent: 100, Mute: false));
        backend.AddSession(new AudioSessionInfo("sess-spotify", 2001, "spotify.exe", "Spotify", AudioFlow.Render, "dev-speakers", IsActive: true, VolumePercent: 80, Mute: false));

        var fgMonitor = new FakeForegroundWindowMonitor();
        var procMonitor = new FakeProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        // Meeting profile ducked spotify.exe from 80% -> 20%
        Assert.Equal(20, backend.GetSession("sess-spotify")!.VolumePercent);

        // User manually changes spotify.exe to 65%
        backend.RaiseExternalSessionVolumeChanged("sess-spotify", 2001, "spotify.exe", 65, mute: false);
        Assert.Equal(65, backend.GetSession("sess-spotify")!.VolumePercent);

        backend.ClearCallHistory();

        // Meeting ends (zoom.exe audio session becomes inactive)
        backend.RaiseSessionStateChanged("sess-zoom", 1001, "zoom.exe", AudioFlow.Render, isActive: false);

        Assert.Equal(RuleDecision.Idle, coordinator.CurrentDecision);
        Assert.Equal(65, backend.GetSession("sess-spotify")!.VolumePercent);
        Assert.DoesNotContain(backend.SetSessionVolumeCalls, c => c.SessionInstanceId == "sess-spotify");
    }

    [Fact]
    public void Hotplug_WhenPrimaryConnectsMidProfile_AndNotManuallyOverridden_UpgradesToPrimary()
    {
        var defaultProfile = CreateDefaultProfile();
        var meetingProfile = CreateMeetingProfile();
        var zoomRule = new AutomationRule(
            Guid.NewGuid(),
            "Zoom Meeting",
            enabled: true,
            priorityOrder: 0,
            targetExeName: "zoom.exe",
            triggerMode: TriggerMode.ActiveAudioSession,
            profileId: meetingProfile.Id);

        var config = new AppConfig(
            [defaultProfile, meetingProfile],
            [zoomRule],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            []);

        var configStore = new FakeConfigStore(config);
        var backend = CreateStandardBackend();
        backend.SetDeviceActive("dev-headset", false);
        backend.SetInitialDefaultDeviceAllRoles(AudioFlow.Render, "dev-monitor");
        backend.AddSession(new AudioSessionInfo("sess-zoom", 1001, "zoom.exe", "Zoom", AudioFlow.Render, "dev-speakers", IsActive: true, VolumePercent: 100, Mute: false));

        var fgMonitor = new FakeForegroundWindowMonitor();
        var procMonitor = new FakeProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        var stateChangedCount = 0;
        coordinator.StateChanged += (_, _) => stateChangedCount++;

        coordinator.Start();
        Assert.Equal("dev-speakers", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));

        var stateChangedBefore = stateChangedCount;
        backend.RaiseDeviceTopologyChanged("dev-headset", AudioFlow.Render, isActive: true);

        Assert.Equal("dev-headset", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));
        Assert.Equal("dev-headset", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Console));
        Assert.Equal("dev-headset", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Communications));
        Assert.True(stateChangedCount > stateChangedBefore);
    }

    [Fact]
    public void Hotplug_WhenActiveFallbackDisconnects_DropsToNextFallback()
    {
        var defaultProfile = CreateDefaultProfile();
        var meetingProfile = CreateMeetingProfile();
        var zoomRule = new AutomationRule(
            Guid.NewGuid(),
            "Zoom Meeting",
            enabled: true,
            priorityOrder: 0,
            targetExeName: "zoom.exe",
            triggerMode: TriggerMode.ActiveAudioSession,
            profileId: meetingProfile.Id);

        var config = new AppConfig(
            [defaultProfile, meetingProfile],
            [zoomRule],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            []);

        var configStore = new FakeConfigStore(config);
        var backend = CreateStandardBackend();
        backend.AddSession(new AudioSessionInfo("sess-zoom", 1001, "zoom.exe", "Zoom", AudioFlow.Render, "dev-headset", IsActive: true, VolumePercent: 100, Mute: false));

        var fgMonitor = new FakeForegroundWindowMonitor();
        var procMonitor = new FakeProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        Assert.Equal("dev-headset", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));

        backend.RaiseDeviceTopologyChanged("dev-headset", AudioFlow.Render, isActive: false);

        Assert.Equal("dev-speakers", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));
        Assert.Equal("dev-speakers", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Console));
        Assert.Equal("dev-speakers", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Communications));
    }

    [Fact]
    public void Stop_OnExit_LeavesAudioStateIntactAndPersistsPendingResets()
    {
        var defaultProfile = CreateDefaultProfile();
        var meetingProfile = CreateMeetingProfile();
        var zoomRule = new AutomationRule(
            Guid.NewGuid(),
            "Zoom Meeting",
            enabled: true,
            priorityOrder: 0,
            targetExeName: "zoom.exe",
            triggerMode: TriggerMode.ActiveAudioSession,
            profileId: meetingProfile.Id);

        var pendingReset = new PendingRouteReset("discord.exe", AudioFlow.Render, null);
        var config = new AppConfig(
            [defaultProfile, meetingProfile],
            [zoomRule],
            new AppSettings { DefaultProfileId = defaultProfile.Id, RevertMode = RevertMode.DefaultProfile },
            [pendingReset]);

        var configStore = new FakeConfigStore(config);
        var backend = CreateStandardBackend();
        backend.AddSession(new AudioSessionInfo("sess-zoom", 1001, "zoom.exe", "Zoom", AudioFlow.Render, "dev-speakers", IsActive: true, VolumePercent: 100, Mute: false));
        backend.AddSession(new AudioSessionInfo("sess-spotify", 2001, "spotify.exe", "Spotify", AudioFlow.Render, "dev-speakers", IsActive: true, VolumePercent: 80, Mute: false));

        var fgMonitor = new FakeForegroundWindowMonitor();
        var procMonitor = new FakeProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        Assert.Equal(meetingProfile.Id, coordinator.CurrentDecision.ProfileId);
        Assert.Equal("dev-headset", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));

        backend.ClearCallHistory();
        var savesBeforeStop = configStore.SaveCount;

        coordinator.Stop();

        Assert.Empty(backend.SetDefaultDeviceCalls);
        Assert.Empty(backend.SetMasterVolumeCalls);
        Assert.Empty(backend.SetSessionVolumeCalls);
        Assert.Empty(backend.SetAppDefaultEndpointCalls);
        Assert.Equal("dev-headset", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));
        Assert.Equal(20, backend.GetSession("sess-spotify")!.VolumePercent);
        Assert.Equal(savesBeforeStop + 1, configStore.SaveCount);
        Assert.NotNull(configStore.LastSavedConfig);
        Assert.Contains(pendingReset, configStore.LastSavedConfig!.PendingRouteResets);
        Assert.True(debounce.CancelCount > 0);
        Assert.False(fgMonitor.IsRunning);
        Assert.False(procMonitor.IsRunning);
    }

    [Fact]
    public void ReloadConfig_StartsProcessMonitorOnlyWhenNeeded()
    {
        var defaultProfile = CreateDefaultProfile();
        var gamingProfile = CreateGamingProfile();

        // Initial config: no ProcessRunning rules and no PendingRouteResets
        var initialConfig = new AppConfig(
            [defaultProfile, gamingProfile],
            [
                new AutomationRule(
                    Guid.NewGuid(),
                    "Foreground Game",
                    enabled: true,
                    priorityOrder: 0,
                    targetExeName: "game.exe",
                    triggerMode: TriggerMode.ForegroundWindow,
                    profileId: gamingProfile.Id)
            ],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            []);

        var configStore = new FakeConfigStore(initialConfig);
        var backend = CreateStandardBackend();
        var fgMonitor = new FakeForegroundWindowMonitor();
        var procMonitor = new FakeProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        Assert.Equal(0, procMonitor.StartCount);
        Assert.False(procMonitor.IsRunning);

        // Add an enabled ProcessRunning rule -> IProcessMonitor.Start() is called
        var withProcessRule = new AppConfig(
            [defaultProfile, gamingProfile],
            [
                new AutomationRule(
                    Guid.NewGuid(),
                    "Valorant Running",
                    enabled: true,
                    priorityOrder: 0,
                    targetExeName: "valorant.exe",
                    triggerMode: TriggerMode.ProcessRunning,
                    profileId: gamingProfile.Id)
            ],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            []);

        coordinator.ReloadConfig(withProcessRule);

        Assert.Equal(1, procMonitor.StartCount);
        Assert.True(procMonitor.IsRunning);

        // Remove the ProcessRunning rule -> IProcessMonitor.Stop() is called
        var withoutProcessRule = new AppConfig(
            [defaultProfile, gamingProfile],
            [],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            []);

        coordinator.ReloadConfig(withoutProcessRule);

        Assert.Equal(1, procMonitor.StopCount);
        Assert.False(procMonitor.IsRunning);
    }

    [Fact]
    public void SetPausedAndSetManualLock_ControlEvaluationAndReevaluateOnResume()
    {
        var defaultProfile = CreateDefaultProfile();
        var meetingProfile = CreateMeetingProfile();
        var gamingProfile = CreateGamingProfile();
        var zoomRule = new AutomationRule(
            Guid.NewGuid(),
            "Zoom Meeting",
            enabled: true,
            priorityOrder: 0,
            targetExeName: "zoom.exe",
            triggerMode: TriggerMode.ActiveAudioSession,
            profileId: meetingProfile.Id);

        var config = new AppConfig(
            [defaultProfile, meetingProfile, gamingProfile],
            [zoomRule],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            []);

        var configStore = new FakeConfigStore(config);
        var backend = CreateStandardBackend();
        var fgMonitor = new FakeForegroundWindowMonitor();
        var procMonitor = new FakeProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        // Pause prevents automatic switching when zoom starts
        coordinator.SetPaused(true);
        Assert.True(coordinator.IsPaused);
        Assert.True(coordinator.CurrentDecision.IsPaused);

        backend.RaiseSessionCreated(new AudioSessionInfo("sess-zoom", 1001, "zoom.exe", "Zoom", AudioFlow.Render, "dev-speakers", IsActive: true, VolumePercent: 100, Mute: false));
        Assert.Null(coordinator.CurrentDecision.ProfileId);
        Assert.Empty(backend.SetDefaultDeviceCalls);

        // Unpausing immediately evaluates and applies Meeting
        coordinator.SetPaused(false);
        Assert.False(coordinator.IsPaused);
        Assert.Equal(meetingProfile.Id, coordinator.CurrentDecision.ProfileId);

        // Manual lock overrides automatic rule
        coordinator.SetManualLock(gamingProfile.Id);
        Assert.Equal(gamingProfile.Id, coordinator.ManualLockedProfileId);
        Assert.True(coordinator.CurrentDecision.IsManualLock);
        Assert.Equal(gamingProfile.Id, coordinator.CurrentDecision.ProfileId);

        // Clearing manual lock returns to Auto and re-evaluates zoom rule
        coordinator.SetManualLock(null);
        Assert.Null(coordinator.ManualLockedProfileId);
        Assert.False(coordinator.CurrentDecision.IsManualLock);
        Assert.Equal(meetingProfile.Id, coordinator.CurrentDecision.ProfileId);
    }

    [Fact]
    public void SessionCreated_AppliesPendingResetAndLateStartingSessionVolume()
    {
        var defaultProfile = CreateDefaultProfile();
        var meetingProfile = CreateMeetingProfile();
        var zoomRule = new AutomationRule(
            Guid.NewGuid(),
            "Zoom Meeting",
            enabled: true,
            priorityOrder: 0,
            targetExeName: "zoom.exe",
            triggerMode: TriggerMode.ActiveAudioSession,
            profileId: meetingProfile.Id);

        var config = new AppConfig(
            [defaultProfile, meetingProfile],
            [zoomRule],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            [new PendingRouteReset("spotify.exe", AudioFlow.Render, null)]);

        var configStore = new FakeConfigStore(config);
        var backend = CreateStandardBackend();
        backend.AddSession(new AudioSessionInfo("sess-zoom", 1001, "zoom.exe", "Zoom", AudioFlow.Render, "dev-speakers", IsActive: true, VolumePercent: 100, Mute: false));
        backend.SetInitialAppDefaultEndpoint(2001, AudioFlow.Render, AudioRole.Multimedia, "dev-speakers");

        var fgMonitor = new FakeForegroundWindowMonitor();
        var procMonitor = new FakeProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        var savesBefore = configStore.SaveCount;

        // spotify.exe spawns mid-profile: pending route reset is applied + persisted, and wildcard ducking ducks it to 20%
        backend.RaiseSessionCreated(new AudioSessionInfo("sess-spotify", 2001, "spotify.exe", "Spotify", AudioFlow.Render, "dev-headset", IsActive: true, VolumePercent: 85, Mute: false));

        Assert.Empty(coordinator.Config.PendingRouteResets);
        Assert.Equal(savesBefore + 1, configStore.SaveCount);
        Assert.Null(backend.GetAppDefaultEndpoint(2001, AudioFlow.Render, AudioRole.Multimedia));
        Assert.Equal(20, backend.GetSession("sess-spotify")!.VolumePercent);
    }

    [Fact]
    public void SharedProfileRuleSwitched_PreservesManualOverridesAcrossRuleHandoff()
    {
        var defaultProfile = CreateDefaultProfile();
        var meetingProfile = CreateMeetingProfile(RoleScope.MultimediaOnly);
        var zoomRule = new AutomationRule(
            Guid.NewGuid(),
            "Zoom Meeting",
            enabled: true,
            priorityOrder: 0,
            targetExeName: "zoom.exe",
            triggerMode: TriggerMode.ActiveAudioSession,
            profileId: meetingProfile.Id);
        var teamsRule = new AutomationRule(
            Guid.NewGuid(),
            "Teams Meeting",
            enabled: true,
            priorityOrder: 1,
            targetExeName: "teams.exe",
            triggerMode: TriggerMode.ActiveAudioSession,
            profileId: meetingProfile.Id);

        var config = new AppConfig(
            [defaultProfile, meetingProfile],
            [zoomRule, teamsRule],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            []);

        var configStore = new FakeConfigStore(config);
        var backend = CreateStandardBackend();
        backend.SetDeviceActive("dev-headset", false);
        backend.AddSession(new AudioSessionInfo("sess-zoom", 1001, "zoom.exe", "Zoom", AudioFlow.Render, "dev-speakers", IsActive: true, VolumePercent: 100, Mute: false));
        backend.AddSession(new AudioSessionInfo("sess-teams", 1002, "teams.exe", "Teams", AudioFlow.Render, "dev-speakers", IsActive: true, VolumePercent: 100, Mute: false));

        var fgMonitor = new FakeForegroundWindowMonitor();
        var procMonitor = new FakeProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        Assert.Equal(zoomRule.Id, coordinator.CurrentDecision.RuleId);
        Assert.Equal("dev-speakers", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));

        // User manually switches Render Multimedia to Monitor
        backend.RaiseExternalDefaultDeviceChanged(AudioFlow.Render, AudioRole.Multimedia, "dev-monitor");
        backend.ClearCallHistory();

        // Zoom ends while Teams continues -> SharedProfileRuleSwitched on Meeting profile
        backend.RaiseSessionStateChanged("sess-zoom", 1001, "zoom.exe", AudioFlow.Render, isActive: false);
        Assert.Equal(teamsRule.Id, coordinator.CurrentDecision.RuleId);
        Assert.Equal(meetingProfile.Id, coordinator.CurrentDecision.ProfileId);

        // Headset reconnects -> manual Monitor override must still survive shared-profile handoff
        backend.RaiseDeviceTopologyChanged("dev-headset", AudioFlow.Render, isActive: true);

        Assert.Empty(backend.SetDefaultDeviceCalls);
        Assert.Equal("dev-monitor", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));
    }

    [Fact]
    public void TransientGetAudioSessionsFailure_PreservesActiveAudioRuleAndDoesNotRevertToIdle()
    {
        var defaultProfile = CreateDefaultProfile();
        var meetingProfile = CreateMeetingProfile();
        var zoomRule = new AutomationRule(
            Guid.NewGuid(),
            "Zoom Meeting",
            enabled: true,
            priorityOrder: 0,
            targetExeName: "zoom.exe",
            triggerMode: TriggerMode.ActiveAudioSession,
            profileId: meetingProfile.Id);

        var config = new AppConfig(
            [defaultProfile, meetingProfile],
            [zoomRule],
            new AppSettings { DefaultProfileId = defaultProfile.Id, RevertMode = RevertMode.DefaultProfile },
            []);

        var configStore = new FakeConfigStore(config);
        var innerBackend = CreateStandardBackend();
        innerBackend.AddSession(new AudioSessionInfo("sess-zoom", 1001, "zoom.exe", "Zoom", AudioFlow.Render, "dev-speakers", IsActive: true, VolumePercent: 100, Mute: false));
        var backend = new FaultInjectingAudioBackend(innerBackend);

        var fgMonitor = new FakeForegroundWindowMonitor();
        var procMonitor = new FakeProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        Assert.Equal(meetingProfile.Id, coordinator.CurrentDecision.ProfileId);
        Assert.Equal("dev-headset", innerBackend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));

        innerBackend.ClearCallHistory();

        // Simulate transient COM/WASAPI failure during session enumeration
        backend.GetAudioSessionsException = new System.Runtime.InteropServices.COMException("AUDCLNT_E_DEVICE_INVALIDATED", unchecked((int)0x88890004));
        innerBackend.RaiseSessionStateChanged("sess-other", 2001, "spotify.exe", AudioFlow.Render, isActive: false, updateState: false);

        // Active Meeting rule must stay active instead of spuriously reverting to Idle
        Assert.Equal(meetingProfile.Id, coordinator.CurrentDecision.ProfileId);
        Assert.Equal(zoomRule.Id, coordinator.CurrentDecision.RuleId);
        Assert.Empty(innerBackend.SetDefaultDeviceCalls);
        Assert.Contains(log.Entries, e => e.Level == ActivityLogLevel.Warning);
    }

    [Fact]
    public void Start_WhenMonitorStartThrows_RollsBackStartedMonitorsAndUnsubscribesEvents()
    {
        var defaultProfile = CreateDefaultProfile();
        var gamingProfile = CreateGamingProfile();
        var processRule = new AutomationRule(
            Guid.NewGuid(),
            "Valorant Running",
            enabled: true,
            priorityOrder: 0,
            targetExeName: "valorant.exe",
            triggerMode: TriggerMode.ProcessRunning,
            profileId: gamingProfile.Id);
        var fgRule = new AutomationRule(
            Guid.NewGuid(),
            "Game Foreground",
            enabled: true,
            priorityOrder: 1,
            targetExeName: "game.exe",
            triggerMode: TriggerMode.ForegroundWindow,
            profileId: gamingProfile.Id);

        var config = new AppConfig(
            [defaultProfile, gamingProfile],
            [processRule, fgRule],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            []);

        var configStore = new FakeConfigStore(config);
        var backend = CreateStandardBackend();
        var fgMonitor = new FakeForegroundWindowMonitor();
        var procMonitor = new FakeProcessMonitor
        {
            StartException = new InvalidOperationException("Process monitor failed to start")
        };
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);

        Assert.Throws<InvalidOperationException>(() => coordinator.Start());

        // Foreground monitor that was already started must be stopped
        Assert.Equal(1, fgMonitor.StartCount);
        Assert.Equal(1, fgMonitor.StopCount);
        Assert.False(fgMonitor.IsRunning);
        Assert.False(procMonitor.IsRunning);

        // Events must be unsubscribed so subsequent monitor/backend events have no effect
        fgMonitor.RaiseForegroundExeChanged("game.exe");
        Assert.Equal(0, debounce.ScheduleCount);

        procMonitor.RaiseRunningExesChanged("valorant.exe");
        Assert.Equal(RuleDecision.Idle, coordinator.CurrentDecision);
        Assert.Empty(backend.SetDefaultDeviceCalls);

        // Coordinator can still start cleanly once the transient failure is resolved
        procMonitor.StartException = null;
        coordinator.Start();

        Assert.True(fgMonitor.IsRunning);
        Assert.True(procMonitor.IsRunning);
        Assert.Equal(gamingProfile.Id, coordinator.CurrentDecision.ProfileId);
    }

    [Fact]
    public void ReloadConfig_WhenStoreSaveThrows_LeavesInMemoryConfigAndManualLockUnchanged()
    {
        var defaultProfile = CreateDefaultProfile();
        var gamingProfile = CreateGamingProfile();
        var initialConfig = new AppConfig(
            [defaultProfile, gamingProfile],
            [],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            []);

        var configStore = new FakeConfigStore(initialConfig);
        var backend = CreateStandardBackend();
        var fgMonitor = new FakeForegroundWindowMonitor();
        var procMonitor = new FakeProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();
        coordinator.SetManualLock(gamingProfile.Id);
        Assert.Equal(gamingProfile.Id, coordinator.ManualLockedProfileId);

        configStore.SaveException = new IOException("Disk full");

        var updatedConfig = new AppConfig(
            [defaultProfile],
            [],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            []);

        Assert.Throws<IOException>(() => coordinator.ReloadConfig(updatedConfig));

        Assert.Equal(2, coordinator.Config.Profiles.Count);
        Assert.Contains(coordinator.Config.Profiles, p => p.Id == gamingProfile.Id);
        Assert.Equal(gamingProfile.Id, coordinator.ManualLockedProfileId);
    }

    [Fact]
    public void ReloadConfig_PreservesConcurrentPendingRouteResets()
    {
        var defaultProfile = CreateDefaultProfile();
        var pendingReset = new PendingRouteReset("discord.exe", AudioFlow.Render, "dev-speakers");
        var initialConfig = new AppConfig(
            [defaultProfile],
            [],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            [pendingReset]);

        var configStore = new FakeConfigStore(initialConfig);
        var backend = CreateStandardBackend();
        var fgMonitor = new FakeForegroundWindowMonitor();
        var procMonitor = new FakeProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        // Simulate a stale UI config snapshot that does not contain the live pending route reset.
        var staleUiConfig = new AppConfig(
            [defaultProfile],
            [],
            new AppSettings { DefaultProfileId = defaultProfile.Id, ForegroundDebounceMs = 250 },
            []);

        coordinator.ReloadConfig(staleUiConfig);

        Assert.Contains(pendingReset, coordinator.Config.PendingRouteResets);
        Assert.NotNull(configStore.LastSavedConfig);
        Assert.Contains(pendingReset, configStore.LastSavedConfig!.PendingRouteResets);
        Assert.Equal(250, coordinator.Config.Settings.ForegroundDebounceMs);
    }

    [Fact]
    public void ReloadConfig_WhenActiveProfileEdited_ImmediatelyReappliesUpdatedProfile()
    {
        var defaultProfile = CreateDefaultProfile();
        var meetingProfile = CreateMeetingProfile();
        var zoomRule = new AutomationRule(
            Guid.NewGuid(),
            "Zoom Meeting",
            enabled: true,
            priorityOrder: 0,
            targetExeName: "zoom.exe",
            triggerMode: TriggerMode.ActiveAudioSession,
            profileId: meetingProfile.Id);

        var initialConfig = new AppConfig(
            [defaultProfile, meetingProfile],
            [zoomRule],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            []);

        var configStore = new FakeConfigStore(initialConfig);
        var backend = CreateStandardBackend();
        backend.AddSession(new AudioSessionInfo("sess-zoom", 1001, "zoom.exe", "Zoom", AudioFlow.Render, "dev-speakers", IsActive: true, VolumePercent: 100, Mute: false));
        backend.AddSession(new AudioSessionInfo("sess-spotify", 2001, "spotify.exe", "Spotify", AudioFlow.Render, "dev-speakers", IsActive: true, VolumePercent: 80, Mute: false));

        var fgMonitor = new FakeForegroundWindowMonitor();
        var procMonitor = new FakeProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        var switchedEvents = new List<ProfileSwitchedEventArgs>();
        coordinator.ProfileSwitched += (_, args) => switchedEvents.Add(args);

        coordinator.Start();

        Assert.Equal("dev-headset", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));
        Assert.Equal(20, backend.GetSession("sess-spotify")!.VolumePercent);
        switchedEvents.Clear();

        // Edit the active profile's render device, master volume, and wildcard ducking ceiling.
        var editedMeeting = new AudioProfile
        {
            Id = meetingProfile.Id,
            Name = "Meeting",
            DefaultRenderTarget = new DeviceRoleTarget(
                DeviceTargetMode.SetDevice,
                RoleScope.Both,
                primaryDevices: [new DeviceFallbackEntry("dev-monitor", "Monitor")]),
            MasterRenderVolume = 60,
            MasterRenderMute = false,
            WildcardDucking = new WildcardDuckingConfig(enabled: true, volumePercent: 45, mute: false)
        };

        var updatedConfig = new AppConfig(
            [defaultProfile, editedMeeting],
            [zoomRule],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            []);

        coordinator.ReloadConfig(updatedConfig);

        Assert.Equal("dev-monitor", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));
        Assert.Equal((60, false), backend.GetMasterVolume(AudioFlow.Render));
        Assert.Equal(45, backend.GetSession("sess-spotify")!.VolumePercent);
        Assert.Single(switchedEvents);
        Assert.Equal("Profile updated", switchedEvents[0].Reason);
    }

    [Fact]
    public void SessionStateChanged_DoesNotLetStaleEventOverrideLiveSessionIsActive()
    {
        var defaultProfile = CreateDefaultProfile();
        var meetingProfile = CreateMeetingProfile();
        var zoomRule = new AutomationRule(
            Guid.NewGuid(),
            "Zoom Meeting",
            enabled: true,
            priorityOrder: 0,
            targetExeName: "zoom.exe",
            triggerMode: TriggerMode.ActiveAudioSession,
            profileId: meetingProfile.Id);

        var config = new AppConfig(
            [defaultProfile, meetingProfile],
            [zoomRule],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            []);

        var configStore = new FakeConfigStore(config);
        var backend = CreateStandardBackend();
        backend.AddSession(new AudioSessionInfo("sess-zoom", 1001, "zoom.exe", "Zoom", AudioFlow.Render, "dev-speakers", IsActive: true, VolumePercent: 100, Mute: false));

        var fgMonitor = new FakeForegroundWindowMonitor();
        var procMonitor = new FakeProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();
        Assert.Equal(meetingProfile.Id, coordinator.CurrentDecision.ProfileId);

        // Live WASAPI session is now inactive, but an out-of-order stale event reports IsActive = true.
        backend.AddSession(new AudioSessionInfo("sess-zoom", 1001, "zoom.exe", "Zoom", AudioFlow.Render, "dev-speakers", IsActive: false, VolumePercent: 100, Mute: false));
        backend.RaiseSessionStateChanged("sess-zoom", 1001, "zoom.exe", AudioFlow.Render, isActive: true, updateState: false);

        Assert.Equal(RuleDecision.Idle, coordinator.CurrentDecision);
    }

    [Fact]
    public void Start_AppliesPendingRouteResetForPreExistingSession()
    {
        var defaultProfile = CreateDefaultProfile();
        var config = new AppConfig(
            [defaultProfile],
            [],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            [new PendingRouteReset("spotify.exe", AudioFlow.Render, null)]);

        var configStore = new FakeConfigStore(config);
        var backend = CreateStandardBackend();
        backend.AddSession(new AudioSessionInfo("sess-spotify", 2001, "spotify.exe", "Spotify", AudioFlow.Render, "dev-speakers", IsActive: true, VolumePercent: 80, Mute: false));
        backend.SetInitialAppDefaultEndpoint(2001, AudioFlow.Render, AudioRole.Multimedia, "dev-headset");

        var fgMonitor = new FakeForegroundWindowMonitor();
        var procMonitor = new FakeProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        Assert.Null(backend.GetAppDefaultEndpoint(2001, AudioFlow.Render, AudioRole.Multimedia));
        Assert.Empty(coordinator.Config.PendingRouteResets);
        Assert.False(procMonitor.IsRunning);
        Assert.True(configStore.SaveCount >= 1);
    }

    [Fact]
    public void OnRunningExesChanged_AppliesPendingRouteResetForMatchingLiveSession()
    {
        var defaultProfile = CreateDefaultProfile();
        var config = new AppConfig(
            [defaultProfile],
            [],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            [new PendingRouteReset("spotify.exe", AudioFlow.Render, null)]);

        var configStore = new FakeConfigStore(config);
        var backend = CreateStandardBackend();
        var fgMonitor = new FakeForegroundWindowMonitor();
        var procMonitor = new FakeProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        Assert.True(procMonitor.IsRunning);
        Assert.Single(coordinator.Config.PendingRouteResets);

        // App starts with a live session without SessionCreated firing, then ProcessMonitor observes it.
        backend.AddSession(new AudioSessionInfo("sess-spotify", 2002, "spotify.exe", "Spotify", AudioFlow.Render, "dev-speakers", IsActive: true, VolumePercent: 80, Mute: false));
        backend.SetInitialAppDefaultEndpoint(2002, AudioFlow.Render, AudioRole.Multimedia, "dev-headset");

        var savesBefore = configStore.SaveCount;
        procMonitor.RaiseRunningExesChanged("spotify.exe");

        Assert.Null(backend.GetAppDefaultEndpoint(2002, AudioFlow.Render, AudioRole.Multimedia));
        Assert.Empty(coordinator.Config.PendingRouteResets);
        Assert.Equal(savesBefore + 1, configStore.SaveCount);
        Assert.False(procMonitor.IsRunning);
    }
}
