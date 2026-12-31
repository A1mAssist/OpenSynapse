using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// Razer camera page. Values are read and written through the matching RzNative DLL.
/// Numeric ranges are not exposed by the DLL, so edits are validated by the native
/// readback and rolled back on rejection instead of inventing a shared range.
/// </summary>
public sealed class RazerKiyoViewModel : INotifyPropertyChanged, IDisposable
{
    private sealed record KiyoPreset(
        int Brightness,
        int Contrast,
        int Saturation,
        int WhiteBalanceTemperature,
        bool WhiteBalanceAuto);

    private const int CustomPresetIndex = 4;
    private static readonly KiyoPreset[] Presets =
    [
        new(128, 128, 128, 4000, true),
        new(128, 128, 128, 3950, false),
        new(121, 146, 136, 3950, true),
        new(128, 128, 128, 5000, false),
        new(128, 128, 128, 5000, true),
    ];

    private readonly Func<CancellationToken, Task<RazerKiyoService?>> _connect;
    private readonly Func<ProfileDocument>? _getProfile;
    private readonly Func<CancellationToken, Task<bool>>? _saveProfile;
    private RazerKiyoService? _service;
    private RazerKiyoValue? _brightness;
    private RazerKiyoValue? _contrast;
    private RazerKiyoValue? _saturation;
    private RazerKiyoValue? _whiteBalance;
    private RazerKiyoValue? _focus;
    private RazerKiyoValue? _zoom;
    private bool _isBusy;
    private bool _disposed;
    private bool _whiteBalanceAuto;
    private bool _focusAuto;
    private bool _applyingPreset;
    private int _brightnessValue;
    private int _contrastValue;
    private int _saturationValue;
    private int _whiteBalanceTemperatureValue;
    private int _focusValue;
    private int _selectedPresetIndex = CustomPresetIndex;
    private string _firmwareText = "--";
    private string _serialText = "--";
    private string _statusText = string.Empty;
    private string _errorText = string.Empty;

    public RazerKiyoViewModel(
        Action<string>? diagnostic = null,
        Func<ProfileDocument>? getActiveProfile = null,
        Func<CancellationToken, Task<bool>>? saveProfileAsync = null)
        : this(
            cancellationToken => RazerKiyoService.ConnectAsync(diagnostic, cancellationToken),
            getActiveProfile,
            saveProfileAsync)
    {
    }

