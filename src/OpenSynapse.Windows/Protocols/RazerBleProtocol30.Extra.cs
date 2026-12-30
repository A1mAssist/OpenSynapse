using System.Buffers.Binary;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// Protocol 30 settings outside the core mouse surface: Snap Tap, debounce, battery chemistry and
/// smart dimming. Frames follow the middleware rzDevice30 descriptors.
/// </summary>
/// <summary>One Snap Tap pair: two key ids and the tap mode the middleware stores with them.</summary>
public readonly record struct RazerBleSnapTapPair(byte KeyId1, byte KeyId2, byte Mode);

public sealed record RazerBleSnapTapState(
    byte ProfileId,
    bool Enabled,
    IReadOnlyList<RazerBleSnapTapPair> Pairs);

public readonly record struct RazerBleDebounceState(
    byte Make,
    byte MakeMask,
    byte Break,
    byte BreakMask);

public readonly record struct RazerBleSmartIlluminationState(byte Status, byte Mode);

public enum RazerBleBatteryChemistry : byte
{
    Alkaline = 0,
    NiMH = 1,
    Lithium = 2,
}

public enum RazerBleScrollTactileMode : byte
{
    Tactile = 0,
    FreeSpin = 1,
    MicroTactile = 2,
}

public enum RazerBlePowerPlan : byte
{
    PowerSave = 0,
    Balance = 1,
    HighPerformance = 2,
}

public static partial class RazerBleProtocol30
{
    public static byte[] CreateGetSnapTap(byte transactionId, byte profileId = 0) =>
        CreateCommand(transactionId, nameof(CreateGetSnapTap), param6: profileId);

    public static RazerBleSnapTapState ReadSnapTap(RazerBleResponse response)
    {
        var layout = Wire.SnapTapRead;
        var pair = Wire.SnapTapPair;
        var data = response.Payload;
        if (data.Count < layout.Length)
        {
            throw new InvalidOperationException(
                $"Protocol 30 Snap Tap reply carried {data.Count} bytes, expected at least {layout.Length}.");
        }

        var count = data[layout["count"]];
        if (data.Count < layout.Length + count * pair.Length)
        {
            throw new InvalidOperationException(
                $"Protocol 30 Snap Tap reply declared {count} pairs but carried {data.Count} bytes.");
        }

        var pairs = new List<RazerBleSnapTapPair>(count);
        for (var index = 0; index < count; index++)
        {
            var offset = layout.Length + index * pair.Length;
            pairs.Add(new RazerBleSnapTapPair(data[offset + pair["first"]], data[offset + pair["second"]], data[offset + pair["mode"]]));
        }

        return new RazerBleSnapTapState(data[layout["profile"]], data[layout["enabled"]] != 0, pairs);
    }

    public static byte[] CreateSetSnapTap(
        byte transactionId,
        byte profileId,
        bool enabled,
        IReadOnlyList<RazerBleSnapTapPair> pairs)
    {
        ArgumentNullException.ThrowIfNull(pairs);
        if (pairs.Count > Wire.MaxSnapTapPairs)
        {
            throw new ArgumentOutOfRangeException(nameof(pairs), $"Protocol 30 Snap Tap accepts at most {Wire.MaxSnapTapPairs} pairs.");
        }

        var layout = Wire.SnapTapWrite;
        var pair = Wire.SnapTapPair;
        var payload = new byte[layout.Length + Wire.MaxSnapTapPairs * pair.Length + Wire.SnapTapTrailer];
        payload[layout["count"]] = (byte)pairs.Count;
        payload[layout["enabled"]] = enabled ? (byte)1 : (byte)0;
        for (var index = 0; index < pairs.Count; index++)
        {
            var offset = layout.Length + index * pair.Length;
            payload[offset + pair["first"]] = pairs[index].KeyId1;
            payload[offset + pair["second"]] = pairs[index].KeyId2;
            payload[offset + pair["mode"]] = pairs[index].Mode;
        }

        return CreateCommand(transactionId, nameof(CreateSetSnapTap), param6: profileId, payload: payload);
    }

    public static byte[] CreateGetDebounce(byte transactionId) =>
        CreateCommand(transactionId, nameof(CreateGetDebounce));

    public static RazerBleDebounceState ReadDebounce(RazerBleResponse response)
    {
        var layout = Wire.Debounce;
        var data = response.Payload;
        if (data.Count < layout.Length)
        {
            throw new InvalidOperationException(
                $"Protocol 30 debounce reply carried {data.Count} bytes, expected {layout.Length}.");
        }

        return new RazerBleDebounceState(data[layout["make"]], data[layout["makeMask"]], data[layout["break"]], data[layout["breakMask"]]);
    }

    public static byte[] CreateSetDebounce(byte transactionId, RazerBleDebounceState state) =>
        CreateCommand(transactionId, nameof(CreateSetDebounce),
            payload: Wire.Debounce.Encode(("make", state.Make), ("makeMask", state.MakeMask), ("break", state.Break), ("breakMask", state.BreakMask)));

