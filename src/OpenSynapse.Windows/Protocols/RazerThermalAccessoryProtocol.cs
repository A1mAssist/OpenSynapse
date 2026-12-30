using Wire = OpenSynapse.Windows.Protocols.RazerThermalAccessoryWire;
using Elsa = OpenSynapse.Windows.Protocols.RazerThermalAccessoryWire.Elsa;
using Pwm = OpenSynapse.Windows.Protocols.RazerThermalAccessoryWire.Pwm;

namespace OpenSynapse.Windows.Protocols;

internal enum RazerThermalChannelKind { Fan, Pump }

internal sealed record RazerThermalChannel(
    int Index, string Name, RazerThermalChannelKind Kind, int? CurrentRpm,
    int? TargetDuty, int? ActualDuty, int? Mode, bool Connected)
{
    internal int? TargetRpm { get; init; }
    internal double? TemperatureC { get; init; }
    internal string? ReadError { get; init; }

    internal static RazerThermalChannel Unavailable(int index, string name, RazerThermalChannelKind kind, string error) =>
        new(index, name, kind, null, null, null, null, false) { ReadError = error };
}

internal sealed record RazerThermalState(
    string Name, int Edition, IReadOnlyList<RazerThermalChannel> Channels,
    double? CpuTemperature, double? GpuTemperature, string? Error);

/// <summary>Elsa output/input commands and the separate PWM Protocol25 thermal class.</summary>
internal static class RazerThermalAccessoryProtocol
{
    internal const ushort HanboProductId = 0x0F35;
    internal const ushort PwmProductId = 0x0F3C;
    internal const int MaximumHanboDuty = 100;
    internal const int PwmRpmPerUnit = 50;
    internal const int PwmMaximumRpm = 3000;
    internal const int PwmChannelCount = 8;
    internal const int CurvePointCount = 9;
    internal const byte PwmModeManual = 4;
    internal const byte PwmModeQuiet = 5;
    internal const byte PwmModeNormal = 6;
    internal const byte PwmModePerformance = 7;

    internal static byte[] CreateHanboGetDeviceInfo() => CreateElsa(Elsa.Info);
    internal static byte[] CreateHanboGetFanInfo() => CreateElsa(Elsa.FanInfo);
    internal static byte[] CreateHanboGetPumpInfo() => CreateElsa(Elsa.PumpInfo);
    internal static byte[] CreateHanboGetFanCurve() => CreateElsa(Elsa.FanCurve);
    internal static byte[] CreateHanboGetPumpCurve() => CreateElsa(Elsa.PumpCurve);
    internal static byte[] CreateHanboSetFan(int mode, int speed) => CreateHanboSet(Elsa.SetFan, mode, speed);
    internal static byte[] CreateHanboSetPump(int mode, int speed) => CreateHanboSet(Elsa.SetPump, mode, speed);
    internal static byte[] CreateHanboGetLedBrightness() => CreateElsa(Elsa.Brightness);
    internal static byte[] CreateHanboSetLedBrightness(int device, int brightness) =>
        CreateElsa(Elsa.SetBrightness, Elsa.PairPayload(device, brightness));

    // rzDeviceElsa.getCPUGPUTemperature: class 0xC0/0x01, reply 0xC1/0x02.
    // The payload is [cpu integer, cpu decimal, gpu integer, gpu decimal, 0].
    // The official helper splits a float, but Uint8Array truncates the decimal
    // byte, so the wire format carries whole degrees in practice.
    internal static byte[] CreateHanboSetCpuGpuTemperature(int cpuCelsius, int gpuCelsius)
    {
        if (cpuCelsius is < 0 or > 255) throw new ArgumentOutOfRangeException(nameof(cpuCelsius));
        if (gpuCelsius is < 0 or > 255) throw new ArgumentOutOfRangeException(nameof(gpuCelsius));
        return CreateElsa(Elsa.Temperature, Elsa.Temperatures(cpuCelsius, gpuCelsius));
    }

    // Elsa curves contain nine temperatures, not temperature/duty pairs.
    internal static byte[] CreateHanboSetFanCurve(IReadOnlyList<byte> temperatures, byte mode = 0) =>
        CreateCurveRequest(Elsa.SetFanCurve, temperatures, mode);
    internal static byte[] CreateHanboSetPumpCurve(IReadOnlyList<byte> temperatures, byte mode = 0) =>
        CreateCurveRequest(Elsa.SetPumpCurve, temperatures, mode);

