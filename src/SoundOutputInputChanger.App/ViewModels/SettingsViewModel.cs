using System.Collections.ObjectModel;
using System.Windows.Input;
using SoundOutputInputChanger.App.Services;
using SoundOutputInputChanger.Core.Engine;
using SoundOutputInputChanger.Core.Models;
using SoundOutputInputChanger.Core.Services;

namespace SoundOutputInputChanger.App.ViewModels;

public sealed class SettingsViewModel : ObservableObject, IDisposable
{
    private const int MaxDisplayedLogEntries = 200;

    private readonly AutomationCoordinator _coordinator;
    private readonly IActivityLog _activityLog;
    private readonly IStartupService _startupService;
    private readonly Action? _onDefaultProfileChanged;

    private RevertMode _revertMode;
    private Guid _defaultProfileId;
    private int _foregroundDebounceMs = 400;
    private bool _startWithWindows;
    private bool _minimizeToTrayOnClose = true;
    private bool _showToastNotifications = true;
    private string _statusMessage = string.Empty;
    private bool _isRefreshing;
    private bool _disposed;

    public SettingsViewModel(
        AutomationCoordinator coordinator,
        IActivityLog activityLog,
        IStartupService startupService,
        Action? onDefaultProfileChanged = null)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _activityLog = activityLog ?? throw new ArgumentNullException(nameof(activityLog));
        _startupService = startupService ?? throw new ArgumentNullException(nameof(startupService));
        _onDefaultProfileChanged = onDefaultProfileChanged;

        RevertModeChoices =
        [
            new EnumChoice<RevertMode>(RevertMode.DefaultProfile, "Default Profile"),
            new EnumChoice<RevertMode>(RevertMode.PreviousSnapshot, "Previous Snapshot")
        ];

        ClearLogCommand = new RelayCommand(ClearLog);

        var existingEntries = _activityLog.Entries;
        for (var i = existingEntries.Count - 1; i >= 0; i--)
        {
            LogEntries.Add(existingEntries[i]);
        }

        _activityLog.EntryAdded += OnActivityLogEntryAdded;
        RefreshFromCoordinator();
    }

    public ObservableCollection<AudioProfile> AvailableProfiles { get; } = [];

    public IReadOnlyList<EnumChoice<RevertMode>> RevertModeChoices { get; }

    public ObservableCollection<ActivityLogEntry> LogEntries { get; } = [];

    public bool HasLogEntries => LogEntries.Count > 0;

    public RevertMode RevertMode
    {
        get => _revertMode;
        set
        {
            if (_isRefreshing || _revertMode == value)
            {
                return;
            }

            _revertMode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsDefaultProfileRevertMode));
            PersistSettings();
        }
    }

    public bool IsDefaultProfileRevertMode => RevertMode == RevertMode.DefaultProfile;

    public Guid DefaultProfileId
    {
        get => _defaultProfileId;
        set
        {
            if (_isRefreshing || value == Guid.Empty || _defaultProfileId == value)
            {
                return;
            }

            if (!AvailableProfiles.Any(p => p.Id == value))
            {
                return;
            }

            _defaultProfileId = value;
            OnPropertyChanged();
            if (PersistSettings())
            {
                _onDefaultProfileChanged?.Invoke();
            }
        }
    }

    public int ForegroundDebounceMs
    {
        get => _foregroundDebounceMs;
        set
        {
            if (_isRefreshing)
            {
                return;
            }

            var clamped = Math.Clamp(value, 0, 10000);
            if (_foregroundDebounceMs == clamped)
            {
                return;
            }

            _foregroundDebounceMs = clamped;
            OnPropertyChanged();
            PersistSettings();
        }
    }

    public bool StartWithWindows
    {
        get => _startWithWindows;
        set
        {
            if (_isRefreshing || _startWithWindows == value)
            {
                return;
            }

            try
            {
                _startupService.SetEnabled(value);
            }
            catch (Exception ex)
            {
                StatusMessage = $"Failed to update Windows startup registration: {ex.Message}";
                OnPropertyChanged();
                return;
            }

            _startWithWindows = value;
            StatusMessage = string.Empty;
            OnPropertyChanged();
            PersistSettings();
        }
    }

    public bool MinimizeToTrayOnClose
    {
        get => _minimizeToTrayOnClose;
        set
        {
            if (_isRefreshing || _minimizeToTrayOnClose == value)
            {
                return;
            }

            _minimizeToTrayOnClose = value;
            OnPropertyChanged();
            PersistSettings();
        }
    }

    public bool ShowToastNotifications
    {
        get => _showToastNotifications;
        set
        {
            if (_isRefreshing || _showToastNotifications == value)
            {
                return;
            }

            _showToastNotifications = value;
            OnPropertyChanged();
            PersistSettings();
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public ICommand ClearLogCommand { get; }

    public void RefreshFromCoordinator()
    {
        if (_disposed)
        {
            return;
        }

        var config = _coordinator.GetConfigSnapshot();

        _isRefreshing = true;
        try
        {
            AvailableProfiles.Clear();
            foreach (var profile in config.Profiles)
            {
                AvailableProfiles.Add(profile);
            }

            _revertMode = config.Settings.RevertMode;
            _defaultProfileId = config.Settings.DefaultProfileId;
            _foregroundDebounceMs = Math.Clamp(config.Settings.ForegroundDebounceMs, 0, 10000);
            _startWithWindows = config.Settings.StartWithWindows;
            _minimizeToTrayOnClose = config.Settings.MinimizeToTrayOnClose;
            _showToastNotifications = config.Settings.ShowToastNotifications;
        }
        finally
        {
            _isRefreshing = false;
        }

        OnPropertyChanged(nameof(RevertMode));
        OnPropertyChanged(nameof(IsDefaultProfileRevertMode));
        OnPropertyChanged(nameof(DefaultProfileId));
        OnPropertyChanged(nameof(ForegroundDebounceMs));
        OnPropertyChanged(nameof(StartWithWindows));
        OnPropertyChanged(nameof(MinimizeToTrayOnClose));
        OnPropertyChanged(nameof(ShowToastNotifications));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _activityLog.EntryAdded -= OnActivityLogEntryAdded;
    }

    private void ClearLog()
    {
        _activityLog.Clear();
        LogEntries.Clear();
        OnPropertyChanged(nameof(HasLogEntries));
    }

    private bool PersistSettings()
    {
        var updatedSettings = new AppSettings
        {
            RevertMode = _revertMode,
            DefaultProfileId = _defaultProfileId,
            ForegroundDebounceMs = _foregroundDebounceMs,
            StartWithWindows = _startWithWindows,
            MinimizeToTrayOnClose = _minimizeToTrayOnClose,
            ShowToastNotifications = _showToastNotifications
        };

        try
        {
            _coordinator.UpdateConfig(current => new AppConfig(
                current.Profiles.ToList(),
                current.Rules.ToList(),
                updatedSettings,
                current.PendingRouteResets.ToList()));
            StatusMessage = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to save settings: {ex.Message}";
            RefreshFromCoordinator();
            return false;
        }
    }

    private void OnActivityLogEntryAdded(object? sender, ActivityLogEntry entry)
    {
        if (_disposed || entry is null)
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
                    InsertLogEntry(entry);
                }
            });
            return;
        }

        InsertLogEntry(entry);
    }

    private void InsertLogEntry(ActivityLogEntry entry)
    {
        LogEntries.Insert(0, entry);
        while (LogEntries.Count > MaxDisplayedLogEntries)
        {
            LogEntries.RemoveAt(LogEntries.Count - 1);
        }

        OnPropertyChanged(nameof(HasLogEntries));
    }
}
