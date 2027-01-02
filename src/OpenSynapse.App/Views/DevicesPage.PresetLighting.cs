using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private PresetLightingEdit<RazerHidDeviceViewModel> _hidEffect = null!;
    private PresetLightingEdit<RazerHidKrakenViewModel> _krakenEffect = null!;
    private PresetLightingEdit<MainViewModel> _bladeEffect = null!;

    private void InitializePresetLighting(string route)
    {
        var queue = _mouseApplyQueue;
        MainViewModel? Model() => DataContext as MainViewModel;
        Task Suspend(object _) => SuspendStudioLightingAsync();
        object HidScope(RazerHidDeviceViewModel device) =>
            (_deviceSelectionRevision, device.KeyboardAutoApplyContext, device.SelectedLightingZone, device.LightingPowerProfileIndex);
        RazerHidDeviceViewModel? Hid() => SelectedRazerHidDevice;
        switch (route)
        {
            case "razer-hid":
                Task PrepareHidEffect(RazerHidDeviceViewModel device) =>
                    device.LightingEnabled && device.CanSaveLighting && device.IsLightingPowerProfileActive && !device.AwaitingChromaImport
                        ? SuspendStudioLightingAsync() : Task.CompletedTask;

                _hidEffect = new PresetLightingEdit<RazerHidDeviceViewModel>(queue, Hid,
                    device => !device.AwaitingChromaImport && device.CanSaveLighting ? device.ApplyLightingAsync(Lifetime) : Task.CompletedTask,
                    PrepareHidEffect, HidScope)
                    .Bind(HidLightingEffect, HidLightingRenderMode, HidLightingDockMode, HidLightingParameters);
                new PresetLightingEdit<RazerHidDeviceViewModel>(queue, Hid, device =>
                {
                    device.Brightness = (byte)Math.Round(HidLightingBrightness.Value);
                    return device.LightingEnabled ? device.ApplyBrightnessAsync(Lifetime) : device.ApplyLightingAsync(Lifetime);
                }, scope: HidScope).Bind(HidLightingBrightness);
                new PresetLightingEdit<RazerHidDeviceViewModel>(queue, Hid,
                    device => device.LightingEnabled ? device.ApplyLedStateAsync(Lifetime) : device.ApplyLightingAsync(Lifetime),
                    PrepareHidEffect, HidScope).Bind(HidLightingLedState);
                break;
            case "wrist-rest":
                new PresetLightingEdit<RazerHidDeviceViewModel>(queue, Hid,
                    device => device.CanApplyWristRest ? device.ApplyWristRestAsync(Lifetime) : Task.CompletedTask,
                    Suspend, HidScope).Bind(HidWristRestInputs);
                break;
            case "blade":
                _bladeEffect = new PresetLightingEdit<MainViewModel>(queue, Model,
                    vm => vm.Blade.ApplySelectedLightingEffectAsync(Lifetime),
                    vm => vm.Blade.CanTakeOverLighting ? SuspendStudioLightingAsync() : Task.CompletedTask,
                    vm => (_deviceSelectionRevision, vm.Blade.LightingAutoApplyContext))
                    .Bind(LightingEffectCombo, LightingRenderModeCombo, WaveDirectionCombo, ReactiveSpeedCombo,
                        StarlightSpeedCombo, StarlightColorModeCombo, AnimationSpeedCombo);
                break;
            case "kraken":
                _krakenEffect = new PresetLightingEdit<RazerHidKrakenViewModel>(queue, () => SelectedRazerHidKraken,
                    device => device.ApplyAsync(Lifetime), Suspend, _ => _deviceSelectionRevision).Bind(KrakenLightingInputs);
                break;
            case "keyboard":
                new PresetLightingEdit<RazerKeyboardViewModel>(queue, () => Model()?.Accessories.SelectedKeyboard,
                    device => device.ApplyLightingAsync(Lifetime), Suspend, device => (_deviceSelectionRevision, device.KeyboardAutoApplyContext))
                    .Bind(KeyboardLightingEffect, KeyboardPrimaryColor, KeyboardSecondaryColor);
                break;
            case "ble":
                new PresetLightingEdit<RazerBleDeviceViewModel>(queue, () => Model()?.SelectedBle,
                    device => device.ApplyLightingAsync(Lifetime), Suspend, device => (_deviceSelectionRevision, device.KeyboardAutoApplyContext))
                    .Bind(BleLightingInputs);
                break;
            case "coolingpad":
                new PresetLightingEdit<RazerCoolingPadViewModel>(queue, () => Model()?.CoolingPad,
                    device => device.ApplyLightingAsync(Lifetime), Suspend,
                    device => (_deviceSelectionRevision, device.LightingAutoApplyContext)).Bind(CoolingPadLightingInputs);
                break;
            case "gamepad":
                new PresetLightingEdit<RazerGamepadViewModel>(queue, () => Model()?.Accessories.SelectedGamepad,
                    device => device.ApplyLightingAsync(Lifetime), _ => { StopGamepadCalibration(); return SuspendStudioLightingAsync(); },
                    device => (_deviceSelectionRevision, device.SelectedLightingRegionIndex))
                    .Bind(GamepadLightingEffect, GamepadLightingColor, GamepadLightingSpeed, GamepadLightingBrightness);
                break;
            case "chroma":
                new PresetLightingEdit<RazerChromaViewModel>(queue, () => Model()?.Accessories.SelectedChroma,
                    device => device.ApplyEffectAsync(Lifetime),
                    device => device.CanTakeOverLighting ? Suspend(device) : Task.CompletedTask,
                    device => (_deviceSelectionRevision, device.LightingAutoApplyContext))
                    .Bind(ChromaLightingEffect, ChromaPrimaryColor, ChromaSecondaryColor);
                new PresetLightingEdit<RazerChromaViewModel>(queue, () => Model()?.Accessories.SelectedChroma,
                    device => device.ApplyBrightnessAsync(Lifetime), scope: device => (_deviceSelectionRevision, device.LightingAutoApplyContext)).Bind(ChromaLightingBrightness);
                break;
            case "awbleheadset":
                new PresetLightingEdit<RazerAwBleHeadsetViewModel>(queue, () => Model()?.SelectedAwBleHeadset,
                    device => device.ApplyChromaEffectAsync(Lifetime), scope: _ => _deviceSelectionRevision).Bind(AwChromaInputs);
                new PresetLightingEdit<RazerAwBleHeadsetViewModel>(queue, () => Model()?.SelectedAwBleHeadset,
                    device => device.ApplyChromaBrightnessAsync(Lifetime), scope: _ => _deviceSelectionRevision).Bind(AwChromaBrightness);
                break;
        }
    }
}