    internal static byte[] CreateElsa(byte commandClass, ReadOnlySpan<byte> arguments = default)
    {
        if (arguments.Length > Elsa.Output - Elsa.Payload) throw new ArgumentOutOfRangeException(nameof(arguments));
        var report = new byte[Elsa.Output];
        report[0] = Elsa.ReportId; // claimInterface/report ID from Hanbo's product configuration.
        report[Elsa.RequestClass] = commandClass;
        report[Elsa.RequestId] = Elsa.CommandId;
        arguments.CopyTo(report.AsSpan(Elsa.Payload));
        return report;
    }

    internal static bool MatchesHanbo(byte[] response, byte requestClass, byte requestId) =>
        response.Length == Elsa.Input && response[Elsa.ResponseClass] == requestClass + Elsa.ClassDelta &&
        response[Elsa.ResponseId] == requestId + Elsa.IdDelta;

    internal static void ValidateHanboAck(byte[] response)
    {
        if (response.Length != Elsa.Input || response[Elsa.Ack] != Elsa.Success)
            throw new InvalidOperationException("Hanbo rejected the command.");
    }

    internal static int ReadHanboEdition(byte[] response)
    {
        RequireElsa(response, Elsa.Info);
        return System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(response.AsSpan(Elsa.Edition));
    }

    internal static RazerThermalChannel ReadHanboFan(byte[] response)
    {
        RequireElsa(response, Elsa.FanInfo);
        return new(response[Elsa.FanIndex], "Fans", RazerThermalChannelKind.Fan,
            RazerAccessoryProtocol.ReadUInt16BigEndian(response, Elsa.FanSpeed),
            response[Elsa.FanTarget], response[Elsa.FanActual], response[Elsa.FanMode], response[Elsa.FanConnected] == 1);
    }

    internal static RazerThermalChannel ReadHanboPump(byte[] response)
    {
        RequireElsa(response, Elsa.PumpInfo);
        return new(2, "Pump", RazerThermalChannelKind.Pump,
            RazerAccessoryProtocol.ReadUInt16BigEndian(response, Elsa.PumpSpeed),
            response[Elsa.PumpTarget], response[Elsa.PumpActual], response[Elsa.PumpMode], response[Elsa.PumpConnected] == 1)
        {
            TemperatureC = response[Elsa.PumpWhole] == Elsa.Unavailable ? null : response[Elsa.PumpWhole] + response[Elsa.PumpFraction] / 10d,
        };
    }

    internal static (int Pump, int Fan) ReadHanboLedBrightness(byte[] response)
    {
        RequireElsa(response, Elsa.Brightness);
        return (response[Elsa.PumpLed], response[Elsa.FanLed]);
    }

    internal static IReadOnlyList<byte> ReadCurve(byte[] response)
    {
        if (!MatchesHanbo(response, Elsa.PumpCurve, Elsa.CommandId) && !MatchesHanbo(response, Elsa.FanCurve, Elsa.CommandId))
            throw new InvalidDataException("Invalid Elsa curve response.");
        return response.AsSpan(Elsa.CurveStart, CurvePointCount).ToArray();
    }

    // PWM_PC_FAN ports 26..33 use the PWM polling module's -21 offset.
    // UI channels 1..8 therefore select thermal objects Fan1..Fan8 (5..12).
    internal static byte PwmThermalId(int channelNumber) =>
        channelNumber is >= 1 and <= PwmChannelCount
            ? (byte)(Pwm.FirstId + channelNumber - 1)
            : throw new ArgumentOutOfRangeException(nameof(channelNumber));

    internal static byte[] CreatePwmGetFanSpeed(byte classId, byte thermalId) =>
        Pwm.Create(Pwm.Speed, Wire.Selector(classId, thermalId));

    internal static byte[] CreatePwmSetFanSpeed(byte classId, byte thermalId, int rpm) =>
        Pwm.Create(Pwm.SetSpeed, Wire.Selector(classId, thermalId, checked((byte)ToPwmUnits(rpm))));

    internal static byte[] CreatePwmGetFanInformation(byte classId) =>
        Pwm.Create(Pwm.Info, [classId]);

    // Shared rzDevice25 protocol: setThermalFanDutyCycle / getThermalFanDutyCycle.
    // Duty is percentage 0..100 and is distinct from the RPM 0D:01 path.
    internal static byte[] CreatePwmGetDutyCycle(byte classId, byte thermalId) =>
        Pwm.Create(Pwm.Duty, Wire.Selector(classId, thermalId));

