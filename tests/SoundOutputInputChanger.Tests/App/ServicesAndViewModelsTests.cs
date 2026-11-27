using System.Collections.Specialized;
using System.IO;
using SoundOutputInputChanger.App.Services;
using SoundOutputInputChanger.App.ViewModels;
using SoundOutputInputChanger.Core.Engine;
using SoundOutputInputChanger.Core.Models;
using SoundOutputInputChanger.Core.Services;
using SoundOutputInputChanger.Tests.Fakes;

namespace SoundOutputInputChanger.Tests.App;

public class ServicesAndViewModelsTests
{
    private sealed class InMemoryConfigStore(AppConfig config) : IConfigStore
    {
        private AppConfig _config = config;

        public Exception? SaveException { get; set; }

        public AppConfig Load() => _config;
        public void Save(AppConfig config)
        {
            if (SaveException is not null)
            {
                throw SaveException;
            }

            _config = config;
        }
    }

    private sealed class StubForegroundMonitor : IForegroundWindowMonitor
    {
        public string? CurrentExe { get; set; }
        public event EventHandler<string?>? ForegroundExeChanged;

        public void Start() { }
        public void Stop() { }
        public string? GetCurrentForegroundExe() => CurrentExe;

        public void RaiseForegroundChanged(string? exeName)
        {
            CurrentExe = exeName;
            ForegroundExeChanged?.Invoke(this, exeName);
        }
    }

    private sealed class StubProcessMonitor : IProcessMonitor
    {
        private readonly HashSet<string> _running = new(StringComparer.OrdinalIgnoreCase);
        public event EventHandler<IReadOnlySet<string>>? RunningExesChanged;

        public void Start() { }
        public void Stop() { }
        public IReadOnlySet<string> GetRunningExes() => _running;

        public void RaiseRunningChanged(params string[] exes)
        {
            _running.Clear();
            foreach (var exe in exes)
            {
                _running.Add(exe);
            }

            RunningExesChanged?.Invoke(this, _running);
        }
    }

    private sealed class StubStartupService : IStartupService
    {
        public bool Enabled { get; private set; }
        public List<bool> SetEnabledCalls { get; } = [];

        public bool IsEnabled() => Enabled;

        public void SetEnabled(bool enabled)
        {
            Enabled = enabled;
            SetEnabledCalls.Add(enabled);
        }
    }

    [Fact]
    public void MainWindowViewModel_StatusBadge_ReflectsAutoLockedAndPausedStates()
    {
        var defaultProfile = new AudioProfile { Name = "Default" };
        var meetingProfile = new AudioProfile
        {
            Name = "Meeting",
            DefaultRenderTarget = new DeviceRoleTarget(
                DeviceTargetMode.SetDevice,
                RoleScope.Both,
                primaryDevices: [new DeviceFallbackEntry("dev-headset", "Headset")])
        };
        var gamingProfile = new AudioProfile
        {
            Name = "Gaming",
            DefaultRenderTarget = new DeviceRoleTarget(
                DeviceTargetMode.SetDevice,
                RoleScope.Both,
                primaryDevices: [new DeviceFallbackEntry("dev-speakers", "Speakers")])
        };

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

        var backend = new FakeAudioBackend();
        backend.AddDevice(new AudioDeviceInfo("dev-headset", "Headset", AudioFlow.Render, IsActive: true));
        backend.AddDevice(new AudioDeviceInfo("dev-speakers", "Speakers", AudioFlow.Render, IsActive: true));
        backend.SetInitialDefaultDeviceAllRoles(AudioFlow.Render, "dev-speakers");

        var configStore = new InMemoryConfigStore(config);
        var fgMonitor = new StubForegroundMonitor();
        var procMonitor = new StubProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        using var vm = new MainWindowViewModel(coordinator);

        // Idle state
        Assert.Equal("Auto: Idle", vm.StatusBadgeText);
        Assert.False(vm.IsPaused);
        Assert.Equal("Pause", vm.PauseButtonText);

        // Active rule with profile "Meeting"
        backend.RaiseSessionCreated(new AudioSessionInfo(
            "sess-zoom",
            1001,
            "zoom.exe",
            "Zoom",
            AudioFlow.Render,
            "dev-speakers",
            IsActive: true,
            VolumePercent: 100,
            Mute: false));

        Assert.Equal("Auto: Meeting", vm.StatusBadgeText);
        Assert.False(vm.IsPaused);
        Assert.Equal("Pause", vm.PauseButtonText);

        // Manual lock "Gaming"
        coordinator.SetManualLock(gamingProfile.Id);
        Assert.Equal("Locked: Gaming", vm.StatusBadgeText);
        Assert.False(vm.IsPaused);
        Assert.Equal("Pause", vm.PauseButtonText);

        // Paused
        vm.TogglePauseCommand.Execute(null);
        Assert.Equal("Paused", vm.StatusBadgeText);
        Assert.True(vm.IsPaused);
        Assert.Equal("Resume", vm.PauseButtonText);

        // Resume restores locked badge
        vm.TogglePauseCommand.Execute(null);
        Assert.Equal("Locked: Gaming", vm.StatusBadgeText);
        Assert.False(vm.IsPaused);
        Assert.Equal("Pause", vm.PauseButtonText);

        // Navigation command accepts string and int indices
        vm.NavigateCommand.Execute("1");
        Assert.Equal(1, vm.SelectedNavIndex);
        vm.NavigateCommand.Execute(2);
        Assert.Equal(2, vm.SelectedNavIndex);
    }

