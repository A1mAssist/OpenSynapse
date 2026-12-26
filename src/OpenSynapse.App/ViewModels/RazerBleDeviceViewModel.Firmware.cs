using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerBleDeviceViewModel
{
    private PeripheralFirmwareViewModel? _firmwareInfo;
    public bool IsFirmwareMaintained => RazerPeripheralFirmwareMaintenance.IsMaintained(_device.ProductId, _device.Id);
    public PeripheralFirmwareViewModel Firmware
    {
        get
        {
            if (_firmwareInfo is not null) return _firmwareInfo;
            _firmwareInfo = new(_device.ProductId, _device.Id, Name, FirmwareText, ReadFirmwareAfterUpdateAsync);
            _firmwareInfo.PropertyChanged += (_, _) =>
            {
                OnPropertyChanged(nameof(IsFirmwareMaintained));
                OnPropertyChanged(nameof(CanEdit));
                NotifyDpiStageModeChanged();
            };
            return _firmwareInfo;
        }
    }

    private async Task<string?> ReadFirmwareAfterUpdateAsync(CancellationToken token)
    {
        var devices = await RazerBleDiscovery.FindAsync(token);
        var target = devices.FirstOrDefault(candidate => StringComparer.OrdinalIgnoreCase.Equals(candidate.Id, _device.Id));
        if (target is null) return null;
        var transport = await WindowsRazerBleTransport.ConnectAsync(target.Id, token, layla: IsLayla);
        using var session = new RazerBleSession(transport, diagnostic: _diagnostic, layla: IsLayla,
            productId: target.ProductId, instanceId: target.Id);
        var response = await session.SendAsync(transaction => RazerBleProtocol30.CreateGetFirmware(transaction),
            "get firmware after update", token);
        _firmware = RazerBleProtocol30.ReadFirmware(response).ToVersionString();
        OnPropertyChanged(nameof(FirmwareText));
        return _firmware;
    }
}
