using System.Collections.ObjectModel;
using System.Windows.Input;
using SoundOutputInputChanger.Core.Engine;
using SoundOutputInputChanger.Core.Models;
using SoundOutputInputChanger.Core.Services;

namespace SoundOutputInputChanger.App.ViewModels;

public sealed record DeviceOptionItem(string? DeviceId, string DisplayName)
{
    public string SelectionKey => DeviceId ?? string.Empty;
}

public sealed class LiveSessionItemViewModel : ObservableObject
{
    private readonly IAudioBackend _audioBackend;
    private readonly Func<bool> _isSuppressed;
    private readonly Action<string>? _reportStatus;
    private readonly Action<string>? _onManualVolumeOverride;

    private int _volumePercent;
    private bool _mute;
    private string? _assignedRenderDeviceId;
    private string? _assignedCaptureDeviceId;

    public LiveSessionItemViewModel(
        AudioSessionInfo session,
        IAudioBackend audioBackend,
        Func<bool> isSuppressed,
        string? assignedRenderDeviceId,
        string? assignedCaptureDeviceId,
        Action<string>? reportStatus = null,
        Action<string>? onManualVolumeOverride = null)
    {
        ArgumentNullException.ThrowIfNull(session);

        _audioBackend = audioBackend ?? throw new ArgumentNullException(nameof(audioBackend));
        _isSuppressed = isSuppressed ?? throw new ArgumentNullException(nameof(isSuppressed));
        _reportStatus = reportStatus;
        _onManualVolumeOverride = onManualVolumeOverride;

        SessionInstanceId = session.SessionInstanceId;
        ProcessId = session.ProcessId;
        ExeName = session.ExeName;
        DisplayName = string.IsNullOrWhiteSpace(session.DisplayName)
            ? session.ExeName
            : session.DisplayName;
        Flow = session.Flow;

        _volumePercent = Math.Clamp(session.VolumePercent, 0, 100);
        _mute = session.Mute;
        _assignedRenderDeviceId = string.IsNullOrWhiteSpace(assignedRenderDeviceId) ? null : assignedRenderDeviceId;
        _assignedCaptureDeviceId = string.IsNullOrWhiteSpace(assignedCaptureDeviceId) ? null : assignedCaptureDeviceId;
    }

    public string SessionInstanceId { get; }

    public int ProcessId { get; }

    public string ExeName { get; }

    public string DisplayName { get; }

    public AudioFlow Flow { get; }

    public string FlowLabel => Flow == AudioFlow.Capture ? "Input" : "Output";

    public bool CanRouteApp =>
        ProcessId > 0 && !LiveMixerViewModel.IsSystemExeName(ExeName);

