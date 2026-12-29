using OpenSynapse.Core.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class MainViewModel
{
    // Data source for HomeDevices; DevicesPage no longer renders an inline selector.
    private void RefreshDeviceSelectorItems()
    {
        DeviceSelectorItems.Clear();
        if (!IsLiteMode &&
            _deviceDescriptors.Any(device => DeviceProtocolFamilies.IsBlade(device.ProtocolFamily)))
        {
            DeviceSelectorItems.Add(new DeviceSelectorItemViewModel(
                DeviceSelectorItemKind.Blade,
                Blade.DeviceName,
                "\uE7F8"));
        }
        foreach (var row in RazerHid.Devices.Where(row =>
                     row.Connection.IsReady && row.Connection.Capabilities.Count > 0))
        {
            DeviceSelectorItems.Add(new(DeviceSelectorItemKind.RazerHid, row.Name, row.IconGlyph, row));
        }
        foreach (var row in PackMice.Rows)
            DeviceSelectorItems.Add(new(DeviceSelectorItemKind.PackMouse, row.Name, "\uE962", row));

        foreach (var row in RazerHid.KrakenDevices.Where(row =>
                     row.Connection.IsReady && !IsKrakenCoveredByAudioPage(row)))
        {
            DeviceSelectorItems.Add(new(DeviceSelectorItemKind.Kraken, row.Name, row.IconGlyph, row));
        }

        foreach (var row in BlackSharkDevices)
        {
            DeviceSelectorItems.Add(new(DeviceSelectorItemKind.BlackShark, row.Name, row.IconGlyph, row));
        }

        foreach (var row in Accessories.HeadsetAudioDevices)
        {
            DeviceSelectorItems.Add(new(DeviceSelectorItemKind.HeadsetAudio, row.Name, row.IconGlyph, row));
        }

        foreach (var row in Accessories.KeyboardDevices)
        {
            DeviceSelectorItems.Add(new DeviceSelectorItemViewModel(
                DeviceSelectorItemKind.Keyboard,
                row.Name,
                row.IconGlyph,
                row));
        }

        foreach (var row in Accessories.GamepadDevices)
        {
            DeviceSelectorItems.Add(new DeviceSelectorItemViewModel(
                DeviceSelectorItemKind.Gamepad,
                row.Name,
                row.IconGlyph,
                row));
        }

        if (CoolingPad.IsConnected)
        {
            DeviceSelectorItems.Add(new DeviceSelectorItemViewModel(
                DeviceSelectorItemKind.CoolingPad,
                CoolingPad.Name,
                CoolingPad.IconGlyph,
                CoolingPad));
        }

        if (Kiyo.IsConnected)
        {
            DeviceSelectorItems.Add(new DeviceSelectorItemViewModel(
                DeviceSelectorItemKind.Kiyo,
                Kiyo.Name,
                Kiyo.IconGlyph,
                Kiyo));
        }

        foreach (var row in Accessories.ChromaDevices.Where(row =>
                     !RazerHid.Devices.Any(hid =>
                         hid.Connection.IsReady && hid.Connection.Capabilities.Count > 0 &&
                         row.Connection.IsForDevice(hid.Connection))))
        {
            DeviceSelectorItems.Add(new DeviceSelectorItemViewModel(
                DeviceSelectorItemKind.Chroma,
                row.Name,
                row.IconGlyph,
                row));
        }

        foreach (var row in BleDevices)
        {
            DeviceSelectorItems.Add(new(DeviceSelectorItemKind.Ble, row.Name, row.IconGlyph, row));
        }

        if (Accessories.RazerIot.HasDevices)
        {
            DeviceSelectorItems.Add(new DeviceSelectorItemViewModel(
                DeviceSelectorItemKind.Iot,
                Accessories.RazerIot.TitleText,
                "\uE945",
                Accessories.RazerIot));
        }

        foreach (var row in AwBleHeadsetDevices)
        {
            DeviceSelectorItems.Add(new DeviceSelectorItemViewModel(
                DeviceSelectorItemKind.AwBleHeadset,
                row.Name,
                row.IconGlyph,
                row));
        }

        foreach (var row in ApBleHeadsetDevices)
        {
            DeviceSelectorItems.Add(new DeviceSelectorItemViewModel(
                DeviceSelectorItemKind.ApBleHeadset,
                row.Name,
                row.IconGlyph,
                row));
        }

        OnPropertyChanged(nameof(DeviceSelectorItems));
    }
}
