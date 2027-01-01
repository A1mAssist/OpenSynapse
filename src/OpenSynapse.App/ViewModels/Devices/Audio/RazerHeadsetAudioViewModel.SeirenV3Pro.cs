using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed class RazerSeirenV3ProBandViewModel : INotifyPropertyChanged
{
    private static readonly int[] FilterTypes = [3, 4, 5];
    private bool _enabled;
    private double _frequency;
    private double _gainDb;
    private double _qFactor;
    private int _selectedFilterTypeIndex;

    public RazerSeirenV3ProBandViewModel(int index)
    {
        Index = index;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public int Index { get; }
    public string Label => $"#{Index + 1}";
    public string AccessibleName => AppStrings.FormatText("RazerHeadsetSeirenBandLabel", Index + 1);
    public IReadOnlyList<string> FilterTypeOptions { get; } = ["3", "4", "5"];

    public bool Enabled
    {
        get => _enabled;
        set => SetField(ref _enabled, value);
    }

    public double Frequency
    {
        get => _frequency;
        set => SetField(ref _frequency, value);
    }

    public double GainDb
    {
        get => _gainDb;
        set => SetField(ref _gainDb, value);
    }

    public double QFactor
    {
        get => _qFactor;
        set => SetField(ref _qFactor, value);
    }

    public int SelectedFilterTypeIndex
    {
        get => _selectedFilterTypeIndex;
        set
        {
            if (value >= 0 && value < FilterTypes.Length)
            {
                SetField(ref _selectedFilterTypeIndex, value);
            }
        }
    }

    internal int FilterType => FilterTypes[_selectedFilterTypeIndex];

    internal void ApplyBand(RazerParametricEqBand band)
    {
        _enabled = band.Enabled;
        _frequency = band.Frequency;
        _gainDb = band.GainTenths / 10d;
        _qFactor = band.QFactorTenths / 10d;
        var typeIndex = Array.IndexOf(FilterTypes, band.FilterType);
        _selectedFilterTypeIndex = typeIndex >= 0 ? typeIndex : 0;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    internal void Reset()
    {
        _enabled = false;
        _frequency = 0;
        _gainDb = 0;
        _qFactor = 0;
        _selectedFilterTypeIndex = 0;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    private bool SetField<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}

public sealed partial class RazerHeadsetAudioViewModel
{
    private static readonly (byte Value, string Key)[] SeirenV3ProPresets =
    [
        ((byte)RazerSeirenParametricEqPreset.Podcast, "RazerHeadsetPresetPodcast"),
        ((byte)RazerSeirenParametricEqPreset.Arena, "RazerHeadsetPresetArena"),
        ((byte)RazerSeirenParametricEqPreset.FpsCallout, "RazerHeadsetPresetFpsCallout"),
        ((byte)RazerSeirenParametricEqPreset.Studio, "RazerHeadsetPresetStudio"),
        ((byte)RazerSeirenParametricEqPreset.Instrument, "RazerHeadsetPresetInstrument"),
        ((byte)RazerSeirenParametricEqPreset.Custom, "RazerHeadsetPresetCustom"),
    ];

    private bool _seirenV3ProParametricEqLoaded;
    private bool _hasSeirenV3ProParametricEq;
    private RazerSeirenParametricEqState? _seirenV3ProConfirmedState;
    private int _selectedSeirenV3ProPresetIndex = -1;
    private bool _seirenV3ProHighPassEnabled;
    private double _seirenV3ProHighPassValue = 3;
    private string _seirenV3ProErrorText = string.Empty;

    internal bool IsSeirenV3Pro =>
        IsProtocol25 && _connection.ProductId == RazerSeirenV3ProProtocol.ProductId;

    public ObservableCollection<RazerSeirenV3ProBandViewModel> SeirenV3ProBands { get; } =
        new(Enumerable.Range(0, RazerSeirenV3ProProtocol.BandCount)
            .Select(index => new RazerSeirenV3ProBandViewModel(index)));

    public IReadOnlyList<string> SeirenV3ProPresetOptions =>
        SeirenV3ProPresets.Select(preset => AppStrings.Text(preset.Key)).ToArray();

    public Visibility SeirenV3ProVisibility =>
        IsSeirenV3Pro ? Visibility.Visible : Visibility.Collapsed;

    public Visibility SeirenV3ProContentVisibility =>
        IsSeirenV3Pro && _seirenV3ProParametricEqLoaded ? Visibility.Visible : Visibility.Collapsed;

    public bool CanApplySeirenV3Pro =>
        IsSeirenV3Pro && _seirenV3ProParametricEqLoaded && CanEdit;

    public int SelectedSeirenV3ProPresetIndex
    {
        get => _selectedSeirenV3ProPresetIndex;
        set
        {
            if (value < 0 || value >= SeirenV3ProPresets.Length)
            {
                return;
            }

            if (SetField(ref _selectedSeirenV3ProPresetIndex, value))
            {
                SeirenV3ProErrorText = string.Empty;
            }
        }
    }

    public bool SeirenV3ProHighPassEnabled
    {
        get => _seirenV3ProHighPassEnabled;
        set
        {
            if (SetField(ref _seirenV3ProHighPassEnabled, value))
            {
                SeirenV3ProErrorText = string.Empty;
            }
        }
    }

    public double SeirenV3ProHighPassValue
    {
        get => _seirenV3ProHighPassValue;
        set
        {
            if (SetField(ref _seirenV3ProHighPassValue, value))
            {
                SeirenV3ProErrorText = string.Empty;
            }
        }
    }

    public string SeirenV3ProErrorText
    {
        get => _seirenV3ProErrorText;
        private set
        {
            if (SetField(ref _seirenV3ProErrorText, value))
            {
                OnPropertyChanged(nameof(HasSeirenV3ProError));
            }
        }
    }

    public bool HasSeirenV3ProError => !string.IsNullOrWhiteSpace(SeirenV3ProErrorText);

    internal async Task RefreshSeirenV3ProParametricEqAsync(
        CancellationToken cancellationToken = default)
    {
        if (!IsSeirenV3Pro)
        {
            return;
        }

        try
        {
            var actual = await OpenService()
                .ReadSeirenV3ProParametricEqAsync(cancellationToken)
                .ConfigureAwait(true);
            ApplySeirenV3ProParametricEqState(actual);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            _diagnostic?.Invoke($"seiren-v3-pro parametric EQ read: {exception.Message}");
            _seirenV3ProParametricEqLoaded = false;
            _hasSeirenV3ProParametricEq = false;
            _seirenV3ProConfirmedState = null;
            SeirenV3ProErrorText = AppStrings.Text("RazerHeadsetSeirenReadFailed");
            NotifySeirenV3ProStateChanged();
        }
    }

    [ProfileSetting("headset.parametric-eq", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplySeirenV3ProPresetAsync(CancellationToken cancellationToken = default)
    {
        if (!IsSeirenV3Pro || !_seirenV3ProParametricEqLoaded || !CanEdit || !BeginOperation())
        {
            return;
        }

        var previousIndex = _selectedSeirenV3ProPresetIndex;
        if (previousIndex < 0 || previousIndex >= SeirenV3ProPresets.Length)
        {
            IsBusy = false;
            return;
        }

        var previous = _seirenV3ProConfirmedState is { } confirmed
            ? SnapshotSeirenV3ProState(confirmed)
            : null;
        var desiredPresetId = SeirenV3ProPresets[previousIndex].Value;
        try
        {
            var preset = RazerSeirenV3ProProtocol.PresetFor(desiredPresetId);
            var actual = await OpenService()
                .SetSeirenV3ProPresetAsync(preset, cancellationToken)
                .ConfigureAwait(true);
            ApplySeirenV3ProParametricEqState(actual);
            await SaveSeirenV3ProStateAsync(actual, previous, cancellationToken).ConfigureAwait(true);
        }
        catch (RazerSeirenParametricEqWriteException exception)
        {
            await HandleSeirenV3ProWriteFailureAsync(exception, previous).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (previous is not null)
            {
                ApplySeirenV3ProParametricEqState(previous);
            }
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            _diagnostic?.Invoke($"seiren-v3-pro preset switch failed: {exception.Message}");
            if (previous is not null)
            {
                ApplySeirenV3ProParametricEqState(previous);
            }

            SeirenV3ProErrorText = AppStrings.Text("RazerHeadsetSeirenApplyFailed");
            OperationStatusText = string.Empty;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [ProfileSetting("headset.parametric-eq", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplySeirenV3ProCustomEqAsync(CancellationToken cancellationToken = default)
    {
        if (!IsSeirenV3Pro || !_seirenV3ProParametricEqLoaded || !CanEdit || !BeginOperation())
        {
            return;
        }

        var previous = _seirenV3ProConfirmedState is { } confirmed
            ? SnapshotSeirenV3ProState(confirmed)
            : null;
        RazerParametricEqBand[] desiredBands;
        byte highPassValue;
        try
        {
            desiredBands = SeirenV3ProBands
                .OrderBy(band => band.Index)
                .Select(BuildSeirenV3ProCustomBand)
                .ToArray();
            RazerSeirenV3ProProtocol.ValidateBands(desiredBands);
            highPassValue = ReadSeirenV3ProHighPassValue();
            RazerSeirenV3ProProtocol.ValidateHighPass(SeirenV3ProHighPassEnabled, highPassValue);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or OverflowException)
        {
            _diagnostic?.Invoke($"seiren-v3-pro custom EQ rejected: {exception.Message}");
            if (previous is not null)
            {
                ApplySeirenV3ProParametricEqState(previous);
            }

            SeirenV3ProErrorText = AppStrings.Text("RazerHeadsetSeirenInvalidSettings");
            OperationStatusText = string.Empty;
            IsBusy = false;
            return;
        }

        try
        {
            var actual = await OpenService()
                .SetSeirenV3ProCustomAsync(
                    desiredBands,
                    SeirenV3ProHighPassEnabled,
                    highPassValue,
                    cancellationToken)
                .ConfigureAwait(true);
            ApplySeirenV3ProParametricEqState(actual);
            await SaveSeirenV3ProStateAsync(actual, previous, cancellationToken).ConfigureAwait(true);
        }
        catch (RazerSeirenParametricEqWriteException exception)
        {
            await HandleSeirenV3ProWriteFailureAsync(exception, previous).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (previous is not null)
            {
                ApplySeirenV3ProParametricEqState(previous);
            }
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            _diagnostic?.Invoke($"seiren-v3-pro custom EQ write failed: {exception.Message}");
            if (previous is not null)
            {
                ApplySeirenV3ProParametricEqState(previous);
            }

            SeirenV3ProErrorText = AppStrings.Text("RazerHeadsetSeirenApplyFailed");
            OperationStatusText = string.Empty;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task SaveSeirenV3ProStateAsync(
        RazerSeirenParametricEqState actual,
        RazerSeirenParametricEqState? previous,
        CancellationToken cancellationToken)
    {
        var previousSaved = CloneSeirenV3ProProfile(
            ResolveHeadsetProfileSettings()?.SeirenParametricEq);
        var hardwareRestoreFailed = false;
        var saved = await SaveHeadsetSettingAsync(
            settings => settings.SeirenParametricEq = ToSeirenV3ProProfile(actual),
            settings => settings.SeirenParametricEq = previousSaved,
            () =>
            {
                if (previous is not null)
                {
                    ApplySeirenV3ProParametricEqState(previous);
                }
            },
            previous is null
                ? null
                : token => WriteSeirenV3ProStateAsync(previous, token),
            cancellationToken,
            () => hardwareRestoreFailed = true).ConfigureAwait(true);
        if (saved)
        {
            SeirenV3ProErrorText = string.Empty;
            OperationStatusText = AppStrings.Text("BlackSharkSaved");
        }
        else
        {
            if (hardwareRestoreFailed)
            {
                await RefreshSeirenV3ProParametricEqAsync(CancellationToken.None)
                    .ConfigureAwait(true);
                SeirenV3ProErrorText = AppStrings.Text("RazerHeadsetSeirenRecoveryFailed");
            }
            else
            {
                SeirenV3ProErrorText = AppStrings.Text("RazerHidSettingProfileSaveFailed");
            }
        }
    }

    private async Task HandleSeirenV3ProWriteFailureAsync(
        RazerSeirenParametricEqWriteException exception,
        RazerSeirenParametricEqState? previous)
    {
        _diagnostic?.Invoke($"seiren-v3-pro write failed: {exception.Message}");
        var restored = exception.PreviousState ?? previous;
        if (exception.RecoverySucceeded && restored is not null)
        {
            ApplySeirenV3ProParametricEqState(restored);
        }
        else
        {
            await RefreshSeirenV3ProParametricEqAsync(CancellationToken.None).ConfigureAwait(true);
        }

        SeirenV3ProErrorText = AppStrings.Text(exception.RecoverySucceeded
            ? "RazerHeadsetSeirenApplyFailed"
            : "RazerHeadsetSeirenRecoveryFailed");
        OperationStatusText = string.Empty;
    }

    private Task WriteSeirenV3ProStateAsync(
        RazerSeirenParametricEqState state,
        CancellationToken cancellationToken) =>
        OpenService().SetSeirenV3ProStateAsync(
            state.PresetId,
            state.Bands,
            state.HighPassEnabled,
            state.HighPassValue,
            cancellationToken,
            state.Statuses);

    private RazerParametricEqBand BuildSeirenV3ProCustomBand(RazerSeirenV3ProBandViewModel band)
    {
        if (band.FilterType is not (3 or 4 or 5))
        {
            throw new ArgumentOutOfRangeException(nameof(band), "Seiren filter type must be 3, 4 or 5.");
        }

        return RazerSeirenV3ProProtocol.CreateBand(
            RazerSeirenV3ProProtocol.CustomProfile,
            (byte)band.Index,
            band.Enabled,
            band.Frequency,
            band.GainDb,
            band.QFactor,
            (byte)band.FilterType);
    }

    private byte ReadSeirenV3ProHighPassValue()
    {
        var value = SeirenV3ProHighPassValue;
        if (!double.IsFinite(value) ||
            Math.Abs(value - Math.Round(value)) > 1e-6 ||
            value < 1 ||
            value > 5)
        {
            throw new ArgumentOutOfRangeException(
                nameof(SeirenV3ProHighPassValue),
                "Seiren HPF value must be an integer from 1 to 5.");
        }

        return (byte)Math.Round(value);
    }

    private void ApplySeirenV3ProParametricEqState(RazerSeirenParametricEqState state)
    {
        if (!IsSeirenV3Pro)
        {
            return;
        }

        _seirenV3ProConfirmedState = SnapshotSeirenV3ProState(state);
        var presetIndex = Array.FindIndex(
            SeirenV3ProPresets,
            preset => preset.Value == state.PresetId);
        if (presetIndex >= 0)
        {
            SelectedSeirenV3ProPresetIndex = presetIndex;
        }

        SeirenV3ProHighPassEnabled = state.HighPassEnabled;
        SeirenV3ProHighPassValue = state.HighPassValue is >= 1 and <= 5
            ? state.HighPassValue
            : 3;
        foreach (var band in state.Bands.OrderBy(band => band.Index))
        {
            if (band.Index < SeirenV3ProBands.Count)
            {
                SeirenV3ProBands[band.Index].ApplyBand(band);
            }
        }

        _seirenV3ProParametricEqLoaded = true;
        _hasSeirenV3ProParametricEq = true;
        SeirenV3ProErrorText = string.Empty;
        NotifySeirenV3ProStateChanged();
    }

    private void ClearSeirenV3ProParametricEqState()
    {
        _seirenV3ProParametricEqLoaded = false;
        _hasSeirenV3ProParametricEq = false;
        _seirenV3ProConfirmedState = null;
        _selectedSeirenV3ProPresetIndex = -1;
        _seirenV3ProHighPassEnabled = false;
        _seirenV3ProHighPassValue = 3;
        _seirenV3ProErrorText = string.Empty;
        foreach (var band in SeirenV3ProBands)
        {
            band.Reset();
        }

        OnPropertyChanged(nameof(SelectedSeirenV3ProPresetIndex));
        OnPropertyChanged(nameof(SeirenV3ProHighPassEnabled));
        OnPropertyChanged(nameof(SeirenV3ProHighPassValue));
        OnPropertyChanged(nameof(SeirenV3ProErrorText));
        OnPropertyChanged(nameof(HasSeirenV3ProError));
        NotifySeirenV3ProStateChanged();
    }

    private void NotifySeirenV3ProStateChanged()
    {
        OnPropertyChanged(nameof(SeirenV3ProContentVisibility));
        OnPropertyChanged(nameof(CanApplySeirenV3Pro));
        OnPropertyChanged(nameof(ProtocolAvailableCount));
        OnPropertyChanged(nameof(CapabilityText));
        OnPropertyChanged(nameof(EqPresetVisibility));
        OnPropertyChanged(nameof(EqBandsVisibility));
    }

    private static RazerSeirenParametricEqState SnapshotSeirenV3ProState(
        RazerSeirenParametricEqState state) =>
        new(
            state.PresetId,
            state.ProfileId,
            state.Statuses.ToArray(),
            state.Bands.Select(band => band).ToArray(),
            state.HighPassEnabled,
            state.HighPassValue);

    private static SeirenParametricEqProfileSettings ToSeirenV3ProProfile(
        RazerSeirenParametricEqState state) =>
        new()
        {
            PresetId = state.PresetId,
            Bands = state.Bands
                .OrderBy(band => band.Index)
                .Select(band => new SeirenParametricEqBandProfile
                {
                    Index = band.Index,
                    Enabled = band.Enabled,
                    Frequency = band.Frequency,
                    GainTenths = band.GainTenths,
                    QFactorTenths = band.QFactorTenths,
                    FilterType = band.FilterType,
                })
                .ToList(),
            Statuses = state.Statuses.Select(status => (int)status).ToList(),
            HighPassEnabled = state.HighPassEnabled,
            HighPassValue = state.HighPassValue,
        };

    private static SeirenParametricEqProfileSettings? CloneSeirenV3ProProfile(
        SeirenParametricEqProfileSettings? source) =>
        source is null
            ? null
            : new()
            {
                PresetId = source.PresetId,
                Bands = source.Bands?.Select(band => new SeirenParametricEqBandProfile
                {
                    Index = band.Index,
                    Enabled = band.Enabled,
                    Frequency = band.Frequency,
                    GainTenths = band.GainTenths,
                    QFactorTenths = band.QFactorTenths,
                    FilterType = band.FilterType,
                }).ToList(),
                Statuses = source.Statuses?.ToList(),
                HighPassEnabled = source.HighPassEnabled,
                HighPassValue = source.HighPassValue,
            };
}
