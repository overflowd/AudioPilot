using System.ComponentModel;
using System.Windows;
using SoundOutputInputChanger.App.ViewModels;

namespace SoundOutputInputChanger.App.Views;

public partial class MainWindow : Window
{
    private readonly Func<bool> _shouldMinimizeToTrayOnClose;

    public MainWindow(
        MainWindowViewModel viewModel,
        Func<bool> shouldMinimizeToTrayOnClose)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(shouldMinimizeToTrayOnClose);

        _shouldMinimizeToTrayOnClose = shouldMinimizeToTrayOnClose;

        InitializeComponent();
        DataContext = viewModel;
    }

    public bool AllowClose { get; set; }

    public void RestoreAndActivate()
    {
        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose && _shouldMinimizeToTrayOnClose())
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnClosing(e);
    }
}