    internal RazerKiyoViewModel(
        Func<CancellationToken, Task<RazerKiyoService?>> connect,
        Func<ProfileDocument>? getActiveProfile = null,
        Func<CancellationToken, Task<bool>>? saveProfileAsync = null)
    {
        _connect = connect ?? throw new ArgumentNullException(nameof(connect));
        _getProfile = getActiveProfile;
        _saveProfile = saveProfileAsync;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsConnected => !_disposed && _service is not null;
    public string Name => _service?.Name ?? RazerKiyoService.DeviceName;
    public string CategoryText => AppStrings.Text("KiyoCategory");
    public string Identity => _service?.Identity ?? $"VID_1532 / PID_{RazerKiyoDevices.DefaultProductId:X4}";
    public string IconGlyph => "\uE722";
    public DeviceCategory HardwareCategory => DeviceCategory.Accessory;
    public string StatusText => !string.IsNullOrWhiteSpace(_statusText)
        ? _statusText
        : AppStrings.Text(
            _service is { IsAvailable: true } ? "KiyoStatusConnected" : "KiyoStatusNotConnected");
    public string FirmwareText => _firmwareText;
    public string SerialText => _serialText;
    public int ProtocolTotalCount => 8;
    public int ProtocolAvailableCount =>
        (_brightness is not null ? 1 : 0) +
        (_contrast is not null ? 1 : 0) +
        (_saturation is not null ? 1 : 0) +
        (_whiteBalance is not null ? 1 : 0) +
        (_focus is not null ? 1 : 0) +
        (_zoom is not null ? 1 : 0) +
        (_firmwareText != "--" ? 1 : 0) +
        (_serialText != "--" ? 1 : 0);
    public string CapabilityText =>
        AppStrings.FormatText("ProtocolAvailableCount", ProtocolAvailableCount, ProtocolTotalCount);
    public string BrightnessText => FormatValue(_brightness);
    public string ContrastText => FormatValue(_contrast);
    public string SaturationText => FormatValue(_saturation);
    public string WhiteBalanceText => FormatAutoValue(_whiteBalance);
    public string FocusText => FormatAutoValue(_focus);
    public string ZoomText => FormatAutoValue(_zoom);
    public IReadOnlyList<string> PresetOptions =>
    [
        AppStrings.Text("KiyoPresetDefault"),
        AppStrings.Text("KiyoPresetCool"),
        AppStrings.Text("KiyoPresetVibrant"),
        AppStrings.Text("KiyoPresetWarm"),
        AppStrings.Text("KiyoPresetCustom"),
    ];

    public int SelectedPresetIndex
    {
        get => _selectedPresetIndex;
        set
        {
            if (value < 0 || value > CustomPresetIndex)
            {
                return;
            }

            var index = value;
            if (!SetField(ref _selectedPresetIndex, index) || _applyingPreset ||
                index >= CustomPresetIndex)
            {
                return;
            }

            var preset = Presets[index];
            _applyingPreset = true;
            try
            {
                _brightnessValue = preset.Brightness;
                _contrastValue = preset.Contrast;
                _saturationValue = preset.Saturation;
                _whiteBalanceTemperatureValue = preset.WhiteBalanceTemperature;
                _whiteBalanceAuto = preset.WhiteBalanceAuto;
            }
            finally
            {
                _applyingPreset = false;
            }

            OnPropertyChanged(nameof(BrightnessValue));
            OnPropertyChanged(nameof(ContrastValue));
            OnPropertyChanged(nameof(SaturationValue));
            OnPropertyChanged(nameof(WhiteBalanceTemperatureValue));
            OnPropertyChanged(nameof(IsWhiteBalanceAuto));
            NotifyEditorState();
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (_disposed && !value)
            {
                _isBusy = false;
                Dispose();
                return;
            }
            if (SetField(ref _isBusy, value)) NotifyEditorState();
        }
    }

    public bool CanEdit => !_disposed && !IsBusy && _service is { IsAvailable: true };
    public bool CanEditBrightness => CanEdit &&
        _brightness is not null &&
        (_service?.Api.HasFlag(RazerKiyoApi.WriteBrightness) ?? false);
    public bool CanEditContrast => CanEdit &&
        _contrast is not null &&
        (_service?.Api.HasFlag(RazerKiyoApi.WriteContrast) ?? false);
    public bool CanEditSaturation => CanEdit &&
        _saturation is not null &&
        (_service?.Api.HasFlag(RazerKiyoApi.WriteSaturation) ?? false);
    public bool CanEditWhiteBalance => CanEdit &&
        _whiteBalance is not null &&
        (_service?.Api.HasFlag(RazerKiyoApi.WriteWhiteBalance) ?? false);
    public bool CanEditWhiteBalanceTemperature => CanEditWhiteBalance && !IsWhiteBalanceAuto;
    public bool CanEditFocus => CanEdit &&
        _focus is not null &&
        (_service?.Api.HasFlag(RazerKiyoApi.WriteCameraFocus) ?? false);
    public bool CanEditFocusValue => CanEditFocus && !IsFocusAuto;
    public bool CanApplySettings => CanEditBrightness || CanEditContrast || CanEditSaturation ||
        CanEditWhiteBalance || CanEditFocus;
    public bool CanApplyWhiteBalance => CanApplySettings;
    public bool CanApplyPreset => CanEditBrightness && CanEditContrast &&
        CanEditSaturation && CanEditWhiteBalance;

    public int BrightnessValue
    {
        get => _brightnessValue;
        set
        {
            if (SetField(ref _brightnessValue, value))
            {
                UpdatePresetSelectionFromValues();
            }
        }
    }

    public int ContrastValue
    {
        get => _contrastValue;
        set
        {
            if (SetField(ref _contrastValue, value))
            {
                UpdatePresetSelectionFromValues();
            }
        }
    }

    public int SaturationValue
    {
        get => _saturationValue;
        set
        {
            if (SetField(ref _saturationValue, value))
            {
                UpdatePresetSelectionFromValues();
            }
        }
    }

    public int WhiteBalanceTemperatureValue
    {
        get => _whiteBalanceTemperatureValue;
        set
        {
            if (SetField(ref _whiteBalanceTemperatureValue, value))
            {
                UpdatePresetSelectionFromValues();
            }
        }
    }

    public bool IsWhiteBalanceAuto
    {
        get => _whiteBalanceAuto;
        set
        {
            if (!SetField(ref _whiteBalanceAuto, value))
            {
                return;
            }

            OnPropertyChanged(nameof(CanEditWhiteBalanceTemperature));
            UpdatePresetSelectionFromValues();
        }
    }

    public int FocusValue
    {
        get => _focusValue;
        set => SetField(ref _focusValue, value);
    }

    public bool IsFocusAuto
    {
        get => _focusAuto;
        set
        {
            if (SetField(ref _focusAuto, value))
            {
                OnPropertyChanged(nameof(CanEditFocusValue));
                OnPropertyChanged(nameof(CanApplySettings));
            }
        }
    }

    public string ErrorText => _errorText;
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);

