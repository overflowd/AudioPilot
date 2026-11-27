using System.Windows;
using System.Windows.Input;
using SoundOutputInputChanger.App.ViewModels;
using SoundOutputInputChanger.Audio.Services;
using WpfOpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace SoundOutputInputChanger.App.Views;

public partial class RunningAppPickerDialog : Window
{
    private readonly RunningAppPickerViewModel _viewModel;

    public RunningAppPickerDialog(Func<IReadOnlyList<ProcessMetadata>> runningAppsProvider)
    {
        ArgumentNullException.ThrowIfNull(runningAppsProvider);

        _viewModel = new RunningAppPickerViewModel(runningAppsProvider);
        InitializeComponent();
        DataContext = _viewModel;
        Loaded += (_, _) => SearchTextBox.Focus();
    }

    public string? SelectedExeName => _viewModel.SelectedExeName;

    private void OnSelectClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.ConfirmSelection())
        {
            DialogResult = true;
            Close();
        }
    }

    private void OnAppsListMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.ConfirmSelection())
        {
            DialogResult = true;
            Close();
        }
    }

    private void OnBrowseExeClick(object sender, RoutedEventArgs e)
    {
        var dialog = new WpfOpenFileDialog
        {
            Title = "Select Application Executable",
            Filter = "Executable files (*.exe)|*.exe|All files (*.*)|*.*",
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) == true &&
            _viewModel.SetBrowsedFilePath(dialog.FileName))
        {
            DialogResult = true;
            Close();
        }
    }
}