    public int VolumePercent
    {
        get => _volumePercent;
        set
        {
            var clamped = Math.Clamp(value, 0, 100);
            if (_volumePercent == clamped)
            {
                return;
            }

            _volumePercent = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(VolumeLabel));

            if (!_isSuppressed())
            {
                TrySetSessionVolume(clamped, null);
            }
        }
    }

    public string VolumeLabel => $"{VolumePercent}%";

    public bool Mute
    {
        get => _mute;
        set
        {
            if (_mute == value)
            {
                return;
            }

            _mute = value;
            OnPropertyChanged();

            if (!_isSuppressed())
            {
                TrySetSessionVolume(null, value);
            }
        }
    }

    public string? AssignedRenderDeviceId
    {
        get => _assignedRenderDeviceId;
        set
        {
            if (_isSuppressed())
            {
                return;
            }

            var normalized = string.IsNullOrWhiteSpace(value) ? null : value;
            if (string.Equals(_assignedRenderDeviceId, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _assignedRenderDeviceId = normalized;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedRenderDeviceKey));

            ApplyPerAppEndpoint(AudioFlow.Render, normalized);
        }
    }

    public string SelectedRenderDeviceKey
    {
        get => _assignedRenderDeviceId ?? string.Empty;
        set
        {
            if (_isSuppressed())
            {
                return;
            }

            AssignedRenderDeviceId = string.IsNullOrWhiteSpace(value) ? null : value;
        }
    }

    public string? AssignedCaptureDeviceId
    {
        get => _assignedCaptureDeviceId;
        set
        {
            if (_isSuppressed())
            {
                return;
            }

            var normalized = string.IsNullOrWhiteSpace(value) ? null : value;
            if (string.Equals(_assignedCaptureDeviceId, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _assignedCaptureDeviceId = normalized;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedCaptureDeviceKey));

            ApplyPerAppEndpoint(AudioFlow.Capture, normalized);
        }
    }

    public string SelectedCaptureDeviceKey
    {
        get => _assignedCaptureDeviceId ?? string.Empty;
        set
        {
            if (_isSuppressed())
            {
                return;
            }

            AssignedCaptureDeviceId = string.IsNullOrWhiteSpace(value) ? null : value;
        }
    }

    internal void ApplyExternalVolume(int volumePercent, bool mute)
    {
        var clamped = Math.Clamp(volumePercent, 0, 100);
        if (_volumePercent != clamped)
        {
            _volumePercent = clamped;
            OnPropertyChanged(nameof(VolumePercent));
            OnPropertyChanged(nameof(VolumeLabel));
        }

        if (_mute != mute)
        {
            _mute = mute;
            OnPropertyChanged(nameof(Mute));
        }
    }

    internal void UpdateFromSnapshot(
        AudioSessionInfo session,
        string? assignedRenderDeviceId,
        string? assignedCaptureDeviceId)
    {
        ApplyExternalVolume(session.VolumePercent, session.Mute);

        var normalizedRender = string.IsNullOrWhiteSpace(assignedRenderDeviceId) ? null : assignedRenderDeviceId;
        if (!string.Equals(_assignedRenderDeviceId, normalizedRender, StringComparison.OrdinalIgnoreCase))
        {
            _assignedRenderDeviceId = normalizedRender;
            OnPropertyChanged(nameof(AssignedRenderDeviceId));
            OnPropertyChanged(nameof(SelectedRenderDeviceKey));
        }

        var normalizedCapture = string.IsNullOrWhiteSpace(assignedCaptureDeviceId) ? null : assignedCaptureDeviceId;
        if (!string.Equals(_assignedCaptureDeviceId, normalizedCapture, StringComparison.OrdinalIgnoreCase))
        {
            _assignedCaptureDeviceId = normalizedCapture;
            OnPropertyChanged(nameof(AssignedCaptureDeviceId));
            OnPropertyChanged(nameof(SelectedCaptureDeviceKey));
        }
    }

    internal void NotifyRoutingSelections()
    {
        OnPropertyChanged(nameof(AssignedRenderDeviceId));
        OnPropertyChanged(nameof(SelectedRenderDeviceKey));
        OnPropertyChanged(nameof(AssignedCaptureDeviceId));
        OnPropertyChanged(nameof(SelectedCaptureDeviceKey));
    }

    private void TrySetSessionVolume(int? volumePercent, bool? mute)
    {
        try
        {
            _audioBackend.SetSessionVolume(SessionInstanceId, volumePercent, mute);
            _onManualVolumeOverride?.Invoke(SessionInstanceId);
        }
        catch (Exception ex)
        {
            _reportStatus?.Invoke($"Failed to update volume for {DisplayName}: {ex.Message}");
        }
    }

    private void ApplyPerAppEndpoint(AudioFlow flow, string? deviceId)
    {
        if (ProcessId <= 0)
        {
            return;
        }

        try
        {
            _audioBackend.SetAppDefaultEndpoint(ProcessId, flow, AudioRole.Console, deviceId);
            _audioBackend.SetAppDefaultEndpoint(ProcessId, flow, AudioRole.Multimedia, deviceId);
            _audioBackend.SetAppDefaultEndpoint(ProcessId, flow, AudioRole.Communications, deviceId);
        }
        catch (Exception ex)
        {
            _reportStatus?.Invoke($"Failed to route {DisplayName}: {ex.Message}");
        }
    }
}

public sealed class LiveMixerViewModel : ObservableObject, IDisposable
{
    private readonly AutomationCoordinator _coordinator;
    private readonly IAudioBackend _audioBackend;
    private readonly Action<AudioProfile>? _onProfileSaved;

    private string? _selectedDefaultRenderId;
    private string? _selectedDefaultCaptureId;
    private int _masterRenderVolume = 100;
    private bool _masterRenderMute;
    private int _masterCaptureVolume = 100;
    private bool _masterCaptureMute;
    private string _newProfileName = "Captured Profile";
    private string _statusMessage = string.Empty;
    private bool _suppressBackendWrites;
    private bool _disposed;

