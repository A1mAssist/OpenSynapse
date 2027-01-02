using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Windows.UI;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerChromaViewModel
{
    private async Task RunWriteAsync(
        Func<RazerChromaStandardService, CancellationToken, Task> write,
        CancellationToken cancellationToken,
        Action<DeviceProfileSettings>? mutateProfile = null,
        Func<RazerChromaStandardService, CancellationToken, Task>? rollbackHardware = null,
        Action? rollbackUi = null, ChromaEditTarget? target = null)
    {
        target ??= CaptureLightingEdit();
        if (!CanWriteLighting(target) || !BeginOperation()) return;
        try
        {
            await write(OpenService(), cancellationToken);
            if (mutateProfile is not null &&
                !await SaveLightingAsync(target, mutateProfile, cancellationToken))
            {
                if (!target.IsCurrent()) return;
                rollbackUi?.Invoke();
                var rollbackFailed = false;
                if (rollbackHardware is not null)
                {
                    try
                    {
                        await rollbackHardware(OpenService(), CancellationToken.None);
                    }
                    catch (Exception exception) when (IsExpectedException(exception))
                    {
                        rollbackFailed = true;
                        _diagnostic?.Invoke($"chroma restore failed: {exception.Message}");
                    }
                }

                if (!target.IsCurrent()) return;
                throw new InvalidOperationException(
                    AppStrings.Text(rollbackFailed
                        ? "RazerHidSettingProfileSaveRollbackFailed" : "RazerHidSettingProfileSaveFailed"));
            }

            if (target.IsCurrent())
            {
                ErrorText = string.Empty;
                OperationStatusText = AppStrings.Text("BlackSharkSaved");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            if (target.IsCurrent())
            {
                ErrorText = exception.Message;
                OperationStatusText = string.Empty;
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private sealed record ChromaEditTarget(
        Func<ProfileDocument?> ResolveProfile, Func<bool> IsCurrent, string DeviceKey);
    internal bool CanTakeOverLighting => !_argbDriverDisposed &&
        (_getProfile?.Invoke() is not { } profile ||
         !ProfileDeviceBindings.IsExcluded(ActiveProfileDefinition(profile), ProfileDeviceKey));

    internal object LightingAutoApplyContext
    {
        get
        {
            var root = _getProfile?.Invoke();
            return (root, root?.Profiles.GetValueOrDefault(root.ActiveProfileName), _currentPowerSource?.Invoke());
        }
    }

    private ChromaEditTarget CaptureLightingEdit()
    {
        var root = _getProfile?.Invoke();
        var name = root?.ActiveProfileName;
        var definition = root?.Profiles.GetValueOrDefault(name!);
        var power = _currentPowerSource?.Invoke();
        var key = ProfileDeviceKey;
        bool Attached() => ReferenceEquals(root, _getProfile?.Invoke()) &&
            (root is null || ReferenceEquals(definition, root.Profiles.GetValueOrDefault(name!)));
        return new(() => Attached() && root is not null ? DeviceProfileSelection.For(root, name!) : null,
            () => !_argbDriverDisposed && Attached() && name == root?.ActiveProfileName &&
                power == _currentPowerSource?.Invoke() && key == ProfileDeviceKey, key);
    }

    private bool CanWriteLighting(ChromaEditTarget target)
    {
        if (!target.IsCurrent()) return false;
        if (target.ResolveProfile() is { } profile &&
            ProfileDeviceBindings.IsExcluded(ActiveProfileDefinition(profile), target.DeviceKey))
        {
            ErrorText = AppStrings.Text("ProfileDeviceNotIncluded");
            OperationStatusText = string.Empty;
            return false;
        }
        return true;
    }

    private async Task<bool> SaveLightingAsync(ChromaEditTarget target,
        Action<DeviceProfileSettings> edit, CancellationToken token)
    {
        var profile = target.ResolveProfile();
        if (_getProfile is not null && profile is null) return false;
        try
        {
            return await PeripheralProfileStore.SaveAsync(profile, _saveProfile, target.DeviceKey, edit, token);
        }
        catch (Exception exception) when (exception is OperationCanceledException || IsExpectedException(exception))
        {
            _diagnostic?.Invoke($"chroma profile save failed: {exception.Message}");
            return false;
        }
    }

    private string ProfileDeviceKey => string.IsNullOrWhiteSpace(_serial)
        ? $"1532:{_connection.ProductId:X4}"
        : _serial;

    [NotProfileScoped]
    public async Task ApplyPersistedProfileAsync(
        PowerSourceKind powerSource,
        CancellationToken cancellationToken = default)
    {
        if (_connection.Channel == RazerChromaChannel.None || _getProfile?.Invoke() is not { } document)
        {
            return;
        }

        var descriptor = new DeviceDescriptor(
            _connection.DevicePath,
            _connection.Name,
            0x1532,
            _connection.ProductId,
            DeviceAccessState.Available,
            DeviceCapabilityState.PendingValidation,
            91,
            1,
            2,
            "chroma",
            DeviceCategory.Lighting);
        var applier = new ChromaProfileApplier(
            (_, _) => Task.FromResult<RazerChromaStandardService?>(OpenService()),
            diagnostic: _diagnostic);
        await applier.ApplyAsync(
            new DeviceProfileApplyContext(
                document,
                descriptor,
                powerSource,
                ProfileResolver.Resolve(document, descriptor, powerSource)),
            cancellationToken);

        if (Body?.Thermal is { IsPwm: true } thermal && HasExplicitThermal(document, powerSource))
        {
            var resolved = ProfileResolver.ResolveWithDeviceKey(
                document, descriptor, powerSource, ProfileDeviceKey).Thermal;
            await thermal.ApplyPersistedThermalAsync(resolved, cancellationToken);
        }
        if (Body?.MonitorStand is { } monitorStand)
        {
            await monitorStand.ApplyPersistedProfileAsync(powerSource, cancellationToken);
        }
        if (Body?.Haptics is { } haptics)
        {
            try
            {
                await haptics.ApplyPersistedProfileAsync(
                    document,
                    descriptor,
                    powerSource,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (
                IsExpectedException(exception) || exception is InvalidDataException or
                    NotSupportedException or TimeoutException)
            {
                _diagnostic?.Invoke($"haptics profile replay failed: {exception.Message}");
                if (string.IsNullOrEmpty(ErrorText)) ErrorText = exception.Message;
            }
        }
        if (RazerChromaStandardService.IsWirelessArgbProduct(_connection.ProductId))
        {
            try
            {
                await RestoreWirelessProfileAsync(
                    document,
                    descriptor,
                    powerSource,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (
                IsExpectedException(exception) || exception is InvalidDataException or
                    NotSupportedException or TimeoutException)
            {
                _diagnostic?.Invoke($"wireless-argb profile replay failed: {exception.Message}");
                if (string.IsNullOrEmpty(ErrorText)) ErrorText = exception.Message;
            }
        }
        if (Body?.Raptor is { } raptor)
        {
            try
            {
                await raptor.ApplyPersistedProfileAsync(powerSource, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (
                IsExpectedException(exception) || exception is InvalidDataException or
                    NotSupportedException or TimeoutException)
            {
                _diagnostic?.Invoke($"raptor panel profile replay failed: {exception.Message}");
                if (string.IsNullOrEmpty(ErrorText)) ErrorText = exception.Message;
            }
        }
    }

    private bool HasExplicitThermal(ProfileDocument document, PowerSourceKind powerSource)
    {
        var active = ActiveProfileDefinition(document);
        var power = powerSource switch
        {
            PowerSourceKind.FullPowerAdapter => active.PluggedIn?.Thermal,
            PowerSourceKind.LowPowerAdapter => active.LowPowerAdapter?.Thermal,
            PowerSourceKind.Battery => active.OnBattery?.Thermal,
            _ => null,
        };
        DeviceProfileSettings? device = null;
        if (active.Devices.TryGetValue(ProfileDeviceKey, out var exact))
        {
            device = exact;
        }
        else
        {
            foreach (var pair in active.Devices)
            {
                if (StringComparer.OrdinalIgnoreCase.Equals(pair.Key, ProfileDeviceKey))
                {
                    device = pair.Value;
                    break;
                }
            }
        }
        return RazerPwmThermalDefaults.IsExplicitlyConfigured(power) ||
            RazerPwmThermalDefaults.IsExplicitlyConfigured(device?.Thermal) ||
            RazerPwmThermalDefaults.IsExplicitlyConfigured(active.Global?.Thermal);
    }

    private static ProfileDefinition ActiveProfileDefinition(ProfileDocument document)
    {
        if (document.Profiles.TryGetValue(document.ActiveProfileName, out var active) &&
            active is not null)
        {
            return active;
        }
        return new ProfileDefinition
        {
            Global = document.Global,
            Devices = document.Devices,
            PluggedIn = document.PluggedIn,
            LowPowerAdapter = document.LowPowerAdapter,
            OnBattery = document.OnBattery,
        };
    }

    private static string ToHex(Color color) =>
        $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private static string EncodeArgbFrame(IReadOnlyList<RazerHidColor> colors) =>
        Convert.ToBase64String(
            colors.SelectMany(color => new[] { color.Red, color.Green, color.Blue }).ToArray());

    private async Task RestoreArgbFrameAsync(
        RazerHidSpecialLightingConnection connection,
        byte port,
        string? previousFrame)
    {
        if (string.IsNullOrWhiteSpace(previousFrame) || _specialLighting is null)
        {
            return;
        }

        try
        {
            var bytes = Convert.FromBase64String(previousFrame);
            var colors = Enumerable.Range(0, bytes.Length / 3)
                .Select(index => new RazerHidColor(
                    bytes[index * 3],
                    bytes[index * 3 + 1],
                    bytes[index * 3 + 2]))
                .ToArray();
            await _specialLighting.SetArgbFrameAsync(
                connection, port, colors, CancellationToken.None);
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            // The save failure is the actionable error; restore is best effort.
        }
    }
}
