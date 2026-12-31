using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage : UserControl
{
    private void InitializeKeyboardAutoApply(string name)
    {
        switch (name)
        {
            case nameof(KeyboardCapsLock):
            case nameof(HidCapsLock):
                (name == nameof(HidCapsLock) ? HidCapsLock : KeyboardCapsLock).Attach(_mouseApplyQueue,
                    () => (DataContext as MainViewModel)?.CapsLockLights, () => Host?.LifetimeToken ?? default);
                break;
            case nameof(KeyboardGameModeAutoApply):
                AttachKeyboard(KeyboardGameModeAutoApply.MainEditor, device => device.PrepareGameModeAutoApply(Lifetime));
                AttachKeyboard(KeyboardGameModeAutoApply.OptionsEditor, device => device.PrepareGameModeOptionsAutoApply(Lifetime));
                break;
            case nameof(KeyboardPolling): AttachKeyboard(KeyboardPollingAutoApply, device => device.PreparePollingAutoApply(Lifetime)); break;
            case nameof(KeyboardLighting):
                AttachKeyboard(KeyboardBrightnessAutoApply, device => device.PrepareBrightnessAutoApply(Lifetime));
                InitializePresetLighting("keyboard");
                break;
            case nameof(KeyboardModTapAutoApply): AttachKeyboard(KeyboardModTapAutoApply, device => device.PrepareModTapAutoApply(Lifetime)); break;
            case nameof(KeyboardPresetProfiles):
                KeyboardPresetProfiles.GetLifetime = () => Lifetime;
                ObserveTriggerEditor(KeyboardPresetProfiles);
                break;
            case nameof(KeyboardDeadZone):
                AutomationProperties.SetLabeledBy(KeyboardDeadZoneSelector, KeyboardDeadZoneLabel);
                KeyboardDeadZoneSelector.SelectionRequested += async (sender, index) =>
                {
                    if (sender is Controls.SegmentedControl { DataContext: KeyboardAnalogViewModel analog })
                        await analog.ApplyDeadZoneAsync(index, Lifetime);
                };
                ObserveTriggerEditor(KeyboardDeadZone);
                break;
            case nameof(KeyboardOled) when Host is not null: KeyboardOledContentPanel.InitializePicker = Host.InitializePicker; break;
            case nameof(KeyboardKeyEditor):
                KeyboardMapping.AttachTriggers(KeyboardTriggers);
                ObserveTriggerEditor(KeyboardTriggers);
                break;
            case nameof(HidKeyEditor):
                HidMapping.AttachTriggers(HidTriggers, HidTriggers.Diagram);
                ObserveTriggerEditor(HidTriggers);
                break;
            case nameof(HidGameModeAutoApply): AttachHid(HidGameModeAutoApply, device => device.PrepareGameModeAutoApply(Lifetime)); break;
            case nameof(HidModTapAutoApply): AttachHid(HidModTapAutoApply, device => device.PrepareModTapAutoApply(Lifetime)); break;
            case nameof(HidKnobAutoApply): AttachHid(HidKnobAutoApply, device => device.PrepareKnobAutoApply(Lifetime)); break;
            case nameof(HidOledAutoApply): AttachHid(HidOledAutoApply, device => device.PrepareOledAutoApply(Lifetime)); break;
            case nameof(HidProfileDebounceAutoApply): AttachHid(HidProfileDebounceAutoApply, device => device.PrepareProfileDebounceAutoApply(Lifetime)); break;
            case nameof(HidKeyswitch): AttachHid(HidKeyswitchAutoApply, device => device.PrepareKeyswitchAutoApply(Lifetime)); break;
            case nameof(BleSmartIlluminationAutoApply): AttachBleKeyboard(BleSmartIlluminationAutoApply, device => device.PrepareSmartIlluminationAutoApply(Lifetime)); break;
            case nameof(BleKeysAutoApply): AttachBleKeyboard(BleKeysAutoApply, device => device.PrepareKeysAutoApply(Lifetime)); break;
        }
    }

    private void AttachKeyboard(StackPanel group, Func<RazerKeyboardViewModel, Func<Task<string?>>?> prepare) =>
        SettingAutoApply.Attach(group, _mouseApplyQueue, () => (group.DataContext as RazerKeyboardViewModel)?.KeyboardAutoApplyContext,
            () => group.DataContext is RazerKeyboardViewModel device ? prepare(device) : null);

    private void AttachBleKeyboard(StackPanel group, Func<RazerBleDeviceViewModel, Func<Task<string?>>?> prepare) =>
        SettingAutoApply.Attach(group, _mouseApplyQueue, () => (group.DataContext as RazerBleDeviceViewModel)?.KeyboardAutoApplyContext,
            () => group.DataContext is RazerBleDeviceViewModel device ? prepare(device) : null);
}
