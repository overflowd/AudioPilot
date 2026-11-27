using System.Collections.ObjectModel;
using SoundOutputInputChanger.Audio.Services;
using SoundOutputInputChanger.Core.Engine;
using SoundOutputInputChanger.Core.Models;
using SoundOutputInputChanger.Core.Services;

namespace SoundOutputInputChanger.App.ViewModels;

public sealed record EnumChoice<T>(T Value, string Label) where T : struct, Enum;

public sealed record DeviceRouteOption(string Key, string Label);

public sealed class RuleListItemViewModel : ObservableObject
{
    private readonly Func<Guid, string> _resolveProfileName;
    private readonly Action<RuleListItemViewModel> _onEnabledToggled;

    public RuleListItemViewModel(
        AutomationRule model,
        Func<Guid, string> resolveProfileName,
        Action<RuleListItemViewModel> onEnabledToggled)
    {
        Model = model ?? throw new ArgumentNullException(nameof(model));
        _resolveProfileName = resolveProfileName ?? throw new ArgumentNullException(nameof(resolveProfileName));
        _onEnabledToggled = onEnabledToggled ?? throw new ArgumentNullException(nameof(onEnabledToggled));
    }

    public AutomationRule Model { get; }

    public string Name => Model.Name;

    public string TargetExeName => Model.TargetExeName;

    public TriggerMode TriggerMode => Model.TriggerMode;

    public string TriggerModeLabel => Model.TriggerMode switch
    {
        TriggerMode.ProcessRunning => "Process Running",
        TriggerMode.ForegroundWindow => "Foreground Window",
        TriggerMode.ActiveAudioSession => "Active Audio / Mic",
        _ => Model.TriggerMode.ToString()
    };

    public Guid ProfileId => Model.ProfileId;

    public string ProfileName => _resolveProfileName(Model.ProfileId);

    public bool Enabled
    {
        get => Model.Enabled;
        set
        {
            if (Model.Enabled != value)
            {
                Model.Enabled = value;
                OnPropertyChanged();
                _onEnabledToggled(this);
            }
        }
    }

    public void NotifyUpdated()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(TargetExeName));
        OnPropertyChanged(nameof(TriggerMode));
        OnPropertyChanged(nameof(TriggerModeLabel));
        OnPropertyChanged(nameof(ProfileId));
        OnPropertyChanged(nameof(ProfileName));
        OnPropertyChanged(nameof(Enabled));
    }
}

public sealed class ProfileListItemViewModel : ObservableObject
{
    public ProfileListItemViewModel(AudioProfile model)
    {
        Model = model ?? throw new ArgumentNullException(nameof(model));
    }

    public AudioProfile Model { get; }

    public Guid Id => Model.Id;

    public string Name => Model.Name;

    public void NotifyUpdated()
    {
        OnPropertyChanged(nameof(Name));
    }
}

public sealed class AppDeviceRouteItemViewModel : ObservableObject
{
    public const string UnchangedKey = "";
    public const string ResetToDefaultKey = "__RESET_TO_SYSTEM_DEFAULT__";

    private readonly Action _onModified;
    private readonly Func<IReadOnlyList<AudioDeviceInfo>> _renderDevicesProvider;
    private readonly Func<IReadOnlyList<AudioDeviceInfo>> _captureDevicesProvider;
    private bool _isRefreshingOptions;

    public AppDeviceRouteItemViewModel(
        AppDeviceRoute model,
        Func<IReadOnlyList<AudioDeviceInfo>> renderDevicesProvider,
        Func<IReadOnlyList<AudioDeviceInfo>> captureDevicesProvider,
        Action onModified)
    {
        Model = model ?? throw new ArgumentNullException(nameof(model));
        _renderDevicesProvider = renderDevicesProvider ?? throw new ArgumentNullException(nameof(renderDevicesProvider));
        _captureDevicesProvider = captureDevicesProvider ?? throw new ArgumentNullException(nameof(captureDevicesProvider));
        _onModified = onModified ?? throw new ArgumentNullException(nameof(onModified));

        RefreshDeviceOptions();
    }

    public AppDeviceRoute Model { get; }

    public ObservableCollection<DeviceRouteOption> RenderOptions { get; } = [];

    public ObservableCollection<DeviceRouteOption> CaptureOptions { get; } = [];

    public string ExeName
    {
        get => Model.ExeName;
        set
        {
            var next = value ?? string.Empty;
            if (!string.Equals(Model.ExeName, next, StringComparison.Ordinal))
            {
                Model.ExeName = next;
                OnPropertyChanged();
                _onModified();
            }
        }
    }

    public string SelectedRenderOptionKey
    {
        get
        {
            if (Model.ResetRenderToSystemDefault)
            {
                return ResetToDefaultKey;
            }

            return Model.RenderFallbackDevices.FirstOrDefault()?.DeviceId ?? UnchangedKey;
        }
        set
        {
            if (_isRefreshingOptions)
            {
                return;
            }

            var key = value ?? UnchangedKey;
            if (string.Equals(SelectedRenderOptionKey, key, StringComparison.Ordinal))
            {
                return;
            }

            if (key == ResetToDefaultKey)
            {
                Model.ResetRenderToSystemDefault = true;
                Model.RenderFallbackDevices.Clear();
            }
            else if (string.IsNullOrEmpty(key))
            {
                Model.ResetRenderToSystemDefault = false;
                Model.RenderFallbackDevices.Clear();
            }
            else
            {
                var label = RenderOptions.FirstOrDefault(o => string.Equals(o.Key, key, StringComparison.OrdinalIgnoreCase))?.Label
                            ?? _renderDevicesProvider().FirstOrDefault(d => string.Equals(d.Id, key, StringComparison.OrdinalIgnoreCase))?.FriendlyName
                            ?? key;
                Model.ResetRenderToSystemDefault = false;
                Model.RenderFallbackDevices.Clear();
                Model.RenderFallbackDevices.Add(new DeviceFallbackEntry(key, StripDisconnectedSuffix(label)));
            }

            OnPropertyChanged();
            _onModified();
        }
    }

    public string SelectedCaptureOptionKey
    {
        get
        {
            if (Model.ResetCaptureToSystemDefault)
            {
                return ResetToDefaultKey;
            }

            return Model.CaptureFallbackDevices.FirstOrDefault()?.DeviceId ?? UnchangedKey;
        }
        set
        {
            if (_isRefreshingOptions)
            {
                return;
            }

            var key = value ?? UnchangedKey;
            if (string.Equals(SelectedCaptureOptionKey, key, StringComparison.Ordinal))
            {
                return;
            }

            if (key == ResetToDefaultKey)
            {
                Model.ResetCaptureToSystemDefault = true;
                Model.CaptureFallbackDevices.Clear();
            }
            else if (string.IsNullOrEmpty(key))
            {
                Model.ResetCaptureToSystemDefault = false;
                Model.CaptureFallbackDevices.Clear();
            }
            else
            {
                var label = CaptureOptions.FirstOrDefault(o => string.Equals(o.Key, key, StringComparison.OrdinalIgnoreCase))?.Label
                            ?? _captureDevicesProvider().FirstOrDefault(d => string.Equals(d.Id, key, StringComparison.OrdinalIgnoreCase))?.FriendlyName
                            ?? key;
                Model.ResetCaptureToSystemDefault = false;
                Model.CaptureFallbackDevices.Clear();
                Model.CaptureFallbackDevices.Add(new DeviceFallbackEntry(key, StripDisconnectedSuffix(label)));
            }

            OnPropertyChanged();
            _onModified();
        }
    }

    public void RefreshDeviceOptions()
    {
        _isRefreshingOptions = true;
        try
        {
            PopulateOptions(RenderOptions, _renderDevicesProvider(), Model.RenderFallbackDevices.FirstOrDefault());
            PopulateOptions(CaptureOptions, _captureDevicesProvider(), Model.CaptureFallbackDevices.FirstOrDefault());
        }
        finally
        {
            _isRefreshingOptions = false;
        }

        OnPropertyChanged(nameof(SelectedRenderOptionKey));
        OnPropertyChanged(nameof(SelectedCaptureOptionKey));
    }

    public void NotifyModelNormalized()
    {
        OnPropertyChanged(nameof(ExeName));
    }

