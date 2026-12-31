namespace OpenSynapse.Core.DevicePacks;

// Bind semantic operations to commands. A binding has no endpoint or permission to execute it.
internal sealed class HidFeatureOperations
{
    internal readonly record struct Binding(string Name, string Key, HidCommandSet Commands)
    {
        internal byte Size => Commands[Key].Size;
        internal byte[] Encode(byte transaction, ReadOnlySpan<byte> payload = default, byte? size = null, byte reportId = 0) =>
            Commands.Request(transaction, Key, payload, size, reportId);
    }

    internal sealed record Rate(Binding Get, Binding Set, HidByteLookup Lookup, int Offset, int? ProfileOffset, bool FullPayload)
    {
        internal byte[] Payload(byte profile, byte? code = null)
        {
            var bytes = new byte[Math.Max(ProfileOffset ?? -1, code.HasValue ? Offset : -1) + 1];
            if (ProfileOffset is int index) bytes[index] = profile;
            if (code is byte value) bytes[Offset] = value;
            return bytes;
        }

        internal int Read(HidFeatureFrame frame, ReadOnlySpan<byte> response)
        {
            var fields = frame.ReadPayload(response, FullPayload ? 0 : Offset + 1, FullPayload);
            return Lookup.Read(fields) ?? throw new InvalidDataException($"Unknown polling-rate code 0x{Lookup.Code(fields):X2}.");
        }
    }

    private readonly Dictionary<string, Rate> _rates = new(StringComparer.Ordinal);
    internal Rate Polling(string name) => _rates[name];
    internal HidFeatureFrame Frame { get; }
    internal HidCommandSet Commands { get; }
    private string Prefix { get; }
    internal string CatalogName(string operation) => Prefix + operation;
    internal byte Storage { get; }
    internal Binding Battery { get; }
    internal Binding Charging { get; }
    internal Binding GetDpi { get; }
    internal Binding SetDpi { get; }
    internal Binding GetScaledDpi { get; }
    internal Binding SetScaledDpi { get; }
    internal Binding GetStages { get; }
    internal Binding SetStages { get; }
    internal HidDpiValueLayout? Dpi { get; }
    internal HidIndexedDpiTable? Stages { get; }
    private readonly int _level, _maximum, _charging;
    private readonly byte _complete;
    private readonly string[] _order;

    internal HidFeatureOperations(PackJson data)
    {
        data.Object("frame", "commands", "prefix", "storage", "completedStatus", "power", "dpi", "stages", "polling", "order");
        Frame = new(data["frame"]);
        Commands = new(data["commands"], Frame);
        Prefix = data.Has("prefix") ? data["prefix"].Text() : "";
        Storage = data.Has("storage") ? data["storage"].Byte() : (byte)0;
        _complete = data["completedStatus"].Byte();
        if (!Frame.AcceptsStatus(_complete)) throw data["completedStatus"].Error("unsuccessful-status");
        if (data.Has("power"))
        {
            var power = data["power"].Object("level", "charging", "levelOffset", "chargingOffset", "maximum");
            Battery = Bind(power["level"]);
            Charging = Bind(power["charging"]);
            _level = power["levelOffset"].Integer(0, Battery.Size - 1);
            _charging = power["chargingOffset"].Integer(0, Charging.Size - 1);
            _maximum = power["maximum"].Integer(1, byte.MaxValue);
        }
        if (data.Has("dpi"))
        {
            var dpi = data["dpi"].Object("read", "write", "readByte", "writeByte", "values");
            Dpi = new(dpi["values"]);
            GetDpi = Bind(dpi["read"], Dpi.ReadLength);
            if (dpi.Has("write")) SetDpi = Bind(dpi["write"], Dpi.WriteLength);
            if (dpi.Has("readByte")) GetScaledDpi = Bind(dpi["readByte"], 2);
            if (dpi.Has("writeByte")) SetScaledDpi = Bind(dpi["writeByte"], 3);
        }
        if (data.Has("stages"))
        {
            var stages = data["stages"].Object("read", "write", "rows");
            GetStages = Bind(stages["read"]);
            Stages = new(stages["rows"], GetStages.Size);
            if (stages.Has("write")) SetStages = Bind(stages["write"], Stages.Size(Stages.MaxCount));
        }
        if (data.Has("polling"))
        {
            foreach (var entry in data["polling"].Array(1, 16))
            {
                entry.Object("name", "read", "write", "rates", "profileOffset", "fullPayload");
                var get = Bind(entry["read"]);
                var set = entry.Has("write") ? Bind(entry["write"]) : default;
                var limit = set == default ? get.Size : Math.Min(get.Size, set.Size);
                int? profile = entry.Has("profileOffset") ? entry["profileOffset"].Integer(0, limit - 1) : null;
                var lookup = HidByteLookup.Parse(entry["rates"], limit, 1, 8000);
                var offset = entry["rates"]["offset"].Byte();
                if (profile == offset) throw entry.Error("overlap");
                if (lookup.Entries.Select(e => e.Value).Distinct().Count() != lookup.Entries.Length ||
                    !_rates.TryAdd(entry["name"].Identifier(), new(get, set, lookup, offset, profile,
                        entry.Has("fullPayload") && entry["fullPayload"].Boolean()))) throw entry.Error("duplicate");
            }
        }
        _order = data["order"].Array(1, 4).Select(op => op.Identifier()).ToArray();
        if (_order.Distinct().Count() != _order.Length || _order.Any(k => k is not ("power" or "dpi" or "stages" or "polling") || !data.Has(k)))
            throw data["order"].Error("duplicate-or-unknown");

        Binding Bind(PackJson key, int minimum = 1)
        {
            var name = key.Text();
            if (!Commands.Contains(name) || Commands[name].Size < minimum) throw key.Error("invalid-command");
            return new(CatalogName(name), name, Commands);
        }
    }

