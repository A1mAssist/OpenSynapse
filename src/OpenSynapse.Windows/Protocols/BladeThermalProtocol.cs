using OpenSynapse.Core.Devices;
using static OpenSynapse.Windows.Protocols.BladeThermalWire;

namespace OpenSynapse.Windows.Protocols;

public static class BladeThermalProtocol
{
    public static readonly byte TransactionId = Transaction;
    public static readonly byte ProfileId = Profile;
    public const byte CpuFanId = 0x01;
    public const byte GpuFanId = 0x02;

    public static byte[] CreateGetFanIdListRequest() =>
        Request(FanIds, []);

    public static byte[] CreateGetCurrentSpeedRequest(byte fanId) =>
        ScalarRequest(CurrentSpeed, ProfileId, ValidateFanId(fanId));

    public static byte[] CreateGetAdvancedFanModeRequest(byte fanId) =>
        ScalarRequest(AdvancedMode, ProfileId, ValidateFanId(fanId));

    public static byte[] CreateGetFanInformationRequest() =>
        Request(FanInformation, []);

    public static BladeThermalFanInformation ParseFanInformation(ReadOnlySpan<byte> response)
    {
        ValidateResponse(
            response,
            CreateGetFanInformationRequest(),
            expectedArguments: FanInformation.Size,
            allowFramingMismatch: true);
        var arguments = response[RazerFeatureReport.ArgumentsOffset..];
        if (arguments[0] != InfoClass)
        {
            throw new InvalidOperationException(
                $"Blade returned an unexpected thermal class for fan information: 0x{arguments[0]:X2}.");
        }

        var fields = arguments[FieldsOffset..];
        return new BladeThermalFanInformation(
            arguments[0],
            ReadBigEndianUInt16(arguments, GpuOffset),
            ReadBigEndianUInt16(arguments, VramOffset),
            fields[0], fields[1], fields[2], fields[3], fields[4], fields[5], fields[6]);
    }

    public static byte[] CreateGetFanDutyCycleRequest(byte classId, byte fanId) =>
        ScalarRequest(DutyCycle, classId, ValidateFanId(fanId));

    public static byte ParseFanDutyCycle(
        ReadOnlySpan<byte> response,
        byte expectedClassId,
        byte expectedFanId)
    {
        expectedFanId = ValidateFanId(expectedFanId);
        ValidateResponse(
            response,
            CreateGetFanDutyCycleRequest(expectedClassId, expectedFanId),
            expectedArguments: DutyCycle.Size);
        var arguments = response[RazerFeatureReport.ArgumentsOffset..];
        if (arguments[ObjectOffset] != expectedClassId || arguments[FanOffset] != expectedFanId)
        {
            throw new InvalidOperationException(
                $"Blade returned an incorrect duty-cycle object: 0x{arguments[ObjectOffset]:X2}/0x{arguments[FanOffset]:X2}; " +
                $"expected 0x{expectedClassId:X2}/0x{expectedFanId:X2}.");
        }

        return arguments[ValueOffset];
    }

    public static byte[] CreateGetThermalReadingRequest() =>
        Request(ThermalReading, []);

    public static BladeThermalReading ParseThermalReading(ReadOnlySpan<byte> response)
    {
        ValidateResponse(response, CreateGetThermalReadingRequest(), expectedArguments: ThermalReading.Size);
        var arguments = response[RazerFeatureReport.ArgumentsOffset..];
        var total = arguments[CountOffset];
        var maximum = ThermalReading.Size - ListStart;
        if (total > maximum)
        {
            throw new InvalidOperationException(
                $"Blade returned an invalid thermal reading count: {total} > {maximum}.");
        }

        return new BladeThermalReading(total, arguments.Slice(ListStart, total).ToArray());
    }

    public static IReadOnlyList<byte> ParseFanIdList(ReadOnlySpan<byte> response)
    {
        ValidateResponse(response, CreateGetFanIdListRequest(), expectedArguments: 0);
        var count = response[RazerFeatureReport.ArgumentsOffset + CountOffset];
        if (count == 0 || count > MaxFanIds)
        {
            throw new InvalidOperationException("Blade returned an invalid fan ID count.");
        }

        return response.Slice(RazerFeatureReport.ArgumentsOffset + ListStart, count).ToArray();
    }

    public static int ParseCurrentSpeedRpm(ReadOnlySpan<byte> response, byte expectedFanId)
        => ParseCurrentSpeedRpm(response, expectedFanId, CreateGetCurrentSpeedRequest(expectedFanId));

