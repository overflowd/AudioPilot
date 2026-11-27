using System.Windows;
using SoundOutputInputChanger.App.Services;
using SoundOutputInputChanger.App.ViewModels;
using SoundOutputInputChanger.App.Views;
using SoundOutputInputChanger.Audio.Services;
using SoundOutputInputChanger.Core.Engine;
using SoundOutputInputChanger.Core.Services;

namespace SoundOutputInputChanger.App;

public partial class App : System.Windows.Application
{
    private SingleInstanceService? _singleInstance;
    private JsonConfigStore? _configStore;
    private InMemoryActivityLog? _activityLog;
    private ProcessMetadataResolver? _processResolver;
    private WindowsAudioBackend? _audioBackend;
    private ForegroundWindowMonitor? _foregroundMonitor;
    private LightweightProcessMonitor? _processMonitor;
    private WpfDebounceTimer? _debounceTimer;
    private AutomationCoordinator? _coordinator;
    private IStartupService? _startupService;
    private INotificationService? _notificationService;
    private TrayIconService? _trayIconService;
    private RulesViewModel? _rulesViewModel;
    private LiveMixerViewModel? _liveMixerViewModel;
    private SettingsViewModel? _settingsViewModel;
    private MainWindowViewModel? _mainWindowViewModel;
    private MainWindow? _mainWindow;

    private bool _isExiting;
    private bool _cleanedUp;

    internal IStartupService? StartupService => _startupService;
    internal RulesViewModel? RulesViewModel => _rulesViewModel;
    internal LiveMixerViewModel? LiveMixerViewModel => _liveMixerViewModel;
    internal SettingsViewModel? SettingsViewModel => _settingsViewModel;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstance = new SingleInstanceService();
        if (!_singleInstance.TryAcquirePrimary())
        {
            _singleInstance.SignalPrimaryToActivate();
            _singleInstance.Dispose();
            _singleInstance = null;
            Shutdown(0);
            return;
        }

        try
        {
            _configStore = new JsonConfigStore();
            _activityLog = new InMemoryActivityLog();
            _processResolver = new ProcessMetadataResolver();
            _audioBackend = new WindowsAudioBackend(_processResolver, _activityLog);
            _foregroundMonitor = new ForegroundWindowMonitor(_processResolver);
            _processMonitor = new LightweightProcessMonitor();
            _debounceTimer = new WpfDebounceTimer();
            _coordinator = new AutomationCoordinator(
                _configStore,
                _audioBackend,
                _foregroundMonitor,
                _processMonitor,
                _debounceTimer,
                _activityLog);

            _startupService = new StartupRegistryService();
            _notificationService = new ToastNotificationService(activityLog: _activityLog);

            _coordinator.ProfileSwitched += OnProfileSwitched;
            _coordinator.Start();

            _rulesViewModel = new RulesViewModel(
                _coordinator,
                _audioBackend,
                () => _processResolver.GetRunningVisibleApps());
            var rulesView = new RulesView(_rulesViewModel);

            _settingsViewModel = new SettingsViewModel(
                _coordinator,
                _activityLog,
                _startupService,
                () => _rulesViewModel?.NotifyDefaultProfileChanged());
            var settingsView = new SettingsView(_settingsViewModel);

            _liveMixerViewModel = new LiveMixerViewModel(
                _coordinator,
                _audioBackend,
                profile =>
                {
                    _rulesViewModel?.MergeCapturedProfile(profile);
                    _settingsViewModel?.RefreshFromCoordinator();
                });
            var liveMixerView = new LiveMixerView(_liveMixerViewModel);

            _mainWindowViewModel = new MainWindowViewModel(_coordinator)
            {
                RulesViewModel = _rulesViewModel,
                LiveMixerViewModel = _liveMixerViewModel,
                SettingsViewModel = _settingsViewModel,
                RulesContent = rulesView,
                LiveMixerContent = liveMixerView,
                SettingsContent = settingsView
            };
            _mainWindow = new MainWindow(
                _mainWindowViewModel,
                () => _coordinator.Config.Settings.MinimizeToTrayOnClose);
            _mainWindow.Closed += (_, _) => ExitApplication();
            MainWindow = _mainWindow;

            _trayIconService = new TrayIconService(
                _coordinator,
                ShowMainWindow,
                ExitApplication);

            _singleInstance.StartActivationListener(() => _ = Dispatcher.BeginInvoke(ShowMainWindow));

            var startMinimized = e.Args.Any(arg =>
                string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase));

            if (!startMinimized)
            {
                ShowMainWindow();
            }
        }
        catch
        {
            CleanupServices();
            throw;
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        CleanupServices();
        base.OnExit(e);
    }

    private void OnProfileSwitched(object? sender, ProfileSwitchedEventArgs args)
    {
        if (_coordinator?.Config.Settings.ShowToastNotifications == true)
        {
            _notificationService?.ShowProfileSwitched(args);
        }
    }

    private void ShowMainWindow()
    {
        if (_isExiting)
        {
            return;
        }

        _mainWindow?.RestoreAndActivate();
    }

    private void ExitApplication()
    {
        if (_isExiting)
        {
            return;
        }

        _isExiting = true;

        if (_mainWindow is not null)
        {
            _mainWindow.AllowClose = true;
            _mainWindow.Close();
        }

        CleanupServices();
        Shutdown(0);
    }

    private void CleanupServices()
    {
        if (_cleanedUp)
        {
            return;
        }

        _cleanedUp = true;

        if (_coordinator is not null)
        {
            _coordinator.ProfileSwitched -= OnProfileSwitched;
            _coordinator.Dispose();
            _coordinator = null;
        }

        _mainWindowViewModel?.Dispose();
        _mainWindowViewModel = null;

        _liveMixerViewModel?.Dispose();
        _liveMixerViewModel = null;

        _settingsViewModel?.Dispose();
        _settingsViewModel = null;

        _rulesViewModel = null;

        _trayIconService?.Dispose();
        _trayIconService = null;

        _debounceTimer?.Dispose();
        _debounceTimer = null;

        _foregroundMonitor?.Dispose();
        _foregroundMonitor = null;

        _processMonitor?.Dispose();
        _processMonitor = null;

        _audioBackend?.Dispose();
        _audioBackend = null;

        _singleInstance?.Dispose();
        _singleInstance = null;
    }
}
