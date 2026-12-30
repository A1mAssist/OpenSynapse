using System.Buffers.Binary;
using Wire = OpenSynapse.Windows.Protocols.RazerMouseExtrasWire;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

public sealed record RazerHidDpiStage(byte Number, int X, int Y, int Z = 0);

public sealed record RazerHidDpiStages(byte ActiveStage, IReadOnlyList<RazerHidDpiStage> Stages)
{
    internal RazerHidDpiStage Active => Stages[ActiveStage - 1];

    // Firmware can update the extra Z metadata independently of the user's settings.
    internal bool Matches(RazerHidDpiStages other) =>
        ActiveStage == other.ActiveStage && Stages.Count == other.Stages.Count &&
        Stages.Zip(other.Stages).All(pair => (pair.First.Number, pair.First.X, pair.First.Y) ==
            (pair.Second.Number, pair.Second.X, pair.Second.Y));
}

/// <summary>Profile key debounce timings as the middleware reports them.</summary>
public sealed record RazerHidProfileDebounce(
    byte ProfileId,
    byte MakeDebounceTimeMs,
    byte MakeMaskTimeMs,
    byte BreakDebounceTimeMs,
    byte BreakMaskTimeMs);

/// <summary>Time-to-dim state as the middleware reports it.</summary>
public sealed record RazerHidTimeToDim(bool Enabled, int Seconds, byte Percentage);

/// <summary>GPU card detection response: led class id, enabled flag and firmware status.</summary>
public sealed record RazerHidGpuCardDetection(byte LedClassId, bool Enabled, byte Status);

/// <summary>Chroma tap configuration; the enum fields are derived from these bytes.</summary>
public sealed record RazerHidChromaTap(byte ProfileId, byte Status, byte TapMode, byte FunctionId);

/// <summary>LK scroll wheel enabled-mode bitmask, bit 1 Tactile, bit 2 FreeSpin, bit 4 MicroTactile.</summary>
public sealed record RazerHidLkScrollWheelMode(byte ProfileId, byte ModeMask);

/// <summary>Onboard macro storage summary as the middleware reports it.</summary>
public sealed record RazerHidMacroStorageInfo(
    int MaxId,
    int MaxMemoryLow,
    int MaxMemoryHigh,
    int AvailableMemoryLow,
    int AvailableMemoryHigh,
    int RecyclableMemoryLow,
    int RecyclableMemoryHigh);

internal static partial class RazerHidMouseProtocol
{
    private static HidFeatureOperations Feature => RazerFeatureReport.Operations;
    internal static HidCommandSet Misc => Feature.Commands;
    internal static HidDpiValueLayout DpiLayout => Feature.Dpi!;
    internal static HidIndexedDpiTable StageLayout => Feature.Stages!;

    internal enum FrameSize { Command, Catalog }

    internal static RazerHidRequest CreateMisc(RazerHidDeviceDefinition device, string operation,
        ReadOnlySpan<byte> payload, HidFeatureCommand? variant = null, FrameSize size = FrameSize.Command)
    {
        var builder = Feature.Prefix + operation;
        var command = variant ?? Misc[operation];
        var declared = size switch
        {
            FrameSize.Catalog => device.GetCommandSize(builder, command.Size),
            _ => command.Size,
        };
        return RazerHidStandardProtocol.Create(device, builder, declared, command.Class, command.Id, payload);
    }

    private static RazerHidRequest Request(RazerHidDeviceDefinition device, HidFeatureOperations.Binding binding,
        ReadOnlySpan<byte> arguments = default, byte? size = null) =>
        new(binding.Name, binding.Encode(device.GetRequiredTransaction(binding.Name), arguments, size));

    private static byte Storage(RazerHidDeviceDefinition device, HidFeatureOperations.Binding binding, byte? storage) =>
        storage ?? device.GetFixedArgumentOrNull(binding.Name, 0) ?? Feature.Storage;

    internal static RazerHidRequest GetBattery(RazerHidDeviceDefinition device) => Request(device, Feature.Battery);
    internal static RazerHidRequest GetCharging(RazerHidDeviceDefinition device) => Request(device, Feature.Charging);

    internal static RazerHidRequest? GetActiveProfile(RazerHidDeviceDefinition device) =>
        device.Transactions.ContainsKey("razer_chroma_misc_get_active_profile")
            ? CreateMisc(device, "get_active_profile", [], Wire.Profiles["GetActiveProfileId"])
            : null;

