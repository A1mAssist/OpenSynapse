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
    internal static byte[] Get(byte transaction, byte profile, RazerProfiledScrollSetting setting) =>
        Create(transaction, profile, setting, null);

    internal static byte[] Set(byte transaction, byte profile, RazerProfiledScrollSetting setting, byte value)
    {
        Validate(setting, value);
        return Create(transaction, profile, setting, value);
    }

    internal static byte Parse(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request, RazerProfiledScrollSetting setting)
    {
        if (!RazerFeatureReport.IsSuccessfulResponse(request, response, 2))
            throw new InvalidDataException("Scroll setting returned an invalid or out-of-order report.");
        var arguments = response[RazerFeatureReport.ArgumentsOffset..];
        if (arguments[0] != request[RazerFeatureReport.ArgumentsOffset])
            throw new InvalidDataException("Scroll setting answered for a different profile.");
        Validate(setting, arguments[1]);
        return arguments[1];
    }

    private static byte[] Create(byte transaction, byte profile, RazerProfiledScrollSetting setting, byte? value)
    {
        if (profile == 0) throw new ArgumentOutOfRangeException(nameof(profile));
        var (commandClass, command, size) = setting switch
        {
            RazerProfiledScrollSetting.Mode => (0x02, 0x30, 2),
            RazerProfiledScrollSetting.EnabledModes => (0x15, 0x0B, 2),
            RazerProfiledScrollSetting.Acceleration => (0x02, 0x16, 2),
            RazerProfiledScrollSetting.AccelerationLevel => (0x02, 0x22, 2),
            RazerProfiledScrollSetting.SmartReel => (0x02, 0x17, 80),
            RazerProfiledScrollSetting.SmartReelLevel => (0x02, 0x23, 2),
            RazerProfiledScrollSetting.FreeNotchedMode => (0x02, 0x14, 2),
            _ => throw new ArgumentOutOfRangeException(nameof(setting)),
        };
        return RazerFeatureReport.CreateRequest(transaction, (byte)size, (byte)commandClass,
            (byte)(command | (value is null ? 0x80 : 0)), [profile, value ?? 0]);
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