    private static void PopulateOptions(
        ObservableCollection<DeviceRouteOption> target,
        IReadOnlyList<AudioDeviceInfo> devices,
        DeviceFallbackEntry? savedEntry)
    {
        target.Clear();
        target.Add(new DeviceRouteOption(UnchangedKey, "Unchanged"));
        target.Add(new DeviceRouteOption(ResetToDefaultKey, "Reset to System Default"));

        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var device in devices)
        {
            if (seenIds.Add(device.Id))
            {
                var label = device.IsActive ? device.FriendlyName : $"{device.FriendlyName} (Disconnected)";
                target.Add(new DeviceRouteOption(device.Id, label));
            }
        }

        if (savedEntry is not null &&
            !string.IsNullOrWhiteSpace(savedEntry.DeviceId) &&
            seenIds.Add(savedEntry.DeviceId))
        {
            var fallbackName = string.IsNullOrWhiteSpace(savedEntry.FriendlyName)
                ? savedEntry.DeviceId
                : savedEntry.FriendlyName;
            target.Add(new DeviceRouteOption(savedEntry.DeviceId, $"{fallbackName} (Disconnected)"));
        }
    }

    private static string StripDisconnectedSuffix(string label)
    {
        const string suffix = " (Disconnected)";
        return label.EndsWith(suffix, StringComparison.Ordinal)
            ? label[..^suffix.Length]
            : label;
    }
}

public sealed class AppVolumeRuleItemViewModel : ObservableObject
{
    private readonly Action _onModified;

    public AppVolumeRuleItemViewModel(AppVolumeRule model, Action onModified)
    {
        Model = model ?? throw new ArgumentNullException(nameof(model));
        _onModified = onModified ?? throw new ArgumentNullException(nameof(onModified));
    }

    public AppVolumeRule Model { get; }

    public string ExeName
    {
        get => Model.ExeName;
        set
        {
            var next = value ?? string.Empty;
            if (!string.Equals(Model.ExeName, next, StringComparison.Ordinal))
            {
                Model.ExeName = next;
                OnPropertyChanged();
                _onModified();
            }
        }
    }

    public int VolumePercent
    {
        get => Model.VolumePercent;
        set
        {
            var clamped = Math.Clamp(value, 0, 100);
            if (Model.VolumePercent != clamped)
            {
                Model.VolumePercent = clamped;
                OnPropertyChanged();
                OnPropertyChanged(nameof(VolumeLabel));
                _onModified();
            }
        }
    }

    public string VolumeLabel => $"{VolumePercent}%";

    public bool Mute
    {
        get => Model.Mute;
        set
        {
            if (Model.Mute != value)
            {
                Model.Mute = value;
                OnPropertyChanged();
                _onModified();
            }
        }
    }

    public void NotifyModelNormalized()
    {
        OnPropertyChanged(nameof(ExeName));
        OnPropertyChanged(nameof(VolumePercent));
        OnPropertyChanged(nameof(VolumeLabel));
        OnPropertyChanged(nameof(Mute));
    }
}

public sealed class RulesViewModel : ObservableObject
{
    private readonly AutomationCoordinator _coordinator;
    private readonly IAudioBackend _audioBackend;
    private readonly Func<IReadOnlyList<ProcessMetadata>> _runningAppsProvider;

    private AutomationRule? _selectedRule;
    private RuleListItemViewModel? _selectedRuleItem;
    private AudioProfile? _selectedProfile;
    private ProfileListItemViewModel? _selectedProfileItem;
    private AudioDeviceInfo? _selectedRenderDeviceToAdd;
    private AudioDeviceInfo? _selectedCommRenderDeviceToAdd;
    private AudioDeviceInfo? _selectedCaptureDeviceToAdd;
    private AudioDeviceInfo? _selectedCommCaptureDeviceToAdd;
    private bool _hasUnsavedChanges;
    private string _saveStatusText = "All changes saved";
    private bool _isReloading;

    public RulesViewModel(
        AutomationCoordinator coordinator,
        IAudioBackend audioBackend,
        Func<IReadOnlyList<ProcessMetadata>>? runningAppsProvider = null)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _audioBackend = audioBackend ?? throw new ArgumentNullException(nameof(audioBackend));
        _runningAppsProvider = runningAppsProvider ?? (() => Array.Empty<ProcessMetadata>());

        TriggerModeChoices =
        [
            new EnumChoice<TriggerMode>(TriggerMode.ProcessRunning, "Process Running"),
            new EnumChoice<TriggerMode>(TriggerMode.ForegroundWindow, "Foreground Window"),
            new EnumChoice<TriggerMode>(TriggerMode.ActiveAudioSession, "Active Audio / Mic")
        ];

        DeviceTargetModeChoices =
        [
            new EnumChoice<DeviceTargetMode>(DeviceTargetMode.Unchanged, "Unchanged"),
            new EnumChoice<DeviceTargetMode>(DeviceTargetMode.SetDevice, "Set Device")
        ];

        RoleScopeChoices =
        [
            new EnumChoice<RoleScope>(RoleScope.Both, "Default + Communications"),
            new EnumChoice<RoleScope>(RoleScope.MultimediaOnly, "Multimedia / Console Only"),
            new EnumChoice<RoleScope>(RoleScope.CommunicationsOnly, "Communications Only"),
            new EnumChoice<RoleScope>(RoleScope.SeparatePerRole, "Separate per Role")
        ];

        AddRuleCommand = new RelayCommand(() => AddRule("New Rule", string.Empty, TriggerMode.ProcessRunning, SelectedProfile?.Id));
        DeleteRuleCommand = new RelayCommand(DeleteSelectedRule, () => SelectedRule is not null);
        MoveRuleUpCommand = new RelayCommand(MoveSelectedRuleUp, CanMoveSelectedRuleUp);
        MoveRuleDownCommand = new RelayCommand(MoveSelectedRuleDown, CanMoveSelectedRuleDown);

        AddProfileCommand = new RelayCommand(() => AddProfile(GenerateUniqueProfileName("New Profile")));
        DeleteProfileCommand = new RelayCommand(DeleteSelectedProfile, () => CanDeleteSelectedProfile);

        AddPrimaryRenderFallbackCommand = new RelayCommand<AudioDeviceInfo>(
            device => AddFallbackDevice(device ?? SelectedRenderDeviceToAdd, SelectedProfile?.DefaultRenderTarget.PrimaryDevices, PrimaryRenderFallbacks),
            device => SelectedProfile is not null && (device ?? SelectedRenderDeviceToAdd) is not null);
        RemovePrimaryRenderFallbackCommand = new RelayCommand<DeviceFallbackEntry>(
            entry => RemoveFallbackDevice(entry, SelectedProfile?.DefaultRenderTarget.PrimaryDevices, PrimaryRenderFallbacks),
            entry => SelectedProfile is not null && entry is not null);
        MovePrimaryRenderFallbackUpCommand = new RelayCommand<DeviceFallbackEntry>(
            entry => MoveFallbackDevice(entry, -1, SelectedProfile?.DefaultRenderTarget.PrimaryDevices, PrimaryRenderFallbacks),
            entry => CanMoveFallback(entry, -1, PrimaryRenderFallbacks));
        MovePrimaryRenderFallbackDownCommand = new RelayCommand<DeviceFallbackEntry>(
            entry => MoveFallbackDevice(entry, 1, SelectedProfile?.DefaultRenderTarget.PrimaryDevices, PrimaryRenderFallbacks),
            entry => CanMoveFallback(entry, 1, PrimaryRenderFallbacks));

        AddCommRenderFallbackCommand = new RelayCommand<AudioDeviceInfo>(
            device => AddFallbackDevice(device ?? SelectedCommRenderDeviceToAdd, SelectedProfile?.DefaultRenderTarget.CommunicationsDevices, CommRenderFallbacks),
            device => SelectedProfile is not null && (device ?? SelectedCommRenderDeviceToAdd) is not null);
        RemoveCommRenderFallbackCommand = new RelayCommand<DeviceFallbackEntry>(
            entry => RemoveFallbackDevice(entry, SelectedProfile?.DefaultRenderTarget.CommunicationsDevices, CommRenderFallbacks),
            entry => SelectedProfile is not null && entry is not null);
        MoveCommRenderFallbackUpCommand = new RelayCommand<DeviceFallbackEntry>(
            entry => MoveFallbackDevice(entry, -1, SelectedProfile?.DefaultRenderTarget.CommunicationsDevices, CommRenderFallbacks),
            entry => CanMoveFallback(entry, -1, CommRenderFallbacks));
        MoveCommRenderFallbackDownCommand = new RelayCommand<DeviceFallbackEntry>(
            entry => MoveFallbackDevice(entry, 1, SelectedProfile?.DefaultRenderTarget.CommunicationsDevices, CommRenderFallbacks),
            entry => CanMoveFallback(entry, 1, CommRenderFallbacks));

