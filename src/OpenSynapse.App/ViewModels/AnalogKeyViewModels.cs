using System.ComponentModel;
using System.Runtime.CompilerServices;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

internal readonly record struct AnalogTriggerValues(
    double Actuation, bool RapidTrigger, double DownSensitivity, double UpSensitivity)
{
    internal string Summary => RapidTrigger
        ? AppStrings.FormatText("AnalogKeyTooltip", Actuation, DownSensitivity, UpSensitivity)
        : AppStrings.FormatText("AnalogKeyTooltipRapidTriggerOff", Actuation);
}

// The three reports are independent. A busy actuation table must not freeze RT or
// keep an unsupported command in the two-second polling loop.
internal sealed class AnalogTriggerPoll
{
    private readonly Dictionary<string, DateTimeOffset> _retryAfter = [];
    private int _cursor;

    internal async Task<T?> ReadAsync<T>(string name, Func<Task<T>> read, Action<string>? log)
    {
        if (_retryAfter.TryGetValue(name, out var retry) && DateTimeOffset.UtcNow < retry) return default;
        try { return await read(); }
        catch (Exception error) when (KeyboardAnalogViewModel.IsExpected(error))
        {
            _retryAfter[name] = DateTimeOffset.UtcNow.AddSeconds(30);
            log?.Invoke($"Keyboard {name} read failed: {error.Message}");
            return default;
        }
    }

    // One report per table. Keep the displayed key hot and cycle through the rest.
    internal AnalogKeyKeyViewModel[] NextBatch(ushort pid, IReadOnlyList<AnalogKeyKeyViewModel> keys)
    {
        var limit = Math.Min(RazerAnalogKeyProtocol.MaxActuationPointsFor(pid), RazerAnalogKeyProtocol.MaxRapidTriggerKeysFor(pid));
        var selected = keys.Where(key => key.IsSelected).Take(limit + 1).ToArray();
        if (selected.Length > limit) selected = [selected[0]];
        var batch = selected.Concat(keys.Skip(_cursor)).Concat(keys).Distinct().Take(limit).ToArray();
        _cursor = (_cursor + batch.Length - selected.Length) % keys.Count;
        return batch;
    }
}

public sealed class AnalogKeyKeyViewModel : INotifyPropertyChanged
{
    private bool _isSelected;
    private bool _hasTriggerReadback;
    private RazerAnalogRapidTrigger _rawTrigger;
    private AnalogTriggerValues? _preview;
    private double _actuationMillimeters = 2.0;
    private bool _rapidTriggerEnabled;
    private double _rapidTriggerDownSensitivityMillimeters = 0.3;
    private double _rapidTriggerUpSensitivityMillimeters = 0.3;

