using SoundOutputInputChanger.App.ViewModels;
using WpfUserControl = System.Windows.Controls.UserControl;

namespace SoundOutputInputChanger.App.Views;

public partial class LiveMixerView : WpfUserControl
{
    public LiveMixerView(LiveMixerViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        DataContext = viewModel;
    }
}