        AddPrimaryCaptureFallbackCommand = new RelayCommand<AudioDeviceInfo>(
            device => AddFallbackDevice(device ?? SelectedCaptureDeviceToAdd, SelectedProfile?.DefaultCaptureTarget.PrimaryDevices, PrimaryCaptureFallbacks),
            device => SelectedProfile is not null && (device ?? SelectedCaptureDeviceToAdd) is not null);
        RemovePrimaryCaptureFallbackCommand = new RelayCommand<DeviceFallbackEntry>(
            entry => RemoveFallbackDevice(entry, SelectedProfile?.DefaultCaptureTarget.PrimaryDevices, PrimaryCaptureFallbacks),
            entry => SelectedProfile is not null && entry is not null);
        MovePrimaryCaptureFallbackUpCommand = new RelayCommand<DeviceFallbackEntry>(
            entry => MoveFallbackDevice(entry, -1, SelectedProfile?.DefaultCaptureTarget.PrimaryDevices, PrimaryCaptureFallbacks),
            entry => CanMoveFallback(entry, -1, PrimaryCaptureFallbacks));
        MovePrimaryCaptureFallbackDownCommand = new RelayCommand<DeviceFallbackEntry>(
            entry => MoveFallbackDevice(entry, 1, SelectedProfile?.DefaultCaptureTarget.PrimaryDevices, PrimaryCaptureFallbacks),
            entry => CanMoveFallback(entry, 1, PrimaryCaptureFallbacks));

        AddCommCaptureFallbackCommand = new RelayCommand<AudioDeviceInfo>(
            device => AddFallbackDevice(device ?? SelectedCommCaptureDeviceToAdd, SelectedProfile?.DefaultCaptureTarget.CommunicationsDevices, CommCaptureFallbacks),
            device => SelectedProfile is not null && (device ?? SelectedCommCaptureDeviceToAdd) is not null);
        RemoveCommCaptureFallbackCommand = new RelayCommand<DeviceFallbackEntry>(
            entry => RemoveFallbackDevice(entry, SelectedProfile?.DefaultCaptureTarget.CommunicationsDevices, CommCaptureFallbacks),
            entry => SelectedProfile is not null && entry is not null);
        MoveCommCaptureFallbackUpCommand = new RelayCommand<DeviceFallbackEntry>(
            entry => MoveFallbackDevice(entry, -1, SelectedProfile?.DefaultCaptureTarget.CommunicationsDevices, CommCaptureFallbacks),
            entry => CanMoveFallback(entry, -1, CommCaptureFallbacks));
        MoveCommCaptureFallbackDownCommand = new RelayCommand<DeviceFallbackEntry>(
            entry => MoveFallbackDevice(entry, 1, SelectedProfile?.DefaultCaptureTarget.CommunicationsDevices, CommCaptureFallbacks),
            entry => CanMoveFallback(entry, 1, CommCaptureFallbacks));

        AddAppRouteCommand = new RelayCommand(AddAppRoute, () => SelectedProfile is not null);
        RemoveAppRouteCommand = new RelayCommand<AppDeviceRouteItemViewModel>(
            RemoveAppRoute,
            item => SelectedProfile is not null && item is not null);

        AddAppVolumeRuleCommand = new RelayCommand(AddAppVolumeRule, () => SelectedProfile is not null);
        RemoveAppVolumeRuleCommand = new RelayCommand<AppVolumeRuleItemViewModel>(
            RemoveAppVolumeRule,
            item => SelectedProfile is not null && item is not null);

        SaveChangesCommand = new RelayCommand(SaveChanges);
        RefreshDevicesCommand = new RelayCommand(RefreshDevices);