    public static byte[] CreateGetBatteryDischargeCurve(byte transactionId) =>
        CreateCommand(transactionId, nameof(CreateGetBatteryDischargeCurve));

    public static byte ReadBatteryDischargeCurve(RazerBleResponse response) => First(response);

    public static byte[] CreateSetBatteryDischargeCurve(byte transactionId, byte chemistry) =>
        CreateCommand(transactionId, nameof(CreateSetBatteryDischargeCurve), payload: [chemistry]);

    public static byte[] CreateGetSmartIllumination(byte transactionId, byte profileId = 0) =>
        CreateCommand(transactionId, nameof(CreateGetSmartIllumination), param6: profileId);

    public static RazerBleSmartIlluminationState ReadSmartIllumination(RazerBleResponse response)
    {
        var layout = Wire.SmartIllumination;
        var data = response.Payload;
        if (data.Count < layout.Length)
        {
            throw new InvalidOperationException(
                $"Protocol 30 smart illumination reply carried {data.Count} bytes, expected {layout.Length}.");
        }

        return new RazerBleSmartIlluminationState(data[layout["status"]], data[layout["mode"]]);
    }

    public static byte[] CreateSetSmartIllumination(
        byte transactionId,
        byte profileId,
        byte status,
        byte mode) =>
        CreateCommand(transactionId, nameof(CreateSetSmartIllumination), param6: profileId,
            payload: Wire.SmartIllumination.Encode(("status", status), ("mode", mode)));

    public static byte[] CreateGetScrollMaskingTime(byte transactionId, byte classId = 0) =>
        CreateCommand(transactionId, nameof(CreateGetScrollMaskingTime), param6: classId);

    public static byte[] CreateSetScrollMaskingTime(byte transactionId, byte milliseconds, byte classId = 0) =>
        CreateCommand(transactionId, nameof(CreateSetScrollMaskingTime), param6: classId, payload: [milliseconds]);

    public static byte[] CreateGetScrollAccelerationLevel(byte transactionId, byte classId = 0) =>
        CreateCommand(transactionId, nameof(CreateGetScrollAccelerationLevel), param6: classId);

    public static byte[] CreateSetScrollAccelerationLevel(byte transactionId, byte level, byte classId = 0) =>
        CreateCommand(transactionId, nameof(CreateSetScrollAccelerationLevel), param6: classId, payload: [level]);

    public static byte[] CreateGetScrollTactileMode(byte transactionId, byte classId = 0) =>
        CreateCommand(transactionId, nameof(CreateGetScrollTactileMode), param6: classId);

    public static byte[] CreateSetScrollTactileMode(byte transactionId, RazerBleScrollTactileMode mode, byte classId = 0) =>
        CreateCommand(transactionId, nameof(CreateSetScrollTactileMode), param6: classId, payload: [(byte)mode]);

    public static byte[] CreateGetPowerPlan(byte transactionId, byte profileId = 0) =>
        CreateCommand(transactionId, nameof(CreateGetPowerPlan), param6: profileId);

    public static byte[] CreateSetPowerPlan(byte transactionId, RazerBlePowerPlan plan, byte profileId = 0) =>
        CreateCommand(transactionId, nameof(CreateSetPowerPlan), param6: profileId, payload: [(byte)plan]);

    public static byte ReadSingleByte(RazerBleResponse response) => First(response);

    public static byte[] CreateGetHapticActiveStage(byte transactionId, byte profileId)
    {
        ValidateHapticProfile(profileId);
        return CreateCommand(transactionId, nameof(CreateGetHapticActiveStage), param6: profileId);
    }

    public static byte[] CreateGetHapticMaxStage(byte transactionId, byte profileId)
    {
        ValidateHapticProfile(profileId);
        return CreateCommand(transactionId, nameof(CreateGetHapticMaxStage), param6: profileId);
    }

    public static byte[] CreateSetHapticActiveStage(byte transactionId, byte profileId, byte stage)
    {
        ValidateHapticProfile(profileId);
        if (stage < Wire.MinHapticStage || stage > Wire.MaxHapticStage) throw new ArgumentOutOfRangeException(nameof(stage));
        return CreateCommand(transactionId, nameof(CreateSetHapticActiveStage), param6: profileId, payload: [stage]);
    }

    private static void ValidateHapticProfile(byte profileId)
    {
        if (profileId < Wire.MinHapticProfile || profileId > Wire.MaxHapticProfile) throw new ArgumentOutOfRangeException(nameof(profileId));
    }

    public static byte[] CreateGetProfileName(
        byte transactionId,
        byte profileId,
        ushort offset,
        ushort length)
    {
        var layout = Wire.ProfileName;
        var payload = new byte[layout.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(layout["offset"]), offset);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(layout["lengthRequested"]), length);
        return CreateCommand(transactionId, nameof(CreateGetProfileName), param6: profileId, payload: payload);
    }

    /// <summary>The reply prefixes two header bytes; the requested chunk starts at index 2.</summary>
    public static byte[] ReadProfileNameChunk(RazerBleResponse response) =>
        response.Payload.Skip(Wire.ProfileNameReplyPrefix).ToArray();
}