    [Fact]
    public void ToastNotificationService_FormatsEnglishCopy()
    {
        var fullArgs = new ProfileSwitchedEventArgs("Meeting", "ActiveAudioSession", "zoom.exe", "Headset");
        var (fullTitle, fullBody) = ToastNotificationService.FormatToastText(fullArgs);

        Assert.Equal("Profile Switched: Meeting", fullTitle);
        Assert.Equal("Trigger: zoom.exe • Output: Headset", fullBody);

        var revertedArgs = new ProfileSwitchedEventArgs("Default", "Reverted to default", null, null);
        var (revertedTitle, revertedBody) = ToastNotificationService.FormatToastText(revertedArgs);

        Assert.Equal("Profile Switched: Default", revertedTitle);
        Assert.Equal("Reason: Reverted to default", revertedBody);
        Assert.DoesNotContain("•", revertedBody);

        var triggerOnlyArgs = new ProfileSwitchedEventArgs("Gaming", "Foreground Window", "game.exe", null);
        var (_, triggerOnlyBody) = ToastNotificationService.FormatToastText(triggerOnlyArgs);
        Assert.Equal("Trigger: game.exe", triggerOnlyBody);
        Assert.DoesNotContain("•", triggerOnlyBody);

        var outputOnlyArgs = new ProfileSwitchedEventArgs("Music", "Manual lock", null, "Speakers");
        var (_, outputOnlyBody) = ToastNotificationService.FormatToastText(outputOnlyArgs);
        Assert.Equal("Output: Speakers", outputOnlyBody);
        Assert.DoesNotContain("•", outputOnlyBody);
    }

    [Fact]
    public void StartupRegistryService_FormatsQuotedExecutableCommand()
    {
        var command = StartupRegistryService.FormatRunValue(@"C:\Apps\SOIC\SoundOutputInputChanger.exe");

        Assert.Equal("\"C:\\Apps\\SOIC\\SoundOutputInputChanger.exe\" --minimized", command);
    }

    [Fact]
    public async Task WpfDebounceTimer_ReplacesPendingScheduleAndCancelsCleanly()
    {
        using var timer = new WpfDebounceTimer();
        var invoked = new List<string>();
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        timer.Schedule(TimeSpan.FromMilliseconds(80), () => invoked.Add("first"));
        timer.Schedule(TimeSpan.FromMilliseconds(40), () =>
        {
            invoked.Add("second");
            tcs.TrySetResult("second");
        });

        var winner = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await Task.Delay(120);

        Assert.Equal("second", winner);
        Assert.Single(invoked);
        Assert.Equal("second", invoked[0]);

        var cancelledFired = false;
        timer.Schedule(TimeSpan.FromMilliseconds(50), () => cancelledFired = true);
        timer.Cancel();
        await Task.Delay(120);

        Assert.False(cancelledFired);
    }

    [Fact]
    public async Task SingleInstanceService_AcquiresPrimaryAndSignalsActivation()
    {
        var id = Guid.NewGuid().ToString("N");
        var mutexName = $"Local\\SOIC_Test_Mutex_{id}";
        var pipeName = $"SOIC_Test_Pipe_{id}";

        using var primary = new SingleInstanceService(mutexName, pipeName);
        using var secondary = new SingleInstanceService(mutexName, pipeName);

        Assert.True(primary.TryAcquirePrimary());
        Assert.False(secondary.TryAcquirePrimary());

        var activated = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        primary.StartActivationListener(() => activated.TrySetResult(true));

        secondary.SignalPrimaryToActivate();

        var result = await activated.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(result);
    }

    [Fact]
    public void RulesViewModel_MoveRule_ReindexesPriorityOrderAndPersists()
    {
        var defaultProfile = new AudioProfile { Name = "Default" };
        var ruleA = new AutomationRule(Guid.NewGuid(), "Rule A", true, 0, "a.exe", TriggerMode.ProcessRunning, defaultProfile.Id);
        var ruleB = new AutomationRule(Guid.NewGuid(), "Rule B", true, 1, "b.exe", TriggerMode.ForegroundWindow, defaultProfile.Id);
        var ruleC = new AutomationRule(Guid.NewGuid(), "Rule C", true, 2, "c.exe", TriggerMode.ActiveAudioSession, defaultProfile.Id);

        var config = new AppConfig(
            [defaultProfile],
            [ruleA, ruleB, ruleC],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            []);

        var backend = new FakeAudioBackend();
        var configStore = new InMemoryConfigStore(config);
        var fgMonitor = new StubForegroundMonitor();
        var procMonitor = new StubProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        var vm = new RulesViewModel(coordinator, backend);

        vm.MoveRule(2, 0);

        Assert.Equal([ruleC.Id, ruleA.Id, ruleB.Id], vm.Rules.Select(r => r.Id).ToArray());
        Assert.Equal([0, 1, 2], vm.Rules.Select(r => r.PriorityOrder).ToArray());

        var persisted = configStore.Load();
        var persistedOrdered = persisted.Rules.OrderBy(r => r.PriorityOrder).ToList();
        Assert.Equal([ruleC.Id, ruleA.Id, ruleB.Id], persistedOrdered.Select(r => r.Id).ToArray());
        Assert.Equal([0, 1, 2], persistedOrdered.Select(r => r.PriorityOrder).ToArray());
    }

    [Fact]
    public void RulesViewModel_DeleteDefaultProfile_IsBlocked()
    {
        var defaultProfile = new AudioProfile { Name = "Default" };
        var customProfile = new AudioProfile { Name = "Gaming" };

        var config = new AppConfig(
            [defaultProfile, customProfile],
            [],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            []);

        var backend = new FakeAudioBackend();
        var configStore = new InMemoryConfigStore(config);
        var fgMonitor = new StubForegroundMonitor();
        var procMonitor = new StubProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        var vm = new RulesViewModel(coordinator, backend);

        var deleted = vm.DeleteProfile(defaultProfile.Id);

        Assert.False(deleted);
        Assert.Contains(vm.Profiles, p => p.Id == defaultProfile.Id);
        Assert.Contains(configStore.Load().Profiles, p => p.Id == defaultProfile.Id);
    }

