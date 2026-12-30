using System.Collections.Immutable;

namespace OpenSynapse.Core.DevicePacks;

/// <summary>Source-backed, wired Model D only. Offsets include the HID report ID.</summary>
public static class GloriousModelDProtocol
{
    public static readonly PackMatch Target = new("usb-hid", null, 0x258A, 0x0033, 0xFF00, 1, 520, 4, 1);
    public static readonly PackDpiRange DpiRange = new(1, 6, 100, 12000, 100, true);

    public static bool Supports(DevicePack pack, PackMatch match)
    {
        var caps = pack.Capabilities;
        if (pack.IsOfflineProtocol || pack.ProtocolId != "sinowealth.model-d" || pack.ProtocolMajor != 1 ||
            match != Target || !pack.Matches.Contains(match) || caps.Battery || caps.CurrentDpi is not null ||
            caps.StageSwitch != PackStageSwitch.None || caps.PollingRates.Count != 0 || caps.WriteDpi is not null)
            return false;
        return caps.Stages is not { } range ? caps.PollingRate :
            range.MinCount >= DpiRange.MinCount && range.MaxCount <= DpiRange.MaxCount && range.MinCount <= range.MaxCount &&
            range.MinDpi >= DpiRange.MinDpi && range.MaxDpi <= DpiRange.MaxDpi && range.MinDpi <= range.MaxDpi &&
            range.MinDpi % DpiRange.StepDpi == 0 && range.StepDpi > 0 && range.StepDpi % DpiRange.StepDpi == 0;
    }

    public static byte[] FirmwareQuery() => ModelDReports.Firmware.EncodeRequest();
    public static byte[] ActiveProfileQuery() => ModelDReports.Profile.EncodeRequest();
    public static byte[] ConfigurationQuery() => ModelDReports.Config.EncodeRequest();
    public static byte ConfigurationReportId => ModelDReports.Config.ResponseReportId;

    public static void ValidateFirmware(ReadOnlySpan<byte> response) => ModelDReports.Validate(ModelDReports.Firmware, response, "firmware");

    public static void ValidateActiveProfile(ReadOnlySpan<byte> response) => ModelDReports.Validate(ModelDReports.Profile, response, "profile");

    public static PackMouseState ReadState(PackCapabilities caps, Func<byte[], byte, byte[]> exchange)
    {
        ValidateActiveProfile(exchange(ActiveProfileQuery(), ModelDReports.Profile.ResponseReportId));
        var (stages, hz) = DecodeConfiguration(exchange(ConfigurationQuery(), ConfigurationReportId), caps);
        return new(Stages: stages, PollingRate: hz);
    }

    public static (PackStageTable? Stages, int? PollingRate) DecodeConfiguration(
        ReadOnlySpan<byte> data, PackCapabilities caps)
    {
        ModelDReports.Validate(ModelDReports.Config, data, "config");

        int? rate = caps.PollingRate ? (data[10] & 15) switch
        {
            1 => 125, 2 => 250, 3 => 500, 4 => 1000, _ => null,
        } : null;
        var stages = caps.Stages is { } range ? ReadStages(data, range) : null;
        if (rate is null && stages is null) throw new InvalidDataException(caps.Stages is null ? "config.rate" : "config.stages");
        return (stages, rate);
    }

    private static PackStageTable? ReadStages(ReadOnlySpan<byte> data, PackDpiRange range)
    {
        var count = data[11] & 15;
        var active = (byte)(data[11] >> 4);
        var independent = (data[10] & 0x80) != 0;
        if (count < range.MinCount || count > range.MaxCount || active < 1 || active > count ||
            independent && !range.IndependentAxes) return null;

        // active_dpi is one-based among enabled slots, not an index into the sensor's sparse array.
        var rows = ImmutableArray.CreateBuilder<PackDpiStage>(count);
        for (int slot = 0; slot < 8; slot++)
        {
            if ((data[12] & (1 << slot)) != 0) continue;
            var offset = 13 + (independent ? 2 * slot : slot);
            var x = (data[offset] + 1) * 100;
            var y = independent ? (data[offset + 1] + 1) * 100 : x;
            rows.Add(new((byte)(rows.Count + 1), x, y));
        }
        if (rows.Count != count) return null;
        var table = new PackStageTable(active, rows.MoveToImmutable());
        return table.Fits(range) ? table : null;
    }

#if DEBUG
    // Offline vectors only. The native adapter accepts no configuration writes, even in Debug.
    public static byte[] OfflineRestore(ReadOnlySpan<byte> baseline)
    {
        if (baseline.Length != Target.FeatureReportLength) throw new InvalidDataException("config.baseline-length");
        var (stages, rate) = DecodeConfiguration(baseline, new(PackBatteryUnit.None, DpiRange, PackStageSwitch.None, true, []));
        if (stages is null || rate is null) throw new InvalidDataException("config.baseline");
        var result = baseline.ToArray();
        result[3] = 131 - 8;
        return result;
    }

    public static byte[] OfflineSelectStage(ReadOnlySpan<byte> baseline, byte stage)
    {
        var result = OfflineRestore(baseline);
        int count = result[11] & 15;
        if (stage < 1 || stage > count) throw new ArgumentOutOfRangeException(nameof(stage));
        result[11] = (byte)((stage << 4) | count);
        return result;
    }

    public static byte[] OfflinePollingRate(ReadOnlySpan<byte> baseline, int hz)
    {
        var result = OfflineRestore(baseline);
        var code = hz switch { 125 => 1, 250 => 2, 500 => 3, 1000 => 4, _ => throw new ArgumentOutOfRangeException(nameof(hz)) };
        result[10] = (byte)((result[10] & 0xF0) | code);
        return result;
    }

    public static byte[] OfflineSolidColor(ReadOnlySpan<byte> baseline, byte red, byte green, byte blue)
    {
        var result = OfflineRestore(baseline);
        result[53] = 2;
        (result[57], result[58], result[59]) = (red, blue, green);
        return result;
    }
#endif
}
