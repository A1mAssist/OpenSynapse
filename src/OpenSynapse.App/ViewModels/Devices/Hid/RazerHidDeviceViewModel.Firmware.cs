using System.ComponentModel;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    private PeripheralFirmwareViewModel? _firmware;
    private bool _firmwareWasMaintained;
    private string? _firmwareSerial;
    public bool IsFirmwareMaintained => RazerPeripheralFirmwareMaintenance.IsMaintained(
        Connection.Definition.ProductId, InstanceId);
    public PeripheralFirmwareViewModel Firmware
    {
        get
        {
            if (_firmware is not null) return _firmware;
            _firmwareSerial = _basicState?.Serial;
            _firmware = new(Connection.Definition.ProductId, InstanceId, Name, FirmwareText, ReadFirmwareAfterUpdateAsync);
            _firmwareWasMaintained = IsFirmwareMaintained;
            _firmware.PropertyChanged += FirmwareChanged;
            return _firmware;
        }
    }
    public string FirmwareUpdateStatusText => Firmware.StatusText;
    public string FirmwareUpdateUrl => Firmware.Check?.TargetUrl ?? string.Empty;
    public string FirmwareUpdateGuideUrl => Firmware.Check?.GuideUrl ?? string.Empty;
    public Visibility FirmwareUpdateDownloadVisibility => Firmware.ShowDownload ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FirmwareUpdateGuideVisibility => Visibility.Collapsed;
    public bool CanCheckFirmwareUpdate => Firmware.CanCheck;
    public Task CheckFirmwareUpdateAsync(CancellationToken cancellationToken = default) => Firmware.CheckAsync(cancellationToken);
    public Task InstallFirmwareUpdateAsync(CancellationToken cancellationToken = default) => Firmware.DownloadAndStartAsync(cancellationToken);

    private void FirmwareChanged(object? sender, PropertyChangedEventArgs args)
    {
        OnPropertyChanged(nameof(CanCheckFirmwareUpdate));
        OnPropertyChanged(nameof(FirmwareUpdateStatusText));
        OnPropertyChanged(nameof(FirmwareUpdateUrl));
        OnPropertyChanged(nameof(FirmwareUpdateDownloadVisibility));
        if (_firmwareWasMaintained == IsFirmwareMaintained) return;
        _firmwareWasMaintained = IsFirmwareMaintained;
        OnPropertyChanged(nameof(IsFirmwareMaintained));
        OnPropertyChanged(nameof(IsReady));
        OnCapabilityChanged();
    }

    private async Task<string?> ReadFirmwareAfterUpdateAsync(CancellationToken token)
    {
        _service.InvalidateUnresolvedEndpointCache();
        _service.InvalidateKeyboardMappingReplay();
        var candidates = (await _service.DiscoverAsync(token)).Where(candidate => candidate.IsReady &&
            RazerProductAliases.Canonical(candidate.Definition.ProductId) ==
            RazerProductAliases.Canonical(Connection.Definition.ProductId)).ToArray();
        var target = candidates.FirstOrDefault(candidate => StringComparer.OrdinalIgnoreCase.Equals(candidate.InstanceId, InstanceId));
        if (target is null && WindowsHidDiscovery.IsUsableSerial(_firmwareSerial))
        {
            foreach (var candidate in candidates)
            {
                var serial = await _service.GetSerialAsync(candidate, token);
                if (StringComparer.OrdinalIgnoreCase.Equals(serial, _firmwareSerial)) { target = candidate; break; }
            }
        }
        if (target is null) return null;
        var firmware = await _service.GetFirmwareAsync(target, token);
        if (firmware is null) return null;
        if (_basicState is not null) _basicState = _basicState with { Firmware = firmware };
        OnPropertyChanged(nameof(FirmwareText));
        return firmware.ToString();
    }
}
