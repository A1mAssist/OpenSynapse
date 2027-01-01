using System.Globalization;
using System.Text.Json;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// Profile persistence for one BLE mouse. The value-level helpers keep
/// <see cref="RazerBleDeviceViewModel"/> inside the source-size budget.
/// </summary>
public sealed partial class RazerBleDeviceViewModel
{
    private static void Register(string key) =>
        ProfileSettingCatalog.Register(new ProfileSettingDescriptor(
            key, DeviceCategory.Mouse, PowerScoped: false));

    /// <summary>
    /// Re-applies the saved profile to the open BLE session. Used on profile and
    /// power changes; the service keeps its lifetime from <see cref="LoadAsync"/>.
    /// </summary>
    [NotProfileScoped]
    public Task ApplyPersistedProfileAsync(
        PowerSourceKind powerSource,
        CancellationToken cancellationToken = default) =>
        ApplyPersistedProfileAsync(powerSource, MouseDpiReplayKind.Explicit, cancellationToken);

    internal Task ApplyPersistedProfileAsync(PowerSourceKind powerSource, MouseDpiReplayKind replay,
        CancellationToken cancellationToken) => IsLayla ? ApplyPersistedProfileCoreAsync(powerSource, replay, cancellationToken) :
        _lifetime.RunAsync(token => ApplyPersistedProfileCoreAsync(powerSource, replay, token), cancellationToken);

    private async Task ApplyPersistedProfileCoreAsync(PowerSourceKind powerSource, MouseDpiReplayKind replay,
        CancellationToken cancellationToken)
    {
        if (IsLayla)
        {
            if (Layla is not null)
            {
                await Layla.ApplyProfileAsync(cancellationToken);
                if (!Layla.HasError && !Layla.IsRunning) await LoadLaylaAsync(cancellationToken);
            }
            return;
        }
        if (_service is null || _getProfile?.Invoke() is not { } document)
        {
            return;
        }
        if (document.Profiles.TryGetValue(document.ActiveProfileName, out var activeProfile) &&
            ProfileDeviceBindings.IsExcluded(activeProfile, ProfileDeviceKey))
        {
            return;
        }

        var descriptor = new DeviceDescriptor(
            ProfileDeviceKey,
            _device.Name,
            0x1532,
            _device.ProductId,
            DeviceAccessState.Available,
            DeviceCapabilityState.PendingValidation,
            91,
            1,
            2,
            "ble",
            DeviceCategory.Mouse);
        var applier = new RazerBleProfileApplier(
            id => string.Equals(id, ProfileDeviceKey, StringComparison.OrdinalIgnoreCase) ? _device : null,
            (_, _) => Task.FromResult<RazerBleDeviceService?>(_service));
        var applied = await applier.ApplyAsync(
            new DeviceProfileApplyContext(
                document,
                descriptor,
                powerSource,
                ProfileResolver.Resolve(document, descriptor, powerSource)) { MouseDpiReplay = replay },
            cancellationToken);
        await LoadHapticStageAsync(cancellationToken);
        var dpi = applied.Items.FirstOrDefault(item => item.Key is "ble.dpi" or "ble.dpi-stages");
        if (dpi is not null || _confirmedMouseDpi is not null || _confirmedMouseDpiStages is not null)
        {
            if (_service.DpiConnection is not null && (replay != MouseDpiReplayKind.Reconnect || !HasDpiDraft()))
                await LoadDpiStagesAsync(cancellationToken);
            if (dpi?.Status == ProfileSettingApplyStatus.Failed) ErrorText = dpi.Error ?? string.Empty;
            else if (applied.Items.Any(item => item.Key == "ble.dpi" && item.Status == ProfileSettingApplyStatus.AppliedUnverified))
                OperationStatusText = AppStrings.Text("RazerHidSmartTrackingReadbackUnavailable");
        }
    }

    private Task<bool> RunWriteAsync<T>(
        Func<RazerBleDeviceService, CancellationToken, Task<T>> write,
        Action<T> apply,
        Func<T, CancellationToken, Task<bool>>? persist = null,
        Func<CancellationToken, Task<T>>? readPrevious = null,
        Func<T, CancellationToken, Task>? restorePrevious = null,
        CancellationToken cancellationToken = default) =>
        _lifetime.RunAsync(token => RunWriteCoreAsync(write, apply, persist, readPrevious, restorePrevious, token),
            cancellationToken);

