using System.ComponentModel;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;
using static OpenSynapse.App.ViewModels.DeviceUiCatalog;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// Device lighting: the resolved profile effect as it reaches the keyboard, the Chroma
/// hand-over, and the display-available transitions that hide and restore it.
/// </summary>
public sealed partial class LightingWorkspace : INotifyPropertyChanged
{
    private readonly IBladeLightingController? _bladeLightingController;
    private readonly IRazerDeviceTelemetryReader _deviceTelemetryReader;
    private readonly LocalDiagnosticLog _diagnosticLog;
    private readonly Func<IReadOnlyList<DeviceDescriptor>> _deviceDescriptors;
    private readonly Func<ProfileDocument> _getProfile;
    private readonly Func<PowerSourceKind> _currentPowerSource;
    private readonly Func<BladeLightingDialect> _lightingDialect;
    private readonly Action<bool> _setDisplayAvailable;
    private readonly Func<bool> _isDisplayAvailable;
    private readonly DeviceOperationGate _deviceOperationGate;
    private readonly Action _requestDeviceRefresh;
    private readonly Action<string> _setDeviceOperationError;
    private readonly Func<Func<Task>, Task> _runLightingOnDispatcherAsync;
    private readonly Func<Task<string?>> _stopFanForSuspend;
    private readonly Action<bool> _setRazerHidChroma;
    private readonly BladeViewModel _blade;
    private bool _chromaIntegrationEnabled = true;
    private BladeLogoMode? _displaySuspendedLogoMode;
    private string _lightingShadowFingerprint = string.Empty;
    private string _bladeLightingDevicePath = string.Empty;

    /// <summary>Set while the Lighting Studio output pump owns the devices.</summary>
    internal Func<bool>? StudioLightingActive { get; set; }
    internal Func<Task>? ChromaTargetsChanged { get; set; }

