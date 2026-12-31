using System.ComponentModel;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerKeyboardViewModel
{
    private PeripheralFirmwareViewModel? _firmware;
    private string? _firmwareSerial;
    public bool IsFirmwareMaintained => RazerPeripheralFirmwareMaintenance.IsMaintained(
        _connection.DisplayProductId, RazerPeripheralFirmwareMaintenance.GetInstanceId(_connection.DisplayProductId, DevicePath));
    public PeripheralFirmwareViewModel Firmware
    {
        get
        {
            if (_firmware is not null) return _firmware;
            _firmwareSerial = SerialText is not ("--" or "") ? SerialText : null;
            _firmware = new(_connection.DisplayProductId,
                RazerPeripheralFirmwareMaintenance.GetInstanceId(_connection.DisplayProductId, DevicePath),
                Name, FirmwareText, ReadFirmwareAfterUpdateAsync);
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
    internal void DisposeFirmware() => _firmware?.Dispose();

    private void FirmwareChanged(object? sender, PropertyChangedEventArgs args)
    {
        OnPropertyChanged(nameof(CanCheckFirmwareUpdate));
        OnPropertyChanged(nameof(FirmwareUpdateStatusText));
        OnPropertyChanged(nameof(FirmwareUpdateUrl));
        OnPropertyChanged(nameof(FirmwareUpdateDownloadVisibility));
        OnPropertyChanged(nameof(IsFirmwareMaintained));
        OnPropertyChanged(nameof(CanEdit));
        RefreshPresetAccess();
    }

    private async Task<string?> ReadFirmwareAfterUpdateAsync(CancellationToken token)
    {
        var candidates = (await RazerKeyboardService.FindAllAsync(_diagnostic, token)).Where(candidate =>
            RazerProductAliases.Canonical(candidate.ProductId) == RazerProductAliases.Canonical(_connection.ProductId)).ToArray();
        var instanceId = RazerPeripheralFirmwareMaintenance.GetInstanceId(_connection.DisplayProductId, DevicePath);
        foreach (var candidate in candidates.OrderByDescending(candidate => StringComparer.OrdinalIgnoreCase.Equals(
            RazerPeripheralFirmwareMaintenance.GetInstanceId(candidate.DisplayProductId, candidate.DevicePath), instanceId)))
        {
            var sameInstance = StringComparer.OrdinalIgnoreCase.Equals(instanceId,
                RazerPeripheralFirmwareMaintenance.GetInstanceId(candidate.DisplayProductId, candidate.DevicePath));
            if (!sameInstance && !WindowsHidDiscovery.IsUsableSerial(_firmwareSerial)) continue;
            var service = new RazerKeyboardService(_transport, candidate.DevicePath, TimeSpan.FromMilliseconds(20),
                _diagnostic, candidate.DisplayProductId);
            var state = await service.ReadStateAsync(token);
            if (!sameInstance && !StringComparer.OrdinalIgnoreCase.Equals(state.Serial, _firmwareSerial)) continue;
            FirmwareText = state.Firmware?.ToString() ?? "--";
            return state.Firmware?.ToString();
        }
        return null;
    }
}