    [Fact]
    public void RulesViewModel_DeleteNonDefaultProfile_ReassignsRulesToDefaultProfile()
    {
        var defaultProfile = new AudioProfile { Name = "Default" };
        var customProfile = new AudioProfile { Name = "Meeting" };
        var zoomRule = new AutomationRule(
            Guid.NewGuid(),
            "Zoom",
            true,
            0,
            "zoom.exe",
            TriggerMode.ActiveAudioSession,
            customProfile.Id);

        var config = new AppConfig(
            [defaultProfile, customProfile],
            [zoomRule],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            []);

        var backend = new FakeAudioBackend();
        var configStore = new InMemoryConfigStore(config);
        var fgMonitor = new StubForegroundMonitor();
        var procMonitor = new StubProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        var vm = new RulesViewModel(coordinator, backend);

        var deleted = vm.DeleteProfile(customProfile.Id);

        Assert.True(deleted);
        Assert.DoesNotContain(vm.Profiles, p => p.Id == customProfile.Id);
        Assert.Equal(defaultProfile.Id, Assert.Single(vm.Rules).ProfileId);

        var persisted = configStore.Load();
        Assert.DoesNotContain(persisted.Profiles, p => p.Id == customProfile.Id);
        Assert.Equal(defaultProfile.Id, Assert.Single(persisted.Rules).ProfileId);
    }

    [Fact]
    public void RulesViewModel_AddAndSaveRule_NormalizesExeNameAndPersistsWildcardSlider()
    {
        var defaultProfile = new AudioProfile { Name = "Default" };
        var config = new AppConfig(
            [defaultProfile],
            [],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            []);

        var backend = new FakeAudioBackend();
        var configStore = new InMemoryConfigStore(config);
        var fgMonitor = new StubForegroundMonitor();
        var procMonitor = new StubProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        var vm = new RulesViewModel(coordinator, backend);

        var addedRule = vm.AddRule("Discord", @"C:\Tools\Discord.EXE", TriggerMode.ProcessRunning, defaultProfile.Id);
        Assert.NotNull(vm.SelectedProfile);
        vm.SelectedProfile!.WildcardDucking.Enabled = true;
        vm.SelectedProfile.WildcardDucking.VolumePercent = 25;
        vm.SelectedProfile.WildcardDucking.Mute = false;

        vm.SaveChanges();

        var persisted = configStore.Load();
        var persistedRule = Assert.Single(persisted.Rules, r => r.Id == addedRule.Id);
        Assert.Equal("discord.exe", persistedRule.TargetExeName);

        var persistedProfile = Assert.Single(persisted.Profiles, p => p.Id == defaultProfile.Id);
        Assert.True(persistedProfile.WildcardDucking.Enabled);
        Assert.Equal(25, persistedProfile.WildcardDucking.VolumePercent);
        Assert.False(persistedProfile.WildcardDucking.Mute);
    }

    [Fact]
    public void RulesViewModel_RefreshDevices_PreservesAppDeviceRoutesAndDoesNotMarkDirty()
    {
        var defaultProfile = new AudioProfile
        {
            Name = "Default",
            AppDeviceRoutes =
            [
                new AppDeviceRoute
                {
                    ExeName = "spotify.exe",
                    ResetRenderToSystemDefault = false,
                    RenderFallbackDevices = [new DeviceFallbackEntry("dev-headset", "Headset")],
                    ResetCaptureToSystemDefault = true
                }
            ]
        };

        var config = new AppConfig(
            [defaultProfile],
            [],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            []);

        var backend = new FakeAudioBackend();
        backend.AddDevice(new AudioDeviceInfo("dev-headset", "Headset", AudioFlow.Render, IsActive: true));
        backend.AddDevice(new AudioDeviceInfo("dev-speakers", "Speakers", AudioFlow.Render, IsActive: true));
        backend.AddDevice(new AudioDeviceInfo("dev-mic", "USB Mic", AudioFlow.Capture, IsActive: true));

        var configStore = new InMemoryConfigStore(config);
        var fgMonitor = new StubForegroundMonitor();
        var procMonitor = new StubProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        var vm = new RulesViewModel(coordinator, backend);
        var routeItem = Assert.Single(vm.AppRoutes);
        Assert.Equal("dev-headset", routeItem.SelectedRenderOptionKey);
        Assert.Equal(AppDeviceRouteItemViewModel.ResetToDefaultKey, routeItem.SelectedCaptureOptionKey);
        Assert.False(vm.HasUnsavedChanges);

        // Simulate WPF TwoWay ComboBox pushing null during ItemsSource CollectionChanged Reset.
        routeItem.RenderOptions.CollectionChanged += (_, args) =>
        {
            if (args.Action == NotifyCollectionChangedAction.Reset)
            {
                routeItem.SelectedRenderOptionKey = null!;
            }
        };
        routeItem.CaptureOptions.CollectionChanged += (_, args) =>
        {
            if (args.Action == NotifyCollectionChangedAction.Reset)
            {
                routeItem.SelectedCaptureOptionKey = null!;
            }
        };

        vm.RefreshDevices();

        Assert.Equal("dev-headset", routeItem.SelectedRenderOptionKey);
        Assert.Single(routeItem.Model.RenderFallbackDevices);
        Assert.Equal("dev-headset", routeItem.Model.RenderFallbackDevices[0].DeviceId);
        Assert.False(routeItem.Model.ResetRenderToSystemDefault);
        Assert.Equal(AppDeviceRouteItemViewModel.ResetToDefaultKey, routeItem.SelectedCaptureOptionKey);
        Assert.True(routeItem.Model.ResetCaptureToSystemDefault);
        Assert.False(vm.HasUnsavedChanges);
    }

