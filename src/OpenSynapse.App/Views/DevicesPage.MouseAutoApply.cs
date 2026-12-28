using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.Controls;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage : UserControl
{
    private readonly SettingApplyQueue _mouseApplyQueue = new();
    private SettingAutoApply _hidDpiStagesApply = null!;
    private SettingAutoApply _bleDpiStagesApply = null!;

    private void InitializeCardAutoApply(string name)
    {
        switch (name)
        {
            case nameof(HidPolling): AttachHid(HidPollingAutoApply, device => device.PreparePollingAutoApply(Lifetime)); break;
            case nameof(HidDpiAutoApply): AttachHid(HidDpiAutoApply, device => device.PrepareDpiAutoApply(Lifetime)); break;
            case nameof(HidDpiStagesAutoApply):
                _hidDpiStagesApply = AttachHid(HidDpiStagesAutoApply, device => device.PrepareDpiStagesAutoApply(Lifetime));
                ObserveTriggerEditor(HidDpiStagesAutoApply);
                break;
            case nameof(HidDynamicSensitivityAutoApply): AttachHid(HidDynamicSensitivityAutoApply, device => device.PrepareDynamicSensitivityAutoApply(Lifetime)); break;
            case nameof(HidPower): InitializeHidPower(); break;
            case nameof(BlePolling): AttachBle(BlePollingAutoApply, device => device.PreparePollingAutoApply(Lifetime)); break;
            case nameof(BleDpi):
                AttachBle(BleDpiAutoApply, device => device.PrepareDpiAutoApply(Lifetime));
                ObserveTriggerEditor(BleDpiAutoApply);
                break;
            case nameof(BleDpiStagesAutoApply):
                _bleDpiStagesApply = AttachBle(BleDpiStagesAutoApply, device => device.PrepareDpiStagesAutoApply(Lifetime));
                ObserveTriggerEditor(BleDpiStagesAutoApply);
                break;
            case nameof(BlePower):
                AttachBle(BlePowerAutoApply, device => device.PreparePowerAutoApply(Lifetime));
                AttachBle(BlePowerPlanAutoApply, device => device.PreparePowerPlanAutoApply(Lifetime));
                break;
            case nameof(BleBatteryChemistryAutoApply): AttachBle(BleBatteryChemistryAutoApply, device => device.PrepareBatteryChemistryAutoApply(Lifetime)); break;
            default: InitializeKeyboardAutoApply(name); break;
        }
    }

    private void InitializeHidPower()
    {
        AttachHid(HidIdleAutoApply, device => device.PrepareIdleAutoApply(Lifetime));
        AttachHid(HidLowBatteryAutoApply, device => device.PrepareLowBatteryAutoApply(Lifetime));
        AttachHid(HidAutoSleepAutoApply, device => device.PrepareAutoSleepAutoApply(Lifetime));
        AttachHid(HidChargeLimiterAutoApply, device => device.PrepareChargeLimiterAutoApply(Lifetime));
        AttachHid(HidTimeToDimAutoApply, device => device.PrepareTimeToDimAutoApply(Lifetime));
        AttachHid(HidIndicatorAutoApply, device => device.PrepareIndicatorAutoApply(Lifetime));
        AttachHid(HidIndicatorV2AutoApply, device => device.PrepareIndicatorV2AutoApply(Lifetime));
        AttachHid(HidBatteryChemistryAutoApply, device => device.PrepareBatteryChemistryAutoApply(Lifetime));
    }

    private SettingAutoApply AttachHid(StackPanel group, Func<RazerHidDeviceViewModel, Func<Task<string?>>?> prepare) =>
        SettingAutoApply.Attach(group, _mouseApplyQueue, () => (group.DataContext as RazerHidDeviceViewModel)?.KeyboardAutoApplyContext,
            () => group.DataContext is RazerHidDeviceViewModel device ? prepare(device) : null);

    private SettingAutoApply AttachBle(StackPanel group, Func<RazerBleDeviceViewModel, Func<Task<string?>>?> prepare) =>
        SettingAutoApply.Attach(group, _mouseApplyQueue, () => group.DataContext as RazerBleDeviceViewModel,
            () => group.DataContext is RazerBleDeviceViewModel device ? prepare(device) : null);

    private void RazerHidAddDpiStageClick(object sender, RoutedEventArgs e)
    {
        if (DpiDeviceContext<RazerHidDeviceViewModel>(sender)?.AddDpiStage() == true)
            _hidDpiStagesApply.CommitEdit();
    }

    private void RazerHidRemoveDpiStageClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: RazerHidDpiStageRowViewModel row } &&
            DpiDeviceContext<RazerHidDeviceViewModel>(sender)?.RemoveDpiStage(row) == true)
            _hidDpiStagesApply.CommitEdit();
    }

    private void BleAddDpiStageClick(object sender, RoutedEventArgs e)
    {
        if (DpiDeviceContext<RazerBleDeviceViewModel>(sender)?.AddDpiStage() == true)
            _bleDpiStagesApply.CommitEdit();
    }

    private void BleRemoveDpiStageClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: RazerBleDpiStageRowViewModel row } &&
            DpiDeviceContext<RazerBleDeviceViewModel>(sender)?.RemoveDpiStage(row) == true)
            _bleDpiStagesApply.CommitEdit();
    }

    private void BleSwitchDpiStageClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: RazerBleDpiStageRowViewModel row } ||
            DpiDeviceContext<RazerBleDeviceViewModel>(sender) is not { CanToggleDpiStages: true } device ||
            !device.DpiStages.Contains(row)) return;
        device.ActiveDpiStage = row.Index;
        _bleDpiStagesApply.CommitEdit();
    }

    private static T? DpiDeviceContext<T>(object sender) where T : class
    {
        for (var current = sender as DependencyObject; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is FrameworkElement { DataContext: T device }) return device;
        return null;
    }

    private async void DynamicSensitivityReloadClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if ((sender as Microsoft.UI.Xaml.FrameworkElement)?.DataContext is RazerHidDeviceViewModel device)
            await device.ReloadDynamicSensitivityAsync(Host?.LifetimeToken ?? default);
    }

    private async void DynamicSensitivityCurveCommitted(object? sender, EventArgs e)
    {
        if (sender is not DynamicSensitivityCurveEditor editor ||
            editor.DataContext is not RazerHidDeviceViewModel device ||
            editor.WorkingCurve is not { } curve)
            return;
        device.UpdateDynamicSensitivityCurve(curve, editor.WorkingAnchors);
        await device.ApplyDynamicSensitivityCurveAsync(Host?.LifetimeToken ?? default);
    }
}
