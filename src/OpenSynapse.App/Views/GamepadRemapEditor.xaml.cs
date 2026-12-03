using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views;

public sealed partial class GamepadRemapEditor : UserControl
{
    public GamepadRemapEditor() => InitializeComponent();

    private void MappingContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            args.ItemContainer.ClearValue(AutomationProperties.NameProperty);
            args.ItemContainer.ClearValue(AutomationProperties.AutomationIdProperty);
        }
        else if (args.Item is AnalogJoystickKeyViewModel row)
        {
            AutomationProperties.SetName(args.ItemContainer, row.Label);
            AutomationProperties.SetAutomationId(args.ItemContainer, $"AnalogJoystickKey{row.KeyId}");
        }
    }

    private void RowAssignmentGotFocus(object sender, RoutedEventArgs e)
    {
        if (DataContext is RazerHidDeviceViewModel viewModel &&
            sender is FrameworkElement { DataContext: AnalogJoystickKeyViewModel row })
        {
            viewModel.SelectedAnalogJoystickRow = row;
        }
    }

    private void WasdPresetClick(object sender, RoutedEventArgs e) =>
        (DataContext as RazerHidDeviceViewModel)?.ApplyAnalogJoystickWasdPreset();

    private void TriggerPresetClick(object sender, RoutedEventArgs e) =>
        (DataContext as RazerHidDeviceViewModel)?.ApplyAnalogJoystickTriggerPreset();

    private void ResetPresetClick(object sender, RoutedEventArgs e) =>
        (DataContext as RazerHidDeviceViewModel)?.ResetAnalogJoystickEdits();

    private async void ApplyClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not RazerHidDeviceViewModel viewModel)
        {
            return;
        }

        await viewModel.ApplyAnalogJoystickAsync();
    }
}