    internal LightingWorkspace(
        IBladeLightingController? bladeLightingController,
        IRazerDeviceTelemetryReader deviceTelemetryReader,
        LocalDiagnosticLog diagnosticLog,
        Func<IReadOnlyList<DeviceDescriptor>> deviceDescriptors,
        Func<ProfileDocument> getProfile,
        Func<PowerSourceKind> currentPowerSource,
        Func<BladeLightingDialect> lightingDialect,
        Action<bool> setDisplayAvailable,
        Func<bool> isDisplayAvailable,
        DeviceOperationGate deviceOperationGate,
        Action requestDeviceRefresh,
        Action<string> setDeviceOperationError,
        Func<Func<Task>, Task> runLightingOnDispatcherAsync,
        Func<Task<string?>> stopFanForSuspend,
        Action<bool> setRazerHidChroma,
        BladeViewModel blade)
    {
        _bladeLightingController = bladeLightingController;
        _deviceTelemetryReader = deviceTelemetryReader;
        _diagnosticLog = diagnosticLog;
        _deviceDescriptors = deviceDescriptors;
        _getProfile = getProfile;
        _currentPowerSource = currentPowerSource;
        _lightingDialect = lightingDialect;
        _setDisplayAvailable = setDisplayAvailable;
        _isDisplayAvailable = isDisplayAvailable;
        _deviceOperationGate = deviceOperationGate;
        _requestDeviceRefresh = requestDeviceRefresh;
        _setDeviceOperationError = setDeviceOperationError;
        _runLightingOnDispatcherAsync = runLightingOnDispatcherAsync;
        _stopFanForSuspend = stopFanForSuspend;
        _setRazerHidChroma = setRazerHidChroma;
        _blade = blade;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Chroma takes over through the per-key matrix path, which firmware-rendered models do
    /// not have. Keep the device preference visible when the global service is off.
    /// </summary>
    public Visibility BladeChromaOverrideVisibility =>
        SupportsMatrixLighting
            ? Visibility.Visible
            : Visibility.Collapsed;

    /// <summary>
    /// Firmware-rendered models have no matrix to hand a .chroma file to, so the import button
    /// stays hidden rather than accepting a file the device cannot play.
    /// </summary>
    public Visibility BladeChromaImportVisibility => SupportsMatrixLighting
        ? Visibility.Visible
        : Visibility.Collapsed;

    /// <summary>What the shell last pushed as the lighting shadow, shared with the Blade editor.</summary>
    internal bool IsChromaIntegrationEnabled => _chromaIntegrationEnabled;

    internal string ShadowFingerprint
    {
        get => _lightingShadowFingerprint;
        set => _lightingShadowFingerprint = value;
    }

    internal string LightingDevicePath
    {
        get => _bladeLightingDevicePath;
        set => _bladeLightingDevicePath = value;
    }

    /// <summary>A recovered Blade Fn session can exit software mode; replay the resolved effect.</summary>
    internal void InvalidateBladeLightingRestore() => _lightingShadowFingerprint = string.Empty;

    internal void SetChromaIntegrationEnabled(bool enabled)
    {
        if (_chromaIntegrationEnabled == enabled) return;
        _chromaIntegrationEnabled = enabled;
        RaiseChromaVisibilityChanged();
        _setRazerHidChroma(enabled);
    }

    public async Task PrepareForSuspendAsync()
    {
        await SetDisplayAvailableAsync(false).ConfigureAwait(false);

        var error = await _stopFanForSuspend().ConfigureAwait(false);
        if (error is not null)
        {
            _diagnosticLog.TryWrite("blade-fan", $"suspend restore incomplete: {error}");
        }
    }

    internal async Task<string?> ApplyLoadedProfileAsync(
        DeviceDescriptor? blade,
        PowerSourceKind powerState,
        CancellationToken cancellationToken,
        bool restoreFromStudio = false,
        ProfileDocument? document = null,
        bool bladeOnly = false,
        string? profileName = null)
    {
        if (_bladeLightingController is null && !UsesFirmwareKeyboardLighting)
        {
            return null;
        }

        if (blade is null || blade.Access != DeviceAccessState.Available)
        {
            if (_bladeLightingDevicePath.Length > 0 && _bladeLightingController is not null)
            {
                try
                {
                    await _bladeLightingController.StopAsync();
                }
                catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
                {
                    _diagnosticLog.TryWrite("keyboard-lighting", $"disconnect restore failed: {exception}");
                }
            }

            _bladeLightingDevicePath = string.Empty;
            _lightingShadowFingerprint = string.Empty;
            return null;
        }

        if (!restoreFromStudio && StudioLightingActive?.Invoke() == true)
        {
            return null;
        }

        IReadOnlyList<DeviceDescriptor> devices = restoreFromStudio || bladeOnly
            ? [blade]
            : _deviceDescriptors();
        if (!_isDisplayAvailable())
        {
            var offFingerprint = $"display-off\n{blade.Id}";
            if (StringComparer.Ordinal.Equals(_lightingShadowFingerprint, offFingerprint))
            {
                return null;
            }
            try
            {
                if (UsesFirmwareKeyboardLighting)
                {
                    await _deviceTelemetryReader.SetBlade2023KeyboardEffectAsync(
                        devices,
                        BladeLighting2023Effect.Off,
                        cancellationToken).ConfigureAwait(false);
                }
                else if (CanApplyLightingEffects)
                {
                    await _bladeLightingController!.ApplyAsync(
                        devices,
                        BladeLightingEffect.Off,
                        cancellationToken).ConfigureAwait(false);
                }

                _bladeLightingDevicePath = blade.Id;
                _lightingShadowFingerprint = offFingerprint;
                return null;
            }
            catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
            {
                _bladeLightingDevicePath = string.Empty;
                _lightingShadowFingerprint = string.Empty;
                return RuntimeErrors.Format(exception);
            }
        }

        var profileDocument = document ?? _getProfile();
        var effectiveProfileName = profileName ?? profileDocument.ActiveProfileName;
        if (profileDocument.Profiles.TryGetValue(effectiveProfileName, out var selectedProfile) &&
            ProfileDeviceBindings.IsExcluded(selectedProfile, ProfileResolver.GetDeviceKey(blade)))
        {
            return null;
        }
        var resolved = ProfileResolver.Resolve(
            profileDocument, blade, powerState, effectiveProfileName);
        var profile = resolved.Lighting;
        var lightingEnabled = resolved.Blade.LightingEnabled ?? true;
        var chromaOverrideEnabled = resolved.Blade.ChromaOverrideEnabled ?? true;
        // An empty effect means "inherit": leave the firmware lighting alone instead
        // of turning it off. An explicit off still parses and writes Off below.
        if (lightingEnabled && string.IsNullOrWhiteSpace(profile.Effect))
        {
            _lightingShadowFingerprint = string.Empty;
            return null;
        }
        string fingerprint;
        BladeLightingEffect effect;
        try
        {
            effect = lightingEnabled
                ? BladeLightingProfileCodec.Parse(profile)
                : BladeLightingEffect.Off;
            if (effect.Mode == BladeLightingMode.ChromaFile &&
                effect.ChromaAnimation is null)
            {
                _lightingShadowFingerprint = string.Empty;
                return AppStrings.Text("BladeChromaFileMissing");
            }
            fingerprint = CreateFingerprint(
                profile,
                blade.Id,
                powerState,
                lightingEnabled,
                chromaOverrideEnabled,
                profileName ?? profileDocument.ActiveProfileName);
        }
        catch (InvalidOperationException exception)
        {
            _lightingShadowFingerprint = string.Empty;
            return exception.Message;
        }

        if (StringComparer.Ordinal.Equals(_lightingShadowFingerprint, fingerprint))
        {
            return null;
        }

        if (!CanApplyLightingEffects)
        {
            _bladeLightingDevicePath = string.Empty;
            _lightingShadowFingerprint = string.Empty;
            return null;
        }

        if (UsesFirmwareKeyboardLighting)
        {
            return await ApplyFirmwareKeyboardLightingProfileAsync(
                blade,
                effect,
                resolved.Blade.KeyboardBrightness,
                profile,
                powerState,
                lightingEnabled,
                chromaOverrideEnabled,
                cancellationToken,
                devices).ConfigureAwait(false);
        }

        if (_bladeLightingDevicePath.Length > 0 &&
            _bladeLightingController is not null &&
            !StringComparer.OrdinalIgnoreCase.Equals(_bladeLightingDevicePath, blade.Id))
        {
            try
            {
                await _bladeLightingController.StopAsync();
            }
            catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
            {
                _diagnosticLog.TryWrite("keyboard-lighting", $"path-change restore failed: {exception}");
            }
        }

        try
        {
            await _bladeLightingController!.ApplyAsync(devices, effect, cancellationToken);
            _bladeLightingDevicePath = blade.Id;
            _lightingShadowFingerprint = fingerprint;
            _ = ObserveRuntime(_bladeLightingController.RuntimeCompletion);
            return null;
        }
        catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
        {
            _bladeLightingDevicePath = string.Empty;
            _lightingShadowFingerprint = string.Empty;
            return RuntimeErrors.Format(exception);
        }
    }

    /// <summary>
    /// Applies a resolved profile on models that render keyboard lighting in firmware. They have no matrix
    /// frame path, so brightness and the firmware effect reach the device through the
    /// telemetry reader instead of the lighting controller.
    /// </summary>
    private async Task<string?> ApplyFirmwareKeyboardLightingProfileAsync(
        DeviceDescriptor blade,
        BladeLightingEffect effect,
        byte? keyboardBrightness,
        LightingProfile lightingProfile,
        PowerSourceKind powerState,
        bool lightingEnabled,
        bool chromaOverrideEnabled,
        CancellationToken cancellationToken,
        IReadOnlyList<DeviceDescriptor> devices)
    {
        try
        {
            if (keyboardBrightness is byte brightness)
            {
                _ = await _deviceTelemetryReader.SetBladeKeyboardBrightnessAsync(
                    devices,
                    brightness,
                    cancellationToken).ConfigureAwait(false);
            }

            var target = BladeLighting2023Admitted.Allows(effect.Mode)
                ? BladeLighting2023Admitted.ToWireEffect(effect.Mode)
                : BladeLighting2023Effect.Off;
            _blade._bladeKeyboardEffect2023 = await _deviceTelemetryReader
                .SetBlade2023KeyboardEffectAsync(devices, target, cancellationToken)
                .ConfigureAwait(false);

            _bladeLightingDevicePath = blade.Id;
            _lightingShadowFingerprint = CreateFingerprint(
                lightingProfile,
                blade.Id,
                powerState,
                lightingEnabled,
                chromaOverrideEnabled);
            return null;
        }
        catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
        {
            _bladeLightingDevicePath = string.Empty;
            _lightingShadowFingerprint = string.Empty;
            return RuntimeErrors.Format(exception);
        }
    }

    private BladeLightingDialect LightingDialect => _lightingDialect();
    private bool UsesFirmwareKeyboardLighting => LightingDialect == BladeLightingDialect.FirmwareEffect;
    private bool SupportsMatrixLighting => LightingDialect is
        BladeLightingDialect.LedMatrix710 or BladeLightingDialect.LedMatrixBlade or
        BladeLightingDialect.LedMatrixBlade2 or
        BladeLightingDialect.LedMatrix2026;
    private bool CanApplyLightingEffects => UsesFirmwareKeyboardLighting || SupportsMatrixLighting ||
        LightingDialect == BladeLightingDialect.LedMatrixBlade;

    internal string CreateFingerprint(
        LightingProfile profile,
        string devicePath,
        PowerSourceKind powerState,
        bool lightingEnabled = true,
        bool chromaOverrideEnabled = true,
        string? profileName = null) =>
        $"{profileName ?? _getProfile().ActiveProfileName}\n{powerState}\n{lightingEnabled}\n{chromaOverrideEnabled}\n{BladeLightingProfileCodec.Fingerprint(profile, devicePath)}";

    internal async Task RestoreBladeLightingAfterExternalAsync(string? instanceId = null)
    {
        if (_bladeLightingController is null && !UsesFirmwareKeyboardLighting)
        {
            if (instanceId is not null)
                throw new InvalidOperationException("The Blade lighting controller is unavailable.");
            return;
        }

        await _deviceOperationGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var blade = _deviceDescriptors().FirstOrDefault(device =>
                DeviceProtocolFamilies.IsBlade(device.ProtocolFamily) &&
                device.Access == DeviceAccessState.Available &&
                (instanceId is null || StringComparer.OrdinalIgnoreCase.Equals(device.Id, instanceId)));
            if (instanceId is not null &&
                (blade is null || !CanApplyLightingEffects))
                throw new InvalidOperationException($"Blade lighting instance {instanceId} is offline or unavailable.");
            if (instanceId is not null && _bladeLightingDevicePath.Length > 0 &&
                !StringComparer.OrdinalIgnoreCase.Equals(_bladeLightingDevicePath, instanceId))
                throw new InvalidOperationException("The Blade lighting controller belongs to another instance.");

            _lightingShadowFingerprint = string.Empty;
            var error = await ApplyLoadedProfileAsync(
                blade,
                _currentPowerSource(),
                CancellationToken.None,
                restoreFromStudio: instanceId is not null).ConfigureAwait(false);
            if (instanceId is not null && error is not null)
                throw new InvalidOperationException(error);
        }
        finally
        {
            _deviceOperationGate.Release();
        }
    }

