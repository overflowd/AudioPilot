using System.Collections.ObjectModel;
using SoundOutputInputChanger.Audio.Services;
using SoundOutputInputChanger.Core.Services;

namespace SoundOutputInputChanger.App.ViewModels;

public sealed class RunningAppPickerViewModel : ObservableObject
{
    private readonly Func<IReadOnlyList<ProcessMetadata>> _runningAppsProvider;
    private IReadOnlyList<ProcessMetadata> _allApps = [];
    private string _searchText = string.Empty;
    private ProcessMetadata? _selectedApp;
    private string? _selectedExeName;

    public RunningAppPickerViewModel(Func<IReadOnlyList<ProcessMetadata>> runningAppsProvider)
    {
        _runningAppsProvider = runningAppsProvider ?? throw new ArgumentNullException(nameof(runningAppsProvider));
        RefreshCommand = new RelayCommand(Refresh);
        Refresh();
    }

    public ObservableCollection<ProcessMetadata> FilteredApps { get; } = [];

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                ApplyFilter();
            }
        }
    }

    public ProcessMetadata? SelectedApp
    {
        get => _selectedApp;
        set
        {
            if (SetProperty(ref _selectedApp, value))
            {
                OnPropertyChanged(nameof(CanSelect));
            }
        }
    }

    public bool CanSelect => SelectedApp is not null && !string.IsNullOrWhiteSpace(SelectedApp.ExeName);

    public string? SelectedExeName
    {
        get => _selectedExeName;
        private set => SetProperty(ref _selectedExeName, value);
    }

    public bool HasFilteredApps => FilteredApps.Count > 0;

    public string StatusText => FilteredApps.Count switch
    {
        0 => "No matching visible running apps found. You can also browse for any .exe file.",
        1 => "1 running app found.",
        _ => $"{FilteredApps.Count} running apps found."
    };

    public RelayCommand RefreshCommand { get; }

    public void Refresh()
    {
        try
        {
            _allApps = _runningAppsProvider() ?? [];
        }
        catch
        {
            _allApps = [];
        }

        ApplyFilter();
    }

    public bool ConfirmSelection()
    {
        if (SelectedApp is null)
        {
            return false;
        }

        var normalized = ExeNameNormalizer.Normalize(SelectedApp.ExeName);
        if (string.IsNullOrEmpty(normalized))
        {
            return false;
        }

        SelectedExeName = normalized;
        return true;
    }

    public bool SetBrowsedFilePath(string? filePath)
    {
        var normalized = ExeNameNormalizer.Normalize(filePath);
        if (string.IsNullOrEmpty(normalized))
        {
            return false;
        }

        SelectedExeName = normalized;
        return true;
    }

    private void ApplyFilter()
    {
        var previousExe = SelectedApp?.ExeName;
        var query = SearchText.Trim();

        FilteredApps.Clear();

        foreach (var app in _allApps)
        {
            if (string.IsNullOrEmpty(query) ||
                app.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                app.ExeName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(app.FullPath) && app.FullPath.Contains(query, StringComparison.OrdinalIgnoreCase)))
            {
                FilteredApps.Add(app);
            }
        }

        SelectedApp = !string.IsNullOrEmpty(previousExe)
            ? FilteredApps.FirstOrDefault(a => string.Equals(a.ExeName, previousExe, StringComparison.OrdinalIgnoreCase))
            : FilteredApps.FirstOrDefault();

        OnPropertyChanged(nameof(HasFilteredApps));
        OnPropertyChanged(nameof(StatusText));
    }
}
