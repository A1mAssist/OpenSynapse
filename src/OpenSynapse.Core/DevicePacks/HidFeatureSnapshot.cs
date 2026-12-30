namespace OpenSynapse.Core.DevicePacks;

// Optional first-open gates followed by a read sequence with a shared sparse table/rate reply.
// Sizes describe buffers only. The sequence never resolves a path or grants access to an endpoint.
internal sealed class HidFeatureSnapshot
{
    private readonly HidReportSequence _read;
    private readonly HidReportExchange _result;
    private readonly HidSparseDpiTable? _stages;
    private readonly string _rateError = "response.hz", _stagesError = "response.stages";
    internal HidReportSequence Identify { get; }
    internal HidByteLookup? Rates { get; }
    internal HidByteField? RateField { get; }
    internal HidByteField? ActiveField => _stages?.ActiveField;
    internal int ResultLength => _result.Length;
    internal byte ResultId => _result.ResponseReportId;
    internal IReadOnlyDictionary<byte, (ushort Length, bool Query)> Collections { get; }

    internal static DeclarativeHidProtocol Compile(PackJson definition, PackCapabilities caps)
    {
        var snapshot = new HidFeatureSnapshot(definition, caps);
        return new(HidReportSequence.Join(snapshot.Identify, snapshot.Read(caps)));
    }

    internal HidFeatureSnapshot(PackJson definition, PackCapabilities caps)
    {
        definition.Object("identify", "steps", "polling", "stages", "errors");
        if (caps.Battery || caps.CurrentDpi is not null || caps.EncodeCurrentDpi || caps.WriteDpi is not null ||
            caps.CanSwitchStage || caps.PollingRates.Count > 0 || !caps.PollingRate && caps.Stages is null ||
            caps.PollingRate != definition.Has("polling") || (caps.Stages is not null) != definition.Has("stages"))
            throw definition.Error("capability-mismatch");
        var collections = new Dictionary<byte, (ushort Length, bool Query)>();
        var occupied = new HashSet<int>();
        HidReportExchange Parse(PackJson step)
        {
            step.Object("request", "response", "errors");
            var response = step["response"].Object("length", "paddedLength", "equals", "checksum", "echo");
            occupied.Clear();
            var report = HidReportExchange.Parse(step["request"], response, occupied, trustedFeature: true,
                validationError: step.Has("errors") ? ErrorMap(step["errors"], response) : null);
            var request = report.EncodeRequest();
            Bind(request[0], request.Length, true);
            var size = response.Has("paddedLength") ? response["paddedLength"].Integer(report.Length, 1024) : report.Length;
            Bind(report.ResponseReportId, size, false);
            return report;
        }
        void Bind(byte id, int length, bool query)
        {
            if (collections.TryGetValue(id, out var existing) && existing.Length != length)
                throw definition.Error("inconsistent-report-length");
            collections[id] = (checked((ushort)length), query || existing.Query);
        }
        static HidReportSequence Sequence(IEnumerable<HidReportExchange> reports) =>
            HidReportSequence.Join([.. reports.Select(report => HidReportSequence.Single(report))]);

        Identify = definition.Has("identify") ? Sequence(definition["identify"].Array(1, 4).Select(Parse)) : new([]);
        var reads = definition["steps"].Array(1, 12).Select(Parse).ToArray();
        _read = Sequence(reads);
        _result = reads[^1];
        Collections = collections.AsReadOnly();
        if (caps.PollingRate)
        {
            var rate = definition["polling"];
            Rates = HidByteLookup.Parse(rate, ResultLength, 1, 8000);
            RateField = HidByteField.Parse(rate, ResultLength);
            if (occupied.Contains(RateField.Value.Offset)) throw rate.Error("overlap");
        }
        if (caps.Stages is { } range)
            _stages = HidSparseDpiTable.Parse(definition["stages"], ResultLength, occupied, RateField, range.MaxCount);
        if (definition.Has("errors"))
        {
            var errors = definition["errors"].Object("polling", "stages");
            if (errors.Has("polling")) _rateError = errors["polling"].Identifier();
            if (errors.Has("stages")) _stagesError = errors["stages"].Identifier();
        }
    }

    private static Func<string, string> ErrorMap(PackJson errors, PackJson response)
    {
        errors.Object("length", "equals");
        var map = new Dictionary<string, string>();
        if (errors.Has("length")) map.Add("response.length", errors["length"].Identifier());
        if (errors.Has("equals"))
        {
            var matches = response["equals"].Array(1, 1024);
            var reasons = errors["equals"].Array(matches.Length, matches.Length);
            for (var i = 0; i < matches.Length; i++)
                map[$"response.equals[{matches[i]["offset"].Integer(0, 1023)}]"] = reasons[i].Identifier();
        }
        return error => map.GetValueOrDefault(error, error);
    }

    internal HidReportSequence Read(PackCapabilities caps) => _read.OnResult((state, frame) => state.Mouse = Fields(frame, caps));

    internal PackMouseState Decode(byte[] response, PackCapabilities caps) =>
        Fields(_result.Check(response, _result.EncodeRequest()), caps);

    private PackMouseState Fields(byte[] data, PackCapabilities caps)
    {
        var rate = caps.PollingRate ? Rates?.Read(data) : null;
        var table = caps.Stages is { } range ? _stages?.Read(data, range) : null;
        if (rate is null && table is null) throw new InvalidDataException(caps.Stages is null ? _rateError : _stagesError);
        return new(Stages: table, PollingRate: rate);
    }
}