    internal bool IsBladeChromaOverrideEnabled()
    {
        var blade = _deviceDescriptors().FirstOrDefault(device =>
            DeviceProtocolFamilies.IsBlade(device.ProtocolFamily));
        if (blade is null)
        {
            return true;
        }

        var resolved = ProfileResolver.Resolve(_getProfile(), blade, _currentPowerSource()).Blade;
        return (resolved.ChromaOverrideEnabled ?? true) && (resolved.LightingEnabled ?? true);
    }

    internal void RaiseChromaVisibilityChanged()
    {
        OnPropertyChanged(nameof(BladeChromaOverrideVisibility));
        OnPropertyChanged(nameof(BladeChromaImportVisibility));
    }

    internal async Task ObserveRuntime(Task completion)
    {
        try
        {
            await completion.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (RuntimeErrors.IsExpected(exception) || exception is AggregateException)
        {
            try
            {
                await _runLightingOnDispatcherAsync(() =>
                {
                    if (_bladeLightingController?.RuntimeCompletion == completion)
                    {
                        // Do not reopen denied capture on every device refresh. Manual apply bypasses the fingerprint.
                        if (exception is not AmbientCaptureException
                            { Failure: AmbientCaptureFailure.PermissionDenied or AmbientCaptureFailure.Unsupported })
                            _lightingShadowFingerprint = string.Empty;
                        _bladeLightingDevicePath = string.Empty;
                        _setDeviceOperationError(AppStrings.FormatText("LightingRuntimeError",
                            RuntimeErrors.Format(exception)));
                    }
                    return Task.CompletedTask;
                }).ConfigureAwait(false);
            }
            catch (Exception reportError)
            {
                // Both callers discard this observer, so reporting must not fault it.
                _diagnosticLog.TryWrite("keyboard-lighting",
                    $"runtime error report failed: {exception}; reporting failed: {reportError}");
            }
        }
        catch (Exception exception)
        {
            _diagnosticLog.TryWrite("keyboard-lighting", $"unexpected runtime failure: {exception}");
        }
    }

    private void OnPropertyChanged(string? propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
