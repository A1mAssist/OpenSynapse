using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed class RazerHapticsRegionViewModel : INotifyPropertyChanged
{
    private readonly Action<RazerHapticsRegionViewModel, bool>? _changed;
    private string _name = string.Empty;
    private bool _enabled;
    private double _percentage = 100;
    private bool _canEdit;
    private bool _canPreview;
    private bool _isPreviewing;
    private bool _updating;

    internal RazerHapticsRegionViewModel(
        int regionId,
        Action<RazerHapticsRegionViewModel, bool>? changed = null)
    {
        RegionId = regionId;
        _changed = changed;
        RefreshLocalization();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public int RegionId { get; }
    public string Name
    {
        get => _name;
        private set
        {
            if (_name == value) return;
            _name = value;
            OnPropertyChanged();
        }
    }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (!SetField(ref _enabled, value) || _updating) return;
            _changed?.Invoke(this, true);
        }
    }

    public double Percentage
    {
        get => _percentage;
        set
        {
            var clamped = Math.Clamp(Math.Round(value), 1, 100);
            if (!SetField(ref _percentage, clamped) || _updating) return;
            OnPropertyChanged(nameof(PercentageText));
            _changed?.Invoke(this, false);
        }
    }

    public string PercentageText => $"{Math.Round(Percentage)}%";
    public bool CanEdit
    {
        get => _canEdit;
        private set
        {
            if (!SetField(ref _canEdit, value)) return;
            OnPropertyChanged(nameof(CanPreview));
        }
    }
    public bool CanPreview => CanEdit && _canPreview;
    public bool IsPreviewing
    {
        get => _isPreviewing;
        private set
        {
            if (!SetField(ref _isPreviewing, value)) return;
            OnPropertyChanged(nameof(PreviewLabel));
        }
    }
    public string PreviewLabel => AppStrings.Text(
        IsPreviewing ? "AccessoryHapticsStopPreview" : "AccessoryHapticsPreview");

    internal void Load(bool enabled, int percentage)
    {
        _updating = true;
        try
        {
            Enabled = enabled;
            Percentage = Math.Clamp(percentage <= 0 ? 100 : percentage, 1, 100);
        }
        finally
        {
            _updating = false;
        }
    }

    internal void SetEditingState(bool canEdit, bool canPreview)
    {
        _canPreview = canPreview;
        CanEdit = canEdit;
        OnPropertyChanged(nameof(CanPreview));
    }

    internal void SetPreviewing(bool value) => IsPreviewing = value;

    internal void RefreshLocalization()
    {
        Name = AppStrings.Text(RegionId switch
        {
            RazerHapticsAccessoryProtocol.ChestRegionId => "AccessoryHapticsRegionChest",
            RazerHapticsAccessoryProtocol.WaistRegionId => "AccessoryHapticsRegionWaist",
            RazerHapticsAccessoryProtocol.RightLegRegionId => "AccessoryHapticsRegionRightLeg",
            _ => "AccessoryHapticsRegionLeftLeg",
        });
        OnPropertyChanged(nameof(PreviewLabel));
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new(propertyName));

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }
}