    public AnalogKeyKeyViewModel(byte keyId, string label, double width)
    {
        KeyId = keyId;
        Label = label;
        Width = width;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public byte KeyId { get; }
    public string Label { get; }
    public double Width { get; }

    internal static string KeyLabel(AnalogKeyboardKey key) => key.KeyId switch
    {
        44 or 58 or 60 => RazerMappingActionNames.Localize("Left " + key.Label),
        57 or 62 or 64 => RazerMappingActionNames.Localize("Right " + key.Label),
        _ => key.Label,
    };

    internal bool HasTriggerReadback
    {
        get => _hasTriggerReadback;
        set => SetField(ref _hasTriggerReadback, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (!value) Preview = null;
            SetField(ref _isSelected, value);
        }
    }

    public double ActuationMillimeters
    {
        get => _actuationMillimeters;
        set => SetField(ref _actuationMillimeters, Math.Clamp(value, 0.1, 4.0));
    }

    public bool RapidTriggerEnabled
    {
        get => _rapidTriggerEnabled;
        set => SetField(ref _rapidTriggerEnabled, value);
    }

    public double RapidTriggerDownSensitivityMillimeters
    {
        get => _rapidTriggerDownSensitivityMillimeters;
        set => SetField(ref _rapidTriggerDownSensitivityMillimeters, Math.Clamp(value, 0.1, 4.0));
    }

    public double RapidTriggerUpSensitivityMillimeters
    {
        get => _rapidTriggerUpSensitivityMillimeters;
        set => SetField(ref _rapidTriggerUpSensitivityMillimeters, Math.Clamp(value, 0.1, 4.0));
    }

    internal AnalogTriggerValues Values => new(ActuationMillimeters, RapidTriggerEnabled,
        RapidTriggerDownSensitivityMillimeters, RapidTriggerUpSensitivityMillimeters);

    private AnalogTriggerValues? Preview
    {
        get => _preview;
        set => SetField(ref _preview, value);
    }

    public string AnalogKeyTooltipText => HasTriggerReadback ? (Preview ?? Values).Summary
        : AppStrings.Text("DiagnosticProtocolUnavailable");

    internal static string SelectionText(IReadOnlyList<AnalogKeyKeyViewModel> keys)
    {
        var first = keys.FirstOrDefault(key => key.IsSelected);
        if (first is null) return AppStrings.Text("AnalogKeyNoneSelected");
        var count = AppStrings.FormatText("AnalogKeySelectedCount", keys.Count(key => key.IsSelected));
        return first.HasTriggerReadback ? $"{count} · {first.Label} · {first.AnalogKeyTooltipText}" : count;
    }

    // Show only edited fields on a mixed selection. The raw readback still owns writes and rollback.
    internal static void PreviewSelection(IReadOnlyList<AnalogKeyKeyViewModel> keys,
        AnalogTriggerValues baseline, AnalogTriggerValues draft)
    {
        foreach (var key in keys)
        {
            if (!key.IsSelected) continue;
            key.Preview = draft == baseline ? null : new(
                draft.Actuation != baseline.Actuation ? draft.Actuation : key.ActuationMillimeters,
                draft.RapidTrigger != baseline.RapidTrigger ? draft.RapidTrigger : key.RapidTriggerEnabled,
                draft.DownSensitivity != baseline.DownSensitivity ? draft.DownSensitivity : key.RapidTriggerDownSensitivityMillimeters,
                draft.UpSensitivity != baseline.UpSensitivity ? draft.UpSensitivity : key.RapidTriggerUpSensitivityMillimeters);
        }
    }

    internal void SetRapid(RazerAnalogRapidTrigger value)
    {
        _rawTrigger = value;
        RapidTriggerEnabled = value.Enabled;
        RapidTriggerDownSensitivityMillimeters = Sensitivity(value.DownSensitivity, value.UpSensitivity);
        RapidTriggerUpSensitivityMillimeters = Sensitivity(value.UpSensitivity, value.DownSensitivity);

        static double Sensitivity(ushort raw, ushort other) => raw == 0 && other == 0 ? 0.3 :
            Math.Round(RazerAnalogKeyProtocol.ToMillimeters(raw == 0 ? other : raw), 1, MidpointRounding.AwayFromZero);
    }

    // A lost acknowledgement may follow a successful write. Restore only attempted batches,
    // using firmware values rather than the rounded sensitivities shown by the editor.
    internal static async Task WriteRapidBatchesAsync(ushort pid, IReadOnlyList<AnalogKeyKeyViewModel> keys,
        IEnumerable<RazerAnalogRapidTrigger> edits, Func<RazerAnalogRapidTrigger[], CancellationToken, Task> write,
        CancellationToken token, Func<Task>? saveActuation = null)
    {
        var original = keys.ToDictionary(key => key.KeyId, key => key._rawTrigger);
        var attempted = new List<RazerAnalogRapidTrigger[]>();
        try
        {
            foreach (var batch in edits.Chunk(RazerAnalogKeyProtocol.MaxRapidTriggerKeysFor(pid)))
            {
                token.ThrowIfCancellationRequested();
                attempted.Add(batch.Select(entry => original[entry.KeyId]).ToArray());
                await write(batch, token);
            }
            if (saveActuation is not null) await saveActuation();
        }
        catch (Exception failure)
        {
            using var restore = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            Exception? rollback = null;
            foreach (var batch in attempted)
            {
                try { await write(batch, restore.Token); }
                catch (Exception error) { rollback ??= error; }
            }
            if (rollback is not null)
            {
                foreach (var key in keys) key.HasTriggerReadback = false;
                throw new IOException(AppStrings.FormatText("AnalogKeyApplyMismatch", keys.Count),
                    new AggregateException(failure, rollback));
            }
            throw;
        }
    }

    internal bool MatchesRapid(RazerAnalogRapidTrigger desired) => RapidTriggerEnabled == desired.Enabled &&
        (!desired.Enabled || (Math.Abs(RapidTriggerDownSensitivityMillimeters - RazerAnalogKeyProtocol.ToMillimeters(desired.DownSensitivity)) <= 0.05 &&
            Math.Abs(RapidTriggerUpSensitivityMillimeters - RazerAnalogKeyProtocol.ToMillimeters(desired.UpSensitivity)) <= 0.05));

    // A mixed selection changes only the fields the user edited. Preserve other raw thresholds.
    internal RazerAnalogRapidTrigger? EditRapid(bool? enabled, double? up, double? down)
    {
        if ((enabled is null || enabled == RapidTriggerEnabled) &&
            (up is null || Math.Abs(up.Value - RapidTriggerUpSensitivityMillimeters) <= 0.05) &&
            (down is null || Math.Abs(down.Value - RapidTriggerDownSensitivityMillimeters) <= 0.05)) return null;
        var on = enabled ?? RapidTriggerEnabled;
        return new(KeyId, on, Threshold(up, _rawTrigger.UpSensitivity, RapidTriggerUpSensitivityMillimeters),
            Threshold(down, _rawTrigger.DownSensitivity, RapidTriggerDownSensitivityMillimeters));

        ushort Threshold(double? edit, ushort raw, double display) => edit.HasValue || on && raw == 0
            ? RazerAnalogKeyProtocol.ToThreshold(edit ?? display) : raw;
    }

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        if (propertyName is nameof(HasTriggerReadback) or nameof(Preview) or nameof(ActuationMillimeters)
            or nameof(RapidTriggerEnabled)
            or nameof(RapidTriggerDownSensitivityMillimeters)
            or nameof(RapidTriggerUpSensitivityMillimeters))
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AnalogKeyTooltipText)));
        }
    }
}