    internal static bool UsesScaledDpi(RazerHidDeviceDefinition device) =>
        Feature.GetScaledDpi != default && device.Transactions.ContainsKey(Feature.GetScaledDpi.Name);

    internal static RazerHidRequest GetDpi(RazerHidDeviceDefinition device, byte? storage = null) =>
        UsesScaledDpi(device) ? Request(device, Feature.GetScaledDpi) :
            Request(device, Feature.GetDpi, [Storage(device, Feature.GetDpi, storage)]);

    internal static RazerHidRequest SetDpi(RazerHidDeviceDefinition device, int x, int y, byte? storage = null)
    {
        ValidateDpi(device, x, nameof(x));
        ValidateDpi(device, y, nameof(y));
        var scaled = Feature.SetScaledDpi != default && device.Transactions.ContainsKey(Feature.SetScaledDpi.Name);
        var binding = scaled ? Feature.SetScaledDpi : Feature.SetDpi;
        var target = scaled ? (byte)0 : Storage(device, binding, storage);
        return Request(device, binding, DpiLayout.WriteWords(target, x, y, scaled));
    }

    internal static RazerHidRequest GetDpiStages(RazerHidDeviceDefinition device, byte? storage = null) =>
        Request(device, Feature.GetStages, [Storage(device, Feature.GetStages, storage)],
            device.GetCommandSize(Feature.GetStages.Name, Feature.GetStages.Size));