    internal static byte[] CreatePwmSetDutyCycle(byte classId, byte thermalId, int dutyPercent)
    {
        if (dutyPercent is < 0 or > 100)
            throw new ArgumentOutOfRangeException(nameof(dutyPercent), dutyPercent, "PWM duty is 0..100%.");
        return Pwm.Create(Pwm.SetDuty, Wire.Selector(classId, thermalId, checked((byte)dutyPercent)));
    }

    internal static int ReadPwmDutyCycle(byte[] response, byte expectedClass, byte expectedThermal)
    {
        var data = RazerAccessoryProtocol.Arguments(response);
        if (!Wire.IsFan(data, expectedClass, expectedThermal))
            throw new InvalidDataException("PWM duty response has an unexpected thermal object.");
        if (data[Wire.Value] > 100)
            throw new InvalidDataException($"PWM duty response {data[Wire.Value]}% is out of range.");
        return data[Wire.Value];
    }

    // getThermalFanMode / setThermalFanMode use the shared 0D:82 / 0D:02 pair.
    internal static byte[] CreatePwmGetMode(byte classId, byte thermalId) =>
        Pwm.Create(Pwm.Mode, Wire.Selector(classId, thermalId));

    internal static byte[] CreatePwmSetMode(byte classId, byte thermalId, byte mode)
    {
        if (mode is < PwmModeManual or > PwmModePerformance)
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "PWM mode must be 4..7.");
        return Pwm.Create(Pwm.SetMode, Wire.Selector(classId, thermalId, mode));
    }

    internal static byte ReadPwmMode(byte[] response, byte expectedClass, byte expectedThermal)
    {
        var data = RazerAccessoryProtocol.Arguments(response);
        if (!Wire.IsFan(data, expectedClass, expectedThermal))
            throw new InvalidDataException("PWM mode response has an unexpected thermal object.");
        if (data[Wire.Value] is < PwmModeManual or > PwmModePerformance)
            throw new InvalidDataException($"PWM mode response 0x{data[Wire.Value]:X2} is out of range.");
        return data[Wire.Value];
    }

    internal static (int CurrentRpm, int TargetRpm) ReadPwmSpeed(byte[] response, byte expectedClass, byte expectedThermal)
    {
        var data = RazerAccessoryProtocol.Arguments(response);
        if (data.Length < Pwm.Speed.Size || !Wire.IsFan(data, expectedClass, expectedThermal))
            throw new InvalidDataException("PWM fan response has an unexpected thermal object.");
        return (RazerAccessoryProtocol.ReadUInt16BigEndian(data, Pwm.Current),
            RazerAccessoryProtocol.ReadUInt16BigEndian(data, Pwm.Target));
    }

    internal static int ToPwmUnits(int rpm)
    {
        if (rpm is < 0 or > PwmMaximumRpm || rpm % Pwm.RpmUnit != 0)
            throw new ArgumentOutOfRangeException(nameof(rpm), rpm,
                $"PWM speed must be 0..{PwmMaximumRpm} RPM in {PwmRpmPerUnit} RPM steps.");
        return rpm / Pwm.RpmUnit;
    }

    private static byte[] CreateHanboSet(byte commandClass, int mode, int speed)
    {
        if (mode is < 0 or > 3) throw new ArgumentOutOfRangeException(nameof(mode));
        if (speed is < 0 or > MaximumHanboDuty) throw new ArgumentOutOfRangeException(nameof(speed));
        return CreateElsa(commandClass, Elsa.PairPayload(mode, speed));
    }

    private static byte[] CreateCurveRequest(byte commandClass, IReadOnlyList<byte> temperatures, byte mode)
    {
        ArgumentNullException.ThrowIfNull(temperatures);
        if (temperatures.Count != CurvePointCount || temperatures.Any(value => value > 100))
            throw new ArgumentException("Elsa curves need nine temperatures in 0..100 C.", nameof(temperatures));
        if (mode > 3) throw new ArgumentOutOfRangeException(nameof(mode));
        var payload = new byte[Elsa.CurveLength];
        payload[Elsa.CurveMode] = mode;
        for (var index = 0; index < temperatures.Count; index++) payload[index + Elsa.Points] = temperatures[index];
        return CreateElsa(commandClass, payload);
    }

    private static void RequireElsa(byte[] response, byte requestClass)
    {
        if (!MatchesHanbo(response, requestClass, Elsa.CommandId))
            throw new InvalidDataException("Invalid Elsa response header or length.");
    }
}
