using System.Windows.Input;
using SoundOutputInputChanger.Core.Engine;

namespace SoundOutputInputChanger.App.ViewModels;

public sealed class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly AutomationCoordinator _coordinator;

    private int _selectedNavIndex;
    private string _statusBadgeText = "Auto: Idle";
    private bool _isPaused;
    private bool _isLocked;
    private bool _isActiveAuto;
    private object? _rulesContent;
    private object? _liveMixerContent;
    private object? _settingsContent;
    private bool _disposed;

    public MainWindowViewModel(AutomationCoordinator coordinator)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));

        TogglePauseCommand = new RelayCommand(TogglePause);
        NavigateCommand = new RelayCommand<int>(NavigateTo);

        _coordinator.StateChanged += OnCoordinatorStateChanged;
        RefreshStatus();
    }

    public int SelectedNavIndex
    {
        get => _selectedNavIndex;
        set
        {
            if (value < 0 || value > 2)
            {
                return;
            }

            if (SetProperty(ref _selectedNavIndex, value))
            {
                if (value == 0)
                {
                    RulesViewModel?.RefreshDevices();
                }
                else if (value == 1)
                {
                    LiveMixerViewModel?.Refresh();
                }
                else if (value == 2)
                {
                    SettingsViewModel?.RefreshFromCoordinator();
                }

                OnPropertyChanged(nameof(ActiveContent));
                OnPropertyChanged(nameof(SelectedSectionTitle));
                OnPropertyChanged(nameof(SelectedSectionDescription));
            }
        }
    }

    public string SelectedSectionTitle => SelectedNavIndex switch
    {
        0 => "Rules & Profiles",
        1 => "Live Mixer",
        2 => "Settings & Log",
        _ => "Rules & Profiles"
    };

    public string SelectedSectionDescription => SelectedNavIndex switch
    {
        0 => "Configure automatic profile rules, priorities, and audio device fallbacks.",
        1 => "Monitor and adjust active audio sessions, volumes, and per-app routing.",
        2 => "Manage startup behavior, notifications, revert mode, and live activity logs.",
        _ => string.Empty
    };

    public string StatusBadgeText
    {
        get => _statusBadgeText;
        private set => SetProperty(ref _statusBadgeText, value);
    }

    public bool IsPaused
    {
        get => _isPaused;
        private set
        {
            if (SetProperty(ref _isPaused, value))
            {
                OnPropertyChanged(nameof(PauseButtonText));
            }
        }
    }

    public bool IsLocked
    {
        get => _isLocked;
        private set => SetProperty(ref _isLocked, value);
    }

    public bool IsActiveAuto
    {
        get => _isActiveAuto;
        private set => SetProperty(ref _isActiveAuto, value);
    }

    public string PauseButtonText => IsPaused ? "Resume" : "Pause";

    public RulesViewModel? RulesViewModel { get; set; }

    public LiveMixerViewModel? LiveMixerViewModel { get; set; }

    public SettingsViewModel? SettingsViewModel { get; set; }

    public object? RulesContent
    {
        get => _rulesContent;
        set
        {
            if (SetProperty(ref _rulesContent, value) && SelectedNavIndex == 0)
            {
                OnPropertyChanged(nameof(ActiveContent));
            }
        }
    }

    public object? LiveMixerContent
    {
        get => _liveMixerContent;
        set
        {
            if (SetProperty(ref _liveMixerContent, value) && SelectedNavIndex == 1)
            {
                OnPropertyChanged(nameof(ActiveContent));
            }
        }
    }

    public object? SettingsContent
    {
        get => _settingsContent;
        set
        {
            if (SetProperty(ref _settingsContent, value) && SelectedNavIndex == 2)
            {
                OnPropertyChanged(nameof(ActiveContent));
            }
        }
    }

    public object? ActiveContent => SelectedNavIndex switch
    {
        0 => RulesContent,
        1 => LiveMixerContent,
        2 => SettingsContent,
        _ => RulesContent
    };

    public ICommand TogglePauseCommand { get; }

    public ICommand NavigateCommand { get; }

    public void RefreshStatus()
    {
        if (_disposed)
        {
            return;
        }

        var isPaused = _coordinator.IsPaused;
        var lockedId = _coordinator.ManualLockedProfileId;
        var decision = _coordinator.CurrentDecision;

        IsPaused = isPaused;
        IsLocked = !isPaused && lockedId is not null;
        IsActiveAuto = !isPaused && lockedId is null && decision.ProfileId is not null;
        StatusBadgeText = FormatStatusBadgeText(_coordinator);
    }

    public static string FormatStatusBadgeText(AutomationCoordinator coordinator)
    {
        ArgumentNullException.ThrowIfNull(coordinator);

        if (coordinator.IsPaused)
        {
            return "Paused";
        }

        var profiles = coordinator.Config.Profiles;

        if (coordinator.ManualLockedProfileId is Guid lockedId)
        {
            var lockedProfile = profiles.FirstOrDefault(p => p.Id == lockedId);
            return $"Locked: {lockedProfile?.Name ?? "Unknown"}";
        }

        if (coordinator.CurrentDecision.ProfileId is Guid activeProfileId)
        {
            var activeProfile = profiles.FirstOrDefault(p => p.Id == activeProfileId);
            return $"Auto: {activeProfile?.Name ?? "Unknown"}";
        }

        return "Auto: Idle";
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _coordinator.StateChanged -= OnCoordinatorStateChanged;
    }

    private void TogglePause()
    {
        _coordinator.SetPaused(!_coordinator.IsPaused);
    }

    private void NavigateTo(int index)
    {
        SelectedNavIndex = index;
    }

    private void OnCoordinatorStateChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            _ = dispatcher.BeginInvoke(RefreshStatus);
            return;
        }

        RefreshStatus();
    }
}
