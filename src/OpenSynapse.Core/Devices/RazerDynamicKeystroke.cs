using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenSynapse.Core.Devices;

public enum DynamicKeystrokeTrigger
{
    None = 0,
    Once = 1,
    Continuous = 2,
}

public enum DynamicKeystrokeInterruptMode
{
    Any = 0,
    Dedicated = 1,
}

/// <summary>
/// One keyboard action in a dynamic-keystroke slot. Modifiers use the Razer
/// modifier mask (bit 0 Ctrl, bit 1 Shift, bit 2 Alt, bit 3 GUI); HidUsage is
/// the USB HID keyboard usage stored in the original keyboardGroup.
/// </summary>
public sealed class DynamicKeystrokeAction
{
    public byte HidUsage { get; set; }
    public byte Modifiers { get; set; }

    [JsonIgnore]
    public bool IsEmpty => HidUsage == 0 && Modifiers == 0;

    public DynamicKeystrokeAction Clone() => new()
    {
        HidUsage = HidUsage,
        Modifiers = Modifiers,
    };
}

public sealed class DynamicKeystrokeSlot
{
    public DynamicKeystrokeAction Action { get; set; } = new();
    public DynamicKeystrokeTrigger DownTop { get; set; }
    public DynamicKeystrokeTrigger DownBottom { get; set; }
    public DynamicKeystrokeTrigger UpBottom { get; set; }
    public DynamicKeystrokeTrigger UpTop { get; set; }

    public DynamicKeystrokeSlot Clone() => new()
    {
        Action = Action?.Clone() ?? new(),
        DownTop = DownTop,
        DownBottom = DownBottom,
        UpBottom = UpBottom,
        UpTop = UpTop,
    };

    public DynamicKeystrokeTrigger TriggerAt(int stage) => stage switch
    {
        0 => DownTop,
        1 => DownBottom,
        2 => UpBottom,
        3 => UpTop,
        _ => throw new ArgumentOutOfRangeException(nameof(stage)),
    };

    public void SetTrigger(int stage, DynamicKeystrokeTrigger trigger)
    {
        switch (stage)
        {
            case 0: DownTop = trigger; break;
            case 1: DownBottom = trigger; break;
            case 2: UpBottom = trigger; break;
            case 3: UpTop = trigger; break;
            default: throw new ArgumentOutOfRangeException(nameof(stage));
        }
    }
}

public sealed class RazerDynamicKeystrokeKey
{
    public byte KeyId { get; set; }
    public ushort DownTopThreshold { get; set; }
    public ushort DownBottomThreshold { get; set; }
    public ushort UpBottomThreshold { get; set; }
    public ushort UpTopThreshold { get; set; }
    public List<DynamicKeystrokeSlot> Slots { get; set; } = CreateEmptySlots();

    public static List<DynamicKeystrokeSlot> CreateEmptySlots() =>
        Enumerable.Range(0, RazerDynamicKeystrokeConfiguration.SlotCount)
            .Select(_ => new DynamicKeystrokeSlot()).ToList();
}

public sealed class RazerDynamicKeystrokeConfiguration
{
    public const int CurrentVersion = 1;
    public const ushort SupportedProductId = 0x02D1;
    // Existing Mini profiles and depth reports also use the shared Esc/Tilde key's alternate ID.
    public static IReadOnlySet<byte> ValidKeyIds { get; } = AnalogKeyboardLayouts.TryGet(SupportedProductId, out var mini)
        ? mini.Keys.Select(key => key.KeyId).Append((byte)1).ToFrozenSet()
        : throw new InvalidOperationException("The 02D1 keyboard layout is unavailable.");
    public const int SlotCount = 4;
    public const int MaxInterruptKeys = 4;
    public const double UnitsPerMillimeter = 16_380d;
    public const double MinimumMillimeters = 0.1d;
    public const double MaximumMillimeters = 4.0d;

    public int Version { get; set; } = CurrentVersion;
    public ushort ProductId { get; set; } = SupportedProductId;
    public bool Enabled { get; set; } = true;
    public List<RazerDynamicKeystrokeKey> Keys { get; set; } = [];
    public bool InterruptsEnabled { get; set; }
    public DynamicKeystrokeInterruptMode InterruptMode { get; set; } = DynamicKeystrokeInterruptMode.Any;
    public List<byte> InterruptKeyIds { get; set; } = [];