    public LiveMixerViewModel(
        AutomationCoordinator coordinator,
        IAudioBackend audioBackend,
        Action? onProfilesChanged = null)
        : this(coordinator, audioBackend, onProfilesChanged is null ? null : _ => onProfilesChanged(), internalTag: true)
    {
    }

    public LiveMixerViewModel(
        AutomationCoordinator coordinator,
        IAudioBackend audioBackend,
        Action<AudioProfile> onProfileSaved)
        : this(coordinator, audioBackend, onProfileSaved ?? throw new ArgumentNullException(nameof(onProfileSaved)), internalTag: true)
    {
    }

    private LiveMixerViewModel(
        AutomationCoordinator coordinator,
        IAudioBackend audioBackend,
        Action<AudioProfile>? onProfileSaved,
        bool internalTag)
    {
        _ = internalTag;
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _audioBackend = audioBackend ?? throw new ArgumentNullException(nameof(audioBackend));
        _onProfileSaved = onProfileSaved;

        RefreshCommand = new RelayCommand(Refresh);
        SaveCurrentStateAsProfileCommand = new RelayCommand(ExecuteSaveCurrentStateAsProfileCommand);

        _coordinator.ProfileSwitched += OnProfileSwitched;
        _audioBackend.ExternalSessionVolumeChanged += OnExternalSessionVolumeChanged;
        _audioBackend.ExternalMasterVolumeChanged += OnExternalMasterVolumeChanged;
        _audioBackend.ExternalDefaultDeviceChanged += OnExternalDefaultDeviceChanged;
        _audioBackend.DeviceTopologyChanged += OnDeviceTopologyChanged;
        _audioBackend.SessionCreated += OnSessionCreated;
        _audioBackend.SessionStateChanged += OnSessionStateChanged;

        Refresh();
    }

    public ObservableCollection<AudioDeviceInfo> RenderDevices { get; } = [];

    public ObservableCollection<AudioDeviceInfo> CaptureDevices { get; } = [];

    public ObservableCollection<DeviceOptionItem> RenderRoutingOptions { get; } = [];

    public ObservableCollection<DeviceOptionItem> CaptureRoutingOptions { get; } = [];

    public ObservableCollection<LiveSessionItemViewModel> ActiveSessions { get; } = [];

    public bool HasActiveSessions => ActiveSessions.Count > 0;

