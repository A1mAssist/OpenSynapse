using System.Globalization;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Windows.UI;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerCoolingPadViewModel
{
    private IReadOnlyList<byte> _lightingEffects = [];
    private int _lightingBrightness = 100;
    private int _selectedLightingEffectIndex = -1;
    private int _selectedLightingDirectionIndex;
    private Color _lightingColor = Color.FromArgb(255, 0, 255, 0);
    private Color _lightingSecondColor = Color.FromArgb(255, 0, 0, 255);
    private int _starlightColorModeIndex = 1;
    private int _starlightSpeedIndex = 1;
    private string _lightingStatusText = string.Empty;
    private bool _hasLighting;

    public Visibility LightingVisibility =>
        _hasLighting ? Visibility.Visible : Visibility.Collapsed;

    public int LightingBrightness
    {
        get => _lightingBrightness;
        set
        {
            if (SetField(ref _lightingBrightness, Math.Clamp(value, 0, 100)))
            {
                OnPropertyChanged(nameof(LightingBrightnessText));
            }
        }
    }

    public string LightingBrightnessText => $"{LightingBrightness}%";

    public IReadOnlyList<string> LightingEffectOptions =>
        _lightingEffects.Select(DescribeEffect).ToArray();

    public int SelectedLightingEffectIndex
    {
        get => _selectedLightingEffectIndex;
        set
        {
            // WinUI clears a two-way selection to -1 while replacing ItemsSource.
            if ((uint)value < _lightingEffects.Count && SetField(ref _selectedLightingEffectIndex, value))
            {
                _selectedLightingDirectionIndex = SelectedLightingEffectId == 4 ? 1 : 0;
                OnPropertyChanged(nameof(CanApplyLighting));
                OnPropertyChanged(nameof(LightingColorVisibility));
                OnPropertyChanged(nameof(LightingDirectionVisibility));
                OnPropertyChanged(nameof(LightingDirectionOptions));
                OnPropertyChanged(nameof(SelectedLightingDirectionIndex));
                OnPropertyChanged(nameof(StarlightColorModeVisibility));
                OnPropertyChanged(nameof(StarlightSpeedVisibility));
                OnPropertyChanged(nameof(LightingSecondColorVisibility));
            }
        }
    }

    private byte SelectedLightingEffectId =>
        _selectedLightingEffectIndex < 0
            ? (byte)0
            : _lightingEffects[_selectedLightingEffectIndex];

    public Visibility LightingDirectionVisibility =>
        SelectedLightingEffectId is 4 or 13 ? Visibility.Visible : Visibility.Collapsed;

    public IReadOnlyList<string> LightingDirectionOptions =>
        SelectedLightingEffectId == 13
            ? [AppStrings.Text("CoolingPadLightingDirectionClockwise"),
               AppStrings.Text("CoolingPadLightingDirectionCounterClockwise")]
            : [AppStrings.Text("CoolingPadLightingDirectionLeft"),
               AppStrings.Text("CoolingPadLightingDirectionRight")];

    public int SelectedLightingDirectionIndex
    {
        get => _selectedLightingDirectionIndex;
        set
        {
            if (value is 0 or 1) SetField(ref _selectedLightingDirectionIndex, value);
        }
    }

    public Color LightingColor
    {
        get => _lightingColor;
        set => SetField(ref _lightingColor, value);
    }

    public Color LightingSecondColor
    {
        get => _lightingSecondColor;
        set => SetField(ref _lightingSecondColor, value);
    }

    public Visibility StarlightColorModeVisibility =>
        SelectedLightingEffectId == 7 ? Visibility.Visible : Visibility.Collapsed;

    public IReadOnlyList<string> StarlightColorModeOptions =>
        AppStrings.Texts("BladeStarlightRandom", "BladeStarlightSingle", "BladeStarlightDual");

    public int StarlightColorModeIndex
    {
        get => _starlightColorModeIndex;
        set
        {
            if (value is >= 0 and <= 2 && SetField(ref _starlightColorModeIndex, value))
            {
                OnPropertyChanged(nameof(LightingColorVisibility));
                OnPropertyChanged(nameof(LightingSecondColorVisibility));
            }
        }
    }

    public Visibility StarlightSpeedVisibility =>
        SelectedLightingEffectId == 7 ? Visibility.Visible : Visibility.Collapsed;

    public IReadOnlyList<string> StarlightSpeedOptions =>
        AppStrings.Texts("BladeAnimationSpeedSlow", "BladeAnimationSpeedMedium", "BladeAnimationSpeedFast");

    public int StarlightSpeedIndex
    {
        get => _starlightSpeedIndex;
        set { if (value is >= 0 and <= 2) SetField(ref _starlightSpeedIndex, value); }
    }

    public Visibility LightingColorVisibility =>
        SelectedLightingEffectId is 1 or 2 ||
        (SelectedLightingEffectId == 7 && _starlightColorModeIndex != 0)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility LightingSecondColorVisibility =>
        SelectedLightingEffectId == 7 && _starlightColorModeIndex == 2
            ? Visibility.Visible
            : Visibility.Collapsed;

    public bool CanSelectLighting => IsConnected && !IsBusy && !_disposed && _hasLighting && _lightingEffects.Count > 0;
    public bool CanApplyLighting => CanSelectLighting && _selectedLightingEffectIndex >= 0;
    internal object LightingAutoApplyContext => EditContext;
    public string LightingStatusText
    {
        get => _lightingStatusText;
        private set => SetField(ref _lightingStatusText, value);
    }

    [ProfileSetting("coolingpad.lighting", DeviceCategory.CoolingPad)]
    public async Task ApplyLightingAsync(CancellationToken cancellationToken = default)
    {
        if (!CanApplyLighting || _service is null)
        {
            return;
        }

        IsBusy = true;
        var brightness = LightingBrightness;
        var effect = SelectedLightingEffectId;
        var context = LightingAutoApplyContext;
        RazerCoolingPadLightingState? previous = null;
        var written = false;
        try
        {
            byte[] colors;
            byte flags;
            byte rate;
            if (effect == 7)
            {
                var random = _starlightColorModeIndex == 0;
                var dualColor = _starlightColorModeIndex == 2;
                colors = random
                    ? []
                    : dualColor
                        ? [LightingColor.R, LightingColor.G, LightingColor.B,
                           LightingSecondColor.R, LightingSecondColor.G, LightingSecondColor.B]
                        : [LightingColor.R, LightingColor.G, LightingColor.B];
                flags = RazerCoolingPadProtocol.LightingFlagsForStarlight(random, dualColor);
                rate = RazerCoolingPadProtocol.LightingRateForStarlight(_starlightSpeedIndex + 1);
            }
            else
            {
                colors = effect is 1 or 2
                    ? [LightingColor.R, LightingColor.G, LightingColor.B]
                    : [];
                flags = RazerCoolingPadProtocol.LightingFlagsFor(effect, SelectedLightingDirectionIndex);
                rate = RazerCoolingPadProtocol.LightingRateFor(effect);
            }

            previous = await _service.ReadLightingAsync(cancellationToken)
                ?? throw new InvalidOperationException("Cooling pad lighting is unavailable.");
            if (_disposed || !Equals(context, LightingAutoApplyContext))
            {
                ApplyLightingState(previous);
                LightingStatusText = AppStrings.Text("SettingAutoApplyCancelled");
                return;
            }
            var state = await _service.SetLightingAsync(
                brightness,
                effect,
                flags,
                rate,
                colors,
                cancellationToken);
            written = true;
            var changed = !Equals(context, LightingAutoApplyContext);
            if (changed || !await SaveProfileAsync(profile =>
                {
                    profile.LightingEnabled = true;
                    profile.LightingEffect = effect.ToString(CultureInfo.InvariantCulture);
                    profile.LightingParameters = CreateLightingParameters(
                        brightness, flags, rate, colors);
                }, cancellationToken))
            {
                var restored = await RestoreLightingAsync(previous);
                LightingStatusText = AppStrings.Text(!restored ? "RazerHidSettingProfileSaveRollbackFailed" :
                    changed ? "SettingAutoApplyCancelled" : "RazerHidSettingProfileSaveFailed");
                return;
            }

            ApplyLightingState(state);
            LightingStatusText = AppStrings.Text("BlackSharkSaved");
        }
        catch (Exception exception) when (IsExpected(exception) || exception is OperationCanceledException)
        {
            if (written) await RestoreLightingAsync(previous);
            else if (previous is not null) ApplyLightingState(previous);
            if (exception is OperationCanceledException) throw;
            LightingStatusText = exception.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task LoadLightingCoreAsync(CancellationToken cancellationToken)
    {
        if (_service is null)
        {
            return;
        }

        try
        {
            var state = await _service.ReadLightingAsync(cancellationToken);
            if (state is null)
            {
                _hasLighting = false;
                LightingStatusText = string.Empty;
                OnPropertyChanged(nameof(LightingVisibility));
                OnPropertyChanged(nameof(CanApplyLighting));
                OnPropertyChanged(nameof(ProtocolAvailableCount));
                OnPropertyChanged(nameof(CapabilityText));
                return;
            }

            ApplyLightingState(state);
            LightingStatusText = string.Empty;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            // A timeout is transient. Keep the card and its last value; a null state is
            // the definitive "lighting disabled/unavailable" signal handled above.
            SetError(exception.Message);
            LightingStatusText = string.Empty;
            OnPropertyChanged(nameof(LightingVisibility));
            OnPropertyChanged(nameof(CanApplyLighting));
            OnPropertyChanged(nameof(ProtocolAvailableCount));
            OnPropertyChanged(nameof(CapabilityText));
        }
    }

    private void ApplyLightingState(RazerCoolingPadLightingState state)
    {
        _hasLighting = true;
        OnPropertyChanged(nameof(ProtocolAvailableCount));
        OnPropertyChanged(nameof(CapabilityText));
        var effects = state.EffectIds
            .Where(id => id is 1 or 2 or 3 or 4 or 7 or 9)
            .Distinct()
            .ToArray();
        var effectsChanged = !_lightingEffects.SequenceEqual(effects);
        var wasWheel = SelectedLightingEffectId == 13;
        _lightingEffects = effects;
        _selectedLightingEffectIndex = Array.IndexOf(effects, state.EffectId);
        LightingBrightness = state.BrightnessPercent;
        if (state.EffectId is 4 or 13)
        {
            _selectedLightingDirectionIndex =
                RazerCoolingPadProtocol.LightingDirectionIndexFor(state.EffectId, state.Flags);
        }
        if (state.Colors.Count >= 3)
        {
            LightingColor = Color.FromArgb(255, state.Colors[0], state.Colors[1], state.Colors[2]);
        }
        if (state.EffectId == 7)
        {
            _starlightColorModeIndex = Math.Clamp((int)state.Flags, 0, 2);
            _starlightSpeedIndex = Math.Clamp(state.Rate - 1, 0, 2);
        }
        if (state.Colors.Count >= 6)
        {
            LightingSecondColor = Color.FromArgb(255, state.Colors[3], state.Colors[4], state.Colors[5]);
        }

        OnPropertyChanged(nameof(LightingVisibility));
        if (effectsChanged) OnPropertyChanged(nameof(LightingEffectOptions));
        OnPropertyChanged(nameof(SelectedLightingEffectIndex));
        OnPropertyChanged(nameof(LightingColorVisibility));
        OnPropertyChanged(nameof(LightingSecondColorVisibility));
        OnPropertyChanged(nameof(LightingDirectionVisibility));
        if (wasWheel != (SelectedLightingEffectId == 13)) OnPropertyChanged(nameof(LightingDirectionOptions));
        OnPropertyChanged(nameof(SelectedLightingDirectionIndex));
        OnPropertyChanged(nameof(StarlightColorModeVisibility));
        OnPropertyChanged(nameof(StarlightColorModeIndex));
        OnPropertyChanged(nameof(StarlightSpeedVisibility));
        OnPropertyChanged(nameof(StarlightSpeedIndex));
        OnPropertyChanged(nameof(CanSelectLighting));
        OnPropertyChanged(nameof(CanApplyLighting));
    }

    private static string DescribeEffect(byte effectId) => effectId switch
    {
        1 => AppStrings.Text("RazerLightingEffectStatic"),
        2 => AppStrings.Text("RazerLightingEffectBreathing"),
        3 => AppStrings.Text("RazerLightingEffectSpectrum"),
        4 => AppStrings.Text("RazerLightingEffectWave"),
        7 => AppStrings.Text("Text_51212D25"),
        9 => AppStrings.Text("RazerLightingEffectFire"),
        11 => AppStrings.Text("RazerLightingEffectAmbient"),
        12 => AppStrings.Text("RazerLightingEffectAudioMeter"),
        13 => AppStrings.Text("RazerLightingEffectWheel"),
        19 => AppStrings.Text("RazerLightingEffectTidal"),
        _ => $"Effect {effectId}",
    };

    private void OnCoolingPadLightingCycleHint(string physicalDeviceKey)
    {
        if (!string.IsNullOrEmpty(physicalDeviceKey) &&
            StringComparer.OrdinalIgnoreCase.Equals(_service?.PhysicalDeviceKey, physicalDeviceKey) &&
            _service?.ButtonReportingOwned == true)
        {
            void Handle() => _ = HandleNativeLightingCycleAsync();
            if (_cycleDispatcher is { } dispatcher)
            {
                if (dispatcher.HasThreadAccess) Handle();
                else dispatcher.TryEnqueue(Handle);
            }
        }
    }

    /// <summary>
    /// In DriverMode the lighting button no longer runs the firmware's quick
    /// effect step. Report 05-46-02-03 is its press: advance OpenSynapse's
    /// supported lighting effects and apply the next one immediately.
    /// </summary>
    private async Task HandleNativeLightingCycleAsync()
    {
        if (_disposed || !IsConnected || IsBusy || FanLocked ||
            _fanAutoApplyCts is not null || _service is not { } service || !service.ButtonReportingOwned ||
            !_hasLighting || _lightingEffects.Count == 0) return;
        var context = EditContext;
        var next = (_selectedLightingEffectIndex + 1) % _lightingEffects.Count;
        SelectedLightingEffectIndex = next;
        await ApplyLightingAsync(CancellationToken.None);
        if (!_disposed && Equals(context, EditContext) && _service == service) SetError(string.Empty);
    }
}
