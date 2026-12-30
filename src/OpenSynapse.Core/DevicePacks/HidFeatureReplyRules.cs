namespace OpenSynapse.Core.DevicePacks;

// Only the trusted transport catalogue supplies relaxed profiles. The default is an
// exact report id and command echo, the frame's transaction rule and its standard checksum.
internal sealed class HidFeatureReplyRules
{
    internal enum Result { Mismatched, StaleBusy, Poll, Success, Busy, Rejected, Silent, Unsupported, Unknown }
    internal enum Checksum { Standard, Ignore, Normalize }
    internal enum Size { Unspecified, AtMostRequest, Capacity }

    internal readonly record struct Profile(
        Checksum Checksum, Size Size, bool IgnoreReportId, bool ExactTransaction, bool IgnoreRemaining,
        bool PollSilent, byte? RequiredReportId, byte? OverrideReportId, bool DedicatedSequence, int DrainReadMs,
        HidReportChecksum? PreparedChecksum);

    private readonly HidFeatureFrame _frame;
    private readonly Dictionary<(ushort Vendor, ushort Product, bool Logical, bool Session), Profile> _profiles = [];
    internal byte Busy { get; }
    internal byte Success { get; }
    internal byte Rejected { get; }
    internal byte Silent { get; }
    private readonly byte _unsupported;

    internal HidFeatureReplyRules(HidFeatureFrame frame, PackJson data)
    {
        _frame = frame;
        data.Object("status", "profiles");
        var status = data["status"].Object("busy", "success", "rejected", "silent", "unsupported");
        Busy = status["busy"].Byte();
        Success = status["success"].Byte();
        Rejected = status["rejected"].Byte();
        Silent = status["silent"].Byte();
        _unsupported = status["unsupported"].Byte();
        if (!frame.AcceptsStatus(Busy) || !frame.AcceptsStatus(Success) ||
            new[] { Busy, Success, Rejected, Silent, _unsupported }.Distinct().Count() != 5)
            throw status.Error("invalid-feature-status");

        foreach (var row in data["profiles"].Array(0, 64))
        {
            row.Object("vendor", "physical", "logical", "sessions", "checksum", "size", "ignoreReportId", "exactTransaction",
                "ignoreRemaining", "pollSilent", "requireReportId", "overrideReportId", "dedicatedSequence", "drainReadMs", "preparedChecksum");
            var vendor = row["vendor"].HexId();
            var logical = row.Has("logical");
            if (logical == row.Has("physical")) throw row.Error("one-product-selector-required");
            var sessions = row["sessions"].Boolean();
            var profile = ParseProfile(row);
            if (sessions && (profile.OverrideReportId.HasValue || profile.DedicatedSequence || profile.DrainReadMs != 0 ||
                profile.PreparedChecksum.HasValue)) throw row.Error("single-query-option-on-session");
            foreach (var id in row[logical ? "logical" : "physical"].Array(1, 256))
            {
                var product = id.HexId();
                if (!_profiles.TryAdd((vendor, product, logical, false), profile)) throw id.Error("duplicate-product");
                if (sessions) _profiles.Add((vendor, product, logical, true), profile);
            }
        }
    }