    [JsonIgnore]
    public bool HasActiveBindings => Enabled && Keys.Any(key =>
        key.Slots.Any(slot => !slot.Action.IsEmpty &&
            new[] { slot.DownTop, slot.DownBottom, slot.UpBottom, slot.UpTop }
                .Any(trigger => trigger != DynamicKeystrokeTrigger.None)));

    public RazerDynamicKeystrokeKey? FindKey(byte keyId) =>
        Keys.FirstOrDefault(key => key.KeyId == keyId);

    public RazerDynamicKeystrokeKey GetOrAddKey(byte keyId)
    {
        if (FindKey(keyId) is { } existing)
        {
            return existing;
        }

        var key = new RazerDynamicKeystrokeKey
        {
            KeyId = keyId,
            DownTopThreshold = ToThreshold(1.0),
            DownBottomThreshold = ToThreshold(3.0),
            UpBottomThreshold = ToThreshold(2.0),
            UpTopThreshold = ToThreshold(0.5),
        };
        Keys.Add(key);
        return key;
    }

    public RazerDynamicKeystrokeConfiguration Clone() => new()
    {
        Version = Version,
        ProductId = ProductId,
        Enabled = Enabled,
        Keys = Keys.Select(key => new RazerDynamicKeystrokeKey
        {
            KeyId = key.KeyId,
            DownTopThreshold = key.DownTopThreshold,
            DownBottomThreshold = key.DownBottomThreshold,
            UpBottomThreshold = key.UpBottomThreshold,
            UpTopThreshold = key.UpTopThreshold,
            Slots = key.Slots.Take(SlotCount).Select(slot => slot.Clone()).ToList(),
        }).ToList(),
        InterruptsEnabled = InterruptsEnabled,
        InterruptMode = InterruptMode,
        InterruptKeyIds = InterruptKeyIds.Distinct().ToList(),
    };