    [Fact]
    public void RulesViewModel_RefreshFromCoordinator_SuppressesSelectionChurnAndUpdatesWrappersInPlace()
    {
        var defaultProfile = new AudioProfile { Name = "Default" };
        var gamingProfile = new AudioProfile { Name = "Gaming" };
        var gameRule = new AutomationRule(
            Guid.NewGuid(),
            "Game",
            true,
            0,
            "game.exe",
            TriggerMode.ProcessRunning,
            gamingProfile.Id);

        var config = new AppConfig(
            [defaultProfile, gamingProfile],
            [gameRule],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            []);

        var backend = new FakeAudioBackend();
        var configStore = new InMemoryConfigStore(config);
        var fgMonitor = new StubForegroundMonitor();
        var procMonitor = new StubProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        var vm = new RulesViewModel(coordinator, backend);

        // Simulate WPF TwoWay bindings clearing selections during Profiles/Rules Reset.
        vm.ProfileItems.CollectionChanged += (_, args) =>
        {
            if (args.Action == NotifyCollectionChangedAction.Reset)
            {
                vm.SelectedProfileItem = null;
                vm.SelectedRuleProfileId = Guid.Empty;
            }
        };
        vm.RuleItems.CollectionChanged += (_, args) =>
        {
            if (args.Action == NotifyCollectionChangedAction.Reset)
            {
                vm.SelectedRuleItem = null;
            }
        };

        vm.RefreshFromCoordinator();

        Assert.NotNull(vm.SelectedRule);
        Assert.Equal(gameRule.Id, vm.SelectedRule!.Id);
        Assert.Equal(gamingProfile.Id, vm.SelectedRule.ProfileId);
        Assert.NotNull(vm.SelectedProfile);
        Assert.Equal(gamingProfile.Id, vm.SelectedProfile!.Id);
        Assert.False(vm.HasUnsavedChanges);

        // Editing rule & profile updates row wrappers in place without emitting CollectionChanged Reset.
        var resetCount = 0;
        vm.RuleItems.CollectionChanged += (_, args) =>
        {
            if (args.Action == NotifyCollectionChangedAction.Reset)
            {
                resetCount++;
            }
        };
        vm.ProfileItems.CollectionChanged += (_, args) =>
        {
            if (args.Action == NotifyCollectionChangedAction.Reset)
            {
                resetCount++;
            }
        };

        var ruleItem = Assert.Single(vm.RuleItems);
        var notifiedProps = new List<string>();
        ruleItem.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
            {
                notifiedProps.Add(args.PropertyName);
            }
        };

        vm.SelectedRuleName = "Cyberpunk";
        vm.SelectedProfileName = "FPS Gaming";
        ruleItem.Enabled = false;

