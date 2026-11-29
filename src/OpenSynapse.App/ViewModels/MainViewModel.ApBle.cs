using System.Collections.ObjectModel;
using System.ComponentModel;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class MainViewModel
{
    private RazerApBleHeadsetRowViewModel? _selectedApBleHeadsetRow;
    private RazerApBleHeadsetViewModel? _selectedApBleHeadset;
    private readonly SemaphoreSlim _apBleSelectionGate = new(1, 1);
    private int _apBleSelectionVersion;

    public ObservableCollection<RazerApBleHeadsetRowViewModel> ApBleHeadsetDevices { get; } = new();

    public RazerApBleHeadsetViewModel? SelectedApBleHeadset
    {
        get => _selectedApBleHeadset;
        private set
        {
            if (ReferenceEquals(_selectedApBleHeadset, value)) return;
            if (_selectedApBleHeadset is { } previous)
                previous.PropertyChanged -= OnApBleHeadsetPropertyChanged;
            SetField(ref _selectedApBleHeadset, value);
            if (value is not null) value.PropertyChanged += OnApBleHeadsetPropertyChanged;
        }
    }

    private void OnApBleHeadsetPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (ReferenceEquals(sender, SelectedApBleHeadset) &&
            (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(RazerApBleHeadsetViewModel.BatteryPercent)))
            _selectedApBleHeadsetRow?.SetBatteryPercent(SelectedApBleHeadset?.BatteryPercent);
    }

    /// <summary>Enumeration only: connecting waits until the user opens the row.</summary>
    private async Task RefreshApBleAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        IReadOnlyList<RazerBleDevice> devices;
        try
        {
            devices = (await RazerApBleDiscovery.FindAsync(cancellationToken))
                .Where(device => !WindowsBluetoothDiscovery.IsAwAudioDevice(device))
                .ToArray();
        }
        catch (Exception exception) when (IsExpectedRuntimeException(exception))
        {
            _diagnosticLog.TryWrite("ap-ble", $"discovery failed: {exception.Message}");
            return;
        }

        if (Volatile.Read(ref _disposed) != 0) return;
        if (ApBleHeadsetDevices.Count == devices.Count &&
            ApBleHeadsetDevices.Zip(devices).All(pair =>
                pair.First.Device == pair.Second))
        {
            return;
        }

        var selectedId = _selectedApBleHeadsetRow?.Device.Id;
        var previousRows = ApBleHeadsetDevices.ToDictionary(row => row.Device.Id, StringComparer.OrdinalIgnoreCase);
        ApBleHeadsetDevices.Clear();
        foreach (var device in devices)
        {
            ApBleHeadsetDevices.Add(previousRows.TryGetValue(device.Id, out var previous) && previous.Device == device
                ? previous : new RazerApBleHeadsetRowViewModel(device));
        }

        _selectedApBleHeadsetRow = ApBleHeadsetDevices.FirstOrDefault(row =>
            StringComparer.OrdinalIgnoreCase.Equals(row.Device.Id, selectedId));
        if (SelectedApBleHeadset is { } stale && _selectedApBleHeadsetRow?.Device != stale.Device)
        {
            _apBleSelectionVersion++;
            SelectedApBleHeadset = null;
            await stale.DisposeAsync();
        }
    }

    public async Task SelectApBleHeadsetAsync(
        RazerApBleHeadsetRowViewModel row,
        CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        var version = ++_apBleSelectionVersion;
        await _apBleSelectionGate.WaitAsync(cancellationToken);
        try
        {
            if (Volatile.Read(ref _disposed) != 0 || version != _apBleSelectionVersion ||
                !ApBleHeadsetDevices.Contains(row)) return;
            if (SelectedApBleHeadset is { IsDisposed: false } selected && selected.Device == row.Device)
            {
                _selectedApBleHeadsetRow = row;
                await selected.LoadAsync(cancellationToken);
                return;
            }

            if (SelectedApBleHeadset is { } previous)
            {
                await previous.DisposeAsync();
            }
            if (Volatile.Read(ref _disposed) != 0 || version != _apBleSelectionVersion ||
                !ApBleHeadsetDevices.Contains(row)) return;

            _selectedApBleHeadsetRow = row;
            var viewModel = new RazerApBleHeadsetViewModel(
                row.Device, message => _diagnosticLog.TryWrite("ap-ble", message), () => _profile, SaveProfileAsync);
            SelectedApBleHeadset = viewModel;
            await viewModel.LoadAsync(cancellationToken);
        }
        finally { _apBleSelectionGate.Release(); }
    }
}
