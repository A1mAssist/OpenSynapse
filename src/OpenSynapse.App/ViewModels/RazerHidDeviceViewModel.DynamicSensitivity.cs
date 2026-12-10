using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    private RazerHidDynamicSensitivity? _confirmedDynamicSensitivity;
    private bool _dynamicSensitivityEnabled;
    private int _dynamicSensitivityMode;
    private float[]? _dynamicSensitivityCurve;
    private IReadOnlyList<string>? _dynamicSensitivityModeOptions;
    private bool _isDynamicSensitivityBusy;

    public Visibility DynamicSensitivityVisibility => VisibleWhen(Has(RazerHidBackendCapability.DynamicSensitivityRead));
    public Visibility DynamicSensitivityControlsVisibility => VisibleWhen(_confirmedDynamicSensitivity is not null);
    public Visibility DynamicSensitivityUnavailableVisibility => VisibleWhen(_confirmedDynamicSensitivity is null);
    public Visibility DynamicSensitivityCurveVisibility =>
        VisibleWhen(SelectedDynamicSensitivityModeIndex == 3 && _dynamicSensitivityCurve is { Length: 250 });
    public bool CanReadDynamicSensitivity => IsReady && !RequiresRescan && !IsDynamicSensitivityBusy && !IsBasicBusy;
    public bool CanEditDynamicSensitivity => CanUse(RazerHidBackendCapability.DynamicSensitivityWrite) &&
        _confirmedDynamicSensitivity is not null && !IsDynamicSensitivityBusy && !IsBasicBusy;
    public bool CanEditDynamicSensitivityCurve => CanEditDynamicSensitivity && DynamicSensitivityEnabled &&
        SelectedDynamicSensitivityModeIndex == 3 && _dynamicSensitivityCurve is { Length: 250 };
    public bool CanToggleDynamicSensitivity => CanEditDynamicSensitivity &&
        (DynamicSensitivityEnabled || SelectedDynamicSensitivityModeIndex != 3 || _dynamicSensitivityCurve is { Length: 250 });

    public bool IsDynamicSensitivityBusy
    {
        get => _isDynamicSensitivityBusy;
        private set
        {
            if (SetField(ref _isDynamicSensitivityBusy, value)) NotifyDynamicSensitivityChanged();
        }
    }

    public bool DynamicSensitivityEnabled
    {
        get => _dynamicSensitivityEnabled;
        set
        {
            if (SetField(ref _dynamicSensitivityEnabled, value)) NotifyDynamicSensitivityChanged();
        }
    }

    public int SelectedDynamicSensitivityModeIndex
    {
        get => _dynamicSensitivityMode;
        set
        {
            if (value < 0 || value >= DynamicSensitivityModeOptions.Count) return;
            if (value == RazerDynamicSensitivityProtocol.CustomMode &&
                _dynamicSensitivityCurve is not { Length: RazerDynamicSensitivityProtocol.CustomCurvePointCount })
            {
                // The device only returns the curve while that mode is active, so a
                // key that has never used it has nothing to read. Start from a
                // neutral 1.0 curve; an active custom mode whose curve failed to
                // read stays locked so its stored table is not overwritten.
                if (_confirmedDynamicSensitivity is { Mode: RazerDynamicSensitivityProtocol.CustomMode })
                    return;
                _dynamicSensitivityCurve = NeutralCustomCurve();
            }
            if (SetField(ref _dynamicSensitivityMode, value)) NotifyDynamicSensitivityChanged();
        }
    }

    public IReadOnlyList<float>? DynamicSensitivityCurvePoints => _dynamicSensitivityCurve;

    public IReadOnlyList<string> DynamicSensitivityModeOptions
    {
        get
        {
            if (_dynamicSensitivityModeOptions?.Count != 4)
                _dynamicSensitivityModeOptions = AppStrings.Texts(
                    "DynamicSensitivityClassic", "DynamicSensitivityNatural",
                    "DynamicSensitivityJump", "DynamicSensitivityCustom");
            return _dynamicSensitivityModeOptions;
        }
    }

    public string DynamicSensitivityHint => AppStrings.Text(SelectedDynamicSensitivityModeIndex == 3
        ? _dynamicSensitivityCurve is null ? "DynamicSensitivityCustomUnavailable" : "DynamicSensitivityCustomRetained"
        : "DynamicSensitivityDescription");

    public void UpdateDynamicSensitivityCurve(IReadOnlyList<float> curve)
    {
        if (curve.Count != RazerDynamicSensitivityProtocol.CustomCurvePointCount)
            throw new ArgumentException("A dynamic sensitivity curve must contain 250 points.", nameof(curve));
        var copy = curve.ToArray();
        // Zero input speed has no ratio; the firmware table stores output 0 there.
        copy[0] = RazerDynamicSensitivityProtocol.CurveMinimumRatio;
        foreach (var point in copy)
        {
            if (!float.IsFinite(point) || point < RazerDynamicSensitivityProtocol.CurveMinimumRatio ||
                point > RazerDynamicSensitivityProtocol.CurveMaximumRatio)
                throw new ArgumentOutOfRangeException(nameof(curve),
                    "Dynamic sensitivity curve points must stay between 1.0 and 1.6.");
        }
        _dynamicSensitivityCurve = copy;
        NotifyDynamicSensitivityChanged();
    }

    /// <summary>
    /// A flat 1.0 table: output speed equals input speed until the user drags the
    /// curve, so choosing Custom does not change the feel of the mouse by itself.
    /// </summary>
    private static float[] NeutralCustomCurve()
    {
        var curve = new float[RazerDynamicSensitivityProtocol.CustomCurvePointCount];
        Array.Fill(curve, RazerDynamicSensitivityProtocol.CurveMinimumRatio);
        return curve;
    }

    public async Task ApplyDynamicSensitivityCurveAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await ApplyDynamicSensitivityAsync(cancellationToken);
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
        }
    }

    private void ApplyDynamicSensitivityState(RazerHidDynamicSensitivity? state)
    {
        _confirmedDynamicSensitivity = state;
        if (state is not null)
        {
            // The off command deliberately leaves the firmware curve alone; remember the user's next choice separately.
            var saved = ReadProfile(settings => settings.Viper.DynamicSensitivity);
            var useSaved = !state.Enabled && saved is { Enabled: false };
            _dynamicSensitivityEnabled = state.Enabled;
            _dynamicSensitivityMode = useSaved ? saved!.Mode : state.Mode;
            // An unreadable active custom curve must not be replaced by a stale saved curve.
            _dynamicSensitivityCurve = (useSaved ? saved!.CustomCurve
                : state.CustomCurve ?? (state.Mode == 3 ? null : saved?.CustomCurve))?.ToArray();
            if (_dynamicSensitivityCurve is { Length: RazerDynamicSensitivityProtocol.CustomCurvePointCount } readCurve)
                readCurve[0] = RazerDynamicSensitivityProtocol.CurveMinimumRatio;
        }
        else _dynamicSensitivityCurve = null;
        NotifyDynamicSensitivityChanged();
    }

    public async Task ReloadDynamicSensitivityAsync(CancellationToken token = default)
    {
        if (!CanReadDynamicSensitivity) return;
        IsDynamicSensitivityBusy = true;
        try
        {
            await _service.RunExclusiveAsync(Connection, async cancellationToken =>
            {
                var state = await _service.GetDynamicSensitivityAsync(Connection, cancellationToken);
                ApplyDynamicSensitivityState(state);
                UpdateBasic(basic => basic with { DynamicSensitivity = state });
            }, token);
            ErrorText = string.Empty;
        }
        catch (Exception error)
        {
            ApplyDynamicSensitivityState(null);
            HandleOptionalFailure(error, RazerHidBackendCapability.DynamicSensitivityRead);
        }
        finally { IsDynamicSensitivityBusy = false; }
    }

    internal Func<Task<string?>>? PrepareDynamicSensitivityAutoApply(CancellationToken token)
    {
        if (_confirmedDynamicSensitivity is not { } confirmed || !CanEditDynamicSensitivity) return null;
        var draft = new RazerHidDynamicSensitivity(DynamicSensitivityEnabled,
            checked((byte)SelectedDynamicSensitivityModeIndex), _dynamicSensitivityCurve?.ToArray());
        if (draft.Enabled && draft.Mode == 3 && draft.CustomCurve is not { Count: 250 }) return null;
        var saved = ReadProfile(settings => settings.Viper.DynamicSensitivity);
        var confirmedMode = !confirmed.Enabled && saved is { Enabled: false } ? saved.Mode : confirmed.Mode;
        if (draft.Enabled == confirmed.Enabled && draft.Mode == confirmedMode) return null;
        return CaptureMouseApply(() => CanEditDynamicSensitivity, () =>
        {
            _dynamicSensitivityEnabled = draft.Enabled;
            _dynamicSensitivityMode = draft.Mode;
            _dynamicSensitivityCurve = draft.CustomCurve?.ToArray();
            NotifyDynamicSensitivityChanged();
        }, ApplyDynamicSensitivityAsync, token);
    }

    [ProfileSetting("mouse.dynamic-sensitivity", DeviceCategory.Mouse, powerScoped: true)]
    public Task ApplyDynamicSensitivityAsync(CancellationToken cancellationToken = default) =>
        RunWriteAsync(RazerHidBackendCapability.DynamicSensitivityWrite,
            () => IsDynamicSensitivityBusy, value => IsDynamicSensitivityBusy = value,
            async () =>
            {
                if (_confirmedDynamicSensitivity is not { } previous)
                    throw new RazerReportMismatchException("Dynamic sensitivity state must be read before applying changes.");
                var requestedCurve = _dynamicSensitivityCurve?.ToArray();
                if (requestedCurve is not null)
                    requestedCurve[0] = RazerDynamicSensitivityProtocol.CurveMinimumRatio;
                var requested = new RazerHidDynamicSensitivity(DynamicSensitivityEnabled,
                    checked((byte)SelectedDynamicSensitivityModeIndex), requestedCurve);
                var previousProfile = ReadProfile(settings => settings.Viper.DynamicSensitivity);
                try
                {
                    await _service.SetDynamicSensitivityAsync(Connection, requested, cancellationToken);
                    await SaveProfileAsync(
                        settings => settings.Viper.DynamicSensitivity = new MouseDynamicSensitivityProfile
                        {
                            Enabled = requested.Enabled, Mode = requested.Mode,
                            CustomCurve = requested.CustomCurve?.ToList(),
                        },
                        settings => settings.Viper.DynamicSensitivity = previousProfile,
                        () => ApplyDynamicSensitivityState(previous),
                        RestoreAsync, cancellationToken);
                    var confirmed = requested.Enabled ? requested : previous with { Enabled = false };
                    ApplyDynamicSensitivityState(confirmed);
                    UpdateBasic(basic => basic with { DynamicSensitivity = confirmed });
                }
                catch (RazerHidSettingProfileSaveException error)
                {
                    if (error.RollbackFailed) ApplyDynamicSensitivityState(null);
                    throw;
                }
                catch (Exception error)
                {
                    if (ResolveDeviceProfileSettings() is { } settings) settings.Viper.DynamicSensitivity = previousProfile;
                    try
                    {
                        await RestoreAsync(CancellationToken.None);
                        ApplyDynamicSensitivityState(previous);
                    }
                    catch (Exception rollbackError)
                    {
                        ApplyDynamicSensitivityState(null);
                        throw new RazerReportMismatchException($"Dynamic sensitivity could not be restored: {error.Message}; {rollbackError.Message}");
                    }
                    throw;
                }

                Task RestoreAsync(CancellationToken token) => requested.Enabled && requested.Mode == 3
                    ? _service.SetDynamicSensitivityAsync(Connection, previous, token)
                    : _service.RestoreDynamicSensitivityAsync(Connection, previous, requested, token);
            }, cancellationToken);

    private void NotifyDynamicSensitivityChanged()
    {
        OnPropertyChanged(nameof(DynamicSensitivityVisibility));
        OnPropertyChanged(nameof(DynamicSensitivityControlsVisibility));
        OnPropertyChanged(nameof(DynamicSensitivityUnavailableVisibility));
        OnPropertyChanged(nameof(DynamicSensitivityCurveVisibility));
        OnPropertyChanged(nameof(CanReadDynamicSensitivity));
        OnPropertyChanged(nameof(CanEditDynamicSensitivity));
        OnPropertyChanged(nameof(CanEditDynamicSensitivityCurve));
        OnPropertyChanged(nameof(CanToggleDynamicSensitivity));
        OnPropertyChanged(nameof(DynamicSensitivityModeOptions));
        OnPropertyChanged(nameof(SelectedDynamicSensitivityModeIndex));
        OnPropertyChanged(nameof(DynamicSensitivityEnabled));
        OnPropertyChanged(nameof(DynamicSensitivityHint));
        OnPropertyChanged(nameof(DynamicSensitivityCurvePoints));
    }
}
