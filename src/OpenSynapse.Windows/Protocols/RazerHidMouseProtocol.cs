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
    internal static readonly MouseCommandSet Misc = new(TrustedHidData.Load("razer-misc"));

    internal enum FrameSize { Command, Catalog, Payload }

    internal static RazerHidRequest CreateMisc(RazerHidDeviceDefinition device, string operation,
        ReadOnlySpan<byte> payload, HidFeatureCommand? variant = null, FrameSize size = FrameSize.Command)
    {
        var builder = "razer_chroma_misc_" + operation;
        var command = variant ?? Misc[operation];
        var declared = size switch
        {
            FrameSize.Catalog => device.GetCommandSize(builder, command.Size),
            FrameSize.Payload => checked((byte)payload.Length),
            _ => command.Size,
        };
        return RazerHidStandardProtocol.Create(device, builder, declared, command.Class, command.Id, payload);
    }

    // The middleware declares the profile DPI class data frame as 80 bytes and
    // overrides it per call with 7*stageCount+3.
    internal static readonly byte MiddlewareDpiStageFrameSize = Misc["get_dpi_stages"].Size;
    internal static readonly HidDpiValueLayout DpiLayout = new(TrustedHidData.Load("razer-dpi"));
    internal static readonly HidIndexedDpiTable StageLayout = new(
        TrustedHidData.Load("razer-stages"), MiddlewareDpiStageFrameSize);

    internal static RazerHidRequest GetBattery(RazerHidDeviceDefinition device) =>
        CreateMisc(device, "get_battery_level", []);

    internal static RazerHidRequest GetCharging(RazerHidDeviceDefinition device) =>
        CreateMisc(device, "get_charging_status", []);

    internal static RazerHidRequest? GetActiveProfile(RazerHidDeviceDefinition device) =>
        device.Transactions.ContainsKey("razer_chroma_misc_get_active_profile")
            ? CreateMisc(device, "get_active_profile", [], RazerMouseExtrasWire.Profiles["GetActiveProfileId"])
            : null;

    internal static RazerHidRequest GetDpi(RazerHidDeviceDefinition device, byte? storage = null)
    {
        if (device.Transactions.ContainsKey("razer_chroma_misc_get_dpi_xy_byte"))
        {
            return CreateMisc(device, "get_dpi_xy_byte", []);
        }
        // Synapse addresses the live DPI on the active onboard profile even though the
        // manifest pins this argument to 00, so an explicit storage wins.
        var effectiveStorage = storage
            ?? device.GetFixedArgumentOrNull("razer_chroma_misc_get_dpi_xy", 0)
            ?? RazerHidStandardProtocol.VariableStore;
        return CreateMisc(device, "get_dpi_xy", [effectiveStorage]);
    }

    internal static RazerHidRequest SetDpi(
        RazerHidDeviceDefinition device,
        int x,
        int y,
        byte? storage = null)
    {
        if (device.Transactions.ContainsKey("razer_chroma_misc_set_dpi_xy_byte"))
        {
            ValidateDpi(device, x, nameof(x));
            ValidateDpi(device, y, nameof(y));
            return CreateMisc(device, "set_dpi_xy_byte",
                DpiLayout.WriteWords(0, x, y, byteEncoding: true));
        }

        ValidateDpi(device, x, nameof(x));
        ValidateDpi(device, y, nameof(y));
        var effectiveStorage = storage
            ?? device.GetFixedArgumentOrNull("razer_chroma_misc_set_dpi_xy", 0)
            ?? RazerHidStandardProtocol.VariableStore;
        return CreateMisc(device, "set_dpi_xy",
            DpiLayout.WriteWords(effectiveStorage, x, y, byteEncoding: false));
    }

    internal static RazerHidRequest GetDpiStages(
        RazerHidDeviceDefinition device,
        byte? storage = null)
    {
        var effectiveStorage = storage
            ?? device.GetFixedArgumentOrNull("razer_chroma_misc_get_dpi_stages", 0)
            ?? RazerHidStandardProtocol.VariableStore;
        return CreateMisc(device, "get_dpi_stages", [effectiveStorage], size: FrameSize.Catalog);
    }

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

        var effectiveStorage = storage
            ?? device.GetFixedArgumentOrNull("razer_chroma_misc_set_dpi_stages", 0)
            ?? RazerHidStandardProtocol.VariableStore;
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
        return CreateMisc(device, "set_dpi_stages", arguments, size: FrameSize.Payload);
    }

    internal static RazerHidRequest GetIdleTime(RazerHidDeviceDefinition device) =>
        CreateMisc(device, "get_idle_time", []);

    // The middleware drives the mouse power settings through the class 07 battery
    // namespace. Auto sleep is read through a fallback chain of command ids
    // because the firmware generation differs between the wireless mice; the
    // middleware settles on 07:88 for the mouse family.
    internal static RazerHidRequest GetAutoSleep(RazerHidDeviceDefinition device, byte profileId = 0) =>
        CreateMisc(device, "get_auto_sleep", [profileId]);

    internal static RazerHidRequest SetAutoSleep(RazerHidDeviceDefinition device, bool enabled, byte profileId = 0) =>
        CreateMisc(device, "set_auto_sleep",
            [profileId, enabled ? (byte)1 : (byte)0]);

    internal static RazerHidRequest GetTimeToDim(RazerHidDeviceDefinition device, byte profileId = 0) =>
        CreateMisc(device, "get_time_to_dim", [profileId]);

    /// <summary>
    /// The middleware writes the dim delay as five bytes: profile id, enabled flag,
    /// the delay as a big-endian 16-bit value, then the percentage.
    /// </summary>
    internal static RazerHidRequest SetTimeToDim(
        RazerHidDeviceDefinition device,
        byte profileId,
        bool enabled,
        int seconds,
        byte percentage) =>
        CreateMisc(device, "set_time_to_dim",
            [profileId, enabled ? (byte)1 : (byte)0, High(seconds), Low(seconds), percentage]);

    internal static RazerHidRequest GetBatteryDischargeCurve(RazerHidDeviceDefinition device) =>
        CreateMisc(device, "get_battery_discharge_curve", []);

    internal static RazerHidRequest SetBatteryDischargeCurve(RazerHidDeviceDefinition device, byte chemistry) =>
        chemistry <= 2
            ? CreateMisc(device, "set_battery_discharge_curve", [chemistry])
            : throw new ArgumentOutOfRangeException(nameof(chemistry), "Chemistry must be 0..2.");

    internal static RazerHidRequest GetGpuCardDetection(RazerHidDeviceDefinition device, byte ledClassId) =>
        CreateMisc(device, "get_gpu_card_detection", [ledClassId]);

    internal static RazerHidRequest SetGpuCardDetection(
        RazerHidDeviceDefinition device,
        byte ledClassId,
        byte enabled) =>
        CreateMisc(device, "set_gpu_card_detection", [ledClassId, enabled]);

    internal static RazerHidRequest GetProfileDebounceTime(RazerHidDeviceDefinition device, byte profileId) =>
        CreateMisc(device, "get_profile_debounce_time", [profileId]);

    internal static RazerHidRequest SetProfileDebounceTime(
        RazerHidDeviceDefinition device,
        byte profileId,
        byte makeDebounceTimeMs,
        byte makeMaskTimeMs,
        byte breakDebounceTimeMs,
        byte breakMaskTimeMs) =>
        CreateMisc(device, "set_profile_debounce_time",
            [profileId, makeDebounceTimeMs, makeMaskTimeMs, breakDebounceTimeMs, breakMaskTimeMs]);

    internal static RazerHidRequest GetChromaTap(RazerHidDeviceDefinition device, byte profileId) =>
        CreateMisc(device, "get_chroma_tap", [profileId, 0x00, 0x00, 0x00]);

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
            [profileId, status, tapMode, functionId]);
    }

    internal static RazerHidRequest GetForceChromaCtrl(RazerHidDeviceDefinition device) =>
        CreateMisc(device, "get_force_chroma_ctrl", []);

    internal static RazerHidRequest SetForceChromaCtrl(RazerHidDeviceDefinition device, byte configuration) =>
        CreateMisc(device, "set_force_chroma_ctrl", [configuration]);

    internal static RazerHidRequest GetMacroStorageInfo(RazerHidDeviceDefinition device) =>
        CreateMisc(device, "get_macro_storage_info", []);

    internal static RazerHidRequest GetBatteryChargeLimiter(RazerHidDeviceDefinition device) =>
        CreateMisc(device, "get_battery_charge_limiter", []);

    internal static RazerHidRequest SetBatteryChargeLimiter(RazerHidDeviceDefinition device, byte level, bool enabled) =>
        CreateMisc(device, "set_battery_charge_limiter",
            // The middleware packs the enabled flag into the high bit and the
            // charge level into the low seven bits: `payload[0] = isEnabled << 7 | value`.
            [(byte)((enabled ? 0x80 : 0x00) | (level & 0x7F))]);

    internal static RazerHidRequest GetIndicatorLedConfiguration(RazerHidDeviceDefinition device) =>
        CreateMisc(device, "get_indicator_led_configuration", []);

    internal static RazerHidRequest SetIndicatorLedConfiguration(RazerHidDeviceDefinition device, byte configuration) =>
        (device.UsesReceiverIndicatorModes ? configuration is >= 1 and <= 3 : configuration <= 1)
            ? CreateMisc(device, "set_indicator_led_configuration", [configuration])
            : throw new ArgumentOutOfRangeException(nameof(configuration));

    internal static RazerHidRequest SetIdleTime(RazerHidDeviceDefinition device, int seconds)
    {
        if (seconds is < 60 or > 900)
        {
            throw new ArgumentOutOfRangeException(nameof(seconds));
        }
        return CreateMisc(device, "set_idle_time", [High(seconds), Low(seconds)]);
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
        return CreateMisc(device, "set_low_battery_threshold", [raw]);
    }

    // The bundle targets [1] or [1,n] from local data; OpenSynapse has no local n.
    internal static RazerHidRequest GetScrollMode(RazerHidDeviceDefinition device) =>
        CreateMisc(device, "get_scroll_mode", [RazerHidStandardProtocol.VariableStore],
            RazerMouseExtrasWire.Scroll["GetFreeNotchedMode"]);

    internal static RazerHidRequest SetScrollMode(RazerHidDeviceDefinition device, byte mode) =>
        CreateMisc(device, "set_scroll_mode", [RazerHidStandardProtocol.VariableStore, mode],
            RazerMouseExtrasWire.Scroll["SetFreeNotchedMode"]);

    internal static RazerHidRequest GetScrollAcceleration(RazerHidDeviceDefinition device) =>
        CreateMisc(device, "get_scroll_acceleration", [RazerHidStandardProtocol.VariableStore],
            RazerMouseExtrasWire.Scroll["GetAcceleration"]);

    internal static RazerHidRequest SetScrollAcceleration(RazerHidDeviceDefinition device, bool enabled) =>
        CreateMisc(device, "set_scroll_acceleration", [RazerHidStandardProtocol.VariableStore, enabled ? (byte)1 : (byte)0],
            RazerMouseExtrasWire.Scroll["SetAcceleration"]);

    internal static RazerHidRequest GetSmartReel(RazerHidDeviceDefinition device) =>
        CreateMisc(device, "get_scroll_smart_reel", [RazerHidStandardProtocol.VariableStore],
            RazerMouseExtrasWire.Scroll["GetSmartReel"]);

    internal static RazerHidRequest SetSmartReel(RazerHidDeviceDefinition device, bool enabled) =>
        CreateMisc(device, "set_scroll_smart_reel", [RazerHidStandardProtocol.VariableStore, enabled ? (byte)1 : (byte)0],
            RazerMouseExtrasWire.Scroll["SetSmartReel"]);

    internal static RazerHidRequest GetSmartReelThreshold(RazerHidDeviceDefinition device) =>
        CreateMisc(device, "get_scroll_smart_reel_threshold", [RazerHidStandardProtocol.VariableStore],
            RazerMouseExtrasWire.Scroll["GetSmartReelLevel"]);

    internal static RazerHidRequest SetSmartReelThreshold(RazerHidDeviceDefinition device, byte level) =>
        CreateMisc(device, "set_scroll_smart_reel_threshold", [RazerHidStandardProtocol.VariableStore, level],
            RazerMouseExtrasWire.Scroll["SetSmartReelLevel"]);

    internal static RazerHidRequest GetLkScrollWheelMode(RazerHidDeviceDefinition device, byte profileId = 1) =>
        CreateMisc(device, "get_lk_scroll_wheel_mode", [profileId],
            RazerMouseExtrasWire.Scroll["GetEnabledModes"]);

    internal static RazerHidRequest SetLkScrollWheelMode(RazerHidDeviceDefinition device, byte modeMask, byte profileId = 1)
    {
        if (modeMask is < 1 or > 7)
        {
            throw new ArgumentOutOfRangeException(nameof(modeMask), "At least one scroll mode must stay enabled.");
        }
        return CreateMisc(device, "set_lk_scroll_wheel_mode", [profileId, modeMask],
            RazerMouseExtrasWire.Scroll["SetEnabledModes"]);
    }

    private static void ValidateDpi(RazerHidDeviceDefinition device, int value, string parameterName)
    {
        var maximum = device.MaximumDpi ?? 45_000;
        if (value is < 100 || value > maximum)
        {
            throw new ArgumentOutOfRangeException(parameterName, $"DPI must be between 100 and {maximum}.");
        }
    }

    private static byte High(int value) => checked((byte)(value >> 8));
    private static byte Low(int value) => checked((byte)(value & 0xFF));
}