    private Profile ParseProfile(PackJson row)
    {
        bool Enabled(string key) => row.Has(key) && row[key].Boolean();
        var checksum = row["checksum"].Text() switch
        {
            "standard" => Checksum.Standard, "ignore" => Checksum.Ignore, "normalize" => Checksum.Normalize,
            _ => throw row["checksum"].Error("unsupported-value"),
        };
        var size = row.Has("size") ? row["size"].Text() switch
        {
            "at-most-request" => Size.AtMostRequest, "capacity" => Size.Capacity,
            _ => throw row["size"].Error("unsupported-value"),
        } : Size.Unspecified;
        HidReportChecksum? prepared = null;
        if (row.Has("preparedChecksum"))
        {
            var range = row["preparedChecksum"].Array(2, 2);
            var start = range[0].Integer(1, _frame.PayloadOffset - 1);
            prepared = new(true, start, range[1].Integer(_frame.PayloadOffset, _frame.ChecksumOffset));
        }
        var profile = new Profile(checksum, size, Enabled("ignoreReportId"), Enabled("exactTransaction"),
            Enabled("ignoreRemaining"), Enabled("pollSilent"), row.Has("requireReportId") ? row["requireReportId"].Byte() : null,
            row.Has("overrideReportId") ? row["overrideReportId"].Byte() : null, Enabled("dedicatedSequence"),
            row.Has("drainReadMs") ? row["drainReadMs"].Integer(1, 3000) : 0, prepared);
        if ((profile.IgnoreReportId && (!profile.OverrideReportId.HasValue || profile.RequiredReportId.HasValue)) ||
            (profile.RequiredReportId.HasValue && profile.OverrideReportId.HasValue) ||
            (prepared.HasValue && !profile.RequiredReportId.HasValue) ||
            (checksum == Checksum.Normalize && (size != Size.AtMostRequest || profile.IgnoreReportId)))
            throw row.Error("invalid-reply-constraints");
        return profile;
    }

    // Physical linkers own the wire even when a logical child is addressed.
    internal Profile Select(ushort vendor, ushort physical, ushort? logical, bool session) =>
        _profiles.TryGetValue((vendor, physical, false, session), out var profile) ? profile :
        logical is { } id ? _profiles.GetValueOrDefault((vendor, id, true, session)) : default;

    internal bool ValidPreparedRequest(Profile profile, ReadOnlySpan<byte> report)
    {
        if (report.Length != _frame.Length || profile.RequiredReportId is { } id && report[0] != id) return false;
        if (profile.PreparedChecksum is not { } checksum) return _frame.ValidPreparedRequest(report);
        if (report[_frame.ChecksumOffset] != checksum.Calculate(report)) return false;
        Span<byte> standard = stackalloc byte[_frame.Length];
        report.CopyTo(standard);
        standard[_frame.ChecksumOffset] = _frame.Checksum(standard);
        return _frame.ValidPreparedRequest(standard);
    }

    internal Result Classify(Profile profile, ReadOnlySpan<byte> request, Span<byte> candidate,
        byte responseReportId, bool allowRemainingMismatch, bool canPoll)
    {
        if (request.Length != _frame.Length || candidate.Length != _frame.Length) return Result.Mismatched;
        var status = candidate[_frame.StatusOffset];
        var remaining = profile.IgnoreRemaining || allowRemainingMismatch;
        var matches = profile.ExactTransaction
            ? request[_frame.TransactionOffset] == candidate[_frame.TransactionOffset] && _frame.MatchesEcho(request, candidate, remaining)
            : _frame.MatchesTransaction(request, candidate, remaining);
        if (!matches || (!profile.IgnoreReportId && candidate[0] != responseReportId) ||
            (profile.RequiredReportId is { } id && (request[0] != id || candidate[0] != id)) ||
            (profile.Size == Size.AtMostRequest && candidate[_frame.SizeOffset] > request[_frame.SizeOffset]) ||
            (profile.Size == Size.Capacity && candidate[_frame.SizeOffset] > _frame.Capacity) ||
            (profile.Checksum == Checksum.Standard && !_frame.ValidChecksum(candidate)))
        {
            // A corrupt same-exchange busy response is a mismatch, never a stale receipt.
            return status == Busy && !_frame.MatchesTransaction(request, candidate, allowRemainingMismatch)
                ? Result.StaleBusy : Result.Mismatched;
        }
        // Normalize only after all echo, length and report checks have succeeded.
        if (profile.Checksum == Checksum.Normalize) candidate[_frame.ChecksumOffset] = _frame.Checksum(candidate);
        if (canPoll && (status == Busy || profile.PollSilent && status == Silent)) return Result.Poll;
        if (status == Success) return Result.Success;
        if (status == Busy) return Result.Busy;
        if (status == Rejected) return Result.Rejected;
        if (status == Silent) return Result.Silent;
        return status == _unsupported ? Result.Unsupported : Result.Unknown;
    }
}