    internal static RazerHidRequest SetDpiStages(
        RazerHidDeviceDefinition device,
        RazerHidDpiStages state,
        byte? storage = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Stages is null || state.Stages.Count < 1 || state.Stages.Count > StageLayout.MaxCount ||
            state.ActiveStage is < 1 || state.ActiveStage > state.Stages.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(state));
        }

        var effectiveStorage = Storage(device, Feature.SetStages, storage);
        Span<PackDpiStage> rows = stackalloc PackDpiStage[state.Stages.Count];
        for (var index = 0; index < rows.Length; index++)
        {
            var stage = state.Stages[index];
            if (stage.Number != index + 1 || stage.Z is < 0 or > ushort.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(state),
                    "DPI stages must use consecutive one-based numbers and 16-bit metadata.");
            }
            ValidateDpi(device, stage.X, nameof(state));
            ValidateDpi(device, stage.Y, nameof(state));
            rows[index] = new(stage.Number, stage.X, stage.Y, stage.Z);
        }
        var arguments = StageLayout.Encode(device.ProductId, effectiveStorage, state.ActiveStage, rows);
        return Request(device, Feature.SetStages, arguments, checked((byte)arguments.Length));
    }

    internal static RazerHidRequest GetIdleTime(RazerHidDeviceDefinition device) =>
        CreateMisc(device, "get_idle_time", []);

    // The middleware drives the mouse power settings through the class 07 battery
    // namespace. Auto sleep is read through a fallback chain of command ids
    // because the firmware generation differs between the wireless mice; the
    // middleware settles on 07:88 for the mouse family.
    internal static RazerHidRequest GetAutoSleep(RazerHidDeviceDefinition device, byte profileId = 0) =>
        CreateMisc(device, "get_auto_sleep", Wire.Pair.Payload(profileId));

    internal static RazerHidRequest SetAutoSleep(RazerHidDeviceDefinition device, bool enabled, byte profileId = 0) =>
        CreateMisc(device, "set_auto_sleep",
            Wire.Pair.Payload(profileId, enabled ? (byte)1 : (byte)0));

    internal static RazerHidRequest GetTimeToDim(RazerHidDeviceDefinition device, byte profileId = 0) =>
        CreateMisc(device, "get_time_to_dim", Wire.Dim.Payload(profileId));

    /// <summary>
    /// The middleware writes the dim delay as five bytes: profile id, enabled flag,
    /// the delay as a big-endian 16-bit value, then the percentage.
    /// </summary>
    internal static RazerHidRequest SetTimeToDim(
        RazerHidDeviceDefinition device,
        byte profileId,
        bool enabled,
        int seconds,
        byte percentage)
    {
        var payload = Wire.Dim.Payload(profileId, enabled ? (byte)1 : (byte)0, 0, percentage);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(Wire.Dim[2]), checked((ushort)seconds));
        return CreateMisc(device, "set_time_to_dim", payload);
    }

    internal static RazerHidRequest GetBatteryDischargeCurve(RazerHidDeviceDefinition device) =>
        CreateMisc(device, "get_battery_discharge_curve", []);

    internal static RazerHidRequest SetBatteryDischargeCurve(RazerHidDeviceDefinition device, byte chemistry) =>
        chemistry <= 2
            ? CreateMisc(device, "set_battery_discharge_curve", Wire.Single.Payload(chemistry))
            : throw new ArgumentOutOfRangeException(nameof(chemistry), "Chemistry must be 0..2.");

    internal static RazerHidRequest GetGpuCardDetection(RazerHidDeviceDefinition device, byte ledClassId) =>
        CreateMisc(device, "get_gpu_card_detection", Wire.Gpu.Payload(ledClassId));

    internal static RazerHidRequest SetGpuCardDetection(
        RazerHidDeviceDefinition device,
        byte ledClassId,
        byte enabled) =>
        CreateMisc(device, "set_gpu_card_detection", Wire.Gpu.Payload(ledClassId, enabled));

    internal static RazerHidRequest GetProfileDebounceTime(RazerHidDeviceDefinition device, byte profileId) =>
        CreateMisc(device, "get_profile_debounce_time", Wire.Debounce.Payload(profileId));

    internal static RazerHidRequest SetProfileDebounceTime(
        RazerHidDeviceDefinition device,
        byte profileId,
        byte makeDebounceTimeMs,
        byte makeMaskTimeMs,
        byte breakDebounceTimeMs,
        byte breakMaskTimeMs) =>
        CreateMisc(device, "set_profile_debounce_time",
            Wire.Debounce.Payload(profileId, makeDebounceTimeMs, makeMaskTimeMs, breakDebounceTimeMs, breakMaskTimeMs));

    internal static RazerHidRequest GetChromaTap(RazerHidDeviceDefinition device, byte profileId) =>
        CreateMisc(device, "get_chroma_tap", Wire.Tap.Payload(profileId));

    internal static RazerHidRequest SetChromaTap(
        RazerHidDeviceDefinition device,
        byte profileId,
        byte status,
        byte tapMode,
        byte functionId)
    {
        if (status is not (1 or 2) || tapMode > 1 || functionId is < 1 or > 4)
        {
            throw new ArgumentOutOfRangeException(nameof(status), "Chroma tap values are out of range.");
        }
        return CreateMisc(device, "set_chroma_tap",
            Wire.Tap.Payload(profileId, status, tapMode, functionId));
    }

    internal static RazerHidRequest GetForceChromaCtrl(RazerHidDeviceDefinition device) =>
        CreateMisc(device, "get_force_chroma_ctrl", []);

    internal static RazerHidRequest SetForceChromaCtrl(RazerHidDeviceDefinition device, byte configuration) =>
        CreateMisc(device, "set_force_chroma_ctrl", Wire.Single.Payload(configuration));

    internal static RazerHidRequest GetMacroStorageInfo(RazerHidDeviceDefinition device) =>
        CreateMisc(device, "get_macro_storage_info", []);

    internal static RazerHidRequest GetBatteryChargeLimiter(RazerHidDeviceDefinition device) =>
        CreateMisc(device, "get_battery_charge_limiter", []);

    internal static RazerHidRequest SetBatteryChargeLimiter(RazerHidDeviceDefinition device, byte level, bool enabled) =>
        CreateMisc(device, "set_battery_charge_limiter", Wire.ChargePayload(level, enabled));

    internal static RazerHidRequest GetIndicatorLedConfiguration(RazerHidDeviceDefinition device) =>
        CreateMisc(device, "get_indicator_led_configuration", []);

    internal static RazerHidRequest SetIndicatorLedConfiguration(RazerHidDeviceDefinition device, byte configuration) =>
        (device.UsesReceiverIndicatorModes ? configuration is >= 1 and <= 3 : configuration <= 1)
            ? CreateMisc(device, "set_indicator_led_configuration", Wire.Single.Payload(configuration))
            : throw new ArgumentOutOfRangeException(nameof(configuration));

    internal static RazerHidRequest SetIdleTime(RazerHidDeviceDefinition device, int seconds)
    {
        if (seconds is < 60 or > 900)
        {
            throw new ArgumentOutOfRangeException(nameof(seconds));
        }
        var payload = new byte[Wire.Idle.Length];
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(Wire.Idle[0]), (ushort)seconds);
        return CreateMisc(device, "set_idle_time", payload);
    }

    internal static RazerHidRequest GetLowBatteryThreshold(RazerHidDeviceDefinition device) =>
        CreateMisc(device, "get_low_battery_threshold", []);

    internal static RazerHidRequest SetLowBatteryThreshold(RazerHidDeviceDefinition device, int percent)
    {
        if (percent is < 5 or > 100 || percent % 5 != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(percent), "Threshold must be 5%..100% in 5% steps.");
        }
        // The middleware writes `Math.ceil(percent / 100 * 255)`. Truncating puts
        // the threshold one unit below the official app for most of the range.
        var raw = checked((byte)Math.Ceiling(percent * 255d / 100d));
        return CreateMisc(device, "set_low_battery_threshold", Wire.Single.Payload(raw));
    }

    // The bundle targets [1] or [1,n] from local data; OpenSynapse has no local n.
    internal static RazerHidRequest GetScrollMode(RazerHidDeviceDefinition device) =>
        CreateMisc(device, "get_scroll_mode", Wire.Pair.Payload(RazerHidStandardProtocol.VariableStore),
            Wire.Scroll["GetFreeNotchedMode"]);

    internal static RazerHidRequest SetScrollMode(RazerHidDeviceDefinition device, byte mode) =>
        CreateMisc(device, "set_scroll_mode", Wire.Pair.Payload(RazerHidStandardProtocol.VariableStore, mode),
            Wire.Scroll["SetFreeNotchedMode"]);

    internal static RazerHidRequest GetScrollAcceleration(RazerHidDeviceDefinition device) =>
        CreateMisc(device, "get_scroll_acceleration", Wire.Pair.Payload(RazerHidStandardProtocol.VariableStore),
            Wire.Scroll["GetAcceleration"]);

    internal static RazerHidRequest SetScrollAcceleration(RazerHidDeviceDefinition device, bool enabled) =>
        CreateMisc(device, "set_scroll_acceleration", Wire.Pair.Payload(RazerHidStandardProtocol.VariableStore, enabled ? (byte)1 : (byte)0),
            Wire.Scroll["SetAcceleration"]);

    internal static RazerHidRequest GetSmartReel(RazerHidDeviceDefinition device) =>
        CreateMisc(device, "get_scroll_smart_reel", Wire.Pair.Payload(RazerHidStandardProtocol.VariableStore),
            Wire.Scroll["GetSmartReel"]);

    internal static RazerHidRequest SetSmartReel(RazerHidDeviceDefinition device, bool enabled) =>
        CreateMisc(device, "set_scroll_smart_reel", Wire.Pair.Payload(RazerHidStandardProtocol.VariableStore, enabled ? (byte)1 : (byte)0),
            Wire.Scroll["SetSmartReel"]);

    internal static RazerHidRequest GetSmartReelThreshold(RazerHidDeviceDefinition device) =>
        CreateMisc(device, "get_scroll_smart_reel_threshold", Wire.Pair.Payload(RazerHidStandardProtocol.VariableStore),
            Wire.Scroll["GetSmartReelLevel"]);

    internal static RazerHidRequest SetSmartReelThreshold(RazerHidDeviceDefinition device, byte level) =>
        CreateMisc(device, "set_scroll_smart_reel_threshold", Wire.Pair.Payload(RazerHidStandardProtocol.VariableStore, level),
            Wire.Scroll["SetSmartReelLevel"]);

    internal static RazerHidRequest GetLkScrollWheelMode(RazerHidDeviceDefinition device, byte profileId = 1) =>
        CreateMisc(device, "get_lk_scroll_wheel_mode", Wire.Pair.Payload(profileId),
            Wire.Scroll["GetEnabledModes"]);

    internal static RazerHidRequest SetLkScrollWheelMode(RazerHidDeviceDefinition device, byte modeMask, byte profileId = 1)
    {
        if (modeMask is < 1 or > 7)
        {
            throw new ArgumentOutOfRangeException(nameof(modeMask), "At least one scroll mode must stay enabled.");
        }
        return CreateMisc(device, "set_lk_scroll_wheel_mode", Wire.Pair.Payload(profileId, modeMask),
            Wire.Scroll["SetEnabledModes"]);
    }

    private static void ValidateDpi(RazerHidDeviceDefinition device, int value, string parameterName)
    {
        var maximum = device.MaximumDpi ?? 45_000;
        if (value is < 100 || value > maximum)
        {
            throw new ArgumentOutOfRangeException(parameterName, $"DPI must be between 100 and {maximum}.");
        }
    }
}
