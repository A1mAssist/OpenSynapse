namespace OpenSynapse.Core.Devices;

// Persist distances in tenths of a millimetre, and the second output as a HID usage, not a UI index.
public readonly record struct RazerAnalogHostOptions(
    byte RapidPress, byte RapidRelease, byte SecondPoint, byte SecondUsage)
{
    public const ushort ProductId = 0x0266;

    public RazerAnalogHostKeySettings ForKey(byte keyId, RazerAnalogActuation band)
    {
        RazerAnalogActuationCatalog.Validate(ProductId, band);
        if ((RapidPress == 0) != (RapidRelease == 0) || RapidPress > 21 || RapidRelease > 21 ||
            (SecondPoint == 0) != (SecondUsage == 0) || SecondPoint is > 0 and < 16 or > 36)
            throw new InvalidDataException("Invalid rapid trigger or dual-step settings.");

        var secondary = SecondPoint == 0 ? (byte)0 :
            checked((byte)RazerAnalogActuationCatalog.FromMillimeters(ProductId, SecondPoint / 10d));
        // Synapse's analog-v1 keyboard engine floors both thresholds at 16.
        var make = Math.Max((byte)16, (byte)band.Press);
        if (SecondPoint != 0 && secondary <= make)
            throw new InvalidDataException("The second actuation point must be deeper than the first.");
        return new(keyId, make, Math.Max((byte)16, (byte)band.Release), RapidPress != 0,
            (byte)(RapidPress * 12), (byte)(RapidRelease * 12), SecondPoint != 0, secondary);
    }
}

/// <summary>
/// Host-side press and release settings for one Huntsman V2 Analog (0266) key.
/// Thresholds use the keyboard's depth scale (0..255 = 1.5..3.6 mm).
/// </summary>
public readonly record struct RazerAnalogHostKeySettings(
    byte KeyId,
    byte MakeThreshold,
    byte BreakThreshold,
    bool RapidTrigger = false,
    byte RapidTriggerPressSensitivity = 12,
    byte RapidTriggerReleaseSensitivity = 12,
    bool SecondaryEnabled = false,
    byte SecondaryThreshold = 0);

/// <summary>One digital edge produced by a depth snapshot: stage 1 is the key, stage 2 the dual-step action.</summary>
public readonly record struct RazerAnalogHostTransition(byte KeyId, byte Stage, bool Down)
{
    public const byte PrimaryStage = 1;
    public const byte SecondaryStage = 2;
}

/// <summary>
/// Software actuation, Rapid Trigger and dual-stage trigger for keyboards whose
/// firmware only streams depth in driver mode. A report is a full snapshot of held
/// keys: keys missing from it are up. The engine is pure so the exact edge behavior
/// can be tested without hardware.
/// </summary>
public sealed class RazerAnalogHostEngine
{
    public const byte SecondaryHysteresis = 10;

    private sealed class KeyState(RazerAnalogHostKeySettings settings)
    {
        public RazerAnalogHostKeySettings Settings { get; } = settings;
        public bool Down;
        public bool SecondaryDown;
        public byte Extreme;
        public bool Engaged;
    }

    private KeyState[] _keys = [];
    private bool _continuousRapidTrigger;

    public RazerAnalogHostEngine(
        IEnumerable<RazerAnalogHostKeySettings>? settings = null,
        bool continuousRapidTrigger = false) =>
        Configure(settings ?? [], continuousRapidTrigger);

