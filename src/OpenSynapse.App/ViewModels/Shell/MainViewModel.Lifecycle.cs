using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;

namespace OpenSynapse.App.ViewModels;

public sealed partial class MainViewModel
{
    internal void SetSessionLocked(bool locked)
    {
        Refresh.SetSessionLocked(locked);
        PackMice.SetLocked(locked);
    }

    private void OnRazerWirelessConnectionChanged()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        RazerHid.InvalidateUnresolvedEndpointCache();
        RazerHid.InvalidateKeyboardMappingReplay();
        Refresh.RequestDeviceRefresh("wireless-change");
    }

    private void OnPhysicalInputActivityResumed()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        // A peripheral that woke after app startup may have been negatively cached
        // as an unresolved endpoint before it was ready to answer probes.
        var unresolvedChanged = RazerHid.InvalidateUnresolvedEndpointCacheIfNeeded();
        if (!unresolvedChanged && !Accessories.HasWirelessIdleKeyboard) return;
        if (unresolvedChanged) RazerHid.InvalidateKeyboardMappingReplay();
        Refresh.RequestDeviceRefresh("peripheral-input-wake");
    }

    private void OnGipHeadsetsChanged()
    {
        if (Volatile.Read(ref _disposed) == 0) Refresh.RequestDeviceRefresh("gip-headset-change");
    }

    private void RefreshLocalizationCore()
    {
        Profiles.ProfileStatusText = AppStrings.FormatText("ProfileLoaded",
            Profiles.ActiveProfileName);

        if (Refresh.LastTelemetry is { } telemetry)
        {
            DeviceTelemetryTimeText = AppStrings.FormatText("HardwareQueryTime", telemetry.CapturedAt.ToLocalTime());
            if (Refresh.DiagnosticsRebuildEnabled) Diagnostics.EnsureRazerHidRows();
        }
        Blade.RefreshLocalization();

        foreach (var row in Devices)
        {
            row.RefreshLocalization();
        }
        RazerHid.RefreshLocalization();
        foreach (var mouse in PackMice.Rows) mouse.RefreshLocalization();
        Accessories.RazerIot.RefreshLocalization();
        foreach (var row in BlackSharkDevices)
        {
            row.RefreshLocalization();
        }
        SelectedBlackShark?.RefreshLocalization();
        Accessories.SelectedGamepad?.RefreshLocalization();
        CoolingPad.RefreshLocalization();
        Kiyo.RefreshLocalization();
        foreach (var row in Diagnostics.Rows)
        {
            row.RefreshLocalization();
        }

        Telemetry.RefreshLocalization();

        OnPropertyChanged(string.Empty);
    }

    internal async Task InitializeProfileAsync(CancellationToken cancellationToken = default)
    {
        await LoadProfileAndPacksAsync(cancellationToken);
        await InitializeDeviceHomeAsync(cancellationToken);
        try { _machineSettings = await _machineSettingsStore.LoadAsync(cancellationToken); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ReportApplicationError(AppStrings.FormatText("ProfileLoadError", exception.Message));
        }
        CapsLockLights.Initialize();
        Macros.InitializeMacroRuntime();
        if (!IsLiteMode) Firmware.RefreshVersions();
    }

    private Task LoadProfileAndPacksAsync(CancellationToken token) =>
        Task.WhenAll(Profiles.LoadAsync(token), DevicePacks.LoadAsync());

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await LoadProfileAndPacksAsync(cancellationToken);
        if (!IsLiteMode) await Telemetry.RefreshBatteryHealthAsync(cancellationToken);
        await Refresh.RefreshDevicesAsync(cancellationToken);
        if (!IsLiteMode)
        {
            Firmware.RefreshVersions();
            await Blade.InitializeAsync(cancellationToken);
        }
        if (!IsLiteMode && Telemetry.IsSamplingEnabled)
        {
            await Telemetry.RefreshPerformanceAsync(cancellationToken);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Macros.SetDeviceIoPaused(true);
        PackMice.Dispose();
        CapsLockLights.Dispose();
        WindowsGipHeadsetDiscovery.DevicesChanged -= OnGipHeadsetsChanged;
        Macros.WirelessConnectionChanged -= OnRazerWirelessConnectionChanged;
        PhysicalInputTracker.ActivityResumed -= OnPhysicalInputActivityResumed;
        BeginStopLayla();
        Macros.MacrosChanged -= OnLaylaMacrosChanged;
        await FullscreenPolling.StopAndRestoreAsync().ConfigureAwait(true);
        await DisposeLaylaAsync().ConfigureAwait(true);
        await Refresh.RestoreMouseLightingPowerAsync().ConfigureAwait(true);
        _deviceImages?.Dispose();
        // Dispose runs on the UI thread and still touches bound collections and
        // selections below; keep every continuation there.
        await RazerHid.DisposeAsync().ConfigureAwait(true);
        if (RazerHid.DeviceService is { } hidService)
        {
            hidService.HostMappingInput -= Macros.HandleDeviceMappingInput;
        }
        CoolingPad.PadPowerStateChanged -= Blade.OnCoolingPadPowerStateChanged;
        await CoolingPad.DisposeAsync().ConfigureAwait(true);
        await Macros.DisposeAsync().ConfigureAwait(true);
        _hue?.Dispose();
        Kiyo.Dispose();

        SelectedBlackShark = null;

        if (SelectedBle is { } ble)
        {
            await ble.DisposeAsync().ConfigureAwait(true);
            SelectedBle = null;
        }

        if (SelectedAwBleHeadset is { } awBleHeadset)
        {
            await awBleHeadset.DisposeAsync().ConfigureAwait(true);
            SelectedAwBleHeadset = null;
        }
        if (SelectedApBleHeadset is { } apBleHeadset)
        {
            await apBleHeadset.DisposeAsync().ConfigureAwait(true);
            SelectedApBleHeadset = null;
        }
        _selectedBlackSharkDevice = null;
        BlackSharkDevices.Clear();

        await Accessories.DisposeAsync().ConfigureAwait(true);
        DisposeDeviceHome();

        await Blade.DisposeAsync().ConfigureAwait(true);
        _ = await Fan.StopAsync("application-exit").ConfigureAwait(true);
        await Fan.DisposeAsync().ConfigureAwait(true);
    }
}