    private async Task<bool> RunWriteCoreAsync<T>(
        Func<RazerBleDeviceService, CancellationToken, Task<T>> write,
        Action<T> apply,
        Func<T, CancellationToken, Task<bool>>? persist,
        Func<CancellationToken, Task<T>>? readPrevious,
        Func<T, CancellationToken, Task>? restorePrevious,
        CancellationToken cancellationToken)
    {
        if (_service is not { } service || service.DpiConnection is not { } connection || !BeginOperation()) return false;
        T? previous = default;
        var hasPrevious = false;
        var appliedHardware = false;
        IDisposable? maintenance = null;
        try
        {
            using var operation = service.EnterOperation(connection);
            maintenance = RazerPeripheralFirmwareMaintenance.EnterOperation(_device.ProductId, _device.Id);
            if (persist is not null && readPrevious is not null)
            {
                try
                {
                    previous = await readPrevious(cancellationToken);
                    hasPrevious = true;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // A device that refuses the read still gets the write; only the rollback is lost.
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!IsCurrent()) return false;
            using var writeOperation = service.EnterOperation(connection);
            var result = await write(service, cancellationToken);
            if (!IsCurrent()) return false;
            apply(result);
            appliedHardware = true;
            if (persist is not null && !await persist(result, cancellationToken))
            {
                await RollbackAsync();
                if (!IsCurrent()) return false;
                ErrorText = AppStrings.Text("ViperSettingAppliedProfileSaveFailed");
                OperationStatusText = string.Empty;
                return false;
            }

            if (!IsCurrent()) return false;
            OperationStatusText = AppStrings.Text("BlackSharkSaved");
            ErrorText = string.Empty;
            return true;
        }
        catch (OperationCanceledException)
        {
            if (appliedHardware) await RollbackAsync();
            if (IsCurrent()) OperationStatusText = string.Empty;
            return false;
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            if (appliedHardware) await RollbackAsync();
            if (IsCurrent())
            {
                ErrorText = exception.Message;
                OperationStatusText = string.Empty;
            }
            return false;
        }
        finally
        {
            maintenance?.Dispose();
            EndOperation();
        }

        bool IsCurrent() => IsWriteCurrent(service, connection);

        async Task RollbackAsync()
        {
            if (!IsCurrent() || !hasPrevious || restorePrevious is null) return;
            try
            {
                using var operation = service.EnterOperation(connection);
                await restorePrevious(previous!, CancellationToken.None);
                if (IsCurrent()) apply(previous!);
            }
            catch
            {
                // The original write or save error is the one the user must see.
            }
        }
    }

    private Task<bool> PersistMouseAsync(
        Action<MouseProfileSettings> mutate,
        CancellationToken cancellationToken) =>
        PersistDeviceAsync(device => mutate(device.Viper), cancellationToken);

    private Task<bool> PersistLightingAsync(
        LightingProfile lighting,
        CancellationToken cancellationToken) =>
        PersistDeviceAsync(device => device.Lighting = lighting, cancellationToken);

    /// <summary>
    /// Mutates the BLE device entry and saves it. A failed save restores the whole
    /// entry so the in-memory profile never disagrees with the hardware rollback.
    /// </summary>
    private async Task<bool> PersistDeviceAsync(
        Action<DeviceProfileSettings> mutate,
        CancellationToken cancellationToken)
    {
        if (_getProfile?.Invoke() is not { } document || _saveProfile is null) return true;
        if (document.Profiles.TryGetValue(document.ActiveProfileName, out var activeProfile) &&
            ProfileDeviceBindings.IsExcluded(activeProfile, ProfileDeviceKey))
        {
            return false;
        }

        var devices = activeProfile?.Devices ?? document.Devices;
        var created = !devices.TryGetValue(ProfileDeviceKey, out var device);
        device ??= new DeviceProfileSettings();
        var previous = JsonSerializer.SerializeToNode(device);
        mutate(device);
        if (created)
        {
            devices[ProfileDeviceKey] = device;
        }

        bool saved;
        try
        {
            saved = await _saveProfile(cancellationToken);
        }
        catch
        {
            Restore();
            throw;
        }

        if (!saved) Restore();
        return saved;

        void Restore()
        {
            var originalDevices = activeProfile?.Devices ?? devices;
            if (created)
            {
                originalDevices.Remove(ProfileDeviceKey);
                return;
            }

            originalDevices[ProfileDeviceKey] =
                previous?.Deserialize<DeviceProfileSettings>() ?? new DeviceProfileSettings();
        }
    }

    private LightingProfile BuildLightingProfile() => new()
    {
        Effect = SelectedLightingEffect.ToString(),
        Parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["brightness"] = Brightness.ToString(CultureInfo.InvariantCulture),
            ["direction"] = SelectedLightingDirectionIndex.ToString(CultureInfo.InvariantCulture),
            ["color"] = $"{LightingColor.R:X2}{LightingColor.G:X2}{LightingColor.B:X2}",
        },
    };