public sealed class AnalogKeyRowViewModel
{
    public AnalogKeyRowViewModel(int row, IReadOnlyList<AnalogKeyKeyViewModel> keys)
    {
        Row = row;
        Keys = keys;
    }

    public int Row { get; }
    public IReadOnlyList<AnalogKeyKeyViewModel> Keys { get; }
}

public sealed class AnalogSnapTapPairViewModel : INotifyPropertyChanged
{
    private AnalogKeyKeyViewModel? _key1;
    private AnalogKeyKeyViewModel? _key2;
    private byte _mode;

    public AnalogSnapTapPairViewModel(
        IReadOnlyList<AnalogKeyKeyViewModel> choices,
        AnalogKeyKeyViewModel? key1 = null,
        AnalogKeyKeyViewModel? key2 = null,
        byte mode = 0)
    {
        Choices = choices;
        _key1 = key1;
        _key2 = key2;
        _mode = mode;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<AnalogKeyKeyViewModel> Choices { get; }
    public AnalogKeyKeyViewModel? Key1
    {
        get => _key1;
        set => SetField(ref _key1, value);
    }

    public AnalogKeyKeyViewModel? Key2
    {
        get => _key2;
        set => SetField(ref _key2, value);
    }

    public byte Mode
    {
        get => _mode;
        set => SetField(ref _mode, value);
    }

    public bool SupportsCompareLevel { get; init; } = true;
    public bool SupportsModeSelection { get; init; } = true;

    internal static string? ReadPairs(IReadOnlyList<AnalogSnapTapPairViewModel> rows, int limit, bool enabled,
        out RazerAnalogSnapTapPair[] pairs)
    {
        pairs = new RazerAnalogSnapTapPair[rows.Count];
        if (rows.Count > limit) return AppStrings.FormatText("AnalogKeyPairHelp", limit);
        if (enabled && rows.Count == 0) return AppStrings.Text("SnapTapNeedPairBeforeEnable");
        var used = new HashSet<byte>();
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Key1 is not { } a || row.Key2 is not { } b) return AppStrings.Text("SnapTapNeedTwoKeys");
            if (a.KeyId == b.KeyId) return AppStrings.Text("SnapTapDuplicateInPair");
            if (!used.Add(a.KeyId) || !used.Add(b.KeyId)) return AppStrings.Text("SnapTapDuplicateAcrossPairs");
            pairs[i] = new(a.KeyId, b.KeyId, row.Mode);
        }
        return null;
    }
    public IReadOnlyList<string> ModeOptions => SupportsCompareLevel || Mode == 4
        ? AppStrings.Texts("AnalogSnapTapModeLastInput", "AnalogSnapTapModePrioLeft", "AnalogSnapTapModePrioRight",
            "AnalogSnapTapModeNeutral", "AnalogSnapTapModeCompareLevel")
        : AppStrings.Texts("AnalogSnapTapModeLastInput", "AnalogSnapTapModePrioLeft", "AnalogSnapTapModePrioRight",
            "AnalogSnapTapModeNeutral");

    public int SelectedModeIndex
    {
        get => Mode;
        set { if (value is >= 0 and <= 3 || value == 4 && SupportsCompareLevel) Mode = (byte)value; }
    }

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

