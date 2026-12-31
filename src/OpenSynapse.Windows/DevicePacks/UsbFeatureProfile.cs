using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.DevicePacks;

// This catalog is host-owned. Imported archives can provide the same snapshot grammar for replay,
// never the authorization to open collections or to select a sandbox command.
internal sealed partial class UsbFeatureProfile
{
    internal static IReadOnlyList<UsbFeatureProfile> Trusted { get; } = Load();
    private readonly string _id;
    private readonly int _major;
    internal PackMatch Target { get; }
    internal PackCapabilities Limits { get; }
    internal ushort Revision { get; }
    internal string? ReadConstraint { get; }
    internal HidFeatureSnapshot Snapshot { get; }
    internal (string Option, byte Command, int Prefix)? Sdk { get; }

    private static UsbFeatureProfile[] Load()
    {
        if (TrustedHidData.TryLoad("usb-features") is not { } catalog) return [];
        var profiles = new List<UsbFeatureProfile>();
        foreach (var row in catalog.Array(0, 256))
        {
            row.Object("id", "major", "match", "revision", "capabilities", "source", "constraint", "sdk", "offline");
            if (TrustedHidData.TryLoad(row["source"].Identifier()) is { } source)
                profiles.Add(new(row, source));
        }
        return [.. profiles];
    }

    private UsbFeatureProfile(PackJson row, PackJson source)
    {
        _id = row["id"].Identifier();
        _major = row["major"].Integer(1, ushort.MaxValue);
        Target = DevicePackArchive.ParseMatch(row["match"]);
        Revision = row["revision"].HexId();
        Limits = DevicePackArchive.ParseCapabilities(row["capabilities"], allowOfflineDpiEncoder: false, fixture: false);
        Snapshot = new(source, Limits);
        if (Target.Transport != "usb-hid" || !Target.InterfaceNumber.HasValue || Snapshot.Identify.Count == 0 ||
            Snapshot.ResultId != Target.ReportId || Snapshot.Collections[Target.ReportId].Length != Target.FeatureReportLength)
            throw row.Error("endpoint-mismatch");
        if (row.Has("constraint")) ReadConstraint = row["constraint"].Text();
        if (row.Has("sdk"))
        {
            var sdk = row["sdk"].Object("option", "command", "prefix");
            Sdk = ("--device-pack-" + sdk["option"].Identifier(), (byte)sdk["command"].Integer(1, 249),
                sdk["prefix"].Integer(1, Snapshot.ResultLength));
        }
#if OPENSYNAPSE_PRIVATE_QA
        if (row.Has("offline")) _offline = row["offline"].Object("restore", "solid", "rgbOffsets");
#endif
    }

    internal static UsbFeatureProfile? Find(DevicePack pack, PackMatch match)
    {
        if (pack.IsOfflineProtocol || pack.Matches is not [var only] || only != match ||
            DevicePackArchive.IsReservedVendor(match.VendorId)) return null;
        var matches = Trusted.Where(profile => match == profile.Target && pack.ProtocolId == profile._id &&
            pack.ProtocolMajor == profile._major && profile.Supports(pack.Capabilities)).Take(2).ToArray();
        return matches is [var single] ? single : null;
    }

    private bool Supports(PackCapabilities caps)
    {
        if (caps.Battery || caps.CurrentDpi is not null || caps.WriteDpi is not null || caps.EncodeCurrentDpi ||
            caps.CanSwitchStage || caps.PollingRates.Count != 0 || caps.PollingRate && !Limits.PollingRate) return false;
        if (caps.Stages is not { } range) return caps.PollingRate;
        return Limits.Stages is { } allowed && range.MinCount >= allowed.MinCount && range.MaxCount <= allowed.MaxCount &&
            range.MinCount <= range.MaxCount && range.MinDpi <= range.MaxDpi && range.StepDpi > 0 &&
            range.StepDpi % allowed.StepDpi == 0 && (!range.IndependentAxes || allowed.IndependentAxes) &&
            allowed.Accepts(range.MinDpi, range.MinDpi) && allowed.Accepts(range.MaxDpi, range.MaxDpi);
    }

    internal void Identify(Func<byte[], byte, byte[]> exchange) => Snapshot.Identify.Run(exchange);
    internal PackMouseState ReadState(PackCapabilities caps, Func<byte[], byte, byte[]> exchange) =>
        Snapshot.Read(caps).Run(exchange).Mouse;
}
