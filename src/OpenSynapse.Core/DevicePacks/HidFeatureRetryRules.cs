namespace OpenSynapse.Core.DevicePacks;

// Trusted transport data controls when an existing exchange can be polled or repeated.
// It cannot choose a new request, increase the host limits or start another exchange.
internal sealed class HidFeatureRetryRules
{
    internal enum Conflict { None, Poll, ResendRead, Contended }
    private enum Checksum { Standard, Either, Ignore }
    private readonly record struct Command(byte Class, byte Id);
    private sealed record Signature(byte[]? Transactions, byte[]? Statuses, Command[] ExcludeRequests, bool ExcludeEcho,
        bool IgnoreReportId, Checksum Checksum, bool FastRetry, int Min, int Max, byte[] Prefix);

    private readonly HidFeatureFrame _frame;
    private readonly HidTransactionRules _routing;
    private readonly int _queries, _reads, _foreignLimit, _reissueAfter;
    private readonly TimeSpan _readDelay, _batchDelay, _matrixDelay;
    private readonly byte _readMask, _latched;
    private readonly Command[] _once, _repeat;
    private readonly Dictionary<Command, List<Signature>> _signatures = [];
    internal TimeSpan QueryDelay { get; }

    internal HidFeatureRetryRules(HidFeatureFrame frame, HidTransactionRules routing, PackJson data)
    {
        _frame = frame;
        _routing = routing;
        data.Object("queryAttempts", "readAttempts", "readMask", "singleSend", "repeatOnMismatch", "readMs", "queryMs",
            "batchMs", "matrixBatchMs", "contention");
        _queries = data["queryAttempts"].Integer(1, 5);
        _reads = data["readAttempts"].Integer(1, 10);
        _readDelay = TimeSpan.FromMilliseconds(data["readMs"].Integer(1, 100));
        QueryDelay = TimeSpan.FromMilliseconds(data["queryMs"].Integer(1, 100));
        _batchDelay = TimeSpan.FromMilliseconds(data["batchMs"].Integer(0, 100));
        _matrixDelay = TimeSpan.FromMilliseconds(data["matrixBatchMs"].Integer(0, 100));
        _readMask = (byte)data["readMask"].Integer(1, byte.MaxValue);
        if ((_readMask & (_readMask - 1)) != 0) throw data.Error("invalid-read-mask");
        _once = Commands(data["singleSend"]);
        _repeat = Commands(data["repeatOnMismatch"]);
        if (_once.Intersect(_repeat).Any()) throw data.Error("conflicting-retry-rules");

        var contention = data["contention"].Object("readLimit", "reissueReadAfter", "latched", "signatures");
        _foreignLimit = contention["readLimit"].Integer(_reads, 16);
        _reissueAfter = contention["reissueReadAfter"].Integer(1, _foreignLimit);
        _latched = contention["latched"].Byte();
        foreach (var row in contention["signatures"].Array(0, 32)) ReadSignatures(row);
    }

    private static Command ParseCommand(PackJson json)
    {
        var pair = json.Array(2, 2);
        return new(pair[0].Byte(), pair[1].Byte());
    }

    private static Command[] Commands(PackJson json) => json.Array(0, 64).Select(ParseCommand).ToArray();

    private void ReadSignatures(PackJson row)
    {
        row.Object("transactions", "sessionCounter", "excludeRequests", "excludeEcho", "ignoreReportId",
            "statuses", "checksum", "fastRetry", "frames");
        bool Enabled(string key) => row.Has(key) && row[key].Boolean();
        if (row.Has("transactions") == Enabled("sessionCounter")) throw row.Error("one-counter-required");
        byte[]? Values(string key) => row.Has(key) ? row[key].Array(1, 256).Select(x => x.Byte()).ToArray() : null;
        var transactions = Values("transactions");
        var statuses = Values("statuses");
        var excluded = row.Has("excludeRequests") ? Commands(row["excludeRequests"]) : [];
        var checksum = row["checksum"].Text() switch
        {
            "standard" => Checksum.Standard, "either" => Checksum.Either, "ignore" => Checksum.Ignore,
            _ => throw row.Error("unsupported-value"),
        };
        var excludeEcho = Enabled("excludeEcho");
        if ((checksum == Checksum.Ignore || Enabled("ignoreReportId")) &&
            (transactions is not { Length: 1 } || transactions[0] != _latched)) throw row.Error("latched-counter-required");

        foreach (var item in row["frames"].Array(1, 64))
        {
            item.Object("command", "size", "prefix");
            var command = ParseCommand(item["command"]);
            if (!excludeEcho && !excluded.AsSpan().Contains(command)) throw item.Error("missing-exchange-exclusion");
            var size = item.Has("size") ? item["size"].Array(2, 2) : null;
            var min = size?[0].Integer(0, _frame.Capacity) ?? 0;
            var max = size?[1].Integer(min, _frame.Capacity) ?? byte.MaxValue;
            var prefix = item.Has("prefix") ? item["prefix"].Array(1, min).Select(x => x.Byte()).ToArray() : [];
            if (!_signatures.TryGetValue(command, out var entries)) _signatures.Add(command, entries = []);
            entries.Add(new(transactions, statuses, excluded, excludeEcho, Enabled("ignoreReportId"),
                checksum, Enabled("fastRetry"), min, max, prefix));
        }
    }

