using System.Collections.ObjectModel;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class MainViewModel
{
    private BlackSharkDeviceRowViewModel? _selectedBlackSharkDevice;
    private BlackSharkHeadsetViewModel? _selectedBlackShark;
    private BlackSharkHeadsetViewModel? _blackSharkProbe;
    internal BlackSharkHeadsetViewModel? ConnectedBlackShark => SelectedBlackShark ?? _blackSharkProbe;

    public ObservableCollection<BlackSharkDeviceRowViewModel> BlackSharkDevices { get; } = new();

    public BlackSharkHeadsetViewModel? SelectedBlackShark
    {
        get => _selectedBlackShark;
        private set => SetField(ref _selectedBlackShark, value);
    }

    private async Task RefreshBlackSharkAsync(CancellationToken cancellationToken)
    {
        BlackSharkHeadsetConnection? connection;
        try
        {
            connection = await BlackSharkHeadsetService.FindAsync(
                message => _diagnosticLog.TryWrite("blackshark", message), cancellationToken);
        }
        catch (Exception exception) when (IsExpectedRuntimeException(exception))
        {
            _diagnosticLog.TryWrite("blackshark", $"discovery failed: {exception}");
            return;
        }

        if (connection is null)
        {
            if (BlackSharkDevices.Count == 0 && SelectedBlackShark is null) return;
            BlackSharkDevices.Clear();
            _selectedBlackSharkDevice = null;
            SelectedBlackShark = null;
            _blackSharkProbe = null;
            return;
        }

        if (BlackSharkDevices.Count == 1 &&
            StringComparer.OrdinalIgnoreCase.Equals(
                BlackSharkDevices[0].Connection.DevicePath, connection.DevicePath) &&
            BlackSharkDevices[0].Connection.ProductId == connection.ProductId &&
            BlackSharkDevices[0].Connection.SingleProfileCandidate == connection.SingleProfileCandidate &&
            StringComparer.OrdinalIgnoreCase.Equals(BlackSharkDevices[0].Connection.PhysicalDeviceKey, connection.PhysicalDeviceKey))
        {
            if ((SelectedBlackShark ?? _blackSharkProbe) is { NeedsHardwareRefresh: true } selected)
            {
                await selected.ApplyPersistedProfileAsync(CurrentPowerSource, cancellationToken);
                BlackSharkDevices[0].SetCapabilityText(selected.CapabilityText, selected.BatteryPercent);
            }
            return;
        }

        BlackSharkDevices.Clear();
        var row = new BlackSharkDeviceRowViewModel(connection);
        BlackSharkDevices.Add(row);
        var probe = new BlackSharkHeadsetViewModel(
            connection,
            message => _diagnosticLog.TryWrite("blackshark", message),
            () => _profile,
            SaveProfileAsync);
        _blackSharkProbe = probe;
        await probe.ApplyPersistedProfileAsync(CurrentPowerSource, cancellationToken);
        row.SetCapabilityText(probe.CapabilityText, probe.BatteryPercent);
        if (_selectedBlackSharkDevice is not null &&
            StringComparer.OrdinalIgnoreCase.Equals(
                _selectedBlackSharkDevice.Connection.DevicePath, connection.DevicePath))
        {
            _selectedBlackSharkDevice = BlackSharkDevices[0];
            SelectedBlackShark = probe;
        }
        if (_selectedBlackSharkDevice is null ||
            !StringComparer.OrdinalIgnoreCase.Equals(
                _selectedBlackSharkDevice.Connection.DevicePath, connection.DevicePath))
        {
            _selectedBlackSharkDevice = null;
            SelectedBlackShark = null;
        }
    }

    public async Task SelectBlackSharkAsync(
        BlackSharkDeviceRowViewModel row,
        CancellationToken cancellationToken = default)
    {
        var cached = _blackSharkProbe ?? SelectedBlackShark;
        var headset = cached is not null && StringComparer.OrdinalIgnoreCase.Equals(cached.DevicePath, row.Connection.DevicePath)
            ? cached
            : new BlackSharkHeadsetViewModel(row.Connection,
                message => _diagnosticLog.TryWrite("blackshark", message), () => _profile, SaveProfileAsync);
        _selectedBlackSharkDevice = row;
        SelectedBlackShark = headset;
        // The discovery probe already owns its replay and readback, including any error shown on selection.
        if (!ReferenceEquals(cached, headset))
            await headset.LoadAsync(cancellationToken);
        if (!ReferenceEquals(headset, SelectedBlackShark) || cancellationToken.IsCancellationRequested) return;
        row.SetCapabilityText(headset.CapabilityText, headset.BatteryPercent);
    }
}