/// <summary>
/// Sensa HD body page shared by Freyja (0F45) and Soma Sensa HD (0F6D).
/// </summary>
public sealed class RazerHapticsAccessoryViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private readonly ushort _productId;
    private readonly Action<string>? _diagnostic;
    private readonly Func<ProfileDocument>? _getProfile;
    private readonly Func<CancellationToken, Task<bool>>? _saveProfile;
    private readonly Func<string>? _getProfileDeviceKey;
    private RazerHapticsAccessoryService? _service;
    private bool _isConnected;
    private bool _isBusy;
    private bool _enabled;
    private double _intensity = 4;
    private double _gain;
    private double _perception;
    private double _transient;
    private double _signalGain;
    private bool _applyToAllRegions = true;
    private bool _globalConfirmed;
    private bool _regionsConfirmed;
    private bool _updatingRegions;
    private RazerHapticsRegionViewModel? _previewingRegion;
    private CancellationTokenSource? _previewCancellation;
    private int _previewVersion;
    private string _statusText = string.Empty;
    private string _errorText = string.Empty;

    internal RazerHapticsAccessoryViewModel(
        ushort productId,
        Action<string>? diagnostic = null,
        Func<ProfileDocument>? getActiveProfile = null,
        Func<CancellationToken, Task<bool>>? saveProfileAsync = null,
        Func<string>? getProfileDeviceKey = null)
    {
        _productId = productId;
        _diagnostic = diagnostic;
        _getProfile = getActiveProfile;
        _saveProfile = saveProfileAsync;
        _getProfileDeviceKey = getProfileDeviceKey;
        for (var index = 0; index < RazerHapticsAccessoryProtocol.RegionIds.Length; index++)
        {
            var regionId = RazerHapticsAccessoryProtocol.RegionIds[index];
            var region = new RazerHapticsRegionViewModel(regionId, OnRegionChanged);
            region.Load(true, 100);
            Regions.Add(region);
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<RazerHapticsRegionViewModel> Regions { get; } = new();
    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (!SetField(ref _isConnected, value)) return;
            UpdateEditingState();
            OnPropertyChanged(nameof(RegionsVisibility));
        }
    }
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetField(ref _isBusy, value)) return;
            UpdateEditingState();
        }
    }
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (!SetField(ref _enabled, value) || _updatingRegions) return;
            if (value && _regionsConfirmed && Regions.All(region => !region.Enabled))
            {
                SetRegions(() =>
                {
                    foreach (var region in Regions) region.Load(true, region.Percentage is 0 ? 100 : (int)region.Percentage);
                });
            }
        }
    }
    public double Intensity
    {
        get => _intensity;
        set
        {
            var clamped = Math.Clamp(Math.Round(value), 1, 6);
            if (!SetField(ref _intensity, clamped)) return;
            OnPropertyChanged(nameof(IntensityText));
        }
    }
    public string IntensityText => $"{Math.Round(Intensity)}/6";
    public double Gain { get => _gain; set => SetField(ref _gain, Math.Clamp(Math.Round(value), 0, 100)); }
    public double Perception { get => _perception; set => SetField(ref _perception, Math.Clamp(Math.Round(value), 0, 100)); }
    public double Transient { get => _transient; set => SetField(ref _transient, Math.Clamp(Math.Round(value), 0, 100)); }
    public double SignalGain { get => _signalGain; set => SetField(ref _signalGain, Math.Clamp(Math.Round(value), 0, 100)); }
    public bool ApplyToAllRegions
    {
        get => _applyToAllRegions;
        set
        {
            if (!SetField(ref _applyToAllRegions, value) ||
                !value ||
                !_regionsConfirmed ||
                _updatingRegions)
            {
                return;
            }

            var lead = Regions[0];
            SetRegions(() =>
            {
                foreach (var region in Regions.Skip(1))
                {
                    region.Load(lead.Enabled, (int)lead.Percentage);
                }
            });
        }
    }
    public Visibility RegionsVisibility =>
        IsConnected && _regionsConfirmed ? Visibility.Visible : Visibility.Collapsed;
    public string StatusText { get => _statusText; private set => SetField(ref _statusText, value); }
    public string ErrorText
    {
        get => _errorText;
        private set
        {
            if (!SetField(ref _errorText, value)) return;
            OnPropertyChanged(nameof(HasError));
        }
    }
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);
    public bool CanEdit => IsConnected && !IsBusy && _globalConfirmed;
    public bool CanEditRegions => CanEdit && _regionsConfirmed;
    internal string PreviewingRegionName => _previewingRegion?.Name ?? string.Empty;

    internal async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy) return;
        StopPreview();
        IsBusy = true;
        try
        {
            _service ??= await RazerHapticsAccessoryService.ConnectAsync(
                _productId, _diagnostic, cancellationToken).ConfigureAwait(false);
            if (_service is null)
            {
                IsConnected = false;
                _globalConfirmed = false;
                _regionsConfirmed = false;
                OnPropertyChanged(nameof(CanEdit));
                OnPropertyChanged(nameof(CanEditRegions));
                OnPropertyChanged(nameof(RegionsVisibility));
                ErrorText = $"No 91-byte haptics channel found for {_productId:X4}.";
                return;
            }

            var state = await _service.ReadStateAsync(cancellationToken).ConfigureAwait(false);
            _globalConfirmed = state.GlobalError is null;
            _regionsConfirmed = _globalConfirmed &&
                state.Error is null &&
                state.Regions is { Count: 4 } &&
                state.Regions.All(region => region.Error is null);
            SetRegions(() =>
            {
                if (_globalConfirmed)
                {
                    _enabled = state.Mode != 0 || state.IntensityEnabled;
                    _intensity = Math.Clamp(state.Intensity is < 1 or > 6 ? 4 : state.Intensity, 1, 6);
                    _gain = Math.Clamp(state.Gain, 0, 100);
                    _perception = Math.Clamp(state.Perception, 0, 100);
                    _transient = Math.Clamp(state.Transient, 0, 100);
                    _signalGain = Math.Clamp(state.SignalGain, 0, 100);
                }

                if (_regionsConfirmed)
                {
                    foreach (var region in Regions)
                    {
                        var current = state.Regions!.First(item => item.RegionId == region.RegionId);
                        region.Load(current.Enabled, current.Percentage);
                    }
                }
            });
            OnPropertyChanged(nameof(Enabled));
            OnPropertyChanged(nameof(Intensity));
            OnPropertyChanged(nameof(IntensityText));
            OnPropertyChanged(nameof(Gain));
            OnPropertyChanged(nameof(Perception));
            OnPropertyChanged(nameof(Transient));
            OnPropertyChanged(nameof(SignalGain));
            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(CanEditRegions));
            OnPropertyChanged(nameof(RegionsVisibility));
            IsConnected = true;
            ErrorText = state.Error ?? string.Empty;
            StatusText = _globalConfirmed
                ? state.Mode == 0
                    ? AppStrings.Text("CoolingPadModeOff")
                    : AppStrings.Text("CoolingPadStatusConnected")
                : string.Empty;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            IsConnected = false;
            _globalConfirmed = false;
            _regionsConfirmed = false;
            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(CanEditRegions));
            OnPropertyChanged(nameof(RegionsVisibility));
            ErrorText = exception.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [ProfileSetting("haptics.accessory", DeviceCategory.Accessory, powerScoped: true)]
    internal async Task ApplyAsync(CancellationToken cancellationToken = default)
    {
        if (!CanEdit || _service is null) return;
        StopPreview();
        IsBusy = true;
        var previous = CaptureUi();
        var previousDesired = ToDesired();
        var previousGlobal = ToGlobalState();
        var regionsConfirmed = _regionsConfirmed;
        try
        {
            var desired = ToDesired();
            var global = ToGlobalState();
            if (regionsConfirmed)
            {
                await _service.ApplyAsync(desired, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await _service.ApplyGlobalAsync(global, cancellationToken).ConfigureAwait(false);
            }

            try
            {
                if (!await PeripheralProfileStore.SaveAsync(
                        _getProfile?.Invoke(),
                        _saveProfile,
                        ProfileDeviceKey,
                        device =>
                        {
                            var target = device.Haptics ??= new HapticsProfileSettings();
                            target.Enabled = global.IntensityEnabled;
                            target.Intensity = global.Intensity;
                            target.Gain = global.Gain;
                            target.Perception = global.Perception;
                            target.Transient = global.Transient;
                            target.SignalGain = global.SignalGain;
                            if (regionsConfirmed)
                            {
                                target.ApplyToAllRegions = ApplyToAllRegions;
                                target.Regions = Regions.ToDictionary(
                                    region => region.RegionId.ToString(CultureInfo.InvariantCulture),
                                    region => new HapticsRegionProfileSettings
                                    {
                                        Enabled = region.Enabled,
                                        Percentage = (int)Math.Round(region.Percentage),
                                    },
                                    StringComparer.Ordinal);
                            }
                        },
                        cancellationToken).ConfigureAwait(false))
                {
                    throw new InvalidOperationException(
                        AppStrings.Text("RazerHidSettingProfileSaveFailed"));
                }
            }
            catch
            {
                try
                {
                    if (regionsConfirmed)
                    {
                        await _service.ApplyAsync(previousDesired, CancellationToken.None).ConfigureAwait(false);
                    }
                    else
                    {
                        await _service.ApplyGlobalAsync(previousGlobal, CancellationToken.None).ConfigureAwait(false);
                    }
                }
                catch (Exception restoreException) when (
                    restoreException is OperationCanceledException || IsExpected(restoreException))
                {
                    _diagnostic?.Invoke($"haptics profile rollback failed: {restoreException.Message}");
                }

                RestoreUi(previous, regionsConfirmed);
                throw;
            }

            StatusText = AppStrings.Text("BlackSharkSaved");
            ErrorText = string.Empty;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            RestoreUi(previous, regionsConfirmed);
            StatusText = string.Empty;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            RestoreUi(previous, regionsConfirmed);
            ErrorText = exception.Message;
            StatusText = string.Empty;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [NotProfileScoped]
    internal async Task ApplyPersistedProfileAsync(
        ProfileDocument document,
        DeviceDescriptor descriptor,
        PowerSourceKind powerSource,
        CancellationToken cancellationToken = default)
    {
        if (_service is null || !IsConnected) return;
        var settings = ProfileResolver.ResolveWithDeviceKey(
            document,
            descriptor,
            powerSource,
            ProfileDeviceKey).Haptics;
        var hasSavedRegions = settings.Regions is { Count: > 0 } &&
            settings.Regions.Values.Any(region =>
                region is not null &&
                (region.Enabled is not null || region.Percentage is not null));
        if (settings.Enabled is null && settings.Intensity is null && settings.Gain is null &&
            settings.Perception is null && settings.Transient is null &&
            settings.SignalGain is null && settings.ApplyToAllRegions is null &&
            !hasSavedRegions)
        {
            return;
        }

        var state = await _service.ReadStateAsync(cancellationToken).ConfigureAwait(false);
        if (state.GlobalError is not null)
        {
            throw new InvalidOperationException(
                "Cannot restore Sensa haptics: " + state.GlobalError);
        }

        var currentEnabled = state.Mode != 0 || state.IntensityEnabled;
        var global = new RazerHapticsGlobalState(
            (settings.Enabled ?? currentEnabled) ? 1 : 0,
            settings.Enabled ?? currentEnabled,
            settings.Intensity ?? Math.Clamp(state.Intensity is < 1 or > 6 ? 4 : state.Intensity, 1, 6),
            settings.Gain ?? state.Gain,
            settings.Perception ?? state.Perception,
            settings.Transient ?? state.Transient,
            settings.SignalGain ?? state.SignalGain);
        var regionsConfirmed = state.Error is null &&
            state.Regions is { Count: 4 } &&
            state.Regions.All(region => region.Error is null);

        if (hasSavedRegions && !regionsConfirmed)
        {
            await _service.ApplyGlobalAsync(global, cancellationToken).ConfigureAwait(false);
            var previousApplyToAll = ApplyToAllRegions;
            SetRegions(() =>
            {
                ApplyGlobalUi(global);
                _applyToAllRegions = settings.ApplyToAllRegions ?? previousApplyToAll;
            });
            ErrorText = "Cannot restore Sensa haptics regions: " +
                (state.Error ?? "region table is missing.");
            _diagnostic?.Invoke(ErrorText);
            OnPropertyChanged(string.Empty);
            return;
        }

        if (hasSavedRegions)
        {
            var currentRegions = state.Regions!.ToDictionary(item => item.RegionId);
            var mergedRegions = new List<RazerHapticsRegionSetting>(4);
            foreach (var regionId in RazerHapticsAccessoryProtocol.RegionIds)
            {
                var current = currentRegions[regionId];
                HapticsRegionProfileSettings? saved = null;
                settings.Regions?.TryGetValue(
                    regionId.ToString(CultureInfo.InvariantCulture), out saved);
                mergedRegions.Add(new RazerHapticsRegionSetting(
                    regionId,
                    saved?.Enabled ?? current.Enabled,
                    saved?.Percentage ?? (current.Percentage > 0 ? current.Percentage : 100)));
            }

            var desired = new RazerHapticsDesiredState(
                global.Mode,
                global.IntensityEnabled,
                global.Intensity,
                global.Gain,
                global.Perception,
                global.Transient,
                global.SignalGain,
                mergedRegions);
            await _service.ApplyAsync(desired, cancellationToken).ConfigureAwait(false);
            var previousApplyToAll = ApplyToAllRegions;
            SetRegions(() =>
            {
                ApplyGlobalUi(global);
                _applyToAllRegions = settings.ApplyToAllRegions ?? previousApplyToAll;
                foreach (var region in Regions)
                {
                    var saved = desired.Regions.First(item => item.RegionId == region.RegionId);
                    region.Load(saved.Enabled, saved.Percentage);
                }
            });
            ErrorText = string.Empty;
        }
        else
        {
            await _service.ApplyGlobalAsync(global, cancellationToken).ConfigureAwait(false);
            var previousApplyToAll = ApplyToAllRegions;
            SetRegions(() =>
            {
                ApplyGlobalUi(global);
                _applyToAllRegions = settings.ApplyToAllRegions ?? previousApplyToAll;
                if (regionsConfirmed)
                {
                    foreach (var region in Regions)
                    {
                        var current = state.Regions!.First(item => item.RegionId == region.RegionId);
                        region.Load(current.Enabled, current.Percentage);
                    }
                }
            });
            ErrorText = state.Error ?? string.Empty;
        }

        OnPropertyChanged(string.Empty);
    }

    internal async Task PreviewRegionAsync(
        RazerHapticsRegionViewModel region,
        CancellationToken cancellationToken = default)
    {
        if (region.IsPreviewing)
        {
            StopPreview();
            return;
        }

        if (!CanEdit || !_regionsConfirmed || _service is null || !Regions.Contains(region)) return;
        CancelPreviewTask();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var version = ++_previewVersion;
        _previewingRegion = region;
        _previewCancellation = cancellation;
        region.SetPreviewing(true);
        ErrorText = string.Empty;
        StatusText = AppStrings.Text("AccessoryHapticsPreviewSending");
        try
        {
            await _service.PreviewRegionAsync(region.RegionId, cancellation.Token).ConfigureAwait(false);
            if (version == _previewVersion)
            {
                StatusText = AppStrings.FormatText("AccessoryHapticsPreviewSent", region.Name);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (version == _previewVersion)
            {
                StatusText = AppStrings.Text("AccessoryHapticsPreviewStopped");
            }
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            if (version == _previewVersion)
            {
                ErrorText = exception.Message;
                StatusText = string.Empty;
            }
        }
        finally
        {
            if (version == _previewVersion)
            {
                region.SetPreviewing(false);
                _previewingRegion = null;
                _previewCancellation = null;
            }

            cancellation.Dispose();
        }
    }

    internal void StopPreview()
    {
        if (_previewingRegion is { } region)
        {
            region.SetPreviewing(false);
            _previewingRegion = null;
            StatusText = AppStrings.Text("AccessoryHapticsPreviewStopped");
        }

        _previewVersion++;
        CancelPreviewTask();
    }

    public void RefreshLocalization()
    {
        foreach (var region in Regions) region.RefreshLocalization();
    }

    public async ValueTask DisposeAsync()
    {
        StopPreview();
        if (_service is { } service) await service.DisposeAsync().ConfigureAwait(false);
    }

    private string ProfileDeviceKey =>
        _getProfileDeviceKey?.Invoke() ?? $"1532:{_productId:X4}";

    private RazerHapticsDesiredState ToDesired() =>
        new(
            Enabled ? 1 : 0,
            Enabled,
            (int)Math.Round(Intensity),
            (int)Math.Round(Gain),
            (int)Math.Round(Perception),
            (int)Math.Round(Transient),
            (int)Math.Round(SignalGain),
            Regions.Select(region => new RazerHapticsRegionSetting(
                region.RegionId,
                region.Enabled,
                (int)Math.Round(region.Percentage))).ToArray());

    private RazerHapticsGlobalState ToGlobalState() =>
        new(
            Enabled ? 1 : 0,
            Enabled,
            (int)Math.Round(Intensity),
            (int)Math.Round(Gain),
            (int)Math.Round(Perception),
            (int)Math.Round(Transient),
            (int)Math.Round(SignalGain));

    private void ApplyGlobalUi(RazerHapticsGlobalState desired)
    {
        _enabled = desired.IntensityEnabled;
        _intensity = desired.Intensity;
        _gain = desired.Gain;
        _perception = desired.Perception;
        _transient = desired.Transient;
        _signalGain = desired.SignalGain;
    }

    private HapticsUiSnapshot CaptureUi() => new(
        Enabled,
        Intensity,
        Gain,
        Perception,
        Transient,
        SignalGain,
        ApplyToAllRegions,
        Regions.Select(region => (region.Enabled, (int)Math.Round(region.Percentage))).ToArray());

    private void RestoreUi(HapticsUiSnapshot snapshot, bool includeRegions)
    {
        SetRegions(() =>
        {
            _enabled = snapshot.Enabled;
            _intensity = snapshot.Intensity;
            _gain = snapshot.Gain;
            _perception = snapshot.Perception;
            _transient = snapshot.Transient;
            _signalGain = snapshot.SignalGain;
            _applyToAllRegions = snapshot.ApplyToAll;
            if (includeRegions)
            {
                for (var index = 0; index < Regions.Count; index++)
                {
                    var value = snapshot.Regions[index];
                    Regions[index].Load(value.Enabled, value.Percentage);
                }
            }
        });
        OnPropertyChanged(string.Empty);
    }

    private void OnRegionChanged(RazerHapticsRegionViewModel region, bool enabledChanged)
    {
        if (_updatingRegions || !_regionsConfirmed) return;
        SetRegions(() =>
        {
            var conflictApplied = false;
            if (enabledChanged && region.Enabled && !_enabled)
            {
                _enabled = true;
                conflictApplied = true;
                foreach (var other in Regions)
                {
                    if (!ReferenceEquals(other, region))
                    {
                        other.Load(false, (int)other.Percentage);
                    }
                }
            }

            if (_applyToAllRegions && !conflictApplied)
            {
                foreach (var other in Regions)
                {
                    if (!ReferenceEquals(other, region))
                    {
                        other.Load(region.Enabled, (int)region.Percentage);
                    }
                }
            }
        });
        OnPropertyChanged(nameof(Enabled));
    }

    private void SetRegions(Action update)
    {
        _updatingRegions = true;
        try
        {
            update();
        }
        finally
        {
            _updatingRegions = false;
        }
    }

    private void UpdateEditingState()
    {
        var canEdit = CanEdit;
        var canEditRegions = canEdit && _regionsConfirmed;
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanEditRegions));
        foreach (var region in Regions)
        {
            region.SetEditingState(canEditRegions, _regionsConfirmed);
        }
    }

    private void CancelPreviewTask()
    {
        var cancellation = _previewCancellation;
        _previewCancellation = null;
        cancellation?.Cancel();
        _previewingRegion?.SetPreviewing(false);
        _previewingRegion = null;
    }

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or TimeoutException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or ArgumentException;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new(propertyName));

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private sealed record HapticsUiSnapshot(
        bool Enabled,
        double Intensity,
        double Gain,
        double Perception,
        double Transient,
        double SignalGain,
        bool ApplyToAll,
        (bool Enabled, int Percentage)[] Regions);
}
