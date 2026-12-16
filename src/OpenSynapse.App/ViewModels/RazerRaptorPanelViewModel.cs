using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// Optional native panel tuning for Raptor 27 (0F12 / 0F28). The Chroma card owns
/// lighting independently; this view model only appears when the pinned
/// ScarlettNative 1.0.11.0 component answers for the selected monitor.
/// </summary>
public sealed class RazerRaptorPanelViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private static readonly int[] ColorPresetValues = [5, 12, 4, 8, 1, 11];

    private readonly ushort _productId;
    private readonly Action<string>? _diagnostic;
    private readonly Func<ProfileDocument>? _getProfile;
    private readonly Func<CancellationToken, Task<bool>>? _saveProfile;
    private RazerRaptorScarlettService? _service;
    private bool _available;
    private bool _isBusy;
    private bool _disposed;
    private string? _expectedSerial;
    private string _errorText = string.Empty;
    private string _statusText = string.Empty;
    private int _selectedDisplayModeIndex;
    private double _brightness = 80;
    private double _contrast = 50;
    private int _selectedOverdriveIndex = 1;
    private int _selectedGammaIndex = 2;
    private int _selectedColorPresetIndex;
    private double _redPercent = 50;
    private double _greenPercent = 50;
    private double _bluePercent = 50;
    private int _selectedGamutIndex;
    private bool _thxCinemaEnabled;

    public RazerRaptorPanelViewModel(
        ushort productId,
        Action<string>? diagnostic = null,
        Func<ProfileDocument>? getActiveProfile = null,
        Func<CancellationToken, Task<bool>>? saveProfileAsync = null)
    {
        _productId = productId;
        _diagnostic = diagnostic;
        _getProfile = getActiveProfile;
        _saveProfile = saveProfileAsync;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ushort ProductId => _productId;
    public bool SupportsGamut => RazerRaptorScarlettService.SupportsGamutFor(_productId);
    public bool SupportsThx => RazerRaptorScarlettService.SupportsThxFor(_productId);
    public Visibility PanelVisibility => _available ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CustomDisplayVisibility =>
        _available && SelectedDisplayModeIndex == RazerRaptorScarlettService.CustomDisplayMode
            ? Visibility.Visible
            : Visibility.Collapsed;
    public Visibility CustomColorVisibility =>
        _available && ColorPresetValues[SelectedColorPresetIndex] == RazerRaptorScarlettService.CustomColorPreset
            ? Visibility.Visible
            : Visibility.Collapsed;
    public Visibility GamutVisibility =>
        _available && SupportsGamut ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ThxVisibility =>
        _available && SupportsThx ? Visibility.Visible : Visibility.Collapsed;
    public bool IsBusy => _isBusy;
    public bool CanApply => _available && !_isBusy;
    public bool CanRefresh => _available && !_isBusy;

    public string ErrorText
    {
        get => _errorText;
        private set
        {
            if (SetField(ref _errorText, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);

    public string StatusText
    {
        get => _statusText;
        private set => SetField(ref _statusText, value);
    }

    public IReadOnlyList<string> DisplayModeOptions =>
    [
        AppStrings.Text("RaptorDisplayDefault"),
        AppStrings.Text("RaptorDisplayFps"),
        AppStrings.Text("RaptorDisplayRacing"),
        AppStrings.Text("RaptorDisplayMmo"),
        AppStrings.Text("RaptorDisplayStreaming"),
        AppStrings.Text("RaptorDisplayCustom"),
    ];

    public int SelectedDisplayModeIndex
    {
        get => _selectedDisplayModeIndex;
        set
        {
            if (!SetField(ref _selectedDisplayModeIndex, Math.Clamp(value, 0, 5)))
            {
                return;
            }

            OnPropertyChanged(nameof(CustomDisplayVisibility));
        }
    }

    public double Brightness
    {
        get => _brightness;
        set
        {
            if (SetField(ref _brightness, Math.Clamp(value, 0, 100)))
            {
                OnPropertyChanged(nameof(BrightnessText));
            }
        }
    }

    public string BrightnessText => $"{Math.Round(Brightness)}%";

    public double Contrast
    {
        get => _contrast;
        set
        {
            if (SetField(ref _contrast, Math.Clamp(value, 0, 100)))
            {
                OnPropertyChanged(nameof(ContrastText));
            }
        }
    }

    public string ContrastText => $"{Math.Round(Contrast)}%";

    public IReadOnlyList<string> OverdriveOptions =>
    [
        AppStrings.Text("RaptorOverdriveNative"),
        AppStrings.Text("RaptorOverdriveWeak"),
        AppStrings.Text("RaptorOverdriveStrong"),
    ];

    public int SelectedOverdriveIndex
    {
        get => _selectedOverdriveIndex;
        set => SetField(ref _selectedOverdriveIndex, Math.Clamp(value, 0, 2));
    }

    public IReadOnlyList<string> GammaOptions =>
    [
        AppStrings.Text("RaptorGamma14"),
        AppStrings.Text("RaptorGamma18"),
        AppStrings.Text("RaptorGamma22"),
    ];

    public int SelectedGammaIndex
    {
        get => _selectedGammaIndex;
        set => SetField(ref _selectedGammaIndex, Math.Clamp(value, 0, 2));
    }

    public IReadOnlyList<string> ColorPresetOptions =>
    [
        AppStrings.Text("RaptorColorNormal"),
        AppStrings.Text("RaptorColorLowBlueLight"),
        AppStrings.Text("RaptorColorWarm"),
        AppStrings.Text("RaptorColorCool"),
        AppStrings.Text("RaptorColorSrgb"),
        AppStrings.Text("RaptorColorCustom"),
    ];

    public int SelectedColorPresetIndex
    {
        get => _selectedColorPresetIndex;
        set
        {
            if (!SetField(ref _selectedColorPresetIndex, Math.Clamp(value, 0, ColorPresetValues.Length - 1)))
            {
                return;
            }

            OnPropertyChanged(nameof(CustomColorVisibility));
        }
    }

    public double RedPercent
    {
        get => _redPercent;
        set
        {
            if (SetField(ref _redPercent, Math.Clamp(value, 0, 100)))
            {
                OnPropertyChanged(nameof(RedText));
            }
        }
    }

    public string RedText => $"{Math.Round(RedPercent)}%";

    public double GreenPercent
    {
        get => _greenPercent;
        set
        {
            if (SetField(ref _greenPercent, Math.Clamp(value, 0, 100)))
            {
                OnPropertyChanged(nameof(GreenText));
            }
        }
    }

    public string GreenText => $"{Math.Round(GreenPercent)}%";

    public double BluePercent
    {
        get => _bluePercent;
        set
        {
            if (SetField(ref _bluePercent, Math.Clamp(value, 0, 100)))
            {
                OnPropertyChanged(nameof(BlueText));
            }
        }
    }

    public string BlueText => $"{Math.Round(BluePercent)}%";

    public IReadOnlyList<string> GamutOptions =>
    [
        AppStrings.Text("RaptorGamutNative"),
        AppStrings.Text("RaptorGamutDciP3"),
        AppStrings.Text("RaptorGamutRec709"),
    ];

    public int SelectedGamutIndex
    {
        get => _selectedGamutIndex;
        set => SetField(ref _selectedGamutIndex, Math.Clamp(value, 0, 2));
    }

    public bool ThxCinemaEnabled
    {
        get => _thxCinemaEnabled;
        set => SetField(ref _thxCinemaEnabled, value);
    }

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(DisplayModeOptions));
        OnPropertyChanged(nameof(OverdriveOptions));
        OnPropertyChanged(nameof(GammaOptions));
        OnPropertyChanged(nameof(ColorPresetOptions));
        OnPropertyChanged(nameof(GamutOptions));
    }

    [NotProfileScoped]
    public async Task LoadAsync(
        string? expectedSerial = null,
        CancellationToken cancellationToken = default)
    {
        if (_disposed || !RazerRaptorScarlettService.IsSupported(_productId) || _isBusy)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(expectedSerial))
        {
            _expectedSerial = expectedSerial.Trim();
        }

        _isBusy = true;
        try
        {
            var result = await OpenService().LoadAsync(expectedSerial, cancellationToken)
                .ConfigureAwait(true);
            if (!result.Available || result.State is null)
            {
                _available = false;
                if (!string.IsNullOrWhiteSpace(result.Error))
                {
                    _diagnostic?.Invoke($"raptor panel: {result.Error}");
                }

                NotifyState();
                return;
            }

            _available = true;
            ApplyState(result.State);
            ErrorText = string.Empty;
            StatusText = string.Empty;
            NotifyState();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _available = false;
            _diagnostic?.Invoke($"raptor panel: {exception.Message}");
            NotifyState();
        }
        finally
        {
            _isBusy = false;
            OnPropertyChanged(nameof(IsBusy));
            OnPropertyChanged(nameof(CanApply));
            OnPropertyChanged(nameof(CanRefresh));
        }
    }

    [NotProfileScoped]
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || _isBusy)
        {
            return;
        }

        if (!_available || _service is null)
        {
            // The display may come online after Chroma discovery, or the optional
            // component may be installed while the app is open. Retry only on an
            // explicit/user-visible refresh, replacing an unavailable native handle.
            if (_service is { IsAvailable: false } stale)
            {
                await stale.DisposeAsync().ConfigureAwait(true);
                _service = null;
            }

            await LoadAsync(_expectedSerial, cancellationToken).ConfigureAwait(true);
            return;
        }

        var service = _service;
        _isBusy = true;
        NotifyBusy();
        try
        {
            var result = await service.ReadSnapshotAsync(cancellationToken).ConfigureAwait(true);
            if (result.Available && result.State is not null)
            {
                ApplyState(result.State);
                ErrorText = string.Empty;
                StatusText = string.Empty;
            }
            else
            {
                ErrorText = result.Error ?? "The Raptor panel could not be read.";
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            ErrorText = exception.Message;
        }
        finally
        {
            _isBusy = false;
            NotifyBusy();
        }
    }

    [ProfileSetting("raptor.panel", DeviceCategory.Monitor)]
    public async Task ApplyAsync(CancellationToken cancellationToken = default)
    {
        if (!CanApply || _service is not { } service)
        {
            return;
        }

        _isBusy = true;
        NotifyBusy();
        StatusText = string.Empty;
        try
        {
            var before = await service.ReadSnapshotAsync(cancellationToken).ConfigureAwait(true);
            if (!before.Available || before.State is null)
            {
                throw new InvalidOperationException(
                    before.Error ?? "The current Raptor panel state could not be read.");
            }

            var patch = BuildPatch();
            var after = await service.ApplyAsync(patch, cancellationToken).ConfigureAwait(true);
            bool saved;
            try
            {
                saved = await PeripheralProfileStore.SaveAsync(
                    _getProfile?.Invoke(),
                    _saveProfile,
                    service.MonitorSerial ?? $"1532:{_productId:X4}",
                    device => ApplyPatchToProfile(device, patch),
                    cancellationToken).ConfigureAwait(true);
            }
            catch
            {
                await RestoreAfterSaveFailureAsync(service, before.State, patch).ConfigureAwait(true);
                throw;
            }

            if (!saved)
            {
                await RestoreAfterSaveFailureAsync(service, before.State, patch).ConfigureAwait(true);
                ApplyState(before.State);
                throw new InvalidOperationException(
                    AppStrings.Text("RazerHidSettingProfileSaveFailed"));
            }

            ApplyState(after);
            ErrorText = string.Empty;
            StatusText = AppStrings.Text("BlackSharkSaved");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            ErrorText = exception.Message;
            StatusText = string.Empty;
            try
            {
                var current = await service.ReadSnapshotAsync(cancellationToken).ConfigureAwait(true);
                if (current.Available && current.State is not null)
                {
                    ApplyState(current.State);
                }
            }
            catch (Exception refreshException) when (IsExpected(refreshException))
            {
                _diagnostic?.Invoke($"raptor panel refresh: {refreshException.Message}");
            }
        }
        finally
        {
            _isBusy = false;
            NotifyBusy();
        }
    }

    private async Task RestoreAfterSaveFailureAsync(
        RazerRaptorScarlettService service,
        RazerRaptorPanelState before,
        RazerRaptorPanelPatch attempted)
    {
        try
        {
            await service.RestoreStateAsync(
                BuildRestorePatch(before, attempted),
                before,
                CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"raptor profile save rollback: {exception.Message}");
        }
    }

    [NotProfileScoped]
    public async Task ApplyPersistedProfileAsync(
        PowerSourceKind powerSource,
        CancellationToken cancellationToken = default)
    {
        if (_disposed || !_available || _service is not { } service ||
            _getProfile?.Invoke() is not { } document ||
            string.IsNullOrWhiteSpace(service.MonitorSerial))
        {
            return;
        }

        try
        {
            var descriptor = new DeviceDescriptor(
                $"1532:{_productId:X4}",
                SupportsGamut ? "Razer Raptor 27 (165Hz)" : "Razer Raptor 27",
                0x1532,
                _productId,
                DeviceAccessState.Available,
                DeviceCapabilityState.PendingValidation,
                91,
                1,
                2,
                "raptor-panel",
                DeviceCategory.Monitor);
            var settings = ProfileResolver.ResolveWithDeviceKey(
                document,
                descriptor,
                powerSource,
                service.MonitorSerial).Raptor;
            var patch = new RazerRaptorPanelPatch(
                DisplayMode: settings.DisplayMode,
                Brightness: settings.Brightness,
                Contrast: settings.Contrast,
                Overdrive: settings.Overdrive,
                Gamma: settings.Gamma,
                ColorPreset: settings.ColorPreset,
                Red: settings.RedPercent,
                Green: settings.GreenPercent,
                Blue: settings.BluePercent,
                Gamut: SupportsGamut ? settings.Gamut : null,
                ThxCinemaEnabled: SupportsThx ? settings.ThxCinemaEnabled : null);
            if (patch == new RazerRaptorPanelPatch())
            {
                return;
            }

            var after = await service.ApplyAsync(patch, cancellationToken).ConfigureAwait(true);
            ApplyState(after);
            ErrorText = string.Empty;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"raptor profile apply: {exception.Message}");
            ErrorText = exception.Message;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_service is { } service)
        {
            await service.DisposeAsync().ConfigureAwait(false);
        }
    }

    private RazerRaptorPanelPatch BuildPatch()
    {
        var patch = new RazerRaptorPanelPatch(DisplayMode: SelectedDisplayModeIndex);
        if (SelectedDisplayModeIndex == RazerRaptorScarlettService.CustomDisplayMode)
        {
            patch = patch with
            {
                Brightness = (int)Math.Round(Brightness),
                Contrast = (int)Math.Round(Contrast),
                Overdrive = SelectedOverdriveIndex,
                Gamma = SelectedGammaIndex,
                Gamut = SupportsGamut ? SelectedGamutIndex : null,
            };
        }

        var preset = ColorPresetValues[SelectedColorPresetIndex];
        patch = patch with { ColorPreset = preset };
        if (preset == RazerRaptorScarlettService.CustomColorPreset)
        {
            patch = patch with
            {
                Red = (int)Math.Round(RedPercent),
                Green = (int)Math.Round(GreenPercent),
                Blue = (int)Math.Round(BluePercent),
            };
        }

        if (SupportsThx)
        {
            patch = patch with { ThxCinemaEnabled = ThxCinemaEnabled };
        }

        return patch;
    }

    private static RazerRaptorPanelPatch BuildRestorePatch(
        RazerRaptorPanelState before,
        RazerRaptorPanelPatch attempted) => new(
        DisplayMode: attempted.DisplayMode is null ? null : before.DisplayMode,
        Brightness: attempted.Brightness is null ? null : before.Brightness,
        Contrast: attempted.Contrast is null ? null : before.Contrast,
        Overdrive: attempted.Overdrive is null ? null : before.Overdrive,
        Gamma: attempted.Gamma is null ? null : before.Gamma,
        ColorPreset: attempted.ColorPreset is null ? null : before.ColorPreset,
        Red: attempted.Red is null ? null : before.Red,
        Green: attempted.Green is null ? null : before.Green,
        Blue: attempted.Blue is null ? null : before.Blue,
        Gamut: attempted.Gamut is null ? null : before.Gamut,
        ThxCinemaEnabled: attempted.ThxCinemaEnabled is null ? null : before.ThxCinemaEnabled);

    private static void ApplyPatchToProfile(
        DeviceProfileSettings device,
        RazerRaptorPanelPatch patch)
    {
        var settings = device.Raptor ??= new RaptorProfileSettings();
        if (patch.DisplayMode is not null) settings.DisplayMode = patch.DisplayMode;
        if (patch.Brightness is not null) settings.Brightness = patch.Brightness;
        if (patch.Contrast is not null) settings.Contrast = patch.Contrast;
        if (patch.Overdrive is not null) settings.Overdrive = patch.Overdrive;
        if (patch.Gamma is not null) settings.Gamma = patch.Gamma;
        if (patch.ColorPreset is not null) settings.ColorPreset = patch.ColorPreset;
        if (patch.Red is not null) settings.RedPercent = patch.Red;
        if (patch.Green is not null) settings.GreenPercent = patch.Green;
        if (patch.Blue is not null) settings.BluePercent = patch.Blue;
        if (patch.Gamut is not null) settings.Gamut = patch.Gamut;
        if (patch.ThxCinemaEnabled is not null) settings.ThxCinemaEnabled = patch.ThxCinemaEnabled;
    }

    private void ApplyState(RazerRaptorPanelState state)
    {
        SelectedDisplayModeIndex = state.DisplayMode;
        Brightness = state.Brightness;
        Contrast = state.Contrast;
        SelectedOverdriveIndex = state.Overdrive;
        SelectedGammaIndex = state.Gamma;
        SelectedColorPresetIndex = Array.IndexOf(ColorPresetValues, state.ColorPreset);
        RedPercent = state.Red;
        GreenPercent = state.Green;
        BluePercent = state.Blue;
        SelectedGamutIndex = state.Gamut ?? 0;
        ThxCinemaEnabled = state.ThxCinemaEnabled ?? false;
        OnPropertyChanged(nameof(CustomDisplayVisibility));
        OnPropertyChanged(nameof(CustomColorVisibility));
        OnPropertyChanged(nameof(GamutVisibility));
        OnPropertyChanged(nameof(ThxVisibility));
    }

    private RazerRaptorScarlettService OpenService()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _service ??= new RazerRaptorScarlettService(_productId, _diagnostic);
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(PanelVisibility));
        OnPropertyChanged(nameof(CustomDisplayVisibility));
        OnPropertyChanged(nameof(CustomColorVisibility));
        OnPropertyChanged(nameof(GamutVisibility));
        OnPropertyChanged(nameof(ThxVisibility));
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(CanRefresh));
    }

    private void NotifyBusy()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(CanRefresh));
    }

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or TimeoutException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or ArgumentException;

    private bool SetField<T>(
        ref T field,
        T value,
        [CallerMemberName] string? propertyName = null)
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
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
