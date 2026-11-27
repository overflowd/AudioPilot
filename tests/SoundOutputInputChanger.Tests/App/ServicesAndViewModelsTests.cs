using System.Collections.Specialized;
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

        public AppConfig Load() => _config;
        public void Save(AppConfig config) => _config = config;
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
}