    private Command Key(ReadOnlySpan<byte> report) => new(report[_frame.ClassOffset], report[_frame.IdOffset]);
    internal bool IsRead(ReadOnlySpan<byte> request) => (request[_frame.IdOffset] & _readMask) != 0;
    internal int Attempts(ReadOnlySpan<byte> request) => request.Length == _frame.Length && _once.Contains(Key(request)) ? 1 : _queries;
    internal TimeSpan BatchDelay(bool matrix) => matrix ? _matrixDelay : _batchDelay;
    internal bool IsForeign(ReadOnlySpan<byte> request, ReadOnlySpan<byte> candidate) => Foreign(request, candidate) is not null;

    private Signature? Foreign(ReadOnlySpan<byte> request, ReadOnlySpan<byte> candidate)
    {
        if (request.Length != _frame.Length || candidate.Length != _frame.Length ||
            !_signatures.TryGetValue(Key(candidate), out var entries)) return null;
        var transaction = candidate[_frame.TransactionOffset];
        var size = candidate[_frame.SizeOffset];
        foreach (var entry in entries)
        {
            if (entry.Transactions is { } values ? !values.AsSpan().Contains(transaction) : !_routing.IsSessionValue(transaction)) continue;
            if (!entry.IgnoreReportId && candidate[0] != request[0] || size < entry.Min || size > entry.Max ||
                entry.Statuses is { } statuses && !statuses.AsSpan().Contains(candidate[_frame.StatusOffset]) ||
                entry.ExcludeRequests.AsSpan().Contains(Key(request))) continue;
            if (entry.ExcludeEcho && _frame.MatchesEcho(request, candidate, ignoreRemaining: true) &&
                (request[_frame.TransactionOffset] == transaction || request[_frame.TransactionOffset] == _frame.WildcardTransaction ||
                 transaction == _latched)) continue;
            if (entry.Checksum != Checksum.Ignore && !_frame.ValidChecksum(candidate) &&
                (entry.Checksum != Checksum.Either || !_frame.ValidChecksum(candidate, withTransaction: true))) continue;
            if (candidate[_frame.PayloadOffset..].StartsWith(entry.Prefix)) return entry;
        }
        return null;
    }

    // One state per request. Keep consecutive foreign receipts across a displaced read,
    // but clear them as soon as an ordinary report (including a mismatch) arrives.
    internal sealed class State(HidFeatureRetryRules rules, byte[] request, TimeSpan deviceWait)
    {
        private byte[]? _first;
        private bool _changed, _fastRetry;
        internal int Consecutive { get; private set; }
        internal int Attempts { get; } = rules.Attempts(request);
        internal int ReadLimit => Consecutive == 0 ? rules._reads : rules._foreignLimit;
        internal TimeSpan ReadDelay => _first is not null && _first[0] == rules._latched ? TimeSpan.Zero : rules._readDelay;
        internal bool MayResendMismatch(int attempt) => attempt < Attempts &&
            (rules.IsRead(request) || rules._repeat.AsSpan().Contains(rules.Key(request)));

        internal TimeSpan AfterSend()
        {
            var delay = _fastRetry && deviceWait > rules._readDelay ? rules._readDelay : deviceWait;
            _fastRetry = false;
            return delay;
        }

        internal Conflict Observe(ReadOnlySpan<byte> candidate, int attempt)
        {
            if (rules.Foreign(request, candidate) is not { } signature)
            {
                Consecutive = 0;
                _first = null;
                _changed = false;
                return Conflict.None;
            }
            Consecutive++;
            var slice = candidate[rules._frame.TransactionOffset..rules._frame.ChecksumOffset];
            if (_first is null) _first = slice.ToArray();
            else if (!slice.SequenceEqual(_first)) _changed = true;

            var latched = slice[0] == rules._latched;
            if (attempt == 1 && Consecutive == rules._reissueAfter && !latched && rules.IsRead(request) && Attempts > 1)
            {
                _fastRetry = signature.FastRetry;
                return Conflict.ResendRead;
            }
            // Repeated reads of one unchanging receipt do not prove an active writer.
            return Consecutive >= rules._foreignLimit && (latched || _changed) ? Conflict.Contended : Conflict.Poll;
        }
    }
}