    internal static int ParseCurrentSpeedRpm(
        ReadOnlySpan<byte> response,
        byte expectedFanId,
        ReadOnlySpan<byte> request,
        int maximumTargetRpm = BladeFanCurve.MaximumPointFanSpeedRpm)
    {
        expectedFanId = ValidateFanId(expectedFanId);
        ValidateResponse(response, request, expectedArguments: CurrentSpeed.Size, allowFramingMismatch: true);
        var arguments = response[RazerFeatureReport.ArgumentsOffset..];
        if ((arguments[ObjectOffset] != OmittedProfile && arguments[ObjectOffset] != ProfileId) || arguments[FanOffset] != expectedFanId)
        {
            throw new InvalidOperationException(
                "Blade returned an incorrect current-fan object; expected profile 1 or an omitted selector.");
        }

        var rpm = arguments[ValueOffset] * RpmUnit;
        // Firmware boost and spin-down can exceed a writable setpoint. Use a broad
        // sanity guard for corrupt samples, never clamp a reading to the slider.
        if (rpm > 2 * maximumTargetRpm)
        {
            throw new InvalidOperationException(
                $"Blade fan {expectedFanId} reported implausible speed 0x{arguments[ValueOffset]:X2} ({rpm} RPM, model target ceiling {maximumTargetRpm} RPM).");
        }

        return rpm;
    }

    public static byte ParseAdvancedFanMode(ReadOnlySpan<byte> response, byte expectedFanId)
        => ParseAdvancedFanMode(response, expectedFanId, CreateGetAdvancedFanModeRequest(expectedFanId));

    internal static byte ParseAdvancedFanMode(
        ReadOnlySpan<byte> response,
        byte expectedFanId,
        ReadOnlySpan<byte> request)
    {
        expectedFanId = ValidateFanId(expectedFanId);
        ValidateResponse(response, request, expectedArguments: AdvancedMode.Size, allowFramingMismatch: true);
        var arguments = response[RazerFeatureReport.ArgumentsOffset..];
        if ((arguments[ObjectOffset] != OmittedProfile && arguments[ObjectOffset] != ProfileId) || arguments[FanOffset] != expectedFanId)
        {
            throw new InvalidOperationException(
                "Blade returned an incorrect advanced-fan object; expected profile 1 or an omitted selector.");
        }

        return arguments[ValueOffset];
    }

    private static void ValidateResponse(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request,
        byte expectedArguments,
        bool allowFramingMismatch = false)
    {
        if (!RazerFeatureReport.IsSuccessfulResponse(
                request, response, expectedArguments, allowRemainingPacketsMismatch: allowFramingMismatch))
        {
            throw new InvalidOperationException("Blade thermal control returned an invalid or out-of-order feature report.");
        }
    }

    private static byte ValidateFanId(byte fanId) => fanId switch
    {
        CpuFanId or GpuFanId => fanId,
        _ => throw new ArgumentOutOfRangeException(nameof(fanId)),
    };

    private static ushort ReadBigEndianUInt16(ReadOnlySpan<byte> source, int offset) =>
        (ushort)((source[offset] << 8) | source[offset + 1]);
}

/// <summary>
/// Exact rzDevice25 0D:83 decode. The middleware exposes the GPU/VRAM/A..G view
/// and a second fan-curve view over the same bytes; the aliases below preserve
/// that overlap. Raw bytes stay byte-for-byte; the RPM properties apply the
/// middleware's 100x scale to B/D/F.
/// </summary>
public readonly record struct BladeThermalFanInformation(
    byte ClassId,
    ushort Gpu,
    ushort Vram,
    byte A,
    byte B,
    byte C,
    byte D,
    byte E,
    byte F,
    byte G)
{
    public ushort ThermalSampling => Gpu;

    public byte Hysteresis => (byte)(Vram >> 8);

    public ushort FanUpdate => (ushort)(((Vram & 0xFF) << 8) | A);

    public ushort FanMaxDelta => (ushort)((B << 8) | C);

    public int MinimumFanSpeedRpm => B * RpmUnit;

    public int DefaultFanSpeedRpm => D * RpmUnit;

    public int MaximumFanSpeedRpm => F * RpmUnit;
}

/// <summary>
/// 0D:85 response: a count followed by that many raw temperature-reading bytes.
/// The middleware does not apply a scale or unit, so Values stays raw.
/// </summary>
public readonly record struct BladeThermalReading(
    byte Total,
    IReadOnlyList<byte> Values);