        RefreshDevices();
        RefreshFromCoordinator();
    }

    public ObservableCollection<AutomationRule> Rules { get; } = [];

    public ObservableCollection<RuleListItemViewModel> RuleItems { get; } = [];

    public ObservableCollection<AudioProfile> Profiles { get; } = [];

    public ObservableCollection<ProfileListItemViewModel> ProfileItems { get; } = [];

    public ObservableCollection<AudioDeviceInfo> AvailableRenderDevices { get; } = [];

    public ObservableCollection<AudioDeviceInfo> AvailableCaptureDevices { get; } = [];

    public ObservableCollection<DeviceFallbackEntry> PrimaryRenderFallbacks { get; } = [];

    public ObservableCollection<DeviceFallbackEntry> CommRenderFallbacks { get; } = [];

    public ObservableCollection<DeviceFallbackEntry> PrimaryCaptureFallbacks { get; } = [];

    public ObservableCollection<DeviceFallbackEntry> CommCaptureFallbacks { get; } = [];

    public ObservableCollection<AppDeviceRouteItemViewModel> AppRoutes { get; } = [];

    public ObservableCollection<AppVolumeRuleItemViewModel> AppVolumeRules { get; } = [];

    public IReadOnlyList<EnumChoice<TriggerMode>> TriggerModeChoices { get; }

    public IReadOnlyList<EnumChoice<DeviceTargetMode>> DeviceTargetModeChoices { get; }

    public IReadOnlyList<EnumChoice<RoleScope>> RoleScopeChoices { get; }

    public Func<IReadOnlyList<ProcessMetadata>> RunningAppsProvider => _runningAppsProvider;

    public Guid DefaultProfileId => _coordinator.Config.Settings.DefaultProfileId;

    public AutomationRule? SelectedRule
    {
        get => _selectedRule;
        set
        {
            if (_isReloading)
            {
                return;
            }

            if (SetProperty(ref _selectedRule, value))
            {
                var matchingItem = value is null
                    ? null
                    : RuleItems.FirstOrDefault(i => ReferenceEquals(i.Model, value));
                if (!ReferenceEquals(_selectedRuleItem, matchingItem))
                {
                    _selectedRuleItem = matchingItem;
                    OnPropertyChanged(nameof(SelectedRuleItem));
                }

                OnSelectedRuleChanged();
            }
        }
    }

    public RuleListItemViewModel? SelectedRuleItem
    {
        get => _selectedRuleItem;
        set
        {
            if (_isReloading)
            {
                return;
            }

            if (SetProperty(ref _selectedRuleItem, value))
            {
                SelectedRule = value?.Model;
            }
        }
    }

    public AudioProfile? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (_isReloading)
            {
                return;
            }

            if (SetProperty(ref _selectedProfile, value))
            {
                var matchingItem = value is null
                    ? null
                    : ProfileItems.FirstOrDefault(i => ReferenceEquals(i.Model, value));
                if (!ReferenceEquals(_selectedProfileItem, matchingItem))
                {
                    _selectedProfileItem = matchingItem;
                    OnPropertyChanged(nameof(SelectedProfileItem));
                }

                OnSelectedProfileChanged();
            }
        }
    }

    public ProfileListItemViewModel? SelectedProfileItem
    {
        get => _selectedProfileItem;
        set
        {
            if (_isReloading)
            {
                return;
            }

            if (SetProperty(ref _selectedProfileItem, value))
            {
                SelectedProfile = value?.Model;
            }
        }
    }

    public AudioDeviceInfo? SelectedRenderDeviceToAdd
    {
        get => _selectedRenderDeviceToAdd;
        set
        {
            if (SetProperty(ref _selectedRenderDeviceToAdd, value))
            {
                AddPrimaryRenderFallbackCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public AudioDeviceInfo? SelectedCommRenderDeviceToAdd
    {
        get => _selectedCommRenderDeviceToAdd;
        set
        {
            if (SetProperty(ref _selectedCommRenderDeviceToAdd, value))
            {
                AddCommRenderFallbackCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public AudioDeviceInfo? SelectedCaptureDeviceToAdd
    {
        get => _selectedCaptureDeviceToAdd;
        set
        {
            if (SetProperty(ref _selectedCaptureDeviceToAdd, value))
            {
                AddPrimaryCaptureFallbackCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public AudioDeviceInfo? SelectedCommCaptureDeviceToAdd
    {
        get => _selectedCommCaptureDeviceToAdd;
        set
        {
            if (SetProperty(ref _selectedCommCaptureDeviceToAdd, value))
            {
                AddCommCaptureFallbackCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasSelectedRule => SelectedRule is not null;

    public bool HasSelectedProfile => SelectedProfile is not null;

    public bool IsSelectedProfileDefault =>
        SelectedProfile is not null && SelectedProfile.Id == _coordinator.Config.Settings.DefaultProfileId;

    public bool CanDeleteSelectedProfile =>
        SelectedProfile is not null && !IsSelectedProfileDefault;

    public bool HasUnsavedChanges
    {
        get => _hasUnsavedChanges;
        private set => SetProperty(ref _hasUnsavedChanges, value);
    }

    public string SaveStatusText
    {
        get => _saveStatusText;
        private set => SetProperty(ref _saveStatusText, value);
    }

    // Selected Rule proxy properties
    public string SelectedRuleName
    {
        get => SelectedRule?.Name ?? string.Empty;
        set
        {
            if (_isReloading || SelectedRule is null)
            {
                return;
            }

            var next = value ?? string.Empty;
            if (!string.Equals(SelectedRule.Name, next, StringComparison.Ordinal))
            {
                SelectedRule.Name = next;
                OnPropertyChanged();
                MarkDirty();
                SelectedRuleItem?.NotifyUpdated();
            }
        }
    }

    public bool SelectedRuleEnabled
    {
        get => SelectedRule?.Enabled ?? false;
        set
        {
            if (_isReloading || SelectedRule is null || SelectedRule.Enabled == value)
            {
                return;
            }

            SelectedRule.Enabled = value;
            OnPropertyChanged();
            MarkDirty();
            SelectedRuleItem?.NotifyUpdated();
        }
    }

    public string SelectedRuleTargetExeName
    {
        get => SelectedRule?.TargetExeName ?? string.Empty;
        set
        {
            if (_isReloading || SelectedRule is null)
            {
                return;
            }

            var next = value ?? string.Empty;
            if (!string.Equals(SelectedRule.TargetExeName, next, StringComparison.Ordinal))
            {
                SelectedRule.TargetExeName = next;
                OnPropertyChanged();
                MarkDirty();
                SelectedRuleItem?.NotifyUpdated();
            }
        }
    }

    public TriggerMode SelectedRuleTriggerMode
    {
        get => SelectedRule?.TriggerMode ?? TriggerMode.ProcessRunning;
        set
        {
            if (_isReloading || SelectedRule is null || SelectedRule.TriggerMode == value)
            {
                return;
            }

            SelectedRule.TriggerMode = value;
            OnPropertyChanged();
            MarkDirty();
            SelectedRuleItem?.NotifyUpdated();
        }
    }

    public Guid SelectedRuleProfileId
    {
        get => SelectedRule?.ProfileId ?? Guid.Empty;
        set
        {
            if (_isReloading || SelectedRule is null || SelectedRule.ProfileId == value)
            {
                return;
            }

            SelectedRule.ProfileId = value;
            OnPropertyChanged();
            MarkDirty();
            SelectedRuleItem?.NotifyUpdated();

            var assignedProfile = Profiles.FirstOrDefault(p => p.Id == value);
            if (assignedProfile is not null)
            {
                SelectedProfile = assignedProfile;
            }
        }
    }

    // Selected Profile proxy properties
    public string SelectedProfileName
    {
        get => SelectedProfile?.Name ?? string.Empty;
        set
        {
            if (_isReloading || SelectedProfile is null)
            {
                return;
            }

            var next = value ?? string.Empty;
            if (!string.Equals(SelectedProfile.Name, next, StringComparison.Ordinal))
            {
                SelectedProfile.Name = next;
                OnPropertyChanged();
                MarkDirty();
                SelectedProfileItem?.NotifyUpdated();
                NotifyRuleItemsForProfile(SelectedProfile.Id);
            }
        }
    }

    public DeviceTargetMode RenderTargetMode
    {
        get => SelectedProfile?.DefaultRenderTarget.Mode ?? DeviceTargetMode.Unchanged;
        set
        {
            if (SelectedProfile is null || SelectedProfile.DefaultRenderTarget.Mode == value)
            {
                return;
            }

            SelectedProfile.DefaultRenderTarget.Mode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsRenderSetDevice));
            OnPropertyChanged(nameof(ShowPrimaryRenderFallbacks));
            OnPropertyChanged(nameof(ShowCommRenderFallbacks));
            MarkDirty();
        }
    }

    public RoleScope RenderRoleScope
    {
        get => SelectedProfile?.DefaultRenderTarget.Scope ?? RoleScope.Both;
        set
        {
            if (SelectedProfile is null || SelectedProfile.DefaultRenderTarget.Scope == value)
            {
                return;
            }

            SelectedProfile.DefaultRenderTarget.Scope = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowPrimaryRenderFallbacks));
            OnPropertyChanged(nameof(ShowCommRenderFallbacks));
            MarkDirty();
        }
    }

    public bool IsRenderSetDevice => RenderTargetMode == DeviceTargetMode.SetDevice;

    public bool ShowPrimaryRenderFallbacks =>
        IsRenderSetDevice && RenderRoleScope != RoleScope.CommunicationsOnly;

    public bool ShowCommRenderFallbacks =>
        IsRenderSetDevice && (RenderRoleScope == RoleScope.SeparatePerRole || RenderRoleScope == RoleScope.CommunicationsOnly);

    public DeviceTargetMode CaptureTargetMode
    {
        get => SelectedProfile?.DefaultCaptureTarget.Mode ?? DeviceTargetMode.Unchanged;
        set
        {
            if (SelectedProfile is null || SelectedProfile.DefaultCaptureTarget.Mode == value)
            {
                return;
            }

            SelectedProfile.DefaultCaptureTarget.Mode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsCaptureSetDevice));
            OnPropertyChanged(nameof(ShowPrimaryCaptureFallbacks));
            OnPropertyChanged(nameof(ShowCommCaptureFallbacks));
            MarkDirty();
        }
    }

    public RoleScope CaptureRoleScope
    {
        get => SelectedProfile?.DefaultCaptureTarget.Scope ?? RoleScope.Both;
        set
        {
            if (SelectedProfile is null || SelectedProfile.DefaultCaptureTarget.Scope == value)
            {
                return;
            }

            SelectedProfile.DefaultCaptureTarget.Scope = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowPrimaryCaptureFallbacks));
            OnPropertyChanged(nameof(ShowCommCaptureFallbacks));
            MarkDirty();
        }
    }

    public bool IsCaptureSetDevice => CaptureTargetMode == DeviceTargetMode.SetDevice;

    public bool ShowPrimaryCaptureFallbacks =>
        IsCaptureSetDevice && CaptureRoleScope != RoleScope.CommunicationsOnly;

    public bool ShowCommCaptureFallbacks =>
        IsCaptureSetDevice && (CaptureRoleScope == RoleScope.SeparatePerRole || CaptureRoleScope == RoleScope.CommunicationsOnly);

    public bool EnableMasterRender
    {
        get => SelectedProfile is not null &&
               (SelectedProfile.MasterRenderVolume.HasValue || SelectedProfile.MasterRenderMute.HasValue);
        set
        {
            if (SelectedProfile is null || EnableMasterRender == value)
            {
                return;
            }

            if (value)
            {
                SelectedProfile.MasterRenderVolume ??= 100;
                SelectedProfile.MasterRenderMute ??= false;
            }
            else
            {
                SelectedProfile.MasterRenderVolume = null;
                SelectedProfile.MasterRenderMute = null;
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(MasterRenderVolume));
            OnPropertyChanged(nameof(MasterRenderVolumeLabel));
            OnPropertyChanged(nameof(MasterRenderMute));
            MarkDirty();
        }
    }

    public int MasterRenderVolume
    {
        get => SelectedProfile?.MasterRenderVolume ?? 100;
        set
        {
            if (SelectedProfile is null)
            {
                return;
            }

            var clamped = Math.Clamp(value, 0, 100);
            if (SelectedProfile.MasterRenderVolume != clamped)
            {
                SelectedProfile.MasterRenderVolume = clamped;
                SelectedProfile.MasterRenderMute ??= false;
                OnPropertyChanged();
                OnPropertyChanged(nameof(MasterRenderVolumeLabel));
                OnPropertyChanged(nameof(EnableMasterRender));
                MarkDirty();
            }
        }
    }

    public string MasterRenderVolumeLabel => $"{MasterRenderVolume}%";

    public bool MasterRenderMute
    {
        get => SelectedProfile?.MasterRenderMute ?? false;
        set
        {
            if (SelectedProfile is null)
            {
                return;
            }

            if (SelectedProfile.MasterRenderMute != value)
            {
                SelectedProfile.MasterRenderMute = value;
                SelectedProfile.MasterRenderVolume ??= 100;
                OnPropertyChanged();
                OnPropertyChanged(nameof(EnableMasterRender));
                MarkDirty();
            }
        }
    }

    public bool EnableMasterCapture
    {
        get => SelectedProfile is not null &&
               (SelectedProfile.MasterCaptureVolume.HasValue || SelectedProfile.MasterCaptureMute.HasValue);
        set
        {
            if (SelectedProfile is null || EnableMasterCapture == value)
            {
                return;
            }

            if (value)
            {
                SelectedProfile.MasterCaptureVolume ??= 100;
                SelectedProfile.MasterCaptureMute ??= false;
            }
            else
            {
                SelectedProfile.MasterCaptureVolume = null;
                SelectedProfile.MasterCaptureMute = null;
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(MasterCaptureVolume));
            OnPropertyChanged(nameof(MasterCaptureVolumeLabel));
            OnPropertyChanged(nameof(MasterCaptureMute));
            MarkDirty();
        }
    }

    public int MasterCaptureVolume
    {
        get => SelectedProfile?.MasterCaptureVolume ?? 100;
        set
        {
            if (SelectedProfile is null)
            {
                return;
            }

            var clamped = Math.Clamp(value, 0, 100);
            if (SelectedProfile.MasterCaptureVolume != clamped)
            {
                SelectedProfile.MasterCaptureVolume = clamped;
                SelectedProfile.MasterCaptureMute ??= false;
                OnPropertyChanged();
                OnPropertyChanged(nameof(MasterCaptureVolumeLabel));
                OnPropertyChanged(nameof(EnableMasterCapture));
                MarkDirty();
            }
        }
    }

    public string MasterCaptureVolumeLabel => $"{MasterCaptureVolume}%";

    public bool MasterCaptureMute
    {
        get => SelectedProfile?.MasterCaptureMute ?? false;
        set
        {
            if (SelectedProfile is null)
            {
                return;
            }

            if (SelectedProfile.MasterCaptureMute != value)
            {
                SelectedProfile.MasterCaptureMute = value;
                SelectedProfile.MasterCaptureVolume ??= 100;
                OnPropertyChanged();
                OnPropertyChanged(nameof(EnableMasterCapture));
                MarkDirty();
            }
        }
    }

    public bool WildcardDuckingEnabled
    {
        get => SelectedProfile?.WildcardDucking.Enabled ?? false;
        set
        {
            if (SelectedProfile is null || SelectedProfile.WildcardDucking.Enabled == value)
            {
                return;
            }

            SelectedProfile.WildcardDucking.Enabled = value;
            OnPropertyChanged();
            MarkDirty();
        }
    }

    public int WildcardDuckingVolume
    {
        get => SelectedProfile?.WildcardDucking.VolumePercent ?? 20;
        set
        {
            if (SelectedProfile is null)
            {
                return;
            }

            var clamped = Math.Clamp(value, 0, 100);
            if (SelectedProfile.WildcardDucking.VolumePercent != clamped)
            {
                SelectedProfile.WildcardDucking.VolumePercent = clamped;
                OnPropertyChanged();
                OnPropertyChanged(nameof(WildcardDuckingVolumeLabel));
                MarkDirty();
            }
        }
    }

    public string WildcardDuckingVolumeLabel => $"{WildcardDuckingVolume}%";

    public bool WildcardDuckingMute
    {
        get => SelectedProfile?.WildcardDucking.Mute ?? false;
        set
        {
            if (SelectedProfile is null || SelectedProfile.WildcardDucking.Mute == value)
            {
                return;
            }

            SelectedProfile.WildcardDucking.Mute = value;
            OnPropertyChanged();
            MarkDirty();
        }
    }

    // Commands
    public RelayCommand AddRuleCommand { get; }
    public RelayCommand DeleteRuleCommand { get; }
    public RelayCommand MoveRuleUpCommand { get; }
    public RelayCommand MoveRuleDownCommand { get; }
    public RelayCommand AddProfileCommand { get; }
    public RelayCommand DeleteProfileCommand { get; }

    public RelayCommand<AudioDeviceInfo> AddPrimaryRenderFallbackCommand { get; }
    public RelayCommand<DeviceFallbackEntry> RemovePrimaryRenderFallbackCommand { get; }
    public RelayCommand<DeviceFallbackEntry> MovePrimaryRenderFallbackUpCommand { get; }
    public RelayCommand<DeviceFallbackEntry> MovePrimaryRenderFallbackDownCommand { get; }

    public RelayCommand<AudioDeviceInfo> AddCommRenderFallbackCommand { get; }
    public RelayCommand<DeviceFallbackEntry> RemoveCommRenderFallbackCommand { get; }
    public RelayCommand<DeviceFallbackEntry> MoveCommRenderFallbackUpCommand { get; }
    public RelayCommand<DeviceFallbackEntry> MoveCommRenderFallbackDownCommand { get; }

    public RelayCommand<AudioDeviceInfo> AddPrimaryCaptureFallbackCommand { get; }
    public RelayCommand<DeviceFallbackEntry> RemovePrimaryCaptureFallbackCommand { get; }
    public RelayCommand<DeviceFallbackEntry> MovePrimaryCaptureFallbackUpCommand { get; }
    public RelayCommand<DeviceFallbackEntry> MovePrimaryCaptureFallbackDownCommand { get; }

    public RelayCommand<AudioDeviceInfo> AddCommCaptureFallbackCommand { get; }
    public RelayCommand<DeviceFallbackEntry> RemoveCommCaptureFallbackCommand { get; }
    public RelayCommand<DeviceFallbackEntry> MoveCommCaptureFallbackUpCommand { get; }
    public RelayCommand<DeviceFallbackEntry> MoveCommCaptureFallbackDownCommand { get; }

    public RelayCommand AddAppRouteCommand { get; }
    public RelayCommand<AppDeviceRouteItemViewModel> RemoveAppRouteCommand { get; }

    public RelayCommand AddAppVolumeRuleCommand { get; }
    public RelayCommand<AppVolumeRuleItemViewModel> RemoveAppVolumeRuleCommand { get; }

    public RelayCommand SaveChangesCommand { get; }
    public RelayCommand RefreshDevicesCommand { get; }

    public void NotifyDefaultProfileChanged()
    {
        OnPropertyChanged(nameof(DefaultProfileId));
        OnPropertyChanged(nameof(IsSelectedProfileDefault));
        OnPropertyChanged(nameof(CanDeleteSelectedProfile));
        DeleteProfileCommand.RaiseCanExecuteChanged();
    }

    public void MergeCapturedProfile(AudioProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        if (Profiles.Any(p => p.Id == profile.Id))
        {
            return;
        }

        var cloned = CloneProfile(profile);
        Profiles.Add(cloned);
        ProfileItems.Add(new ProfileListItemViewModel(cloned));
        RaiseProfileCommandStates();
    }

    public void RefreshFromCoordinator()
    {
        var previousRuleId = _selectedRule?.Id;
        var previousProfileId = _selectedProfile?.Id;

        var config = _coordinator.GetConfigSnapshot();

        _isReloading = true;
        try
        {
            _selectedRule = null;
            _selectedRuleItem = null;
            _selectedProfile = null;
            _selectedProfileItem = null;

            Profiles.Clear();
            ProfileItems.Clear();
            foreach (var profile in config.Profiles)
            {
                var cloned = CloneProfile(profile);
                Profiles.Add(cloned);
                ProfileItems.Add(new ProfileListItemViewModel(cloned));
            }

            Rules.Clear();
            RuleItems.Clear();
            var orderedRules = config.Rules
                .OrderBy(r => r.PriorityOrder)
                .ToList();

            for (var i = 0; i < orderedRules.Count; i++)
            {
                var cloned = CloneRule(orderedRules[i]);
                cloned.PriorityOrder = i;
                Rules.Add(cloned);
                RuleItems.Add(CreateRuleListItem(cloned));
            }
        }
        finally
        {
            _isReloading = false;
        }

        var nextRule = previousRuleId is Guid rid
            ? Rules.FirstOrDefault(r => r.Id == rid)
            : Rules.FirstOrDefault();

        if (nextRule is not null)
        {
            SelectedRule = nextRule;
        }
        else
        {
            OnPropertyChanged(nameof(SelectedRule));
            OnPropertyChanged(nameof(SelectedRuleItem));
            OnSelectedRuleChanged();
        }

        if (SelectedProfile is null)
        {
            var nextProfile = previousProfileId is Guid pid
                ? Profiles.FirstOrDefault(p => p.Id == pid)
                : Profiles.FirstOrDefault(p => p.Id == config.Settings.DefaultProfileId) ?? Profiles.FirstOrDefault();

            if (nextProfile is not null)
            {
                SelectedProfile = nextProfile;
            }
            else
            {
                OnPropertyChanged(nameof(SelectedProfile));
                OnPropertyChanged(nameof(SelectedProfileItem));
                OnSelectedProfileChanged();
            }
        }

        HasUnsavedChanges = false;
        SaveStatusText = "All changes saved";
        OnPropertyChanged(nameof(DefaultProfileId));
        RaiseRuleCommandStates();
        RaiseProfileCommandStates();
    }

    public void RefreshDevices()
    {
        var selectedRenderId = SelectedRenderDeviceToAdd?.Id;
        var selectedCommRenderId = SelectedCommRenderDeviceToAdd?.Id;
        var selectedCaptureId = SelectedCaptureDeviceToAdd?.Id;
        var selectedCommCaptureId = SelectedCommCaptureDeviceToAdd?.Id;

        AvailableRenderDevices.Clear();
        foreach (var device in SafeGetDevices(AudioFlow.Render)
                     .OrderByDescending(d => d.IsActive)
                     .ThenBy(d => d.FriendlyName, StringComparer.OrdinalIgnoreCase))
        {
            AvailableRenderDevices.Add(device);
        }

        AvailableCaptureDevices.Clear();
        foreach (var device in SafeGetDevices(AudioFlow.Capture)
                     .OrderByDescending(d => d.IsActive)
                     .ThenBy(d => d.FriendlyName, StringComparer.OrdinalIgnoreCase))
        {
            AvailableCaptureDevices.Add(device);
        }

        SelectedRenderDeviceToAdd = FindDeviceOrDefault(AvailableRenderDevices, selectedRenderId);
        SelectedCommRenderDeviceToAdd = FindDeviceOrDefault(AvailableRenderDevices, selectedCommRenderId);
        SelectedCaptureDeviceToAdd = FindDeviceOrDefault(AvailableCaptureDevices, selectedCaptureId);
        SelectedCommCaptureDeviceToAdd = FindDeviceOrDefault(AvailableCaptureDevices, selectedCommCaptureId);

        foreach (var routeItem in AppRoutes)
        {
            routeItem.RefreshDeviceOptions();
        }
    }

    public void MoveRule(int oldIndex, int newIndex)
    {
        if (oldIndex < 0 || oldIndex >= Rules.Count ||
            newIndex < 0 || newIndex >= Rules.Count ||
            oldIndex == newIndex)
        {
            return;
        }

        var moved = Rules[oldIndex];
        Rules.Move(oldIndex, newIndex);
        RuleItems.Move(oldIndex, newIndex);
        ReindexRules();

        SelectedRule = moved;
        SaveChanges();
        RaiseRuleCommandStates();
    }

    public AutomationRule AddRule(string name, string targetExeName, TriggerMode triggerMode, Guid? profileId = null)
    {
        var resolvedProfileId = ResolveProfileId(profileId);
        var rule = new AutomationRule(
            Guid.NewGuid(),
            string.IsNullOrWhiteSpace(name) ? "New Rule" : name.Trim(),
            enabled: true,
            priorityOrder: Rules.Count,
            targetExeName: targetExeName?.Trim() ?? string.Empty,
            triggerMode: triggerMode,
            profileId: resolvedProfileId);

        Rules.Add(rule);
        RuleItems.Add(CreateRuleListItem(rule));
        ReindexRules();
        SelectedRule = rule;
        MarkDirty();
        RaiseRuleCommandStates();
        return rule;
    }

    public void DeleteSelectedRule()
    {
        if (SelectedRule is null)
        {
            return;
        }

        var index = Rules.IndexOf(SelectedRule);
        if (index < 0)
        {
            return;
        }

        Rules.RemoveAt(index);
        RuleItems.RemoveAt(index);
        ReindexRules();

        SelectedRule = Rules.Count > 0
            ? Rules[Math.Min(index, Rules.Count - 1)]
            : null;

        MarkDirty();
        RaiseRuleCommandStates();
    }

    public AudioProfile AddProfile(string name)
    {
        var resolvedName = string.IsNullOrWhiteSpace(name)
            ? GenerateUniqueProfileName("New Profile")
            : name.Trim();

        var profile = new AudioProfile
        {
            Id = Guid.NewGuid(),
            Name = resolvedName
        };

        Profiles.Add(profile);
        ProfileItems.Add(new ProfileListItemViewModel(profile));
        SelectedProfile = profile;
        MarkDirty();
        RaiseProfileCommandStates();
        return profile;
    }

    public bool DeleteProfile(Guid profileId)
    {
        var defaultProfileId = _coordinator.Config.Settings.DefaultProfileId;
        if (profileId == defaultProfileId)
        {
            return false;
        }

        var profileIndex = -1;
        for (var i = 0; i < Profiles.Count; i++)
        {
            if (Profiles[i].Id == profileId)
            {
                profileIndex = i;
                break;
            }
        }

        if (profileIndex < 0)
        {
            return false;
        }

        var fallbackProfileId = Profiles.Any(p => p.Id == defaultProfileId)
            ? defaultProfileId
            : Profiles.FirstOrDefault(p => p.Id != profileId)?.Id ?? Guid.Empty;

        var wasSelectedProfile = SelectedProfile?.Id == profileId;

        _isReloading = true;
        try
        {
            Profiles.RemoveAt(profileIndex);
            ProfileItems.RemoveAt(profileIndex);

            foreach (var rule in Rules)
            {
                if (rule.ProfileId == profileId)
                {
                    rule.ProfileId = fallbackProfileId;
                }
            }

            if (wasSelectedProfile)
            {
                _selectedProfile = null;
                _selectedProfileItem = null;
            }
        }
        finally
        {
            _isReloading = false;
        }

        if (wasSelectedProfile)
        {
            SelectedProfile = Profiles.FirstOrDefault(p => p.Id == fallbackProfileId) ?? Profiles.FirstOrDefault();
        }

        foreach (var ruleItem in RuleItems)
        {
            ruleItem.NotifyUpdated();
        }

        OnPropertyChanged(nameof(SelectedRuleProfileId));
        SaveChanges();
        RaiseProfileCommandStates();
        return true;
    }

    public void SaveChanges()
    {
        ReindexRules();

        foreach (var rule in Rules)
        {
            rule.Name = string.IsNullOrWhiteSpace(rule.Name) ? "Unnamed Rule" : rule.Name.Trim();
            rule.TargetExeName = ExeNameNormalizer.Normalize(rule.TargetExeName);
        }

        foreach (var profile in Profiles)
        {
            profile.Name = string.IsNullOrWhiteSpace(profile.Name) ? "Unnamed Profile" : profile.Name.Trim();
            if (profile.MasterRenderVolume.HasValue)
            {
                profile.MasterRenderVolume = Math.Clamp(profile.MasterRenderVolume.Value, 0, 100);
            }

            if (profile.MasterCaptureVolume.HasValue)
            {
                profile.MasterCaptureVolume = Math.Clamp(profile.MasterCaptureVolume.Value, 0, 100);
            }

            profile.WildcardDucking.VolumePercent = Math.Clamp(profile.WildcardDucking.VolumePercent, 0, 100);

            foreach (var route in profile.AppDeviceRoutes)
            {
                route.ExeName = ExeNameNormalizer.Normalize(route.ExeName);
            }

            foreach (var volRule in profile.AppVolumeRules)
            {
                volRule.ExeName = ExeNameNormalizer.Normalize(volRule.ExeName);
                volRule.VolumePercent = Math.Clamp(volRule.VolumePercent, 0, 100);
            }
        }

        var profilesSnapshot = Profiles.Select(CloneProfile).ToList();
        var rulesSnapshot = Rules.Select(CloneRule).ToList();

        try
        {
            _coordinator.UpdateConfig(current => new AppConfig(
                profilesSnapshot,
                rulesSnapshot,
                CloneSettings(current.Settings),
                current.PendingRouteResets.Select(r => r with { }).ToList()));
        }
        catch (Exception ex)
        {
            HasUnsavedChanges = true;
            SaveStatusText = $"Failed to save changes: {ex.Message}";
            return;
        }

        foreach (var routeItem in AppRoutes)
        {
            routeItem.NotifyModelNormalized();
        }

        foreach (var volItem in AppVolumeRules)
        {
            volItem.NotifyModelNormalized();
        }

        foreach (var profileItem in ProfileItems)
        {
            profileItem.NotifyUpdated();
        }

        foreach (var ruleItem in RuleItems)
        {
            ruleItem.NotifyUpdated();
        }

        OnPropertyChanged(nameof(SelectedRuleName));
        OnPropertyChanged(nameof(SelectedRuleTargetExeName));
        OnPropertyChanged(nameof(SelectedProfileName));

        HasUnsavedChanges = false;
        SaveStatusText = "Changes saved & applied";
    }

    public void NotifyRuleListChanged()
    {
        MarkDirty();
        SelectedRuleItem?.NotifyUpdated();
        OnPropertyChanged(nameof(SelectedRuleEnabled));
    }

    private RuleListItemViewModel CreateRuleListItem(AutomationRule rule)
    {
        return new RuleListItemViewModel(
            rule,
            ResolveProfileDisplayName,
            OnRuleItemEnabledToggled);
    }

    private string ResolveProfileDisplayName(Guid profileId)
    {
        return Profiles.FirstOrDefault(p => p.Id == profileId)?.Name ?? "Unassigned";
    }

    private void OnRuleItemEnabledToggled(RuleListItemViewModel item)
    {
        MarkDirty();
        if (ReferenceEquals(item.Model, SelectedRule))
        {
            OnPropertyChanged(nameof(SelectedRuleEnabled));
        }
    }

    private void NotifyRuleItemsForProfile(Guid profileId)
    {
        foreach (var item in RuleItems)
        {
            if (item.ProfileId == profileId)
            {
                item.NotifyUpdated();
            }
        }
    }

    private void OnSelectedRuleChanged()
    {
        OnPropertyChanged(nameof(HasSelectedRule));
        OnPropertyChanged(nameof(SelectedRuleName));
        OnPropertyChanged(nameof(SelectedRuleEnabled));
        OnPropertyChanged(nameof(SelectedRuleTargetExeName));
        OnPropertyChanged(nameof(SelectedRuleTriggerMode));
        OnPropertyChanged(nameof(SelectedRuleProfileId));

        if (SelectedRule is not null)
        {
            var matchedProfile = Profiles.FirstOrDefault(p => p.Id == SelectedRule.ProfileId);
            if (matchedProfile is not null)
            {
                SelectedProfile = matchedProfile;
            }
        }

        RaiseRuleCommandStates();
    }

    private void OnSelectedProfileChanged()
    {
        SyncProfileSubCollections();

        OnPropertyChanged(nameof(HasSelectedProfile));
        OnPropertyChanged(nameof(IsSelectedProfileDefault));
        OnPropertyChanged(nameof(CanDeleteSelectedProfile));
        OnPropertyChanged(nameof(SelectedProfileName));

        OnPropertyChanged(nameof(RenderTargetMode));
        OnPropertyChanged(nameof(RenderRoleScope));
        OnPropertyChanged(nameof(IsRenderSetDevice));
        OnPropertyChanged(nameof(ShowPrimaryRenderFallbacks));
        OnPropertyChanged(nameof(ShowCommRenderFallbacks));

        OnPropertyChanged(nameof(CaptureTargetMode));
        OnPropertyChanged(nameof(CaptureRoleScope));
        OnPropertyChanged(nameof(IsCaptureSetDevice));
        OnPropertyChanged(nameof(ShowPrimaryCaptureFallbacks));
        OnPropertyChanged(nameof(ShowCommCaptureFallbacks));

        OnPropertyChanged(nameof(EnableMasterRender));
        OnPropertyChanged(nameof(MasterRenderVolume));
        OnPropertyChanged(nameof(MasterRenderVolumeLabel));
        OnPropertyChanged(nameof(MasterRenderMute));

        OnPropertyChanged(nameof(EnableMasterCapture));
        OnPropertyChanged(nameof(MasterCaptureVolume));
        OnPropertyChanged(nameof(MasterCaptureVolumeLabel));
        OnPropertyChanged(nameof(MasterCaptureMute));

        OnPropertyChanged(nameof(WildcardDuckingEnabled));
        OnPropertyChanged(nameof(WildcardDuckingVolume));
        OnPropertyChanged(nameof(WildcardDuckingVolumeLabel));
        OnPropertyChanged(nameof(WildcardDuckingMute));

        RaiseProfileCommandStates();
    }

    private void SyncProfileSubCollections()
    {
        SyncListToObservable(SelectedProfile?.DefaultRenderTarget.PrimaryDevices, PrimaryRenderFallbacks);
        SyncListToObservable(SelectedProfile?.DefaultRenderTarget.CommunicationsDevices, CommRenderFallbacks);
        SyncListToObservable(SelectedProfile?.DefaultCaptureTarget.PrimaryDevices, PrimaryCaptureFallbacks);
        SyncListToObservable(SelectedProfile?.DefaultCaptureTarget.CommunicationsDevices, CommCaptureFallbacks);

        AppRoutes.Clear();
        if (SelectedProfile is not null)
        {
            foreach (var route in SelectedProfile.AppDeviceRoutes)
            {
                AppRoutes.Add(new AppDeviceRouteItemViewModel(
                    route,
                    () => AvailableRenderDevices,
                    () => AvailableCaptureDevices,
                    MarkDirty));
            }
        }

        AppVolumeRules.Clear();
        if (SelectedProfile is not null)
        {
            foreach (var volRule in SelectedProfile.AppVolumeRules)
            {
                AppVolumeRules.Add(new AppVolumeRuleItemViewModel(volRule, MarkDirty));
            }
        }
    }

    private static void SyncListToObservable(
        List<DeviceFallbackEntry>? source,
        ObservableCollection<DeviceFallbackEntry> destination)
    {
        destination.Clear();
        if (source is null)
        {
            return;
        }

        foreach (var entry in source)
        {
            destination.Add(entry);
        }
    }

    private void AddFallbackDevice(
        AudioDeviceInfo? device,
        List<DeviceFallbackEntry>? backingList,
        ObservableCollection<DeviceFallbackEntry> observableList)
    {
        if (device is null || backingList is null)
        {
            return;
        }

        if (backingList.Any(e => string.Equals(e.DeviceId, device.Id, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        var entry = new DeviceFallbackEntry(device.Id, device.FriendlyName);
        backingList.Add(entry);
        observableList.Add(entry);
        MarkDirty();
        RaiseFallbackCommandStates();
    }

    private void RemoveFallbackDevice(
        DeviceFallbackEntry? entry,
        List<DeviceFallbackEntry>? backingList,
        ObservableCollection<DeviceFallbackEntry> observableList)
    {
        if (entry is null || backingList is null)
        {
            return;
        }

        var index = observableList.IndexOf(entry);
        if (index < 0)
        {
            return;
        }

        observableList.RemoveAt(index);
        if (index < backingList.Count)
        {
            backingList.RemoveAt(index);
        }

        MarkDirty();
        RaiseFallbackCommandStates();
    }

    private void MoveFallbackDevice(
        DeviceFallbackEntry? entry,
        int delta,
        List<DeviceFallbackEntry>? backingList,
        ObservableCollection<DeviceFallbackEntry> observableList)
    {
        if (entry is null || backingList is null)
        {
            return;
        }

        var oldIndex = observableList.IndexOf(entry);
        var newIndex = oldIndex + delta;
        if (oldIndex < 0 || newIndex < 0 || newIndex >= observableList.Count)
        {
            return;
        }

        observableList.Move(oldIndex, newIndex);
        var item = backingList[oldIndex];
        backingList.RemoveAt(oldIndex);
        backingList.Insert(newIndex, item);

        MarkDirty();
        RaiseFallbackCommandStates();
    }

    private static bool CanMoveFallback(
        DeviceFallbackEntry? entry,
        int delta,
        ObservableCollection<DeviceFallbackEntry> observableList)
    {
        if (entry is null)
        {
            return false;
        }

        var index = observableList.IndexOf(entry);
        var nextIndex = index + delta;
        return index >= 0 && nextIndex >= 0 && nextIndex < observableList.Count;
    }

    private void AddAppRoute()
    {
        if (SelectedProfile is null)
        {
            return;
        }

        var model = new AppDeviceRoute();
        SelectedProfile.AppDeviceRoutes.Add(model);
        AppRoutes.Add(new AppDeviceRouteItemViewModel(
            model,
            () => AvailableRenderDevices,
            () => AvailableCaptureDevices,
            MarkDirty));
        MarkDirty();
    }

    private void RemoveAppRoute(AppDeviceRouteItemViewModel? item)
    {
        if (SelectedProfile is null || item is null)
        {
            return;
        }

        AppRoutes.Remove(item);
        SelectedProfile.AppDeviceRoutes.Remove(item.Model);
        MarkDirty();
    }

    private void AddAppVolumeRule()
    {
        if (SelectedProfile is null)
        {
            return;
        }

        var model = new AppVolumeRule(string.Empty, 100, false);
        SelectedProfile.AppVolumeRules.Add(model);
        AppVolumeRules.Add(new AppVolumeRuleItemViewModel(model, MarkDirty));
        MarkDirty();
    }

    private void RemoveAppVolumeRule(AppVolumeRuleItemViewModel? item)
    {
        if (SelectedProfile is null || item is null)
        {
            return;
        }

        AppVolumeRules.Remove(item);
        SelectedProfile.AppVolumeRules.Remove(item.Model);
        MarkDirty();
    }

    private void DeleteSelectedProfile()
    {
        if (SelectedProfile is not null)
        {
            DeleteProfile(SelectedProfile.Id);
        }
    }

    private bool CanMoveSelectedRuleUp()
    {
        if (SelectedRule is null)
        {
            return false;
        }

        return Rules.IndexOf(SelectedRule) > 0;
    }

    private bool CanMoveSelectedRuleDown()
    {
        if (SelectedRule is null)
        {
            return false;
        }

        var index = Rules.IndexOf(SelectedRule);
        return index >= 0 && index < Rules.Count - 1;
    }

    private void MoveSelectedRuleUp()
    {
        if (SelectedRule is null)
        {
            return;
        }

        var index = Rules.IndexOf(SelectedRule);
        if (index > 0)
        {
            MoveRule(index, index - 1);
        }
    }

    private void MoveSelectedRuleDown()
    {
        if (SelectedRule is null)
        {
            return;
        }

        var index = Rules.IndexOf(SelectedRule);
        if (index >= 0 && index < Rules.Count - 1)
        {
            MoveRule(index, index + 1);
        }
    }

    private void ReindexRules()
    {
        for (var i = 0; i < Rules.Count; i++)
        {
            Rules[i].PriorityOrder = i;
        }
    }

    private Guid ResolveProfileId(Guid? requestedId)
    {
        if (requestedId is Guid id && Profiles.Any(p => p.Id == id))
        {
            return id;
        }

        if (SelectedProfile is not null)
        {
            return SelectedProfile.Id;
        }

        var defaultId = _coordinator.Config.Settings.DefaultProfileId;
        if (Profiles.Any(p => p.Id == defaultId))
        {
            return defaultId;
        }

        return Profiles.FirstOrDefault()?.Id ?? Guid.Empty;
    }

    private string GenerateUniqueProfileName(string baseName)
    {
        if (!Profiles.Any(p => string.Equals(p.Name, baseName, StringComparison.OrdinalIgnoreCase)))
        {
            return baseName;
        }

        var index = 2;
        while (Profiles.Any(p => string.Equals(p.Name, $"{baseName} {index}", StringComparison.OrdinalIgnoreCase)))
        {
            index++;
        }

        return $"{baseName} {index}";
    }

    private IReadOnlyList<AudioDeviceInfo> SafeGetDevices(AudioFlow flow)
    {
        try
        {
            return _audioBackend.GetDevices(flow) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static AudioDeviceInfo? FindDeviceOrDefault(
        ObservableCollection<AudioDeviceInfo> devices,
        string? preferredId)
    {
        if (!string.IsNullOrEmpty(preferredId))
        {
            var match = devices.FirstOrDefault(d => string.Equals(d.Id, preferredId, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }

        return devices.FirstOrDefault();
    }

    private void MarkDirty()
    {
        HasUnsavedChanges = true;
        SaveStatusText = "Unsaved changes";
    }

    private void RaiseRuleCommandStates()
    {
        DeleteRuleCommand.RaiseCanExecuteChanged();
        MoveRuleUpCommand.RaiseCanExecuteChanged();
        MoveRuleDownCommand.RaiseCanExecuteChanged();
    }

    private void RaiseProfileCommandStates()
    {
        DeleteProfileCommand.RaiseCanExecuteChanged();
        AddAppRouteCommand.RaiseCanExecuteChanged();
        RemoveAppRouteCommand.RaiseCanExecuteChanged();
        AddAppVolumeRuleCommand.RaiseCanExecuteChanged();
        RemoveAppVolumeRuleCommand.RaiseCanExecuteChanged();
        RaiseFallbackCommandStates();
    }

    private void RaiseFallbackCommandStates()
    {
        AddPrimaryRenderFallbackCommand.RaiseCanExecuteChanged();
        RemovePrimaryRenderFallbackCommand.RaiseCanExecuteChanged();
        MovePrimaryRenderFallbackUpCommand.RaiseCanExecuteChanged();
        MovePrimaryRenderFallbackDownCommand.RaiseCanExecuteChanged();

        AddCommRenderFallbackCommand.RaiseCanExecuteChanged();
        RemoveCommRenderFallbackCommand.RaiseCanExecuteChanged();
        MoveCommRenderFallbackUpCommand.RaiseCanExecuteChanged();
        MoveCommRenderFallbackDownCommand.RaiseCanExecuteChanged();

        AddPrimaryCaptureFallbackCommand.RaiseCanExecuteChanged();
        RemovePrimaryCaptureFallbackCommand.RaiseCanExecuteChanged();
        MovePrimaryCaptureFallbackUpCommand.RaiseCanExecuteChanged();
        MovePrimaryCaptureFallbackDownCommand.RaiseCanExecuteChanged();

        AddCommCaptureFallbackCommand.RaiseCanExecuteChanged();
        RemoveCommCaptureFallbackCommand.RaiseCanExecuteChanged();
        MoveCommCaptureFallbackUpCommand.RaiseCanExecuteChanged();
        MoveCommCaptureFallbackDownCommand.RaiseCanExecuteChanged();
    }

    private static AutomationRule CloneRule(AutomationRule source)
    {
        return new AutomationRule(
            source.Id,
            source.Name,
            source.Enabled,
            source.PriorityOrder,
            source.TargetExeName,
            source.TriggerMode,
            source.ProfileId);
    }

    private static AudioProfile CloneProfile(AudioProfile source)
    {
        return new AudioProfile
        {
            Id = source.Id,
            Name = source.Name,
            DefaultRenderTarget = CloneDeviceRoleTarget(source.DefaultRenderTarget),
            DefaultCaptureTarget = CloneDeviceRoleTarget(source.DefaultCaptureTarget),
            MasterRenderVolume = source.MasterRenderVolume,
            MasterRenderMute = source.MasterRenderMute,
            MasterCaptureVolume = source.MasterCaptureVolume,
            MasterCaptureMute = source.MasterCaptureMute,
            AppDeviceRoutes = source.AppDeviceRoutes.Select(r => new AppDeviceRoute
            {
                ExeName = r.ExeName,
                ResetRenderToSystemDefault = r.ResetRenderToSystemDefault,
                RenderFallbackDevices = r.RenderFallbackDevices.Select(d => d with { }).ToList(),
                ResetCaptureToSystemDefault = r.ResetCaptureToSystemDefault,
                CaptureFallbackDevices = r.CaptureFallbackDevices.Select(d => d with { }).ToList()
            }).ToList(),
            AppVolumeRules = source.AppVolumeRules.Select(v => new AppVolumeRule(
                v.ExeName,
                v.VolumePercent,
                v.Mute)).ToList(),
            WildcardDucking = new WildcardDuckingConfig(
                source.WildcardDucking.Enabled,
                source.WildcardDucking.VolumePercent,
                source.WildcardDucking.Mute)
        };
    }

    private static DeviceRoleTarget CloneDeviceRoleTarget(DeviceRoleTarget? source)
    {
        if (source is null)
        {
            return new DeviceRoleTarget();
        }

        return new DeviceRoleTarget(
            source.Mode,
            source.Scope,
            source.PrimaryDevices.Select(d => d with { }).ToList(),
            source.CommunicationsDevices.Select(d => d with { }).ToList());
    }

    private static AppSettings CloneSettings(AppSettings source)
    {
        return new AppSettings
        {
            RevertMode = source.RevertMode,
            DefaultProfileId = source.DefaultProfileId,
            ForegroundDebounceMs = source.ForegroundDebounceMs,
            ShowToastNotifications = source.ShowToastNotifications,
            StartWithWindows = source.StartWithWindows,
            MinimizeToTrayOnClose = source.MinimizeToTrayOnClose
        };
    }
}