    internal int ReadBattery(ReadOnlySpan<byte> response)
    {
        var level = Frame.ReadPayload(response, _level + 1, false)[_level];
        return level <= _maximum ? level * 100 / _maximum : throw new InvalidDataException("response.percent");
    }

    internal bool ReadCharging(ReadOnlySpan<byte> response) => Frame.ReadPayload(response, _charging + 1, false)[_charging] != 0;

    internal (int X, int Y) ReadDpi(ReadOnlySpan<byte> response, bool scaled) =>
        Dpi!.ReadWords(Frame.ReadPayload(response, scaled ? 2 : Dpi!.ReadLength, false), scaled);

    internal (byte Storage, byte Active, PackDpiStage[] Stages) ReadStages(ReadOnlySpan<byte> response) =>
        Stages!.Read(Frame.ReadPayload(response, Stages!.Size(1), false));

    internal DeclarativeHidProtocol Compile(PackJson parameters, PackCapabilities caps)
    {
        parameters.Object("transaction", "storage", "reportId", "scaled", "product", "polling", "profile");
        var tx = parameters["transaction"].Byte();
        var storage = parameters.Has("storage") ? parameters["storage"].Byte() : Storage;
        var id = parameters.Has("reportId") ? parameters["reportId"].Byte() : (byte)0;
        var product = parameters.Has("product") ? parameters["product"].HexId() : (ushort)0;
        var scaled = parameters.Has("scaled") && parameters["scaled"].Boolean();
        var readDpi = scaled ? GetScaledDpi : GetDpi;
        var writeDpi = scaled ? SetScaledDpi : SetDpi;
        var range = caps.Stages;
        Rate? rate = null;
        if (caps.PollingRate != parameters.Has("polling") || (caps.PollingRate &&
            (!_order.Contains("polling") || !_rates.TryGetValue(parameters["polling"].Identifier(), out rate))) ||
            (parameters.Has("profile") && rate?.ProfileOffset is null)) throw parameters.Error("polling-mismatch");
        var profile = parameters.Has("profile") ? parameters["profile"].Byte() : (byte)0;
        if (caps.BatteryUnit == PackBatteryUnit.Level || caps.Battery && !_order.Contains("power") ||
            caps.CurrentDpi is not null && (!_order.Contains("dpi") || readDpi == default) ||
            scaled && (caps.CurrentDpi is null || caps.CurrentDpi.MaxDpi > Dpi!.ByteScale) ||
            caps.EncodeCurrentDpi && writeDpi == default || range is not null && (!_order.Contains("stages") || range.MaxCount > Stages!.MaxCount) ||
            caps.CanSwitchStage && (!caps.WriteTable || SetStages == default)) throw parameters.Error("capability-mismatch");

        var reads = new List<HidReportSequence>();
        HidDpiOperation? dpi = null;
        HidReportEncoding? polling = null;
        foreach (var name in _order)
        {
            if (name == "polling" && rate is not null)
            {
                reads.Add(Exchange(rate.Get.Encode(tx, rate.Payload(profile), reportId: id)).OnResult((s, f) =>
                    s.Mouse = s.Mouse with { PollingRate = rate.Read(Frame, f) }));
                if (caps.PollingRates.Count > 0)
                {
                    if (rate.Set == default || caps.PollingRates.Except(rate.Lookup.Entries.Select(e => e.Value)).Any())
                        throw parameters["polling"].Error("unsupported-rate");
                    polling = new(null, [], caps.PollingRates.ToDictionary(hz => hz, rate.Lookup.Encode),
                        code => rate.Set.Encode(tx, rate.Payload(profile, code), reportId: id));
                }
            }
            if (name == "power" && caps.Battery)
            {
                reads.Add(Exchange(Battery.Encode(tx, reportId: id)).OnResult((s, f) => s.Mouse = s.Mouse with { BatteryPercent = ReadBattery(f) }));
                reads.Add(Exchange(Charging.Encode(tx, reportId: id)).OnResult((s, f) => s.Mouse = s.Mouse with { Charging = ReadCharging(f) }));
            }
            if (name == "dpi" && caps.CurrentDpi is { } limits)
            {
                var read = Exchange(readDpi.Encode(tx, scaled ? [] : [storage], reportId: id)).OnResult((state, frame) =>
                {
                    var xy = ReadDpi(frame, scaled);
                    if (!limits.Accepts(xy.X, xy.Y)) throw new InvalidDataException("response.dpi");
                    state.Mouse = state.Mouse with { CurrentDpi = xy };
                });
                dpi = new(read, limits, caps.EncodeCurrentDpi ? (exchange, x, y) => Exchange(EncodeDpi(x, y)).Run(exchange) : null);
                reads.Add(read);
            }
            if (name == "stages" && range is not null)
            {
                reads.Add(Exchange(GetStages.Encode(tx, [storage], reportId: id)).OnResult((state, frame) =>
                {
                    var (_, active, rows) = ReadStages(frame);
                    var table = new PackStageTable(active, [.. rows]);
                    if (!table.Fits(range, preserveMetadata: true)) throw new InvalidDataException("response.stages");
                    state.Mouse = state.Mouse with { Stages = table };
                }));
            }
        }
        return new(HidReportSequence.Join([.. reads]))
        {
            Dpi = dpi, DpiRange = caps.CurrentDpi, DpiEncoding = caps.EncodeCurrentDpi ? (_, x, y) => [EncodeDpi(x, y)] : null,
            PollingEncoding = polling, StageRange = range, TableEncoding = caps.WriteTable ? EncodeTable : null,
        };

        byte[] EncodeDpi(int x, int y) => writeDpi.Encode(tx, Dpi!.WriteWords(storage, x, y, scaled), reportId: id);
        byte[] EncodeTable(PackStageTable table, byte active)
        {
            var bytes = Stages!.Encode(product, storage, active, table.Stages.AsSpan());
            return SetStages.Encode(tx, bytes, checked((byte)bytes.Length), id);
        }

        HidReportSequence Exchange(byte[] request) => HidReportSequence.Single(new(new(request, null, null, false), Frame.Length,
            new Dictionary<int, byte> { [0] = id, [Frame.StatusOffset] = _complete }, null, null, null, validateHeader: (sent, reply) =>
            {
                if (!Frame.MatchesTransaction(sent, reply, false)) throw new InvalidDataException("response.echo");
                if (reply[Frame.SizeOffset] > Frame.Capacity) throw new InvalidDataException("response.length");
                if (!Frame.ValidChecksum(reply) && !Frame.ValidChecksum(reply, true)) throw new InvalidDataException("response.checksum");
            }));
    }
}
