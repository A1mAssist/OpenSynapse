using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage : UserControl
{
    private void InitializeKeyboardAutoApply()
    {
        foreach (var picker in new[] { KeyboardCapsLock, HidCapsLock })
            picker.Attach(_mouseApplyQueue, () => (DataContext as MainViewModel)?.CapsLockLights,
                () => Host?.LifetimeToken ?? default);
        AttachKeyboard(KeyboardGameModeAutoApply, device => device.PrepareGameModeAutoApply(Lifetime));
        AttachKeyboard(KeyboardGameModeOptionsAutoApply, device => device.PrepareGameModeOptionsAutoApply(Lifetime));
        AttachKeyboard(KeyboardPollingAutoApply, device => device.PreparePollingAutoApply(Lifetime));
        AttachKeyboard(KeyboardBrightnessAutoApply, device => device.PrepareBrightnessAutoApply(Lifetime));
        AttachKeyboard(KeyboardModTapAutoApply, device => device.PrepareModTapAutoApply(Lifetime));
        AttachHidKeyboard(HidGameModeAutoApply, device => device.PrepareGameModeAutoApply(Lifetime));
        AttachHidKeyboard(HidModTapAutoApply, device => device.PrepareModTapAutoApply(Lifetime));
        AttachHidKeyboard(HidKnobAutoApply, device => device.PrepareKnobAutoApply(Lifetime));
        AttachHidKeyboard(HidOledAutoApply, device => device.PrepareOledAutoApply(Lifetime));
        AttachHidKeyboard(HidProfileDebounceAutoApply, device => device.PrepareProfileDebounceAutoApply(Lifetime));
        AttachHidKeyboard(HidKeyswitchAutoApply, device => device.PrepareKeyswitchAutoApply(Lifetime));
        HidMapping.AttachTriggers(HidTriggers, HidTriggers.Diagram);
        KeyboardMapping.AttachTriggers(KeyboardTriggers, KeyboardTriggers.Diagram);
        AttachBleKeyboard(BleSmartIlluminationAutoApply, device => device.PrepareSmartIlluminationAutoApply(Lifetime));
        AttachBleKeyboard(BleKeysAutoApply, device => device.PrepareKeysAutoApply(Lifetime));
    }

    private void AttachKeyboard(StackPanel group, Func<RazerKeyboardViewModel, Func<Task<string?>>?> prepare) =>
        SettingAutoApply.Attach(group, _mouseApplyQueue, () => (group.DataContext as RazerKeyboardViewModel)?.KeyboardAutoApplyContext,
            () => group.DataContext is RazerKeyboardViewModel device ? prepare(device) : null);

    private void AttachHidKeyboard(StackPanel group, Func<RazerHidDeviceViewModel, Func<Task<string?>>?> prepare) =>
        SettingAutoApply.Attach(group, _mouseApplyQueue, () => (group.DataContext as RazerHidDeviceViewModel)?.KeyboardAutoApplyContext,
            () => group.DataContext is RazerHidDeviceViewModel device ? prepare(device) : null);

    private void AttachBleKeyboard(StackPanel group, Func<RazerBleDeviceViewModel, Func<Task<string?>>?> prepare) =>
        SettingAutoApply.Attach(group, _mouseApplyQueue, () => (group.DataContext as RazerBleDeviceViewModel)?.KeyboardAutoApplyContext,
            () => group.DataContext is RazerBleDeviceViewModel device ? prepare(device) : null);
}