    /// <summary>Replaces the key table. Callers must release held outputs before reconfiguring.</summary>
    public void Configure(IEnumerable<RazerAnalogHostKeySettings> settings, bool continuousRapidTrigger = false)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var keys = new SortedDictionary<byte, KeyState>();
        foreach (var item in settings)
        {
            Validate(item);
            keys[item.KeyId] = new(item);
        }
        _keys = [.. keys.Values];
        _continuousRapidTrigger = continuousRapidTrigger;
    }

    public void Reset()
    {
        foreach (var key in _keys)
        {
            key.Down = key.SecondaryDown = key.Engaged = false;
            key.Extreme = 0;
        }
    }

    public IReadOnlyList<RazerAnalogHostTransition> Process(IReadOnlyDictionary<byte, ushort> snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        List<RazerAnalogHostTransition>? transitions = null;
        foreach (var key in _keys)
        {
            var depth = snapshot.TryGetValue(key.Settings.KeyId, out var value)
                ? (byte)Math.Min(value, (ushort)byte.MaxValue)
                : (byte)0;
            if (depth != 0 || key.Down || key.Engaged)
                Step(key, depth, ref transitions);
        }
        return transitions is null ? Array.Empty<RazerAnalogHostTransition>() : transitions;
    }

    private void Step(KeyState state, byte depth,
        ref List<RazerAnalogHostTransition>? transitions)
    {
        var settings = state.Settings;
        var wasDown = state.Down;
        var wasSecondary = state.SecondaryDown;
        var make = Math.Max(settings.MakeThreshold, (byte)1);
        var release = Math.Min(settings.BreakThreshold, make);
        if (depth == 0)
        {
            state.Down = false;
            state.Extreme = 0;
            state.Engaged = false;
        }
        else if (settings.RapidTrigger)
        {
            if (!_continuousRapidTrigger && depth < release)
            {
                state.Down = false;
                state.Engaged = false;
                state.Extreme = depth;
            }
            else if (!state.Engaged)
            {
                state.Engaged = state.Down = depth >= make;
                state.Extreme = depth;
            }
            else if (state.Down)
            {
                state.Extreme = Math.Max(state.Extreme, depth);
                if (depth + settings.RapidTriggerReleaseSensitivity <= state.Extreme)
                {
                    state.Down = false;
                    state.Extreme = depth;
                }
            }
            else
            {
                state.Extreme = Math.Min(state.Extreme, depth);
                if (depth >= state.Extreme + settings.RapidTriggerPressSensitivity)
                {
                    state.Down = true;
                    state.Extreme = depth;
                }
            }
        }
        else
        {
            state.Down = depth >= make || state.Down && depth > release;
        }

        if (!state.Down || !settings.SecondaryEnabled || settings.SecondaryThreshold <= make)
        {
            state.SecondaryDown = false;
        }
        else
        {
            var secondaryMake = settings.SecondaryThreshold;
            var secondaryBreak = secondaryMake > SecondaryHysteresis
                ? (byte)(secondaryMake - SecondaryHysteresis)
                : (byte)0;
            state.SecondaryDown = state.SecondaryDown ? depth > secondaryBreak : depth >= secondaryMake;
        }

        if (wasSecondary && !state.SecondaryDown)
            Add(ref transitions, settings.KeyId, RazerAnalogHostTransition.SecondaryStage, false);
        if (wasDown && !state.Down)
            Add(ref transitions, settings.KeyId, RazerAnalogHostTransition.PrimaryStage, false);
        if (!wasDown && state.Down)
            Add(ref transitions, settings.KeyId, RazerAnalogHostTransition.PrimaryStage, true);
        if (!wasSecondary && state.SecondaryDown)
            Add(ref transitions, settings.KeyId, RazerAnalogHostTransition.SecondaryStage, true);
    }

    private static void Add(ref List<RazerAnalogHostTransition>? transitions, byte keyId, byte stage, bool down)
    {
        transitions ??= [];
        transitions.Add(new(keyId, stage, down));
    }

    private static void Validate(RazerAnalogHostKeySettings settings)
    {
        if (settings.KeyId == 0)
            throw new ArgumentOutOfRangeException(nameof(settings), "A firmware key id cannot be zero.");
        if (settings.RapidTrigger &&
            (settings.RapidTriggerPressSensitivity == 0 || settings.RapidTriggerReleaseSensitivity == 0))
            throw new ArgumentOutOfRangeException(nameof(settings));
        if (settings.SecondaryEnabled && settings.SecondaryThreshold <= settings.MakeThreshold)
            throw new ArgumentOutOfRangeException(nameof(settings));
    }
}
