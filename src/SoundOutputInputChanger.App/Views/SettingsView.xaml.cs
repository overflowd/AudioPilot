using SoundOutputInputChanger.App.ViewModels;
using WpfUserControl = System.Windows.Controls.UserControl;

namespace SoundOutputInputChanger.App.Views;

public partial class SettingsView : WpfUserControl
{
    public SettingsView(SettingsViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        DataContext = viewModel;
    }
}