    public string? SelectedDefaultRenderId
    {
        get => _selectedDefaultRenderId;
        set
        {
            if (_suppressBackendWrites || string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            if (string.Equals(_selectedDefaultRenderId, value, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _selectedDefaultRenderId = value;
            OnPropertyChanged();
            ApplyDefaultDeviceAllRoles(value, AudioFlow.Render, "output");
        }
    }

    public string? SelectedDefaultCaptureId
    {
        get => _selectedDefaultCaptureId;
        set
        {
            if (_suppressBackendWrites || string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            if (string.Equals(_selectedDefaultCaptureId, value, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _selectedDefaultCaptureId = value;
            OnPropertyChanged();
            ApplyDefaultDeviceAllRoles(value, AudioFlow.Capture, "input");
        }
    }

    public int MasterRenderVolume
    {
        get => _masterRenderVolume;
        set
        {
            var clamped = Math.Clamp(value, 0, 100);
            if (_masterRenderVolume == clamped)
            {
                return;
            }

            _masterRenderVolume = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MasterRenderVolumeLabel));

            if (!_suppressBackendWrites)
            {
                TrySetMasterVolume(AudioFlow.Render, clamped, null);
            }
        }
    }

    public string MasterRenderVolumeLabel => $"{MasterRenderVolume}%";

    public bool MasterRenderMute
    {
        get => _masterRenderMute;
        set
        {
            if (_masterRenderMute == value)
            {
                return;
            }

            _masterRenderMute = value;
            OnPropertyChanged();

            if (!_suppressBackendWrites)
            {
                TrySetMasterVolume(AudioFlow.Render, null, value);
            }
        }
    }

    public int MasterCaptureVolume
    {
        get => _masterCaptureVolume;
        set
        {
            var clamped = Math.Clamp(value, 0, 100);
            if (_masterCaptureVolume == clamped)
            {
                return;
            }

            _masterCaptureVolume = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MasterCaptureVolumeLabel));

            if (!_suppressBackendWrites)
            {
                TrySetMasterVolume(AudioFlow.Capture, clamped, null);
            }
        }
    }

    public string MasterCaptureVolumeLabel => $"{MasterCaptureVolume}%";

    public bool MasterCaptureMute
    {
        get => _masterCaptureMute;
        set
        {
            if (_masterCaptureMute == value)
            {
                return;
            }

            _masterCaptureMute = value;
            OnPropertyChanged();

            if (!_suppressBackendWrites)
            {
                TrySetMasterVolume(AudioFlow.Capture, null, value);
            }
        }
    }

    public string NewProfileName
    {
        get => _newProfileName;
        set => SetProperty(ref _newProfileName, value ?? string.Empty);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public ICommand RefreshCommand { get; }

    public ICommand SaveCurrentStateAsProfileCommand { get; }

    public void Refresh()
    {
        if (_disposed)
        {
            return;
        }

        LiveAudioState state;
        try
        {
            state = _audioBackend.CaptureLiveState();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Unable to read live audio state: {ex.Message}";
            return;
        }

        bool renderDevicesChanged;
        bool captureDevicesChanged;
        bool renderRoutingChanged;
        bool captureRoutingChanged;
        bool defaultRenderChanged;
        bool defaultCaptureChanged;
        bool masterRenderVolumeChanged;
        bool masterRenderMuteChanged;
        bool masterCaptureVolumeChanged;
        bool masterCaptureMuteChanged;
        bool sessionCountChanged;

        _suppressBackendWrites = true;
        try
        {
            var activeRenderDevices = state.RenderDevices.Where(d => d.IsActive).ToList();
            var activeCaptureDevices = state.CaptureDevices.Where(d => d.IsActive).ToList();

            renderDevicesChanged = ReconcileDevices(RenderDevices, activeRenderDevices);
            captureDevicesChanged = ReconcileDevices(CaptureDevices, activeCaptureDevices);

            renderRoutingChanged = ReconcileDeviceOptions(RenderRoutingOptions, BuildRoutingOptions(activeRenderDevices));
            captureRoutingChanged = ReconcileDeviceOptions(CaptureRoutingOptions, BuildRoutingOptions(activeCaptureDevices));

            var nextDefaultRenderId = state.DefaultRenderMultimediaId
                ?? SafeGetDefaultDeviceId(AudioFlow.Render, AudioRole.Console);
            var nextDefaultCaptureId = state.DefaultCaptureMultimediaId
                ?? SafeGetDefaultDeviceId(AudioFlow.Capture, AudioRole.Console);

            defaultRenderChanged = !string.Equals(_selectedDefaultRenderId, nextDefaultRenderId, StringComparison.OrdinalIgnoreCase);
            defaultCaptureChanged = !string.Equals(_selectedDefaultCaptureId, nextDefaultCaptureId, StringComparison.OrdinalIgnoreCase);
            _selectedDefaultRenderId = nextDefaultRenderId;
            _selectedDefaultCaptureId = nextDefaultCaptureId;

            var nextMasterRenderVolume = Math.Clamp(state.MasterRenderVolume ?? 100, 0, 100);
            var nextMasterRenderMute = state.MasterRenderMute ?? false;
            var nextMasterCaptureVolume = Math.Clamp(state.MasterCaptureVolume ?? 100, 0, 100);
            var nextMasterCaptureMute = state.MasterCaptureMute ?? false;

            masterRenderVolumeChanged = _masterRenderVolume != nextMasterRenderVolume;
            masterRenderMuteChanged = _masterRenderMute != nextMasterRenderMute;
            masterCaptureVolumeChanged = _masterCaptureVolume != nextMasterCaptureVolume;
            masterCaptureMuteChanged = _masterCaptureMute != nextMasterCaptureMute;

            _masterRenderVolume = nextMasterRenderVolume;
            _masterRenderMute = nextMasterRenderMute;
            _masterCaptureVolume = nextMasterCaptureVolume;
            _masterCaptureMute = nextMasterCaptureMute;

            var previousSessionCount = ActiveSessions.Count;
            var incomingSessionIds = new HashSet<string>(
                state.Sessions.Select(s => s.SessionInstanceId),
                StringComparer.Ordinal);

            for (var i = ActiveSessions.Count - 1; i >= 0; i--)
            {
                if (!incomingSessionIds.Contains(ActiveSessions[i].SessionInstanceId))
                {
                    ActiveSessions.RemoveAt(i);
                }
            }

            var existingById = new Dictionary<string, LiveSessionItemViewModel>(StringComparer.Ordinal);
            foreach (var existing in ActiveSessions)
            {
                existingById[existing.SessionInstanceId] = existing;
            }

            foreach (var session in state.Sessions)
            {
                var normalizedExe = ExeNameNormalizer.Normalize(session.ExeName);

                string? assignedRender = null;
                if (!string.IsNullOrEmpty(normalizedExe) &&
                    state.AppRenderRoutes is not null &&
                    state.AppRenderRoutes.TryGetValue(normalizedExe, out var renderRoute))
                {
                    assignedRender = renderRoute;
                }

                string? assignedCapture = null;
                if (!string.IsNullOrEmpty(normalizedExe) &&
                    state.AppCaptureRoutes is not null &&
                    state.AppCaptureRoutes.TryGetValue(normalizedExe, out var captureRoute))
                {
                    assignedCapture = captureRoute;
                }

                if (existingById.TryGetValue(session.SessionInstanceId, out var existingItem))
                {
                    existingItem.UpdateFromSnapshot(session, assignedRender, assignedCapture);
                }
                else
                {
                    var created = new LiveSessionItemViewModel(
                        session,
                        _audioBackend,
                        () => _suppressBackendWrites,
                        assignedRender,
                        assignedCapture,
                        msg => StatusMessage = msg,
                        _coordinator.NotifyManualSessionVolumeOverride);
                    ActiveSessions.Add(created);
                    existingById[session.SessionInstanceId] = created;
                }
            }

            sessionCountChanged = ActiveSessions.Count != previousSessionCount;
        }
        finally
        {
            _suppressBackendWrites = false;
        }

        if (defaultRenderChanged || renderDevicesChanged)
        {
            OnPropertyChanged(nameof(SelectedDefaultRenderId));
        }

        if (defaultCaptureChanged || captureDevicesChanged)
        {
            OnPropertyChanged(nameof(SelectedDefaultCaptureId));
        }

        if (masterRenderVolumeChanged)
        {
            OnPropertyChanged(nameof(MasterRenderVolume));
            OnPropertyChanged(nameof(MasterRenderVolumeLabel));
        }

        if (masterRenderMuteChanged)
        {
            OnPropertyChanged(nameof(MasterRenderMute));
        }

        if (masterCaptureVolumeChanged)
        {
            OnPropertyChanged(nameof(MasterCaptureVolume));
            OnPropertyChanged(nameof(MasterCaptureVolumeLabel));
        }

        if (masterCaptureMuteChanged)
        {
            OnPropertyChanged(nameof(MasterCaptureMute));
        }

        if (sessionCountChanged)
        {
            OnPropertyChanged(nameof(HasActiveSessions));
        }

        if (renderRoutingChanged || captureRoutingChanged)
        {
            foreach (var sessionItem in ActiveSessions)
            {
                sessionItem.NotifyRoutingSelections();
            }
        }
    }

    public AudioProfile SaveCurrentStateAsProfile(string profileName)
    {
        var state = _audioBackend.CaptureLiveState();
        var trimmedName = string.IsNullOrWhiteSpace(profileName)
            ? "Captured Profile"
            : profileName.Trim();

        AudioProfile? createdProfile = null;
        _coordinator.UpdateConfig(current =>
        {
            var resolvedName = GenerateUniqueProfileName(current.Profiles, trimmedName);
            createdProfile = new AudioProfile
            {
                Id = Guid.NewGuid(),
                Name = resolvedName,
                DefaultRenderTarget = BuildDeviceRoleTarget(
                    state.DefaultRenderMultimediaId,
                    state.DefaultRenderCommunicationsId,
                    state.RenderDevices),
                DefaultCaptureTarget = BuildDeviceRoleTarget(
                    state.DefaultCaptureMultimediaId,
                    state.DefaultCaptureCommunicationsId,
                    state.CaptureDevices),
                MasterRenderVolume = state.MasterRenderVolume,
                MasterRenderMute = state.MasterRenderMute,
                MasterCaptureVolume = state.MasterCaptureVolume,
                MasterCaptureMute = state.MasterCaptureMute,
                AppDeviceRoutes = BuildAppDeviceRoutes(state),
                AppVolumeRules = BuildAppVolumeRules(state)
            };

            var updatedProfiles = current.Profiles.ToList();
            updatedProfiles.Add(createdProfile);

            return new AppConfig(
                updatedProfiles,
                current.Rules.ToList(),
                CloneSettings(current.Settings),
                current.PendingRouteResets.ToList());
        });

        StatusMessage = $"Saved profile \"{createdProfile!.Name}\".";
        _onProfileSaved?.Invoke(createdProfile);

        return createdProfile;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _coordinator.ProfileSwitched -= OnProfileSwitched;
        _audioBackend.ExternalSessionVolumeChanged -= OnExternalSessionVolumeChanged;
        _audioBackend.ExternalMasterVolumeChanged -= OnExternalMasterVolumeChanged;
        _audioBackend.ExternalDefaultDeviceChanged -= OnExternalDefaultDeviceChanged;
        _audioBackend.DeviceTopologyChanged -= OnDeviceTopologyChanged;
        _audioBackend.SessionCreated -= OnSessionCreated;
        _audioBackend.SessionStateChanged -= OnSessionStateChanged;
    }

    private void ExecuteSaveCurrentStateAsProfileCommand()
    {
        try
        {
            SaveCurrentStateAsProfile(NewProfileName);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to save profile: {ex.Message}";
        }
    }

    private void ApplyDefaultDeviceAllRoles(string deviceId, AudioFlow flow, string flowLabel)
    {
        try
        {
            _audioBackend.SetDefaultDevice(deviceId, AudioRole.Console);
            _audioBackend.SetDefaultDevice(deviceId, AudioRole.Multimedia);
            _audioBackend.SetDefaultDevice(deviceId, AudioRole.Communications);
            _coordinator.NotifyManualDeviceOverride(flow);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to change default {flowLabel} device: {ex.Message}";
        }
    }

    private void TrySetMasterVolume(AudioFlow flow, int? volumePercent, bool? mute)
    {
        try
        {
            _audioBackend.SetMasterVolume(flow, volumePercent, mute);
            _coordinator.NotifyManualMasterVolumeOverride(flow);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to update master {flow} volume: {ex.Message}";
        }
    }

    private static List<DeviceOptionItem> BuildRoutingOptions(IReadOnlyList<AudioDeviceInfo> activeDevices)
    {
        var options = new List<DeviceOptionItem>(activeDevices.Count + 1)
        {
            new(null, "System Default")
        };

        foreach (var device in activeDevices)
        {
            options.Add(new DeviceOptionItem(device.Id, device.FriendlyName));
        }

        return options;
    }

    private static bool ReconcileDevices(
        ObservableCollection<AudioDeviceInfo> target,
        IReadOnlyList<AudioDeviceInfo> incoming)
    {
        if (target.Count == incoming.Count)
        {
            var unchanged = true;
            for (var i = 0; i < target.Count; i++)
            {
                if (!string.Equals(target[i].Id, incoming[i].Id, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(target[i].FriendlyName, incoming[i].FriendlyName, StringComparison.Ordinal))
                {
                    unchanged = false;
                    break;
                }
            }

            if (unchanged)
            {
                return false;
            }
        }

        target.Clear();
        foreach (var device in incoming)
        {
            target.Add(device);
        }

        return true;
    }

    private static bool ReconcileDeviceOptions(
        ObservableCollection<DeviceOptionItem> target,
        IReadOnlyList<DeviceOptionItem> incoming)
    {
        if (target.Count == incoming.Count)
        {
            var unchanged = true;
            for (var i = 0; i < target.Count; i++)
            {
                if (!string.Equals(target[i].DeviceId, incoming[i].DeviceId, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(target[i].DisplayName, incoming[i].DisplayName, StringComparison.Ordinal))
                {
                    unchanged = false;
                    break;
                }
            }

            if (unchanged)
            {
                return false;
            }
        }

        target.Clear();
        foreach (var option in incoming)
        {
            target.Add(option);
        }

        return true;
    }

    private string? SafeGetDefaultDeviceId(AudioFlow flow, AudioRole role)
    {
        try
        {
            return _audioBackend.GetDefaultDeviceId(flow, role);
        }
        catch
        {
            return null;
        }
    }

    private void OnExternalSessionVolumeChanged(object? sender, ExternalSessionVolumeEventArgs e)
    {
        if (e is null)
        {
            return;
        }

        DispatchToUi(() =>
        {
            var match = ActiveSessions.FirstOrDefault(
                s => string.Equals(s.SessionInstanceId, e.SessionInstanceId, StringComparison.Ordinal));
            match?.ApplyExternalVolume(e.VolumePercent, e.Mute);
        });
    }

    private void OnExternalMasterVolumeChanged(object? sender, ExternalMasterVolumeEventArgs e)
    {
        if (e is null)
        {
            return;
        }

        DispatchToUi(() =>
        {
            _suppressBackendWrites = true;
            try
            {
                if (e.Flow == AudioFlow.Render)
                {
                    var clamped = Math.Clamp(e.VolumePercent, 0, 100);
                    if (_masterRenderVolume != clamped)
                    {
                        _masterRenderVolume = clamped;
                        OnPropertyChanged(nameof(MasterRenderVolume));
                        OnPropertyChanged(nameof(MasterRenderVolumeLabel));
                    }

                    if (_masterRenderMute != e.Mute)
                    {
                        _masterRenderMute = e.Mute;
                        OnPropertyChanged(nameof(MasterRenderMute));
                    }
                }
                else
                {
                    var clamped = Math.Clamp(e.VolumePercent, 0, 100);
                    if (_masterCaptureVolume != clamped)
                    {
                        _masterCaptureVolume = clamped;
                        OnPropertyChanged(nameof(MasterCaptureVolume));
                        OnPropertyChanged(nameof(MasterCaptureVolumeLabel));
                    }

                    if (_masterCaptureMute != e.Mute)
                    {
                        _masterCaptureMute = e.Mute;
                        OnPropertyChanged(nameof(MasterCaptureMute));
                    }
                }
            }
            finally
            {
                _suppressBackendWrites = false;
            }
        });
    }

    private void OnExternalDefaultDeviceChanged(object? sender, ExternalDeviceChangeEventArgs e)
    {
        if (e is null || e.Role == AudioRole.Communications)
        {
            return;
        }

        DispatchToUi(() =>
        {
            _suppressBackendWrites = true;
            try
            {
                if (e.Flow == AudioFlow.Render)
                {
                    if (!string.Equals(_selectedDefaultRenderId, e.NewDeviceId, StringComparison.OrdinalIgnoreCase))
                    {
                        _selectedDefaultRenderId = e.NewDeviceId;
                        OnPropertyChanged(nameof(SelectedDefaultRenderId));
                    }
                }
                else
                {
                    if (!string.Equals(_selectedDefaultCaptureId, e.NewDeviceId, StringComparison.OrdinalIgnoreCase))
                    {
                        _selectedDefaultCaptureId = e.NewDeviceId;
                        OnPropertyChanged(nameof(SelectedDefaultCaptureId));
                    }
                }
            }
            finally
            {
                _suppressBackendWrites = false;
            }
        });
    }

    private void OnProfileSwitched(object? sender, ProfileSwitchedEventArgs e) => DispatchToUi(Refresh);

    private void OnDeviceTopologyChanged(object? sender, DeviceTopologyEventArgs e) => DispatchToUi(Refresh);

    private void OnSessionCreated(object? sender, AudioSessionInfo e) => DispatchToUi(Refresh);

    private void OnSessionStateChanged(object? sender, AudioSessionStateEventArgs e) => DispatchToUi(Refresh);

    private void DispatchToUi(Action action)
    {
        if (_disposed)
        {
            return;
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            _ = dispatcher.BeginInvoke(() =>
            {
                if (!_disposed)
                {
                    action();
                }
            });
            return;
        }

        action();
    }

    private static DeviceRoleTarget BuildDeviceRoleTarget(
        string? multimediaId,
        string? communicationsId,
        IReadOnlyList<AudioDeviceInfo> devices)
    {
        var hasMultimedia = !string.IsNullOrWhiteSpace(multimediaId);
        var hasComms = !string.IsNullOrWhiteSpace(communicationsId);

        if (!hasMultimedia && !hasComms)
        {
            return new DeviceRoleTarget(DeviceTargetMode.Unchanged, RoleScope.Both);
        }

        if (hasMultimedia && !hasComms)
        {
            return new DeviceRoleTarget(
                DeviceTargetMode.SetDevice,
                RoleScope.Both,
                primaryDevices: [CreateFallbackEntry(multimediaId!, devices)]);
        }

        if (!hasMultimedia && hasComms)
        {
            return new DeviceRoleTarget(
                DeviceTargetMode.SetDevice,
                RoleScope.CommunicationsOnly,
                communicationsDevices: [CreateFallbackEntry(communicationsId!, devices)]);
        }

        if (string.Equals(multimediaId, communicationsId, StringComparison.OrdinalIgnoreCase))
        {
            return new DeviceRoleTarget(
                DeviceTargetMode.SetDevice,
                RoleScope.Both,
                primaryDevices: [CreateFallbackEntry(multimediaId!, devices)]);
        }

        return new DeviceRoleTarget(
            DeviceTargetMode.SetDevice,
            RoleScope.SeparatePerRole,
            primaryDevices: [CreateFallbackEntry(multimediaId!, devices)],
            communicationsDevices: [CreateFallbackEntry(communicationsId!, devices)]);
    }

    private static List<AppDeviceRoute> BuildAppDeviceRoutes(LiveAudioState state)
    {
        var routesByExe = new Dictionary<string, AppDeviceRoute>(StringComparer.OrdinalIgnoreCase);

        if (state.AppRenderRoutes is not null)
        {
            foreach (var (rawExe, deviceId) in state.AppRenderRoutes)
            {
                if (string.IsNullOrWhiteSpace(deviceId))
                {
                    continue;
                }

                var exe = ExeNameNormalizer.Normalize(rawExe);
                if (IsSystemExeName(exe))
                {
                    continue;
                }

                if (!routesByExe.TryGetValue(exe, out var route))
                {
                    route = new AppDeviceRoute { ExeName = exe };
                    routesByExe[exe] = route;
                }

                route.RenderFallbackDevices = [CreateFallbackEntry(deviceId, state.RenderDevices)];
            }
        }

        if (state.AppCaptureRoutes is not null)
        {
            foreach (var (rawExe, deviceId) in state.AppCaptureRoutes)
            {
                if (string.IsNullOrWhiteSpace(deviceId))
                {
                    continue;
                }

                var exe = ExeNameNormalizer.Normalize(rawExe);
                if (IsSystemExeName(exe))
                {
                    continue;
                }

                if (!routesByExe.TryGetValue(exe, out var route))
                {
                    route = new AppDeviceRoute { ExeName = exe };
                    routesByExe[exe] = route;
                }

                route.CaptureFallbackDevices = [CreateFallbackEntry(deviceId, state.CaptureDevices)];
            }
        }

        return routesByExe.Values.ToList();
    }

    private static List<AppVolumeRule> BuildAppVolumeRules(LiveAudioState state)
    {
        var seenExes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rules = new List<AppVolumeRule>();

        foreach (var session in state.Sessions.OrderByDescending(s => s.IsActive))
        {
            var exe = ExeNameNormalizer.Normalize(session.ExeName);
            if (session.ProcessId <= 0 ||
                IsSystemExeName(exe) ||
                !seenExes.Add(exe))
            {
                continue;
            }

            rules.Add(new AppVolumeRule(exe, Math.Clamp(session.VolumePercent, 0, 100), session.Mute));
        }

        return rules;
    }

    internal static bool IsSystemExeName(string? exeName)
    {
        var normalized = ExeNameNormalizer.Normalize(exeName);
        return string.IsNullOrEmpty(normalized) ||
               string.Equals(normalized, "system.exe", StringComparison.OrdinalIgnoreCase);
    }

    private static DeviceFallbackEntry CreateFallbackEntry(string deviceId, IReadOnlyList<AudioDeviceInfo> devices)
    {
        var friendlyName = devices
            .FirstOrDefault(d => string.Equals(d.Id, deviceId, StringComparison.OrdinalIgnoreCase))
            ?.FriendlyName;

        return new DeviceFallbackEntry(
            deviceId,
            string.IsNullOrWhiteSpace(friendlyName) ? deviceId : friendlyName);
    }

    private static string GenerateUniqueProfileName(IReadOnlyList<AudioProfile> existingProfiles, string baseName)
    {
        if (!existingProfiles.Any(p => string.Equals(p.Name, baseName, StringComparison.OrdinalIgnoreCase)))
        {
            return baseName;
        }

        var index = 2;
        while (existingProfiles.Any(p => string.Equals(p.Name, $"{baseName} {index}", StringComparison.OrdinalIgnoreCase)))
        {
            index++;
        }

        return $"{baseName} {index}";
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