    public Task RefreshAsync(CancellationToken cancellationToken = default) => LoadAsync(cancellationToken);

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy || _disposed) return;
        IsBusy = true;
        try
        {
            // Keep the unavailable row visible during rediscovery. Resume on the XAML thread.
            if (_service is not { IsAvailable: true })
            {
                var replacement = await _connect(cancellationToken);
                _service?.Dispose();
                _service = replacement;
            }
            if (_disposed || _service is not { } service) return;

            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(Identity));
            var snapshot = await Task.Run(service.ReadSnapshot, cancellationToken);
            if (_disposed) return;
            cancellationToken.ThrowIfCancellationRequested();
            Apply(snapshot);
            await ApplyPersistedProfileAsync(PowerSourceKind.Unknown, cancellationToken);
            if (_disposed) return;
            snapshot = await Task.Run(service.ReadSnapshot, cancellationToken);
            if (_disposed) return;
            cancellationToken.ThrowIfCancellationRequested();
            Apply(snapshot);
            SetError(string.Empty);
            _statusText = AppStrings.Text("KiyoStatusRead");
            OnPropertyChanged(nameof(StatusText));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            // Keep the service so a transient read failure does not remove the device page.
            if (!_disposed) SetError(AppStrings.FormatText("KiyoErrorRead", exception.Message));
        }
        finally
        {
            IsBusy = false;
        }
    }

    [ProfileSetting("kiyo.camera", DeviceCategory.Accessory)]
    public async Task ApplyCameraSettingsAsync(CancellationToken cancellationToken = default)
    {
        var service = _service;
        if (service is null || IsBusy || !CanApplySettings)
        {
            return;
        }

        IsBusy = true;
        var original = new RazerKiyoSnapshot(
            _brightness,
            _contrast,
            _saturation,
            _whiteBalance,
            _focus,
            _zoom,
            _firmwareText,
            _serialText);
        var desired = new DesiredKiyoValues(
            BrightnessValue,
            ContrastValue,
            SaturationValue,
            WhiteBalanceTemperatureValue,
            IsWhiteBalanceAuto,
            FocusValue,
            IsFocusAuto);
        RazerKiyoSnapshot? applied = null;
        try
        {
            var updated = await Task.Run(
                    () => ApplyCameraSettings(service, original, desired),
                    cancellationToken)
                .ConfigureAwait(true);
            applied = updated;
            if (!await PeripheralProfileStore.SaveAsync(
                    _getProfile?.Invoke(),
                    _saveProfile,
                    ProfileDeviceKey,
                    device =>
                    {
                        device.Kiyo ??= new KiyoProfileSettings();
                        if (updated.Brightness is { } brightness)
                        {
                            device.Kiyo.Brightness = brightness.Value;
                        }
                        if (updated.Contrast is { } contrast)
                        {
                            device.Kiyo.Contrast = contrast.Value;
                        }
                        if (updated.Saturation is { } saturation)
                        {
                            device.Kiyo.Saturation = saturation.Value;
                        }
                        if (updated.WhiteBalance is { } whiteBalance)
                        {
                            device.Kiyo.WhiteBalanceAuto = whiteBalance.IsAuto;
                            device.Kiyo.WhiteBalanceTemperature = whiteBalance.Value;
                        }
                        if (updated.Focus is { } focus)
                        {
                            device.Kiyo.FocusAuto = focus.IsAuto;
                            device.Kiyo.FocusValue = focus.Value;
                        }
                    },
                    cancellationToken))
            {
                await RestoreCameraSettingsAsync(service, original, updated).ConfigureAwait(true);
                Apply(original);
                SetError(AppStrings.Text("RazerHidSettingProfileSaveFailed"));
                return;
            }

            Apply(updated);
            _statusText = AppStrings.Text("KiyoWhiteBalanceApplied");
            OnPropertyChanged(nameof(StatusText));
            SetError(string.Empty);
        }
        catch (OperationCanceledException)
        {
            if (applied is not null)
            {
                await RestoreCameraSettingsAsync(service, original, applied).ConfigureAwait(true);
                Apply(original);
            }
            throw;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            if (applied is not null)
            {
                await RestoreCameraSettingsAsync(service, original, applied).ConfigureAwait(true);
                Apply(original);
            }
            SetError(AppStrings.FormatText("KiyoWhiteBalanceError", exception.Message));
        }
        finally
        {
            IsBusy = false;
            NotifyEditorState();
        }
    }

    [NotProfileScoped]
    public async Task ApplyPersistedProfileAsync(
        PowerSourceKind powerSource,
        CancellationToken cancellationToken = default)
    {
        if (_service is null || _getProfile?.Invoke() is not { } document)
        {
            return;
        }

        var descriptor = new DeviceDescriptor(
            ProfileDeviceKey,
            Name,
            0x1532,
            _service.ProductId,
            DeviceAccessState.Available,
            DeviceCapabilityState.PendingValidation,
            0,
            1,
            2,
            "kiyo",
            DeviceCategory.Accessory);
        var applier = new AccessoryProfileApplier();
        await applier.ApplyAsync(
            new DeviceProfileApplyContext(
                document,
                descriptor,
                powerSource,
                ProfileResolver.Resolve(document, descriptor, powerSource)),
            cancellationToken);
    }

    [NotProfileScoped]
    public async Task OpenSettingsAsync(CancellationToken cancellationToken = default)
    {
        if (_service is not { IsAvailable: true } || IsBusy)
        {
            return;
        }

        try
        {
            var opened = await Task.Run(_service.OpenSettings, cancellationToken).ConfigureAwait(true);
            if (!opened)
            {
                SetError(AppStrings.Text("KiyoSettingsError"));
            }
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            SetError(AppStrings.FormatText("KiyoSettingsErrorText", exception.Message));
        }
    }

    public void RefreshLocalization() =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

    public void Dispose()
    {
        _disposed = true;
        if (IsBusy) return; // Do not unload the native DLL under an in-flight read or write.
        _service?.Dispose();
        _service = null;
    }

    private string ProfileDeviceKey => string.IsNullOrWhiteSpace(_serialText) ||
        string.Equals(_serialText, "--", StringComparison.Ordinal)
            ? $"1532:{(_service?.ProductId ?? RazerKiyoDevices.DefaultProductId):X4}"
            : _serialText;

    private readonly record struct DesiredKiyoValues(
        int Brightness,
        int Contrast,
        int Saturation,
        int WhiteBalanceTemperature,
        bool WhiteBalanceAuto,
        int FocusValue,
        bool FocusAuto);

    private static RazerKiyoSnapshot ApplyCameraSettings(
        RazerKiyoService service,
        RazerKiyoSnapshot original,
        DesiredKiyoValues desired)
    {
        var rollback = new Stack<Action>();
        var current = original;
        try
        {
            if (original.Brightness is { } brightness &&
                brightness.Value != desired.Brightness)
            {
                RequireWrite(service.Api, RazerKiyoApi.WriteBrightness, "Brightness");
                var updated = service.SetBrightness(desired.Brightness);
                rollback.Push(() => TryRestore(() => service.SetBrightness(brightness.Value)));
                current = current with { Brightness = updated };
            }

            if (original.Contrast is { } contrast &&
                contrast.Value != desired.Contrast)
            {
                RequireWrite(service.Api, RazerKiyoApi.WriteContrast, "Contrast");
                var updated = service.SetContrast(desired.Contrast);
                rollback.Push(() => TryRestore(() => service.SetContrast(contrast.Value)));
                current = current with { Contrast = updated };
            }

            if (original.Saturation is { } saturation &&
                saturation.Value != desired.Saturation)
            {
                RequireWrite(service.Api, RazerKiyoApi.WriteSaturation, "Saturation");
                var updated = service.SetSaturation(desired.Saturation);
                rollback.Push(() => TryRestore(() => service.SetSaturation(saturation.Value)));
                current = current with { Saturation = updated };
            }

            if (original.WhiteBalance is { } whiteBalance)
            {
                var target = new RazerKiyoValue(
                    desired.WhiteBalanceTemperature,
                    desired.WhiteBalanceAuto);
                if (whiteBalance != target)
                {
                    RequireWrite(service.Api, RazerKiyoApi.WriteWhiteBalance, "White balance");
                    var updated = service.SetWhiteBalance(
                        desired.WhiteBalanceTemperature,
                        desired.WhiteBalanceAuto);
                    rollback.Push(() => TryRestore(() =>
                        service.SetWhiteBalance(whiteBalance.Value, whiteBalance.IsAuto)));
                    current = current with { WhiteBalance = updated };
                }
            }

            if (original.Focus is { } focus)
            {
                var target = new RazerKiyoValue(desired.FocusValue, desired.FocusAuto);
                if (focus != target)
                {
                    RequireWrite(service.Api, RazerKiyoApi.WriteCameraFocus, "Focus");
                    var updated = service.SetCameraFocus(
                        desired.FocusValue,
                        desired.FocusAuto);
                    rollback.Push(() => TryRestore(() =>
                        service.SetCameraFocus(focus.Value, focus.IsAuto)));
                    current = current with { Focus = updated };
                }
            }

            return current;
        }
        catch
        {
            while (rollback.Count > 0)
            {
                rollback.Pop()();
            }

            throw;
        }
    }

    private static Task RestoreCameraSettingsAsync(
        RazerKiyoService service,
        RazerKiyoSnapshot original,
        RazerKiyoSnapshot updated) =>
        Task.Run(() => RestoreCameraSettings(service, original, updated));

    private static void RestoreCameraSettings(
        RazerKiyoService service,
        RazerKiyoSnapshot original,
        RazerKiyoSnapshot updated)
    {
        if (updated.Brightness is { } brightness &&
            original.Brightness is { } originalBrightness &&
            brightness.Value != originalBrightness.Value)
        {
            TryRestore(() => service.SetBrightness(originalBrightness.Value));
        }
        if (updated.Contrast is { } contrast &&
            original.Contrast is { } originalContrast &&
            contrast.Value != originalContrast.Value)
        {
            TryRestore(() => service.SetContrast(originalContrast.Value));
        }
        if (updated.Saturation is { } saturation &&
            original.Saturation is { } originalSaturation &&
            saturation.Value != originalSaturation.Value)
        {
            TryRestore(() => service.SetSaturation(originalSaturation.Value));
        }
        if (updated.WhiteBalance is { } whiteBalance &&
            original.WhiteBalance is { } originalWhiteBalance &&
            whiteBalance != originalWhiteBalance)
        {
            TryRestore(() => service.SetWhiteBalance(
                originalWhiteBalance.Value,
                originalWhiteBalance.IsAuto));
        }
        if (updated.Focus is { } focus &&
            original.Focus is { } originalFocus &&
            focus != originalFocus)
        {
            TryRestore(() => service.SetCameraFocus(
                originalFocus.Value,
                originalFocus.IsAuto));
        }
    }

    private static void RequireWrite(RazerKiyoApi api, RazerKiyoApi flag, string label)
    {
        if (!api.HasFlag(flag))
        {
            throw new NotSupportedException($"{label} is read-only.");
        }
    }

    private static void TryRestore(Action restore)
    {
        try
        {
            restore();
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            // The primary write/save error is the actionable one; rollback is best effort.
        }
    }

    private void Apply(RazerKiyoSnapshot snapshot)
    {
        _brightness = snapshot.Brightness;
        _contrast = snapshot.Contrast;
        _saturation = snapshot.Saturation;
        _whiteBalance = snapshot.WhiteBalance;
        _focus = snapshot.Focus;
        _zoom = snapshot.Zoom;
        _brightnessValue = snapshot.Brightness?.Value ?? _brightnessValue;
        _contrastValue = snapshot.Contrast?.Value ?? _contrastValue;
        _saturationValue = snapshot.Saturation?.Value ?? _saturationValue;
        _whiteBalanceAuto = snapshot.WhiteBalance?.IsAuto ?? false;
        _whiteBalanceTemperatureValue =
            snapshot.WhiteBalance?.Value ?? _whiteBalanceTemperatureValue;
        _focusAuto = snapshot.Focus?.IsAuto ?? false;
        _focusValue = snapshot.Focus?.Value ?? _focusValue;
        _firmwareText = string.IsNullOrWhiteSpace(snapshot.FirmwareVersion) ? "--" : snapshot.FirmwareVersion;
        _serialText = string.IsNullOrWhiteSpace(snapshot.SerialNumber) ? "--" : snapshot.SerialNumber;
        UpdatePresetSelectionFromValues();
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Identity));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(FirmwareText));
        OnPropertyChanged(nameof(SerialText));
        OnPropertyChanged(nameof(BrightnessText));
        OnPropertyChanged(nameof(ContrastText));
        OnPropertyChanged(nameof(SaturationText));
        OnPropertyChanged(nameof(WhiteBalanceText));
        OnPropertyChanged(nameof(FocusText));
        OnPropertyChanged(nameof(ZoomText));
        OnPropertyChanged(nameof(BrightnessValue));
        OnPropertyChanged(nameof(ContrastValue));
        OnPropertyChanged(nameof(SaturationValue));
        OnPropertyChanged(nameof(WhiteBalanceTemperatureValue));
        OnPropertyChanged(nameof(FocusValue));
        OnPropertyChanged(nameof(IsWhiteBalanceAuto));
        OnPropertyChanged(nameof(IsFocusAuto));
        OnPropertyChanged(nameof(ProtocolAvailableCount));
        OnPropertyChanged(nameof(CapabilityText));
        NotifyEditorState();
    }

    private void UpdatePresetSelectionFromValues()
    {
        if (_applyingPreset)
        {
            return;
        }

        var index = CustomPresetIndex;
        for (var candidate = 0; candidate < Presets.Length - 1; candidate++)
        {
            var preset = Presets[candidate];
            if (preset.Brightness == _brightnessValue &&
                preset.Contrast == _contrastValue &&
                preset.Saturation == _saturationValue &&
                preset.WhiteBalanceTemperature == _whiteBalanceTemperatureValue &&
                preset.WhiteBalanceAuto == _whiteBalanceAuto)
            {
                index = candidate;
                break;
            }
        }

        if (_selectedPresetIndex == index)
        {
            return;
        }

        _selectedPresetIndex = index;
        OnPropertyChanged(nameof(SelectedPresetIndex));
    }

    private void NotifyEditorState()
    {
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanEditBrightness));
        OnPropertyChanged(nameof(CanEditContrast));
        OnPropertyChanged(nameof(CanEditSaturation));
        OnPropertyChanged(nameof(CanEditWhiteBalance));
        OnPropertyChanged(nameof(CanEditWhiteBalanceTemperature));
        OnPropertyChanged(nameof(CanEditFocus));
        OnPropertyChanged(nameof(CanEditFocusValue));
        OnPropertyChanged(nameof(CanApplySettings));
        OnPropertyChanged(nameof(CanApplyWhiteBalance));
        OnPropertyChanged(nameof(CanApplyPreset));
    }

    private static string FormatValue(RazerKiyoValue? value) =>
        value is { } reading ? reading.Value.ToString(CultureInfo.InvariantCulture) : "--";

    private static string FormatAutoValue(RazerKiyoValue? value) =>
        value is { } reading
            ? reading.Value.ToString(CultureInfo.InvariantCulture) +
              (reading.IsAuto ? $" ({AppStrings.Text("KiyoAuto")})" : string.Empty)
            : "--";

    private void SetError(string error)
    {
        _errorText = error;
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(HasError));
    }

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or COMException or
            NotSupportedException or UnauthorizedAccessException or ArgumentException or
            BadImageFormatException or DllNotFoundException or EntryPointNotFoundException or Win32Exception;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new(propertyName));
}
