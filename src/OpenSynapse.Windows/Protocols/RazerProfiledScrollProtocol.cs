using Wire = OpenSynapse.Windows.Protocols.RazerMouseExtrasWire;

namespace OpenSynapse.Windows.Protocols;

internal enum RazerProfiledScrollSetting
{
    Mode,
    EnabledModes,
    Acceleration,
    AccelerationLevel,
    SmartReel,
    SmartReelLevel,
    FreeNotchedMode,
}

/// <summary>Profile-addressed scroll commands selected by the mouse's task runners.</summary>
internal static class RazerProfiledScrollProtocol
{
    private static readonly Dictionary<RazerProfiledScrollSetting, (string Get, string Set)> Commands =
        Enum.GetValues<RazerProfiledScrollSetting>().ToDictionary(setting => setting,
            setting => ("Get" + setting, "Set" + setting));

    internal static byte[] Get(byte transaction, byte profile, RazerProfiledScrollSetting setting)
    {
        if (profile == 0) throw new ArgumentOutOfRangeException(nameof(profile));
        return Create(transaction, profile, setting, null);
    }

    internal static byte[] Set(byte transaction, byte profile, RazerProfiledScrollSetting setting, byte value)
    {
        Validate(setting, value);
        if (profile == 0) throw new ArgumentOutOfRangeException(nameof(profile));
        return Create(transaction, profile, setting, value);
    }

    // The profile-less wheel route uses classId 0 and raw values, not the profiled policy above.
    internal static byte[] Create(byte transaction, byte profile, RazerProfiledScrollSetting setting, byte? value)
    {
        if (!Commands.TryGetValue(setting, out var names)) throw new ArgumentOutOfRangeException(nameof(setting));
        return Wire.Scroll.Request(transaction, value is null ? names.Get : names.Set, Wire.Pair.Payload(profile, value ?? 0));
    }

    internal static byte Parse(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request, RazerProfiledScrollSetting setting)
    {
        if (!RazerFeatureReport.IsSuccessfulResponse(request, response, Wire.Pair.Length))
            throw new InvalidDataException("Scroll setting returned an invalid or out-of-order report.");
        var arguments = response[RazerFeatureReport.ArgumentsOffset..];
        if (arguments[Wire.Pair[0]] != request[RazerFeatureReport.ArgumentsOffset + Wire.Pair[0]])
            throw new InvalidDataException("Scroll setting answered for a different profile.");
        var value = arguments[Wire.Pair[1]];
        // An unset threshold is a valid GET result, not a fourth selectable or writable level.
        if (setting == RazerProfiledScrollSetting.SmartReelLevel && value == 0)
        {
            var get = Wire.Scroll[Commands[setting].Get];
            if (request[RazerFeatureReport.CommandClassOffset] == get.Class &&
                request[RazerFeatureReport.CommandIdOffset] == get.Id) return 0;
        }
        Validate(setting, value);
        return value;
    }

    internal static void Validate(RazerProfiledScrollSetting setting, byte value)
    {
        var valid = setting switch
        {
            RazerProfiledScrollSetting.Mode => value <= 2,
            RazerProfiledScrollSetting.EnabledModes => value is >= 1 and <= 7,
            RazerProfiledScrollSetting.AccelerationLevel or RazerProfiledScrollSetting.SmartReelLevel => value is >= 1 and <= 3,
            _ => value <= 1,
        };
        if (!valid) throw new InvalidDataException($"Invalid {setting} value 0x{value:X2}.");
    }
}
