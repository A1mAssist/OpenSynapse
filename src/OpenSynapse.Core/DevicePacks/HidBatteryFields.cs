using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.DevicePacks;

internal sealed class HidBatteryFields
{
    internal HidReportSequence Read { get; }
    private readonly HidReportExchange _report;
    private readonly HidByteField _charging;
    private readonly int _minimum, _scale;
    internal int PercentOffset { get; }
    internal int StatusOffset => _charging.Offset;

    internal HidBatteryFields(HidReportExchange report, int percent, HidByteField charging, int minimum, int scale)
    {
        (_report, PercentOffset, _charging, _minimum, _scale) = (report, percent, charging, minimum, scale);
        Read = HidReportSequence.Single(report, (state, frame) =>
        {
            var (value, charging) = Fields(frame);
            state.Mouse = state.Mouse with { BatteryPercent = value, Charging = charging };
            state.Keyboard = state.Keyboard with { Percent = value, Charging = charging };
        });
    }

    internal static HidBatteryFields Parse(PackJson definition, PackCapabilities capabilities)
    {
        definition.Object("id", "major", "operations");
        if (capabilities.BatteryUnit != PackBatteryUnit.Percent || capabilities.Stages is not null ||
            capabilities.CurrentDpi is not null || capabilities.PollingRate)
            throw definition.Error("battery-only");
        var operation = definition["operations"].Object(CapabilityIds.BatteryGet)[CapabilityIds.BatteryGet];
        return ParseOperation(operation, legacy: true);
    }

    internal static HidBatteryFields ParseOperation(PackJson operation, bool legacy = false)
    {
        operation.Object("request", "response");
        var response = operation["response"].Object("length", "equals", "checksum", "fields");
        if (legacy)
        {
            operation["request"].Object("bytes")["bytes"].Array(2, 64);
            var size = response.Object("length", "equals", "fields")["length"].Integer(4, 64);
            response["equals"].Array(size - 2, size - 2);
        }
        var occupied = new HashSet<int>();
        var report = HidReportExchange.Parse(operation["request"], response, occupied);
        if (legacy && !occupied.Contains(1)) throw response.Error("report-id-and-command-required");
        int? percent = null;
        HidByteField? charging = null;
        int minimum = 0, scale = 1;
        foreach (var field in response["fields"].Array(2, 2))
        {
            field.Object("name", "offset", "type", "min", "max", "values", "mask", "scale")["type"].Require("u8");
            var offset = field["offset"].Integer(0, report.Length - 1);
            if (!occupied.Add(offset)) throw field["offset"].Error("overlap");
            switch (field["name"].Text())
            {
                case "percent" when percent is null:
                    field.Object("name", "offset", "type", "min", "max", "scale");
                    minimum = field["min"].Integer(0, legacy ? 0 : 1);
                    field["max"].Integer(100, 100);
                    if (field.Has("scale"))
                    {
                        if (legacy) throw field.Error("unknown-field");
                        scale = field["scale"].Integer(1, 100);
                    }
                    percent = offset;
                    break;
                case "charging" when charging is null:
                    field.Object("name", "offset", "type", "values", "mask");
                    var values = field["values"].Array(2, 2);
                    values[0].Integer(0, 0);
                    values[1].Integer(1, 1);
                    if (legacy && field.Has("mask")) throw field.Error("unknown-field");
                    charging = field.Has("mask") ? HidByteField.Parse(field, report.Length) : new(offset, byte.MaxValue, 0);
                    break;
                default: throw field["name"].Error("unknown-or-duplicate");
            }
        }
        return new(report, percent!.Value, charging!.Value, minimum, scale);
    }

    internal static DeclarativeHidProtocol Compile(PackJson spec, PackJson data, PackJson caps)
    {
        spec.Object("id", "major", "request", "percentOffset", "statusOffset", "checksum");
        caps.Object(CapabilityIds.BatteryGet)[CapabilityIds.BatteryGet].Object("unit")["unit"].Require("percent");
        var profile = data.Object("checksum", "operation");
        var battery = ParseOperation(profile["operation"]);
        var request = battery._report.EncodeRequest();
        if (!spec["request"].Array(request.Length, request.Length).Select(b => b.Byte()).SequenceEqual(request))
            throw spec.Error("power-request");
        spec["checksum"].Require(profile["checksum"].Text());
        if (spec["percentOffset"].Byte() != battery.PercentOffset || spec["statusOffset"].Byte() != battery.StatusOffset)
            throw spec.Error("power-layout");
        return new(battery.Read) { ResponseError = reason => reason switch
        {
            "response.checksum" => "power.checksum",
            "response.percent" or "response.charging" => "power.value",
            _ => "power.header",
        } };
    }

    private (int Percent, bool Charging) Fields(ReadOnlySpan<byte> response)
    {
        var percent = response[PercentOffset] * _scale;
        var charging = _charging.Read(response);
        if (percent < _minimum || percent > 100) throw new InvalidDataException("response.percent");
        if (charging > 1) throw new InvalidDataException("response.charging");
        return (percent, charging == 1);
    }
}