public sealed record AnalogDynamicKeystrokeActionOption(byte HidUsage, string Label);

public sealed record AnalogDynamicKeystrokeModifierOption(byte Mask, string Label);

public sealed record AnalogDynamicKeystrokeTriggerOption(
    DynamicKeystrokeTrigger Trigger, string Label);

public sealed record AnalogDynamicKeystrokeModeOption(
    DynamicKeystrokeInterruptMode Mode, string Label);

public sealed record AnalogDynamicKeystrokeKeyOption(byte KeyId, string Label);

public sealed class AnalogDynamicKeystrokeSlotViewModel : INotifyPropertyChanged
{
    private AnalogDynamicKeystrokeActionOption? _selectedAction;
    private AnalogDynamicKeystrokeModifierOption? _selectedModifier;
    private AnalogDynamicKeystrokeTriggerOption? _downTop;
    private AnalogDynamicKeystrokeTriggerOption? _downBottom;
    private AnalogDynamicKeystrokeTriggerOption? _upBottom;
    private AnalogDynamicKeystrokeTriggerOption? _upTop;

    public AnalogDynamicKeystrokeSlotViewModel(
        string title,
        IReadOnlyList<AnalogDynamicKeystrokeActionOption> actions,
        IReadOnlyList<AnalogDynamicKeystrokeModifierOption> modifiers,
        IReadOnlyList<AnalogDynamicKeystrokeTriggerOption> triggers)
    {
        Title = title;
        ActionChoices = actions;
        ModifierChoices = modifiers;
        TriggerChoices = triggers;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Title { get; }
    public IReadOnlyList<AnalogDynamicKeystrokeActionOption> ActionChoices { get; }
    public IReadOnlyList<AnalogDynamicKeystrokeModifierOption> ModifierChoices { get; }
    public IReadOnlyList<AnalogDynamicKeystrokeTriggerOption> TriggerChoices { get; }

    public AnalogDynamicKeystrokeActionOption? SelectedAction
    {
        get => _selectedAction;
        set => SetField(ref _selectedAction, value);
    }

    public AnalogDynamicKeystrokeModifierOption? SelectedModifier
    {
        get => _selectedModifier;
        set => SetField(ref _selectedModifier, value);
    }

    public AnalogDynamicKeystrokeTriggerOption? DownTop
    {
        get => _downTop;
        set => SetField(ref _downTop, value);
    }

    public AnalogDynamicKeystrokeTriggerOption? DownBottom
    {
        get => _downBottom;
        set => SetField(ref _downBottom, value);
    }

    public AnalogDynamicKeystrokeTriggerOption? UpBottom
    {
        get => _upBottom;
        set => SetField(ref _upBottom, value);
    }

    public AnalogDynamicKeystrokeTriggerOption? UpTop
    {
        get => _upTop;
        set => SetField(ref _upTop, value);
    }

    public void Load(DynamicKeystrokeSlot slot)
    {
        SelectedAction = ActionChoices.FirstOrDefault(option => option.HidUsage == slot.Action.HidUsage)
            ?? ActionChoices[0];
        SelectedModifier = ModifierChoices.FirstOrDefault(option => option.Mask == slot.Action.Modifiers)
            ?? ModifierChoices[0];
        DownTop = FindTrigger(slot.DownTop);
        DownBottom = FindTrigger(slot.DownBottom);
        UpBottom = FindTrigger(slot.UpBottom);
        UpTop = FindTrigger(slot.UpTop);
    }

    public DynamicKeystrokeSlot ToModel() => new()
    {
        Action = new DynamicKeystrokeAction
        {
            HidUsage = SelectedAction?.HidUsage ?? 0,
            Modifiers = SelectedModifier?.Mask ?? 0,
        },
        DownTop = DownTop?.Trigger ?? DynamicKeystrokeTrigger.None,
        DownBottom = DownBottom?.Trigger ?? DynamicKeystrokeTrigger.None,
        UpBottom = UpBottom?.Trigger ?? DynamicKeystrokeTrigger.None,
        UpTop = UpTop?.Trigger ?? DynamicKeystrokeTrigger.None,
    };

    private AnalogDynamicKeystrokeTriggerOption FindTrigger(DynamicKeystrokeTrigger trigger) =>
        TriggerChoices.First(option => option.Trigger == trigger);

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
