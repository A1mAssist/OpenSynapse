using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage : UserControl
{
    private RazerCoolingPadViewModel? _coolingPadPresetSource;

    private void CoolingPadPanelLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel) return;
        SyncCoolingPadPresetButtons();
        if (_coolingPadPresetSource == viewModel.CoolingPad) return;
        CoolingPadPanelUnloaded(sender, e);
        _coolingPadPresetSource = viewModel.CoolingPad;
        _coolingPadPresetSource.PropertyChanged += CoolingPadPresetSelectionChanged;
    }

    private void CoolingPadPanelUnloaded(object sender, RoutedEventArgs e)
    {
        if (_coolingPadPresetSource is null) return;
        _coolingPadPresetSource.PropertyChanged -= CoolingPadPresetSelectionChanged;
        _coolingPadPresetSource = null;
    }

    private async void CoolingPadRefreshClick(object sender, RoutedEventArgs e)
    {
        await ViewModel.CoolingPad.RefreshWithFanDiagnosticsAsync(Lifetime);
        if (!ViewModel.CoolingPad.IsConnected)
        {
            SelectDevice("none");
        }
    }

    private async void CoolingPadApplyClick(object sender, RoutedEventArgs e)
    {
        var pad = ViewModel.CoolingPad;
        var lifetime = Lifetime;
        try
        {
            if (pad.SelectedFanControlIndex == 1) await pad.ApplyCurveAsync(lifetime);
            else if (pad.CanApplyFixedMode) await pad.ApplyFixedModeAsync(lifetime);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }

    private async void CoolingPadPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: not null } element &&
            int.TryParse(element.Tag.ToString(), out var index))
        {
            await ViewModel.CoolingPad.SelectFixedPresetAsync(index, Lifetime);
            SyncCoolingPadPresetButtons();
        }
    }

    private void CoolingPadPresetSelectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RazerCoolingPadViewModel.SelectedFixedModeIndex)
            or nameof(RazerCoolingPadViewModel.IsFixedLowSelected)
            or nameof(RazerCoolingPadViewModel.IsFixedMidSelected)
            or nameof(RazerCoolingPadViewModel.IsFixedHighSelected))
        {
            SyncCoolingPadPresetButtons();
        }
    }

    private void SyncCoolingPadPresetButtons()
    {
        if (DataContext is not MainViewModel viewModel) return;
        var pad = viewModel.CoolingPad;
        CoolingPadLowButton.IsChecked = pad.IsFixedLowSelected;
        CoolingPadMidButton.IsChecked = pad.IsFixedMidSelected;
        CoolingPadHighButton.IsChecked = pad.IsFixedHighSelected;
    }

}