        Assert.Equal(0, resetCount);
        Assert.Equal("Cyberpunk", ruleItem.Name);
        Assert.Equal("FPS Gaming", ruleItem.ProfileName);
        Assert.False(vm.SelectedRuleEnabled);
        Assert.Contains(nameof(RuleListItemViewModel.Name), notifiedProps);
        Assert.Contains(nameof(RuleListItemViewModel.ProfileName), notifiedProps);
        Assert.Contains(nameof(RuleListItemViewModel.Enabled), notifiedProps);
    }

    [Fact]
    public void LiveMixerViewModel_SaveCurrentStateAsProfile_CapturesDevicesRoutesAndVolumes()
    {
        var defaultProfile = new AudioProfile { Name = "Default" };
        var config = new AppConfig(
            [defaultProfile],
            [],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            []);

        var backend = new FakeAudioBackend();
        backend.AddDevice(new AudioDeviceInfo("dev-headset", "Headset", AudioFlow.Render, IsActive: true));
        backend.AddDevice(new AudioDeviceInfo("dev-speakers", "Speakers", AudioFlow.Render, IsActive: true));
        backend.AddDevice(new AudioDeviceInfo("dev-mic", "USB Mic", AudioFlow.Capture, IsActive: true));
        backend.SetInitialDefaultDeviceAllRoles(AudioFlow.Render, "dev-headset");
        backend.SetInitialDefaultDeviceAllRoles(AudioFlow.Capture, "dev-mic");
        backend.SetInitialMasterVolume(AudioFlow.Render, 75, mute: false);
        backend.SetInitialMasterVolume(AudioFlow.Capture, 85, mute: false);

        backend.AddSession(new AudioSessionInfo(
            "sess-system",
            0,
            "system",
            "System Sounds",
            AudioFlow.Render,
            "dev-headset",
            IsActive: true,
            VolumePercent: 100,
            Mute: false));
        backend.AddSession(new AudioSessionInfo(
            "sess-spotify",
            4242,
            "spotify.exe",
            "Spotify",
            AudioFlow.Render,
            "dev-speakers",
            IsActive: true,
            VolumePercent: 40,
            Mute: false));
        backend.SetInitialAppDefaultEndpoint(4242, AudioFlow.Render, AudioRole.Multimedia, "dev-speakers");

        var configStore = new InMemoryConfigStore(config);
        var fgMonitor = new StubForegroundMonitor();
        var procMonitor = new StubProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        var profilesChangedInvoked = false;
        using var vm = new LiveMixerViewModel(coordinator, backend, () => profilesChangedInvoked = true);

        var saved = vm.SaveCurrentStateAsProfile("Work");

        Assert.True(profilesChangedInvoked);
        Assert.Equal("Work", saved.Name);

        var persistedProfile = Assert.Single(coordinator.Config.Profiles, p => p.Name == "Work");
        Assert.Equal(DeviceTargetMode.SetDevice, persistedProfile.DefaultRenderTarget.Mode);
        Assert.Equal(RoleScope.Both, persistedProfile.DefaultRenderTarget.Scope);
        var renderFallback = Assert.Single(persistedProfile.DefaultRenderTarget.PrimaryDevices);
        Assert.Equal("dev-headset", renderFallback.DeviceId);
        Assert.Equal("Headset", renderFallback.FriendlyName);

        Assert.Equal(DeviceTargetMode.SetDevice, persistedProfile.DefaultCaptureTarget.Mode);
        Assert.Equal(RoleScope.Both, persistedProfile.DefaultCaptureTarget.Scope);
        var captureFallback = Assert.Single(persistedProfile.DefaultCaptureTarget.PrimaryDevices);
        Assert.Equal("dev-mic", captureFallback.DeviceId);
        Assert.Equal("USB Mic", captureFallback.FriendlyName);

        Assert.Equal(75, persistedProfile.MasterRenderVolume);
        Assert.Equal(false, persistedProfile.MasterRenderMute);

        var route = Assert.Single(persistedProfile.AppDeviceRoutes);
        Assert.Equal("spotify.exe", route.ExeName);
        var routeRender = Assert.Single(route.RenderFallbackDevices);
        Assert.Equal("dev-speakers", routeRender.DeviceId);
        Assert.Equal("Speakers", routeRender.FriendlyName);

        var volRule = Assert.Single(persistedProfile.AppVolumeRules);
        Assert.Equal("spotify.exe", volRule.ExeName);
        Assert.Equal(40, volRule.VolumePercent);
        Assert.False(volRule.Mute);
    }

    [Fact]
    public void LiveMixerViewModel_SliderChange_CallsAudioBackendSetSessionVolume()
    {
        var defaultProfile = new AudioProfile { Name = "Default" };
        var config = new AppConfig(
            [defaultProfile],
            [],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            []);

        var backend = new FakeAudioBackend();
        backend.AddDevice(new AudioDeviceInfo("dev-speakers", "Speakers", AudioFlow.Render, IsActive: true));
        backend.SetInitialDefaultDeviceAllRoles(AudioFlow.Render, "dev-speakers");
        backend.AddSession(new AudioSessionInfo(
            "sess-chrome",
            2002,
            "chrome.exe",
            "Google Chrome",
            AudioFlow.Render,
            "dev-speakers",
            IsActive: true,
            VolumePercent: 80,
            Mute: false));

        var configStore = new InMemoryConfigStore(config);
        var fgMonitor = new StubForegroundMonitor();
        var procMonitor = new StubProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        using var vm = new LiveMixerViewModel(coordinator, backend);
        backend.ClearCallHistory();

        var sessionVm = Assert.Single(vm.ActiveSessions);
        sessionVm.VolumePercent = 30;
        sessionVm.Mute = true;

        Assert.Equal(2, backend.SetSessionVolumeCalls.Count);
        Assert.Equal(("sess-chrome", 30, null), backend.SetSessionVolumeCalls[0]);
        Assert.Equal(("sess-chrome", null, true), backend.SetSessionVolumeCalls[1]);
    }

    [Fact]
    public void LiveMixerViewModel_ExternalVolumeUpdate_UpdatesSliderWithoutEchoingBackToBackend()
    {
        var defaultProfile = new AudioProfile { Name = "Default" };
        var config = new AppConfig(
            [defaultProfile],
            [],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            []);

        var backend = new FakeAudioBackend();
        backend.AddDevice(new AudioDeviceInfo("dev-speakers", "Speakers", AudioFlow.Render, IsActive: true));
        backend.SetInitialDefaultDeviceAllRoles(AudioFlow.Render, "dev-speakers");
        backend.AddSession(new AudioSessionInfo(
            "sess-discord",
            3003,
            "discord.exe",
            "Discord",
            AudioFlow.Render,
            "dev-speakers",
            IsActive: true,
            VolumePercent: 90,
            Mute: false));

        var configStore = new InMemoryConfigStore(config);
        var fgMonitor = new StubForegroundMonitor();
        var procMonitor = new StubProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        using var vm = new LiveMixerViewModel(coordinator, backend);
        backend.ClearCallHistory();

        var sessionVm = Assert.Single(vm.ActiveSessions);
        backend.RaiseExternalSessionVolumeChanged("sess-discord", 3003, "discord.exe", 55, mute: true);

        Assert.Equal(55, sessionVm.VolumePercent);
        Assert.True(sessionVm.Mute);
        Assert.Empty(backend.SetSessionVolumeCalls);
    }

    [Fact]
    public void SettingsViewModel_ToggleStartWithWindows_UpdatesRegistryServiceAndPersistsConfig()
    {
        var defaultProfile = new AudioProfile { Name = "Default" };
        var config = new AppConfig(
            [defaultProfile],
            [],
            new AppSettings { DefaultProfileId = defaultProfile.Id, StartWithWindows = false },
            []);

        var backend = new FakeAudioBackend();
        var configStore = new InMemoryConfigStore(config);
        var fgMonitor = new StubForegroundMonitor();
        var procMonitor = new StubProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();
        var startupService = new StubStartupService();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        using var vm = new SettingsViewModel(coordinator, log, startupService);
        Assert.False(vm.StartWithWindows);

        vm.StartWithWindows = true;

        Assert.True(vm.StartWithWindows);
        Assert.Equal([true], startupService.SetEnabledCalls);
        Assert.True(coordinator.Config.Settings.StartWithWindows);
        Assert.True(configStore.Load().Settings.StartWithWindows);
    }

    [Fact]
    public void SettingsViewModel_ClearLog_ClearsActivityLogAndCollection()
    {
        var defaultProfile = new AudioProfile { Name = "Default" };
        var config = new AppConfig(
            [defaultProfile],
            [],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            []);

        var backend = new FakeAudioBackend();
        var configStore = new InMemoryConfigStore(config);
        var fgMonitor = new StubForegroundMonitor();
        var procMonitor = new StubProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();
        var startupService = new StubStartupService();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        using var vm = new SettingsViewModel(coordinator, log, startupService);

        log.Info("Switched to Gaming profile.");
        log.Warn("Headset disconnected; falling back to Speakers.");

        Assert.True(vm.LogEntries.Count >= 2);
        Assert.True(log.Entries.Count >= 2);

        vm.ClearLogCommand.Execute(null);

        Assert.Empty(log.Entries);
        Assert.Empty(vm.LogEntries);
    }

    [Fact]
    public void LiveMixerAndSettingsViewModels_Refresh_SuppressesComboBoxResetCorruption()
    {
        var defaultProfile = new AudioProfile { Name = "Default" };
        var workProfile = new AudioProfile { Name = "Work" };
        var config = new AppConfig(
            [defaultProfile, workProfile],
            [],
            new AppSettings { DefaultProfileId = workProfile.Id },
            []);

        var backend = new FakeAudioBackend();
        backend.AddDevice(new AudioDeviceInfo("dev-headset", "Headset", AudioFlow.Render, IsActive: true));
        backend.AddDevice(new AudioDeviceInfo("dev-mic", "USB Mic", AudioFlow.Capture, IsActive: true));
        backend.SetInitialDefaultDeviceAllRoles(AudioFlow.Render, "dev-headset");
        backend.SetInitialDefaultDeviceAllRoles(AudioFlow.Capture, "dev-mic");
        backend.AddSession(new AudioSessionInfo(
            "sess-app",
            1234,
            "app.exe",
            "My App",
            AudioFlow.Render,
            "dev-headset",
            IsActive: true,
            VolumePercent: 60,
            Mute: false));
        backend.SetInitialAppDefaultEndpoint(1234, AudioFlow.Render, AudioRole.Multimedia, "dev-headset");

        var configStore = new InMemoryConfigStore(config);
        var fgMonitor = new StubForegroundMonitor();
        var procMonitor = new StubProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();
        var startupService = new StubStartupService();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        using var mixerVm = new LiveMixerViewModel(coordinator, backend);
        using var settingsVm = new SettingsViewModel(coordinator, log, startupService);
        backend.ClearCallHistory();

        var sessionVm = Assert.Single(mixerVm.ActiveSessions);
        mixerVm.RenderDevices.CollectionChanged += (_, args) =>
        {
            if (args.Action == NotifyCollectionChangedAction.Reset)
            {
                mixerVm.SelectedDefaultRenderId = null;
            }
        };
        mixerVm.CaptureDevices.CollectionChanged += (_, args) =>
        {
            if (args.Action == NotifyCollectionChangedAction.Reset)
            {
                mixerVm.SelectedDefaultCaptureId = null;
            }
        };
        mixerVm.RenderRoutingOptions.CollectionChanged += (_, args) =>
        {
            if (args.Action == NotifyCollectionChangedAction.Reset)
            {
                sessionVm.AssignedRenderDeviceId = null;
                sessionVm.SelectedRenderDeviceKey = null!;
            }
        };
        settingsVm.AvailableProfiles.CollectionChanged += (_, args) =>
        {
            if (args.Action == NotifyCollectionChangedAction.Reset)
            {
                settingsVm.DefaultProfileId = Guid.Empty;
            }
        };

        mixerVm.Refresh();
        settingsVm.RefreshFromCoordinator();

        Assert.Equal("dev-headset", mixerVm.SelectedDefaultRenderId);
        Assert.Equal("dev-mic", mixerVm.SelectedDefaultCaptureId);
        Assert.Empty(backend.SetDefaultDeviceCalls);
        Assert.Empty(backend.SetAppDefaultEndpointCalls);
        Assert.Empty(backend.SetMasterVolumeCalls);
        Assert.Empty(backend.SetSessionVolumeCalls);
        Assert.Equal(workProfile.Id, settingsVm.DefaultProfileId);
        Assert.Equal(workProfile.Id, coordinator.Config.Settings.DefaultProfileId);
    }

    [Fact]
    public void RulesViewModel_UnsavedEdits_SurviveDefaultProfileChangeAndLiveMixerCapture()
    {
        var defaultProfile = new AudioProfile { Name = "Default" };
        var gamingProfile = new AudioProfile { Name = "Gaming" };
        var config = new AppConfig(
            [defaultProfile, gamingProfile],
            [],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            []);

        var backend = new FakeAudioBackend();
        backend.AddDevice(new AudioDeviceInfo("dev-speakers", "Speakers", AudioFlow.Render, IsActive: true));
        backend.SetInitialDefaultDeviceAllRoles(AudioFlow.Render, "dev-speakers");

        var configStore = new InMemoryConfigStore(config);
        var fgMonitor = new StubForegroundMonitor();
        var procMonitor = new StubProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();
        var startupService = new StubStartupService();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        var rulesVm = new RulesViewModel(coordinator, backend);
        using var settingsVm = new SettingsViewModel(
            coordinator,
            log,
            startupService,
            () => rulesVm.NotifyDefaultProfileChanged());
        using var mixerVm = new LiveMixerViewModel(
            coordinator,
            backend,
            profile =>
            {
                rulesVm.MergeCapturedProfile(profile);
                settingsVm.RefreshFromCoordinator();
            });

        // Create unsaved edits in RulesViewModel.
        var unsavedRule = rulesVm.AddRule("Unsaved Rule", "obs64.exe", TriggerMode.ProcessRunning, gamingProfile.Id);
        rulesVm.SelectedProfileName = "Gaming Unsaved";
        Assert.True(rulesVm.HasUnsavedChanges);

        // Changing DefaultProfileId in Settings must NOT wipe unsaved RulesViewModel edits.
        settingsVm.DefaultProfileId = gamingProfile.Id;

        Assert.True(rulesVm.HasUnsavedChanges);
        Assert.Contains(rulesVm.Rules, r => r.Id == unsavedRule.Id && r.Name == "Unsaved Rule");
        Assert.Equal("Gaming Unsaved", rulesVm.SelectedProfileName);
        Assert.Equal(gamingProfile.Id, rulesVm.DefaultProfileId);
        Assert.True(rulesVm.IsSelectedProfileDefault);
        Assert.False(rulesVm.CanDeleteSelectedProfile);

        // Saving a live profile from LiveMixer must merge it without wiping unsaved edits.
        var captured = mixerVm.SaveCurrentStateAsProfile("Captured Live");

        Assert.True(rulesVm.HasUnsavedChanges);
        Assert.Contains(rulesVm.Rules, r => r.Id == unsavedRule.Id && r.Name == "Unsaved Rule");
        Assert.Equal("Gaming Unsaved", rulesVm.SelectedProfileName);
        Assert.Contains(rulesVm.Profiles, p => p.Id == captured.Id && p.Name == "Captured Live");
        Assert.Contains(rulesVm.ProfileItems, p => p.Id == captured.Id && p.Name == "Captured Live");
    }

    [Fact]
    public void ViewModels_WhenConfigSaveThrows_SurfaceErrorMessageWithoutThrowing()
    {
        var defaultProfile = new AudioProfile { Name = "Default" };
        var config = new AppConfig(
            [defaultProfile],
            [],
            new AppSettings { DefaultProfileId = defaultProfile.Id, MinimizeToTrayOnClose = true },
            []);

        var backend = new FakeAudioBackend();
        backend.AddDevice(new AudioDeviceInfo("dev-speakers", "Speakers", AudioFlow.Render, IsActive: true));
        backend.SetInitialDefaultDeviceAllRoles(AudioFlow.Render, "dev-speakers");

        var configStore = new InMemoryConfigStore(config);
        var fgMonitor = new StubForegroundMonitor();
        var procMonitor = new StubProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();
        var startupService = new StubStartupService();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        var rulesVm = new RulesViewModel(coordinator, backend);
        using var mixerVm = new LiveMixerViewModel(coordinator, backend);
        using var settingsVm = new SettingsViewModel(coordinator, log, startupService);

        configStore.SaveException = new IOException("Read-only filesystem");

        rulesVm.AddRule("Test", "app.exe", TriggerMode.ProcessRunning, defaultProfile.Id);
        rulesVm.SaveChangesCommand.Execute(null);
        Assert.True(rulesVm.HasUnsavedChanges);
        Assert.Contains("Failed to save changes", rulesVm.SaveStatusText);

        mixerVm.NewProfileName = "Blocked Profile";
        mixerVm.SaveCurrentStateAsProfileCommand.Execute(null);
        Assert.Contains("Failed to save profile", mixerVm.StatusMessage);

        settingsVm.MinimizeToTrayOnClose = false;
        Assert.Contains("Failed to save settings", settingsVm.StatusMessage);
        Assert.True(settingsVm.MinimizeToTrayOnClose);
    }

    [Fact]
    public void LiveMixerViewModel_UnrelatedSessionChange_PreservesExistingSessionInstanceAndDeviceCollections()
    {
        var defaultProfile = new AudioProfile { Name = "Default" };
        var config = new AppConfig(
            [defaultProfile],
            [],
            new AppSettings { DefaultProfileId = defaultProfile.Id },
            []);

        var backend = new FakeAudioBackend();
        backend.AddDevice(new AudioDeviceInfo("dev-speakers", "Speakers", AudioFlow.Render, IsActive: true));
        backend.AddDevice(new AudioDeviceInfo("dev-mic", "USB Mic", AudioFlow.Capture, IsActive: true));
        backend.SetInitialDefaultDeviceAllRoles(AudioFlow.Render, "dev-speakers");
        backend.SetInitialDefaultDeviceAllRoles(AudioFlow.Capture, "dev-mic");
        backend.AddSession(new AudioSessionInfo(
            "sess-chrome",
            2001,
            "chrome.exe",
            "Chrome",
            AudioFlow.Render,
            "dev-speakers",
            IsActive: true,
            VolumePercent: 70,
            Mute: false));

        var configStore = new InMemoryConfigStore(config);
        var fgMonitor = new StubForegroundMonitor();
        var procMonitor = new StubProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        using var vm = new LiveMixerViewModel(coordinator, backend);
        var originalChromeItem = Assert.Single(vm.ActiveSessions);

        var deviceCollectionChangeCount = 0;
        vm.RenderDevices.CollectionChanged += (_, _) => deviceCollectionChangeCount++;
        vm.CaptureDevices.CollectionChanged += (_, _) => deviceCollectionChangeCount++;
        vm.RenderRoutingOptions.CollectionChanged += (_, _) => deviceCollectionChangeCount++;
        vm.CaptureRoutingOptions.CollectionChanged += (_, _) => deviceCollectionChangeCount++;

        // An unrelated session appears and then disappears.
        backend.RaiseSessionCreated(new AudioSessionInfo(
            "sess-discord",
            2002,
            "discord.exe",
            "Discord",
            AudioFlow.Render,
            "dev-speakers",
            IsActive: true,
            VolumePercent: 90,
            Mute: false));

        Assert.Equal(2, vm.ActiveSessions.Count);
        Assert.Same(originalChromeItem, vm.ActiveSessions.Single(s => s.SessionInstanceId == "sess-chrome"));

        backend.RemoveSession("sess-discord");
        vm.Refresh();

        var remaining = Assert.Single(vm.ActiveSessions);
        Assert.Same(originalChromeItem, remaining);
        Assert.Equal(0, deviceCollectionChangeCount);
    }

    [Fact]
    public void LiveMixerViewModel_ManualEdits_RegisterManualOverridesInCoordinator()
    {
        var defaultProfile = new AudioProfile { Name = "Default" };
        var meetingProfile = new AudioProfile
        {
            Name = "Meeting",
            DefaultRenderTarget = new DeviceRoleTarget(
                DeviceTargetMode.SetDevice,
                RoleScope.Both,
                primaryDevices:
                [
                    new DeviceFallbackEntry("dev-headset", "Headset"),
                    new DeviceFallbackEntry("dev-speakers", "Speakers")
                ]),
            WildcardDucking = new WildcardDuckingConfig(enabled: true, volumePercent: 20, mute: false)
        };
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

        var backend = new FakeAudioBackend();
        backend.AddDevice(new AudioDeviceInfo("dev-headset", "Headset", AudioFlow.Render, IsActive: false));
        backend.AddDevice(new AudioDeviceInfo("dev-speakers", "Speakers", AudioFlow.Render, IsActive: true));
        backend.AddDevice(new AudioDeviceInfo("dev-monitor", "Monitor", AudioFlow.Render, IsActive: true));
        backend.SetInitialDefaultDeviceAllRoles(AudioFlow.Render, "dev-speakers");
        backend.AddSession(new AudioSessionInfo("sess-zoom", 1001, "zoom.exe", "Zoom", AudioFlow.Render, "dev-speakers", IsActive: true, VolumePercent: 100, Mute: false));
        backend.AddSession(new AudioSessionInfo("sess-spotify", 2001, "spotify.exe", "Spotify", AudioFlow.Render, "dev-speakers", IsActive: true, VolumePercent: 80, Mute: false));

        var configStore = new InMemoryConfigStore(config);
        var fgMonitor = new StubForegroundMonitor();
        var procMonitor = new StubProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        using var mixerVm = new LiveMixerViewModel(coordinator, backend);
        Assert.Equal("dev-speakers", mixerVm.SelectedDefaultRenderId);
        var spotifyVm = mixerVm.ActiveSessions.Single(s => s.SessionInstanceId == "sess-spotify");
        Assert.Equal(20, spotifyVm.VolumePercent);

        // User edits default render device and spotify volume directly inside Live Mixer.
        mixerVm.SelectedDefaultRenderId = "dev-monitor";
        spotifyVm.VolumePercent = 65;

        backend.ClearCallHistory();

        // Headset reconnects -> hotplug must respect Live Mixer's manual render device override.
        backend.RaiseDeviceTopologyChanged("dev-headset", AudioFlow.Render, isActive: true);
        Assert.Empty(backend.SetDefaultDeviceCalls);
        Assert.Equal("dev-monitor", backend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia));

        // Meeting ends -> unwind must preserve Live Mixer's manual spotify volume override.
        backend.RaiseSessionStateChanged("sess-zoom", 1001, "zoom.exe", AudioFlow.Render, isActive: false);
        Assert.Equal(65, backend.GetSession("sess-spotify")!.VolumePercent);
    }

    [Fact]
    public void LiveMixerViewModel_CoordinatorProfileSwitched_RefreshesLiveMixerUi()
    {
        var defaultProfile = new AudioProfile { Name = "Default" };
        var meetingProfile = new AudioProfile
        {
            Name = "Meeting",
            DefaultRenderTarget = new DeviceRoleTarget(
                DeviceTargetMode.SetDevice,
                RoleScope.Both,
                primaryDevices: [new DeviceFallbackEntry("dev-headset", "Headset")]),
            MasterRenderVolume = 50,
            MasterRenderMute = false,
            WildcardDucking = new WildcardDuckingConfig(enabled: true, volumePercent: 25, mute: false)
        };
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

        var backend = new FakeAudioBackend();
        backend.AddDevice(new AudioDeviceInfo("dev-headset", "Headset", AudioFlow.Render, IsActive: true));
        backend.AddDevice(new AudioDeviceInfo("dev-speakers", "Speakers", AudioFlow.Render, IsActive: true));
        backend.SetInitialDefaultDeviceAllRoles(AudioFlow.Render, "dev-speakers");
        backend.SetInitialMasterVolume(AudioFlow.Render, 80, mute: false);
        backend.AddSession(new AudioSessionInfo("sess-spotify", 2001, "spotify.exe", "Spotify", AudioFlow.Render, "dev-speakers", IsActive: true, VolumePercent: 90, Mute: false));

        var configStore = new InMemoryConfigStore(config);
        var fgMonitor = new StubForegroundMonitor();
        var procMonitor = new StubProcessMonitor();
        var debounce = new FakeDebounceTimer();
        var log = new InMemoryActivityLog();

        using var coordinator = new AutomationCoordinator(configStore, backend, fgMonitor, procMonitor, debounce, log);
        coordinator.Start();

        using var mixerVm = new LiveMixerViewModel(coordinator, backend);
        var spotifyVm = Assert.Single(mixerVm.ActiveSessions);
        Assert.Equal("dev-speakers", mixerVm.SelectedDefaultRenderId);
        Assert.Equal(80, mixerVm.MasterRenderVolume);
        Assert.Equal(90, spotifyVm.VolumePercent);

        // Automated profile switch via coordinator must refresh LiveMixer UI in place.
        coordinator.SetManualLock(meetingProfile.Id);

        Assert.Equal("dev-headset", mixerVm.SelectedDefaultRenderId);
        Assert.Equal(50, mixerVm.MasterRenderVolume);
        Assert.Same(spotifyVm, Assert.Single(mixerVm.ActiveSessions));
        Assert.Equal(25, spotifyVm.VolumePercent);
    }

    [Fact]
    public void ToastNotificationService_FormatsAumidRegistrySubKeyWithoutTouchingRegistryWhenDisabled()
    {
        var log = new InMemoryActivityLog();
        var service = new ToastNotificationService("SoundOutputInputChanger", log, registerAumid: false);

        Assert.NotNull(service);
        Assert.Equal(
            @"Software\Classes\AppUserModelId\SoundOutputInputChanger",
            ToastNotificationService.GetAumidRegistrySubKey("SoundOutputInputChanger"));
        Assert.Empty(log.Entries);
    }
}
