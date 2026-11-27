using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using SoundOutputInputChanger.App.ViewModels;
using SoundOutputInputChanger.Core.Models;
using SoundOutputInputChanger.Core.Services;
using WpfButton = System.Windows.Controls.Button;
using WpfCheckBox = System.Windows.Controls.CheckBox;
using WpfDataObject = System.Windows.DataObject;
using WpfDragDrop = System.Windows.DragDrop;
using WpfDragDropEffects = System.Windows.DragDropEffects;
using WpfDragEventArgs = System.Windows.DragEventArgs;
using WpfListBoxItem = System.Windows.Controls.ListBoxItem;
using WpfMouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;
using WpfOpenFileDialog = Microsoft.Win32.OpenFileDialog;
using WpfPoint = System.Windows.Point;
using WpfUserControl = System.Windows.Controls.UserControl;

namespace SoundOutputInputChanger.App.Views;

public partial class RulesView : WpfUserControl
{
    private readonly RulesViewModel _viewModel;
    private WpfPoint _dragStartPoint;
    private AutomationRule? _draggedRule;

    public RulesView(RulesViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        DataContext = _viewModel;
    }

    private void OnRulesListPreviewMouseLeftButtonDown(object sender, WpfMouseButtonEventArgs e)
    {
        _draggedRule = null;

        if (e.OriginalSource is not DependencyObject source)
        {
            return;
        }

        // Allow CheckBox and Button interactions inside items without triggering a drag operation.
        if (FindAncestor<WpfCheckBox>(source) is not null ||
            FindAncestor<WpfButton>(source) is not null)
        {
            return;
        }

        _dragStartPoint = e.GetPosition(null);
        var item = FindAncestor<WpfListBoxItem>(source);
        _draggedRule = item?.DataContext as AutomationRule;
    }

    private void OnRulesListPreviewMouseMove(object sender, WpfMouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _draggedRule is null)
        {
            return;
        }

        var currentPos = e.GetPosition(null);
        var diff = _dragStartPoint - currentPos;

        if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
        {
            var ruleToDrag = _draggedRule;
            _draggedRule = null;
            var dragData = new WpfDataObject(typeof(AutomationRule), ruleToDrag);
            WpfDragDrop.DoDragDrop(RulesListBox, dragData, WpfDragDropEffects.Move);
        }
    }

    private void OnRulesListDragOver(object sender, WpfDragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(AutomationRule))
            ? WpfDragDropEffects.Move
            : WpfDragDropEffects.None;
        e.Handled = true;
    }

    private void OnRulesListDrop(object sender, WpfDragEventArgs e)
    {
        if (!e.Data.GetDataPresent(typeof(AutomationRule)))
        {
            return;
        }

        if (e.Data.GetData(typeof(AutomationRule)) is not AutomationRule droppedRule)
        {
            return;
        }

        var oldIndex = _viewModel.Rules.IndexOf(droppedRule);
        if (oldIndex < 0)
        {
            return;
        }

        var targetItem = e.OriginalSource is DependencyObject source
            ? FindAncestor<WpfListBoxItem>(source)
            : null;
        var targetRule = targetItem?.DataContext as AutomationRule;
        var newIndex = targetRule is not null
            ? _viewModel.Rules.IndexOf(targetRule)
            : _viewModel.Rules.Count - 1;

        if (newIndex >= 0 && newIndex != oldIndex)
        {
            _viewModel.MoveRule(oldIndex, newIndex);
        }

        e.Handled = true;
    }

    private void OnRuleEnabledCheckBoxClick(object sender, RoutedEventArgs e)
    {
        _viewModel.NotifyRuleListChanged();
    }

    private void OnPickRunningAppForRuleClick(object sender, RoutedEventArgs e)
    {
        var picked = ShowRunningAppPicker();
        if (string.IsNullOrEmpty(picked))
        {
            return;
        }

        _viewModel.SelectedRuleTargetExeName = picked;
        if (string.IsNullOrWhiteSpace(_viewModel.SelectedRuleName) ||
            string.Equals(_viewModel.SelectedRuleName, "New Rule", StringComparison.OrdinalIgnoreCase))
        {
            var stem = System.IO.Path.GetFileNameWithoutExtension(picked);
            if (!string.IsNullOrWhiteSpace(stem))
            {
                _viewModel.SelectedRuleName = char.ToUpperInvariant(stem[0]) + stem[1..];
            }
        }
    }

    private void OnBrowseExeForRuleClick(object sender, RoutedEventArgs e)
    {
        var dialog = new WpfOpenFileDialog
        {
            Title = "Select Target Application Executable",
            Filter = "Executable files (*.exe)|*.exe|All files (*.*)|*.*",
            CheckFileExists = true
        };

        var owner = Window.GetWindow(this);
        if (dialog.ShowDialog(owner) == true)
        {
            var normalized = ExeNameNormalizer.Normalize(dialog.FileName);
            if (!string.IsNullOrEmpty(normalized))
            {
                _viewModel.SelectedRuleTargetExeName = normalized;
            }
        }
    }

    private void OnPickRunningAppForRouteClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AppDeviceRouteItemViewModel item })
        {
            var picked = ShowRunningAppPicker();
            if (!string.IsNullOrEmpty(picked))
            {
                item.ExeName = picked;
            }
        }
    }

    private void OnPickRunningAppForVolumeRuleClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AppVolumeRuleItemViewModel item })
        {
            var picked = ShowRunningAppPicker();
            if (!string.IsNullOrEmpty(picked))
            {
                item.ExeName = picked;
            }
        }
    }

    private string? ShowRunningAppPicker()
    {
        var dialog = new RunningAppPickerDialog(_viewModel.RunningAppsProvider)
        {
            Owner = Window.GetWindow(this)
        };

        return dialog.ShowDialog() == true ? dialog.SelectedExeName : null;
    }

    private static T? FindAncestor<T>(DependencyObject current) where T : DependencyObject
    {
        var node = current;
        while (node is not null)
        {
            if (node is T match)
            {
                return match;
            }

            node = VisualTreeHelper.GetParent(node);
        }

        return null;
    }
}

public sealed class TriggerModeDisplayConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return value is TriggerMode mode
            ? mode switch
            {
                TriggerMode.ProcessRunning => "Process Running",
                TriggerMode.ForegroundWindow => "Foreground Window",
                TriggerMode.ActiveAudioSession => "Active Audio / Mic",
                _ => mode.ToString()
            }
            : string.Empty;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}

public sealed class RuleProfileNameConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length >= 2 &&
            values[0] is Guid profileId &&
            values[1] is IEnumerable<AudioProfile> profiles)
        {
            var match = profiles.FirstOrDefault(p => p.Id == profileId);
            if (match is not null)
            {
                return match.Name;
            }
        }

        return "Unassigned";
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
