using System.Collections.ObjectModel;
using OpenSynapse.Core.Macros;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class MainViewModel
{
    private RazerBleDeviceRowViewModel? _selectedBleDevice;
    private RazerBleDeviceViewModel? _selectedBle;
    private int _bleSelectionVersion;
    private readonly RazerBleSessionFactory _bleSessions = new();

    public ObservableCollection<RazerBleDeviceRowViewModel> BleDevices { get; } = new();

    public RazerBleDeviceViewModel? SelectedBle
    {
        get => _selectedBle;
        private set => SetField(ref _selectedBle, value);
    }

    /// <summary>Mice connect on selection; Pod mappings need a persistent input session.</summary>
    private async Task RefreshBleAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<RazerBleDevice> devices;
        try
        {
            devices = await RazerBleDiscovery.FindAsync(cancellationToken);
        }
        catch (Exception exception) when (IsExpectedRuntimeException(exception))
        {
            _diagnosticLog.TryWrite("ble", $"discovery failed: {exception.Message}");
            return;
        }

        if (!await SyncLaylaAsync(devices, cancellationToken) || Volatile.Read(ref _disposed) != 0) return;

        if (BleDevices.Count == devices.Count &&
            BleDevices.Zip(devices).All(pair => pair.First.Device == pair.Second))
        {
            return;
        }

        var selectedDevice = _selectedBleDevice?.Device;
        var existing = BleDevices.ToArray();
        BleDevices.Clear();
        foreach (var device in devices)
        {
            var row = existing.FirstOrDefault(item => item.Device == device) ?? new RazerBleDeviceRowViewModel(device);
            if (_laylaDevices.TryGetValue(device.Id, out var pod)) row.SetBatteryPercent(pod.BatteryPercent);
            BleDevices.Add(row);
        }

        _selectedBleDevice = BleDevices.FirstOrDefault(row => row.Device == selectedDevice);
        if (_selectedBleDevice is null && SelectedBle is { } stale)
        {
            _bleSelectionVersion++;
            SelectedBle = null;
            await stale.DisposeAsync();
        }
    }

    public async Task SelectBleAsync(
        RazerBleDeviceRowViewModel row,
        CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (row.Device.ProductId == OpenSynapse.Windows.Protocols.RazerLaylaProtocol.ProductId)
        {
            await _laylaLifetime.RunAsync(async lifetime =>
            {
                if (Volatile.Read(ref _disposed) != 0 || !_laylaDevices.TryGetValue(row.Device.Id, out var cachedPod)) return;
                if (SelectedBle is { IsLayla: false } previousMouse) await previousMouse.DisposeAsync();
                lifetime.ThrowIfCancellationRequested();
                _selectedBleDevice = row;
                SelectedBle = cachedPod;
                await cachedPod.LoadAsync(lifetime);
                row.SetBatteryPercent(cachedPod.BatteryPercent);
            }, cancellationToken);
            return;
        }
        var version = ++_bleSelectionVersion;
        if (!BleDevices.Contains(row) || cancellationToken.IsCancellationRequested) return;
        if (_selectedBleDevice is not null &&
            SelectedBle is { IsDisposed: false } selected &&
            StringComparer.OrdinalIgnoreCase.Equals(_selectedBleDevice.Device.Id, row.Device.Id))
        {
            _selectedBleDevice = row;
            await selected.LoadAsync(cancellationToken);
            if (Volatile.Read(ref _disposed) == 0 && version == _bleSelectionVersion && !selected.IsDisposed &&
                ReferenceEquals(SelectedBle, selected) && BleDevices.Contains(row))
                UpdateBleRow(row, selected);
            return;
        }

        var previous = SelectedBle;
        if (previous is { IsLayla: false })
        {
            await previous.DisposeAsync();
        }
        if (Volatile.Read(ref _disposed) != 0 || version != _bleSelectionVersion ||
            !ReferenceEquals(SelectedBle, previous) || !BleDevices.Contains(row) || cancellationToken.IsCancellationRequested) return;

        _selectedBleDevice = row;
        var viewModel = _bleSessions.Create(
            row.Device,
            message => _diagnosticLog.TryWrite("ble", message),
            () => _profile,
            SaveProfileAsync,
            () => Macros.Items.Select(macro => macro.Definition).ToArray(),
            Macros.TryApplyMacroBindingAsync,
            Macros.TryClearMacroTriggerAsync,
            () => SystemMacroCatalog.Bindings(GetActiveProfile().SystemMacros));
        viewModel.ProfileOperationGate = _deviceOperationGate;
        viewModel.DiscoveredEditionId = row.EditionId;
        SelectedBle = viewModel;
        await viewModel.LoadAsync(cancellationToken);
        if (Volatile.Read(ref _disposed) == 0 && version == _bleSelectionVersion && !viewModel.IsDisposed &&
            ReferenceEquals(SelectedBle, viewModel) && BleDevices.Contains(row))
            UpdateBleRow(row, viewModel);
    }

    private void UpdateBleRow(RazerBleDeviceRowViewModel row, RazerBleDeviceViewModel viewModel)
    {
        row.SetBatteryPercent(viewModel.BatteryPercent);
        UpdateBleEdition(row, viewModel.EditionId);
    }

    private void UpdateBleEdition(RazerBleDeviceRowViewModel row, int? edition)
    {
        if (!BleDevices.Contains(row) || !row.SetEdition(edition)) return;
        RefreshDeviceSelectorItems();
        RefreshDeviceOverviewVisibility();
    }

    public Task ApplyBlePollingRateAsync(CancellationToken cancellationToken = default) =>
        SelectedBle?.ApplyPollingRateAsync(cancellationToken) ?? Task.CompletedTask;

    public Task ApplyBleDpiAsync(CancellationToken cancellationToken = default) =>
        SelectedBle?.ApplyDpiAsync(cancellationToken) ?? Task.CompletedTask;
}
