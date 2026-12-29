#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views;

// Exercise the production x:Load path, not the eager constructor used for detached card previews.
internal static class DevicePanelCacheQa
{
    internal static void CheckEditor(FrameworkElement host, FrameworkElement? editor) =>
        Require((host.Visibility == Visibility.Visible) == (editor is not null),
            $"{host.Name} on entry: visibility={host.Visibility}, editor={editor?.Name ?? "not loaded"}.");

    internal static async Task VerifyAsync(StackPanel parent)
    {
        var page = new DevicesPage(null) { DataContext = null, Height = 600 };
        var mouse = new DpiStagesQaFixture(0x00A6);
        await using var ble = new RazerBleDeviceViewModel.DpiStagesQaFixture();
        try
        {
            await mouse.OpenAsync();
            await ble.OpenAsync();
            parent.Children.Add(page);
            var (hid, sections, cache) = page.OpenPanelQa("razer-hid");
            sections.SetContext("qa-hid");
            Require(cache.Loaded("HidDpiAutoApply") is null, "Found controls before the device arrived.");
            hid.DataContext = mouse.Vm;
            await LayoutAsync();
            var stages = cache.Loaded("HidDpiStagesAutoApply");
            Require(sections.Selected == "DeviceGroupDpi" && stages is { ActualHeight: > 0 } && stages.DataContext == mouse.Vm &&
                cache.Loaded("HidKeyEditor") is null && cache.Loaded("RazerHidLightingSettingsGroup") is null &&
                cache.Loaded("HidPeripheralFirmwarePanel") is null, "HID cold load, capabilities or late binding.");
            sections.Select("DeviceGroupKeys");
            Require(sections.Selected != "DeviceGroupKeys", "Unsupported mapping became selectable.");
            hid.Visibility = Visibility.Collapsed;
            var (keys, keyboardSections, _) = page.OpenPanelQa("keyboard");
            var keyboard = RazerKeyboardViewModel.CreateAutoApplyPreview();
            keys.DataContext = keyboard;
            keyboardSections.SetContext("qa-keyboard");
            await LayoutAsync();
            Require(cache.Loaded("KeyboardPolling") is { ActualHeight: > 0 } && cache.Loaded("KeyboardLighting") is null,
                "Keyboard eagerly created lighting or omitted polling.");
            Require(cache.Loaded("KeyboardKeyEditor") is StackPanel editor &&
                editor.Children.OfType<RazerMappingView>().Single().DataContext == keyboard.Mapping,
                "Keyboard mapping was not bound before eviction.");
            keyboardSections.Select("DeviceGroupLighting");
            await LayoutAsync();
            var lights = cache.Loaded("KeyboardLighting");
            Require(lights is { ActualHeight: > 0 } && lights.DataContext == keyboard, "Keyboard lighting unavailable.");
            keyboard.SelectedLightingEffectIndex = 2;
            keyboardSections.Select("DeviceGroupKeys");
            cache.Trim(Environment.TickCount64);
            Require(cache.Loaded("HidDpiStagesAutoApply") == stages && cache.Loaded("KeyboardLighting") == lights,
                "Short navigation discarded a warm control.");
            keyboardSections.Select("DeviceGroupLighting");
            Require(cache.Loaded("KeyboardLighting") == lights && keyboard.SelectedLightingEffectIndex == 2,
                "Lighting draft was lost.");
            page.IsEnabled = false; // The shell locks the page for the duration of an async selection.
            cache.Trim(Environment.TickCount64 + DevicePanelCache.IdleMilliseconds);
            Require(cache.Loaded("HidDpiStagesAutoApply") == stages, "Trim ran during a device switch.");
            page.IsEnabled = true;
            cache.Trim(Environment.TickCount64 + DevicePanelCache.IdleMilliseconds);
            Require(cache.Loaded("HidDpiStagesAutoApply") is null && cache.Loaded("KeyboardPolling") is null &&
                cache.Loaded("KeyboardKeyEditor") is null && cache.Loaded("KeyboardLighting") == lights,
                "Idle trim evicted the wrong card.");
            keys.Visibility = Visibility.Collapsed;
            hid.Visibility = Visibility.Visible;
            sections.SetContext("qa-hid");
            await LayoutAsync();
            var reopened = cache.Loaded("HidDpiStagesAutoApply");
            Require(reopened is StackPanel { ActualHeight: > 0 } group && reopened != stages && reopened.DataContext == mouse.Vm &&
                group.Children.OfType<DevicePanels.MouseDpiStagesPanel>().Single().DataContext == mouse.Vm &&
                mouse.Transport.Writes == 0, "Expired HID controls failed to rebind without writing.");
            hid.Visibility = Visibility.Collapsed;
            var (radio, radioSections, _) = page.OpenPanelQa("ble");
            radio.DataContext = ble.Vm;
            radioSections.SetContext("qa-ble");
            await LayoutAsync();
            Require(cache.Loaded("BleDpiStagesAutoApply") is { ActualHeight: > 0 } && cache.Loaded("BleLightingInputs") is null &&
                ble.Transport.Writes == 0, "BLE stage table load or unexpected write.");
            cache.Trim(Environment.TickCount64 + DevicePanelCache.IdleMilliseconds);
            Require(cache.Loaded("KeyboardLighting") is null, "Inactive keyboard controls remained resident.");
            radio.Visibility = Visibility.Collapsed;
            keys.Visibility = Visibility.Visible;
            keyboardSections.SetContext("qa-keyboard");
            await LayoutAsync();
            Require(keyboardSections.Selected == "DeviceGroupLighting" &&
                cache.Loaded("KeyboardLighting") is { ActualHeight: > 0 } resumed && resumed != lights &&
                resumed.DataContext == keyboard && keyboard.SelectedLightingEffectIndex == 2,
                "Recreating a keyboard editor lost the selected tab or view-model draft.");
        }
        finally
        {
            page.Shutdown();
            parent.Children.Remove(page);
            parent.UpdateLayout();
            await Task.Yield();
            if (mouse.Vm is not null) await mouse.Vm.DisposeAsync();
        }

        async Task LayoutAsync()
        {
            page.UpdateLayout();
            await Task.Yield();
            page.UpdateLayout();
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Device panel QA: " + message);
    }
}
#endif