    private async Task RestoreLightingAsync(RazerBleLightingState state, CancellationToken cancellationToken)
    {
        var service = _service!;
        var connection = service.DpiConnection;
        var effect = (RazerBleLightingEffect)state.EffectId;
        using (EnterWriteOperation(service, connection))
            await service.SetBrightnessAsync(state.BrightnessPercent, cancellationToken);
        var flags = effect switch
        {
            RazerBleLightingEffect.Breathing => (byte)1,
            RazerBleLightingEffect.Wave => state.Direction == 2 ? (byte)2 : (byte)1,
            RazerBleLightingEffect.Wheel => Math.Max((byte)1, state.Direction),
            _ => (byte)0,
        };
        using var operation = EnterWriteOperation(service, connection);
        await service.SetEffectAsync(
            effect,
            flags,
            state.Rate,
            state.Colors as byte[] ?? state.Colors.ToArray(),
            cancellationToken);
    }

    private IDisposable EnterWriteOperation(RazerBleDeviceService service, long? connection)
    {
        if (!IsWriteCurrent(service, connection))
            throw new OperationCanceledException("The BLE connection changed.");
        return service.EnterOperation(connection!.Value);
    }

    private bool IsWriteCurrent(RazerBleDeviceService? service, long? connection) => !IsDisposed &&
        service is not null && connection.HasValue && ReferenceEquals(service, _service) && service.DpiConnection == connection;

    private static void ApplyDpiStagesToProfile(MouseProfileSettings mouse, RazerBleDpiStages state,
        RazerBleDpiStages? remembered, bool synchronize)
    {
        // Mirrored XY from a formerly synchronized table is not an independent override.
        if (!synchronize && mouse.DpiStages is { SynchronizeActiveDpi: true }) mouse.DpiX = mouse.DpiY = null;
        mouse.DpiStages = new ViperDpiStagesProfile
        {
            ActiveStage = state.ActiveStage,
            SynchronizeActiveDpi = synchronize,
            Stages = state.Stages
                .Select(stage => new ViperDpiStageProfile
                {
                    Number = stage.Index,
                    X = stage.X,
                    Y = stage.Y,
                    Z = stage.Z,
                })
                .ToList(),
            RememberedActiveStage = remembered?.ActiveStage ?? 0,
            RememberedStages = remembered?.Stages.Select(stage => new ViperDpiStageProfile
                { Number = stage.Index, X = stage.X, Y = stage.Y, Z = stage.Z }).ToList() ?? [],
        };
        if (synchronize)
        {
            var active = state.Stages[state.ActiveStage - 1];
            mouse.DpiX = active.X;
            mouse.DpiY = active.Y;
        }
    }

    private static void ApplyScrollToProfile(MouseProfileSettings mouse, RazerBleScrollState state)
    {
        if (state.Mode is { } mode and <= 2)
        {
            mouse.ScrollMode = ((MouseScrollMode)mode).ToString();
        }
        if (state.SmartReel is { } smartReel)
        {
            mouse.SmartReelEnabled = smartReel;
        }
        if (state.SmartReelThreshold is { } threshold)
        {
            mouse.SmartReelThreshold = threshold;
        }
        if (state.Acceleration is { } acceleration)
        {
            mouse.ScrollAccelerationEnabled = acceleration;
        }
    }

    private static void ApplyPowerToProfile(MouseProfileSettings mouse, RazerBlePowerState state)
    {
        if (state.LowBatteryPercent is { } lowBattery)
        {
            mouse.LowBatteryThresholdPercent = lowBattery;
        }
        if (state.SleepMinutes is { } sleepMinutes)
        {
            mouse.SleepTimeoutSeconds = sleepMinutes * 60;
        }
        if (state.AutoSleep is { } autoSleep)
        {
            mouse.AutoSleepSeconds = autoSleep
                ? (state.SleepMinutes ?? 5) * 60
                : 0;
        }
    }
}
