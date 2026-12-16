using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    private RazerDynamicKeystrokeConfiguration _analogDynamicKeystroke =
        new() { ProductId = RazerDynamicKeystrokeConfiguration.SupportedProductId, Enabled = true };
    private bool _analogDynamicKeystrokeLoaded;
    private bool _analogDynamicKeystrokeWasStored;
    private bool _analogDynamicKeystrokeEnabled = true;
    private bool _analogDynamicInterruptsEnabled;
    private string _analogDynamicKeystrokeStatusText = string.Empty;
    private double _analogDynamicDownTopMm = 1.0;
    private double _analogDynamicDownBottomMm = 3.0;
    private double _analogDynamicUpBottomMm = 2.0;
    private double _analogDynamicUpTopMm = 0.5;
    private IReadOnlyList<AnalogDynamicKeystrokeActionOption> _analogDynamicActionChoices = [];
    private IReadOnlyList<AnalogDynamicKeystrokeModifierOption> _analogDynamicModifierChoices = [];
    private IReadOnlyList<AnalogDynamicKeystrokeTriggerOption> _analogDynamicTriggerChoices = [];
    private IReadOnlyList<AnalogDynamicKeystrokeModeOption> _analogDynamicModeChoices = [];
    private IReadOnlyList<AnalogDynamicKeystrokeKeyOption> _analogDynamicInterruptKeyChoices = [];
    private readonly ObservableCollection<AnalogDynamicKeystrokeSlotViewModel> _analogDynamicSlots = [];
    private AnalogDynamicKeystrokeModeOption? _analogDynamicInterruptMode;
    private AnalogDynamicKeystrokeKeyOption? _analogDynamicInterruptKey1;
    private AnalogDynamicKeystrokeKeyOption? _analogDynamicInterruptKey2;
    private AnalogDynamicKeystrokeKeyOption? _analogDynamicInterruptKey3;
    private AnalogDynamicKeystrokeKeyOption? _analogDynamicInterruptKey4;
    private string _analogDynamicKeyLabel = AppStrings.Text("AnalogDynamicSelectKey");
    private const string DynamicKeystrokeSelectKeyText = "AnalogDynamicSelectKey";
    private const string DynamicKeystrokeInvalidSavedText = "AnalogDynamicInvalidSaved";
    private const string DynamicKeystrokeReloadedText = "AnalogDynamicReloaded";
    private const string DynamicKeystrokeEditingKeyText = "AnalogDynamicEditingKey";

    public Visibility AnalogDynamicKeystrokeVisibility => VisibleWhen(
        Connection.Definition.ProductId == RazerDynamicKeystrokeConfiguration.SupportedProductId &&
        _analogKeyLayout is not null);
    public IReadOnlyList<AnalogDynamicKeystrokeActionOption> AnalogDynamicActionChoices =>
        _analogDynamicActionChoices;
    public IReadOnlyList<AnalogDynamicKeystrokeModifierOption> AnalogDynamicModifierChoices =>
        _analogDynamicModifierChoices;
    public IReadOnlyList<AnalogDynamicKeystrokeTriggerOption> AnalogDynamicTriggerChoices =>
        _analogDynamicTriggerChoices;
    public IReadOnlyList<AnalogDynamicKeystrokeModeOption> AnalogDynamicModeChoices =>
        _analogDynamicModeChoices;
    public IReadOnlyList<AnalogDynamicKeystrokeKeyOption> AnalogDynamicInterruptKeyChoices =>
        _analogDynamicInterruptKeyChoices;
    public IReadOnlyList<AnalogDynamicKeystrokeSlotViewModel> AnalogDynamicKeystrokeSlots =>
        _analogDynamicSlots;
    public string AnalogDynamicKeystrokeKeyLabel
    {
        get => _analogDynamicKeyLabel;
        private set => SetField(ref _analogDynamicKeyLabel, value);
    }
    public string AnalogDynamicKeystrokeStatusText
    {
        get => _analogDynamicKeystrokeStatusText;
        private set => SetField(ref _analogDynamicKeystrokeStatusText, value);
    }
    public bool AnalogDynamicKeystrokeEnabled
    {
        get => _analogDynamicKeystrokeEnabled;
        set => SetField(ref _analogDynamicKeystrokeEnabled, value);
    }
    public bool AnalogDynamicInterruptsEnabled
    {
        get => _analogDynamicInterruptsEnabled;
        set => SetField(ref _analogDynamicInterruptsEnabled, value);
    }
    public AnalogDynamicKeystrokeModeOption? AnalogDynamicInterruptMode
    {
        get => _analogDynamicInterruptMode;
        set => SetField(ref _analogDynamicInterruptMode, value);
    }
    public AnalogDynamicKeystrokeKeyOption? AnalogDynamicInterruptKey1
    {
        get => _analogDynamicInterruptKey1;
        set => SetField(ref _analogDynamicInterruptKey1, value);
    }
    public AnalogDynamicKeystrokeKeyOption? AnalogDynamicInterruptKey2
    {
        get => _analogDynamicInterruptKey2;
        set => SetField(ref _analogDynamicInterruptKey2, value);
    }
    public AnalogDynamicKeystrokeKeyOption? AnalogDynamicInterruptKey3
    {
        get => _analogDynamicInterruptKey3;
        set => SetField(ref _analogDynamicInterruptKey3, value);
    }
    public AnalogDynamicKeystrokeKeyOption? AnalogDynamicInterruptKey4
    {
        get => _analogDynamicInterruptKey4;
        set => SetField(ref _analogDynamicInterruptKey4, value);
    }
    public double AnalogDynamicDownTopMillimeters
    {
        get => _analogDynamicDownTopMm;
        set => SetField(ref _analogDynamicDownTopMm, SanitizeThreshold(value, _analogDynamicDownTopMm));
    }
    public double AnalogDynamicDownBottomMillimeters
    {
        get => _analogDynamicDownBottomMm;
        set => SetField(ref _analogDynamicDownBottomMm, SanitizeThreshold(value, _analogDynamicDownBottomMm));
    }
    public double AnalogDynamicUpBottomMillimeters
    {
        get => _analogDynamicUpBottomMm;
        set => SetField(ref _analogDynamicUpBottomMm, SanitizeThreshold(value, _analogDynamicUpBottomMm));
    }
    public double AnalogDynamicUpTopMillimeters
    {
        get => _analogDynamicUpTopMm;
        set => SetField(ref _analogDynamicUpTopMm, SanitizeThreshold(value, _analogDynamicUpTopMm));
    }

    private static double SanitizeThreshold(double value, double fallback) =>
        double.IsFinite(value)
            ? Math.Round(Math.Clamp(value, RazerDynamicKeystrokeConfiguration.MinimumMillimeters,
                RazerDynamicKeystrokeConfiguration.MaximumMillimeters), 1,
                MidpointRounding.AwayFromZero)
            : fallback;

    private void InitializeAnalogDynamicKeystrokeOptions()
    {
        if (_analogDynamicActionChoices.Count > 0 || _analogKeyLayout is null)
        {
            return;
        }

        var actions = new List<AnalogDynamicKeystrokeActionOption>
        {
            new(0, AppStrings.Text("AnalogDynamicOptionNone")),
        };
        var keys = new List<AnalogDynamicKeystrokeKeyOption>
        {
            new(0, AppStrings.Text("AnalogDynamicOptionNone")),
        };
        foreach (var key in _analogKeyLayout.Keys)
        {
            if (RazerHuntsmanV3ProKeys.TryGetHidUsage(key.KeyId, out var hidUsage) && hidUsage != 0)
            {
                actions.Add(new(Convert.ToByte(hidUsage), key.Label));
            }
            keys.Add(new(key.KeyId, key.Label));
        }
        _analogDynamicActionChoices = actions;
        _analogDynamicModifierChoices =
        [
            new(0x00, AppStrings.Text("AnalogDynamicOptionNone")),
            new(0x01, AppStrings.Text("AnalogDynamicModifierCtrl")),
            new(0x02, AppStrings.Text("AnalogDynamicModifierShift")),
            new(0x04, AppStrings.Text("AnalogDynamicModifierAlt")),
            new(0x08, AppStrings.Text("AnalogDynamicModifierWin")),
            new(0x03, AppStrings.Text("AnalogDynamicModifierCtrlShift")),
            new(0x05, AppStrings.Text("AnalogDynamicModifierCtrlAlt")),
            new(0x06, AppStrings.Text("AnalogDynamicModifierShiftAlt")),
            new(0x07, AppStrings.Text("AnalogDynamicModifierCtrlShiftAlt")),
        ];
        _analogDynamicTriggerChoices =
        [
            new(DynamicKeystrokeTrigger.None, AppStrings.Text("AnalogDynamicTriggerNone")),
            new(DynamicKeystrokeTrigger.Once, AppStrings.Text("AnalogDynamicTriggerOnce")),
            new(DynamicKeystrokeTrigger.Continuous, AppStrings.Text("AnalogDynamicTriggerContinuous")),
        ];
        _analogDynamicModeChoices =
        [
            new(DynamicKeystrokeInterruptMode.Any, AppStrings.Text("AnalogDynamicInterruptAny")),
            new(DynamicKeystrokeInterruptMode.Dedicated, AppStrings.Text("AnalogDynamicInterruptDedicated")),
        ];
        _analogDynamicInterruptKeyChoices = keys;
        _analogDynamicInterruptMode = _analogDynamicModeChoices[0];
        _analogDynamicInterruptKey1 = keys[0];
        _analogDynamicInterruptKey2 = keys[0];
        _analogDynamicInterruptKey3 = keys[0];
        _analogDynamicInterruptKey4 = keys[0];
        for (var index = 0; index < RazerDynamicKeystrokeConfiguration.SlotCount; index++)
        {
            _analogDynamicSlots.Add(new AnalogDynamicKeystrokeSlotViewModel(
                AppStrings.FormatText("AnalogDynamicSlotTitle", index + 1),
                actions, _analogDynamicModifierChoices, _analogDynamicTriggerChoices));
        }
        OnPropertyChanged(nameof(AnalogDynamicActionChoices));
        OnPropertyChanged(nameof(AnalogDynamicModifierChoices));
        OnPropertyChanged(nameof(AnalogDynamicTriggerChoices));
        OnPropertyChanged(nameof(AnalogDynamicModeChoices));
        OnPropertyChanged(nameof(AnalogDynamicInterruptKeyChoices));
        OnPropertyChanged(nameof(AnalogDynamicKeystrokeSlots));
        OnPropertyChanged(nameof(AnalogDynamicInterruptMode));
        OnPropertyChanged(nameof(AnalogDynamicKeystrokeVisibility));
    }

    private RazerDynamicKeystrokeKey CreateDefaultAnalogDynamicKey(byte keyId) => new()
    {
        KeyId = keyId,
        DownTopThreshold = RazerDynamicKeystrokeConfiguration.ToThreshold(1.0),
        DownBottomThreshold = RazerDynamicKeystrokeConfiguration.ToThreshold(3.0),
        UpBottomThreshold = RazerDynamicKeystrokeConfiguration.ToThreshold(2.0),
        UpTopThreshold = RazerDynamicKeystrokeConfiguration.ToThreshold(0.5),
    };

    private void LoadAnalogDynamicKeystrokeFromProfile()
    {
        if (Connection.Definition.ProductId !=
            RazerDynamicKeystrokeConfiguration.SupportedProductId || _analogKeyLayout is null)
        {
            return;
        }
        InitializeAnalogDynamicKeystrokeOptions();
        var stored = ReadProfile(settings =>
            settings.Extras is not null &&
            settings.Extras.TryGetValue(RazerDynamicKeystrokeProfile.SettingKey, out var value)
                ? value
                : null);
        var wrapper = new DeviceProfileSettings();
        _analogDynamicKeystrokeWasStored = stored is not null;
        if (stored is not null)
        {
            wrapper.Extras[RazerDynamicKeystrokeProfile.SettingKey] = stored;
        }
        if (!RazerDynamicKeystrokeProfile.TryRead(
            wrapper, Connection.Definition.ProductId, out var loaded, out var error))
        {
            _analogDynamicKeystroke = new RazerDynamicKeystrokeConfiguration
            {
                ProductId = Connection.Definition.ProductId,
                Enabled = false,
            };
            AnalogDynamicKeystrokeStatusText = error ?? AppStrings.Text(DynamicKeystrokeInvalidSavedText);
        }
        else
        {
            _analogDynamicKeystroke = loaded;
            if (stored is null)
            {
                _analogDynamicKeystroke.Enabled = true;
            }
            AnalogDynamicKeystrokeStatusText = string.Empty;
        }
        _analogDynamicKeystrokeLoaded = true;
        AnalogDynamicKeystrokeEnabled = _analogDynamicKeystroke.Enabled;
        AnalogDynamicInterruptsEnabled = _analogDynamicKeystroke.InterruptsEnabled;
        AnalogDynamicInterruptMode = _analogDynamicModeChoices.First(option =>
            option.Mode == _analogDynamicKeystroke.InterruptMode);
        var selected = InterruptOptionsFromIds(_analogDynamicKeystroke.InterruptKeyIds);
        AnalogDynamicInterruptKey1 = selected[0];
        AnalogDynamicInterruptKey2 = selected[1];
        AnalogDynamicInterruptKey3 = selected[2];
        AnalogDynamicInterruptKey4 = selected[3];
        SynchronizeAnalogDynamicKeystrokeKey(_analogKeyKeys.FirstOrDefault(key => key.IsSelected));
    }

    private AnalogDynamicKeystrokeKeyOption[] InterruptOptionsFromIds(IReadOnlyList<byte> ids)
    {
        var selected = new AnalogDynamicKeystrokeKeyOption[4];
        for (var index = 0; index < selected.Length; index++)
        {
            selected[index] = index < ids.Count
                ? _analogDynamicInterruptKeyChoices.FirstOrDefault(option => option.KeyId == ids[index])
                    ?? _analogDynamicInterruptKeyChoices[0]
                : _analogDynamicInterruptKeyChoices[0];
        }
        return selected;
    }

    private void SynchronizeAnalogDynamicKeystrokeKey(AnalogKeyKeyViewModel? key)
    {
        if (key is null || _analogDynamicSlots.Count == 0)
        {
            AnalogDynamicKeystrokeKeyLabel = AppStrings.Text(DynamicKeystrokeSelectKeyText);
            return;
        }
        AnalogDynamicKeystrokeKeyLabel = AppStrings.FormatText(DynamicKeystrokeEditingKeyText, key.Label);
        var keyConfiguration = _analogDynamicKeystroke.FindKey(key.KeyId)
            ?? CreateDefaultAnalogDynamicKey(key.KeyId);
        AnalogDynamicDownTopMillimeters =
            RazerDynamicKeystrokeConfiguration.ToMillimeters(keyConfiguration.DownTopThreshold);
        AnalogDynamicDownBottomMillimeters =
            RazerDynamicKeystrokeConfiguration.ToMillimeters(keyConfiguration.DownBottomThreshold);
        AnalogDynamicUpBottomMillimeters =
            RazerDynamicKeystrokeConfiguration.ToMillimeters(keyConfiguration.UpBottomThreshold);
        AnalogDynamicUpTopMillimeters =
            RazerDynamicKeystrokeConfiguration.ToMillimeters(keyConfiguration.UpTopThreshold);
        for (var index = 0; index < _analogDynamicSlots.Count; index++)
        {
            var slot = index < keyConfiguration.Slots.Count
                ? keyConfiguration.Slots[index]
                : new DynamicKeystrokeSlot();
            _analogDynamicSlots[index].Load(slot);
        }
    }

    public async Task ApplyAnalogDynamicKeystrokeAsync(CancellationToken cancellationToken = default)
    {
        if (Connection.Definition.ProductId !=
            RazerDynamicKeystrokeConfiguration.SupportedProductId)
        {
            return;
        }
        var selectedKey = _analogKeyKeys.FirstOrDefault(key => key.IsSelected);
        if (selectedKey is null)
        {
            AnalogDynamicKeystrokeStatusText = AppStrings.Text(DynamicKeystrokeSelectKeyText);
            return;
        }
        var next = _analogDynamicKeystroke.Clone();
        next.Enabled = AnalogDynamicKeystrokeEnabled;
        next.InterruptsEnabled = AnalogDynamicInterruptsEnabled;
        next.InterruptMode = AnalogDynamicInterruptMode?.Mode ?? DynamicKeystrokeInterruptMode.Any;
        var interruptIds = new[] { AnalogDynamicInterruptKey1, AnalogDynamicInterruptKey2,
            AnalogDynamicInterruptKey3, AnalogDynamicInterruptKey4 }
            .Where(option => option is { KeyId: > 0 })
            .Select(option => option!.KeyId)
            .Distinct()
            .ToList();
        next.InterruptKeyIds = next.InterruptMode == DynamicKeystrokeInterruptMode.Dedicated
            ? interruptIds
            : [];
        var keyConfiguration = next.FindKey(selectedKey.KeyId);
        if (keyConfiguration is null)
        {
            keyConfiguration = CreateDefaultAnalogDynamicKey(selectedKey.KeyId);
            next.Keys.Add(keyConfiguration);
        }
        keyConfiguration.DownTopThreshold =
            RazerDynamicKeystrokeConfiguration.ToThreshold(AnalogDynamicDownTopMillimeters);
        keyConfiguration.DownBottomThreshold =
            RazerDynamicKeystrokeConfiguration.ToThreshold(AnalogDynamicDownBottomMillimeters);
        keyConfiguration.UpBottomThreshold =
            RazerDynamicKeystrokeConfiguration.ToThreshold(AnalogDynamicUpBottomMillimeters);
        keyConfiguration.UpTopThreshold =
            RazerDynamicKeystrokeConfiguration.ToThreshold(AnalogDynamicUpTopMillimeters);
        keyConfiguration.Slots = _analogDynamicSlots.Select(slot => slot.ToModel()).ToList();

        RazerDynamicKeystrokeConfiguration validated;
        try
        {
            validated = next.NormalizeAndValidate(Connection.Definition.ProductId);
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
        {
            AnalogDynamicKeystrokeStatusText = exception.Message;
            return;
        }

        var previous = _analogDynamicKeystroke.Clone();
        await RunWriteAsync(
            RazerHidBackendCapability.AnalogKeyWrite,
            () => IsAnalogKeyBusy,
            value => IsAnalogKeyBusy = value,
            async () =>
            {
                await _service.ApplyDynamicKeystrokeAsync(Connection, validated, cancellationToken)
                    .ConfigureAwait(true);
                await SaveProfileAsync(
                    settings => RazerDynamicKeystrokeProfile.Write(settings, validated),
                    settings =>
                    {
                        if (_analogDynamicKeystrokeWasStored)
                            RazerDynamicKeystrokeProfile.Write(settings, previous);
                        else
                            RazerDynamicKeystrokeProfile.Remove(settings);
                    },
                    () => LoadAnalogDynamicKeystrokeFromProfile(),
                    token => _service.ApplyDynamicKeystrokeAsync(Connection, previous, token),
                    cancellationToken).ConfigureAwait(true);
                _analogDynamicKeystroke = validated;
                _analogDynamicKeystrokeLoaded = true;
                AnalogDynamicKeystrokeStatusText = AppStrings.Text("RazerHidOperationSaved");
            },
            cancellationToken);
    }

    public void ReloadAnalogDynamicKeystroke()
    {
        if (Connection.Definition.ProductId ==
            RazerDynamicKeystrokeConfiguration.SupportedProductId)
        {
            LoadAnalogDynamicKeystrokeFromProfile();
            AnalogDynamicKeystrokeStatusText = AppStrings.Text(DynamicKeystrokeReloadedText);
        }
    }

    /// <summary>
    /// Releases any host outputs and the analog input stream held by the device's
    /// dynamic-keystroke session. Safe to call for products that never started one.
    /// </summary>
    private async Task StopAnalogDynamicKeystrokeAsync()
    {
        try
        {
            await _service.StopDynamicKeystrokeAsync(Connection, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Disposal must not fail because a device already went away; the session
            // releases its own outputs when the input stream ends.
            _analogDynamicKeystrokeStatusText = exception.Message;
        }
    }
}
