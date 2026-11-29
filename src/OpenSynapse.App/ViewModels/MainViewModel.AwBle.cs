using System.Collections.ObjectModel;
using System.ComponentModel;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class MainViewModel
{
    private RazerAwBleHeadsetRowViewModel? _selectedAwBleHeadsetRow;
    private RazerAwBleHeadsetViewModel? _selectedAwBleHeadset;
    private readonly SemaphoreSlim _awBleSelectionGate = new(1, 1);
    private int _awBleSelectionVersion;

    public ObservableCollection<RazerAwBleHeadsetRowViewModel> AwBleHeadsetDevices { get; } = new();

    public RazerAwBleHeadsetViewModel? SelectedAwBleHeadset
    {
        get => _selectedAwBleHeadset;
        private set
        {
            if (ReferenceEquals(_selectedAwBleHeadset, value)) return;
            if (_selectedAwBleHeadset is { } previous)
                previous.PropertyChanged -= OnAwBleHeadsetPropertyChanged;
            SetField(ref _selectedAwBleHeadset, value);
            if (value is not null) value.PropertyChanged += OnAwBleHeadsetPropertyChanged;
        }
    }

    private void OnAwBleHeadsetPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (ReferenceEquals(sender, SelectedAwBleHeadset) &&
            (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(RazerAwBleHeadsetViewModel.BatteryPercent)))
            _selectedAwBleHeadsetRow?.SetBatteryPercent(SelectedAwBleHeadset?.BatteryPercent);
    }

    /// <summary>Enumeration only: connecting waits until the user opens the row.</summary>
    private async Task RefreshAwBleAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        IReadOnlyList<RazerBleDevice> devices;
        try
        {
            devices = (await RazerAwBleDiscovery.FindAsync(cancellationToken))
                .Where(WindowsBluetoothDiscovery.IsAwAudioDevice)
                .ToArray();
        }
        catch (Exception exception) when (IsExpectedRuntimeException(exception))
        {
            _diagnosticLog.TryWrite("aw-ble", $"discovery failed: {exception.Message}");
            return;
        }

        if (Volatile.Read(ref _disposed) != 0) return;
        if (AwBleHeadsetDevices.Count == devices.Count &&
            AwBleHeadsetDevices.Zip(devices).All(pair =>
                pair.First.Device == pair.Second))
        {
            return;
        }

        var selectedId = _selectedAwBleHeadsetRow?.Device.Id;
        var previousRows = AwBleHeadsetDevices.ToDictionary(row => row.Device.Id, StringComparer.OrdinalIgnoreCase);
        AwBleHeadsetDevices.Clear();
        foreach (var device in devices)
        {
            AwBleHeadsetDevices.Add(previousRows.TryGetValue(device.Id, out var previous) && previous.Device == device
                ? previous : new RazerAwBleHeadsetRowViewModel(device));
        }

        _selectedAwBleHeadsetRow = AwBleHeadsetDevices.FirstOrDefault(row =>
            StringComparer.OrdinalIgnoreCase.Equals(row.Device.Id, selectedId));
        if (SelectedAwBleHeadset is { } stale && _selectedAwBleHeadsetRow?.Device != stale.Device)
        {
            _awBleSelectionVersion++;
            SelectedAwBleHeadset = null;
            await stale.DisposeAsync();
        }
    }

    public async Task SelectAwBleHeadsetAsync(
        RazerAwBleHeadsetRowViewModel row,
        CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        var version = ++_awBleSelectionVersion;
        await _awBleSelectionGate.WaitAsync(cancellationToken);
        try
        {
            if (Volatile.Read(ref _disposed) != 0 || version != _awBleSelectionVersion ||
                !AwBleHeadsetDevices.Contains(row)) return;
            if (SelectedAwBleHeadset is { IsDisposed: false } selected && selected.Device == row.Device)
            {
                _selectedAwBleHeadsetRow = row;
                await selected.LoadAsync(cancellationToken);
                return;
            }

            if (SelectedAwBleHeadset is { } previous)
            {
                await previous.DisposeAsync();
            }
            if (Volatile.Read(ref _disposed) != 0 || version != _awBleSelectionVersion ||
                !AwBleHeadsetDevices.Contains(row)) return;

            _selectedAwBleHeadsetRow = row;
            var viewModel = new RazerAwBleHeadsetViewModel(
                row.Device,
                message => _diagnosticLog.TryWrite("aw-ble", message),
                () => _profile,
                SaveProfileAsync);
            SelectedAwBleHeadset = viewModel;
            await viewModel.LoadAsync(cancellationToken);
        }
        finally { _awBleSelectionGate.Release(); }
    }
}