    public RazerDynamicKeystrokeConfiguration NormalizeAndValidate(ushort productId)
    {
        if (productId != SupportedProductId)
        {
            throw new NotSupportedException(
                "Dynamic keystroke settings are enabled only for Huntsman V3 Pro Mini 8KHz (02D1).");
        }
        if (ProductId != productId)
        {
            throw new InvalidDataException(
                $"Dynamic keystroke settings target PID 0x{ProductId:X4}, not 0x{productId:X4}.");
        }
        if (Version != CurrentVersion)
        {
            throw new InvalidDataException(
                $"Dynamic keystroke settings version {Version} is not supported.");
        }

        Keys ??= [];
        InterruptKeyIds ??= [];
        var validKeyIds = ValidKeyIds;
        var duplicateKeys = Keys.GroupBy(key => key.KeyId).FirstOrDefault(group => group.Count() > 1);
        if (duplicateKeys is not null)
        {
            throw new InvalidDataException(
                $"Dynamic keystroke key 0x{duplicateKeys.Key:X2} appears more than once.");
        }

        var normalizedKeys = new List<RazerDynamicKeystrokeKey>(Keys.Count);
        foreach (var source in Keys)
        {
            if (source is null || !validKeyIds.Contains(source.KeyId))
            {
                throw new InvalidDataException(
                    $"Dynamic keystroke contains unknown firmware key 0x{source?.KeyId ?? 0:X2}.");
            }
            if (source.UpTopThreshold > source.DownTopThreshold ||
                source.DownTopThreshold > source.UpBottomThreshold ||
                source.UpBottomThreshold > source.DownBottomThreshold ||
                source.UpTopThreshold == 0)
            {
                throw new InvalidDataException(
                    $"Dynamic keystroke thresholds for 0x{source.KeyId:X2} must be non-zero and " +
                    "satisfy up-top <= down-top <= up-bottom <= down-bottom.");
            }

            var slots = source.Slots ?? [];
            if (slots.Count > SlotCount)
            {
                throw new InvalidDataException(
                    $"Dynamic keystroke key 0x{source.KeyId:X2} has more than four slots.");
            }
            var normalizedSlots = new List<DynamicKeystrokeSlot>(SlotCount);
            for (var index = 0; index < SlotCount; index++)
            {
                var slot = index < slots.Count && slots[index] is not null
                    ? slots[index].Clone()
                    : new DynamicKeystrokeSlot();
                slot.Action ??= new DynamicKeystrokeAction();
                if (slot.Action.HidUsage is > 231)
                {
                    throw new InvalidDataException(
                        $"Dynamic keystroke action on 0x{source.KeyId:X2} has invalid HID usage " +
                        $"{slot.Action.HidUsage}.");
                }
                if ((slot.Action.Modifiers & ~0x0F) != 0)
                {
                    throw new InvalidDataException(
                        $"Dynamic keystroke action on 0x{source.KeyId:X2} has invalid modifiers " +
                        $"0x{slot.Action.Modifiers:X2}.");
                }
                if (!Enum.IsDefined(slot.DownTop) || !Enum.IsDefined(slot.DownBottom) ||
                    !Enum.IsDefined(slot.UpBottom) || !Enum.IsDefined(slot.UpTop))
                {
                    throw new InvalidDataException(
                        $"Dynamic keystroke action on 0x{source.KeyId:X2} has an unknown trigger.");
                }
                if (slot.Action.IsEmpty)
                {
                    slot.DownTop = slot.DownBottom = slot.UpBottom = slot.UpTop =
                        DynamicKeystrokeTrigger.None;
                }
                normalizedSlots.Add(slot);
            }
            normalizedKeys.Add(new RazerDynamicKeystrokeKey
            {
                KeyId = source.KeyId,
                DownTopThreshold = source.DownTopThreshold,
                DownBottomThreshold = source.DownBottomThreshold,
                UpBottomThreshold = source.UpBottomThreshold,
                UpTopThreshold = source.UpTopThreshold,
                Slots = normalizedSlots,
            });
        }

        if (!Enum.IsDefined(InterruptMode))
        {
            throw new InvalidDataException("Dynamic keystroke interrupt mode is invalid.");
        }
        var interruptKeys = InterruptKeyIds.Distinct().ToList();
        if (interruptKeys.Count > MaxInterruptKeys)
        {
            throw new InvalidDataException("Dynamic keystroke accepts at most four interrupt keys.");
        }
        if (interruptKeys.Any(keyId => !validKeyIds.Contains(keyId)))
        {
            throw new InvalidDataException(
                "Dynamic keystroke interrupt settings contain an unknown firmware key.");
        }
        if (InterruptsEnabled && InterruptMode == DynamicKeystrokeInterruptMode.Dedicated &&
            interruptKeys.Count == 0)
        {
            throw new InvalidDataException(
                "Dedicated dynamic keystroke interrupts require at least one interrupt key.");
        }

        return new RazerDynamicKeystrokeConfiguration
        {
            Version = CurrentVersion,
            ProductId = ProductId,
            Enabled = Enabled,
            Keys = normalizedKeys,
            InterruptsEnabled = InterruptsEnabled,
            InterruptMode = InterruptMode,
            InterruptKeyIds = InterruptMode == DynamicKeystrokeInterruptMode.Any ? [] : interruptKeys,
        };
    }

    public static ushort ToThreshold(double millimeters) =>
        (ushort)Math.Round(
            Math.Clamp(millimeters, MinimumMillimeters, MaximumMillimeters) * UnitsPerMillimeter,
            MidpointRounding.AwayFromZero);

    public static double ToMillimeters(ushort threshold) => threshold / UnitsPerMillimeter;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = false,
    };

    public string Serialize() => JsonSerializer.Serialize(this, JsonOptions);

    public static RazerDynamicKeystrokeConfiguration Deserialize(string json, ushort productId)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new RazerDynamicKeystrokeConfiguration { ProductId = productId };
        }
        RazerDynamicKeystrokeConfiguration? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<RazerDynamicKeystrokeConfiguration>(json, JsonOptions);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("Dynamic keystroke settings contain invalid JSON.", exception);
        }
        if (parsed is null)
        {
            return new RazerDynamicKeystrokeConfiguration { ProductId = productId };
        }
        // Configurations written before the product field existed belong to 02D1
        // only because that is the only product currently allowed to reach this codec.
        if (parsed.ProductId == 0)
        {
            parsed.ProductId = productId;
        }
        return parsed.NormalizeAndValidate(productId);
    }
}
