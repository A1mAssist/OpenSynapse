using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

// Compiled once from a trusted channel. The command table is independent of the envelope and transport.
internal sealed class HidSizedProfile
{
    private readonly HidCommandSet _commands;
    private readonly byte _initialTransaction;
    internal HidSizedFrame Frame { get; }
    internal HidFeaturePolling Polling { get; }
    internal bool AcknowledgeWrites { get; }
    internal bool RequiredReply { get; }
    internal bool SharedDeadline { get; }

    internal HidSizedProfile(PackJson data)
    {
        data.Object("frame", "session", "commands");
        Frame = new(data["frame"]);
        var session = data["session"].Object("initialTransaction", "polling", "acknowledgeWrites", "requiredReply", "sharedDeadline");
        _initialTransaction = session["initialTransaction"].Byte();
        Polling = HidFeaturePolling.Load(session["polling"].Text());
        AcknowledgeWrites = session["acknowledgeWrites"].Boolean();
        RequiredReply = session["requiredReply"].Boolean();
        SharedDeadline = session["sharedDeadline"].Boolean();
        if (AcknowledgeWrites && !RequiredReply) throw session.Error("write-requires-reply");
        _commands = new(data["commands"], Frame.Capacity);
    }

    internal byte[] Tuple(string name)
    {
        var command = _commands[name];
        return [command.Size, command.Class, command.Id];
    }

    internal byte[] Create(string name, ReadOnlySpan<byte> payload = default, byte? transaction = null) =>
        Frame.Encode(transaction ?? _initialTransaction, _commands[name], payload);

    internal byte[] Create(byte commandClass, byte id, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > Math.Min(Frame.Capacity, byte.MaxValue)) throw new ArgumentOutOfRangeException(nameof(payload));
        return Frame.Encode(_initialTransaction, new((byte)payload.Length, commandClass, id), payload);
    }
}

// A profile can be shared by endpoints with different transaction banks and streaming permissions.
internal sealed class HidFeatureRoute : HidSessionRoute
{
    private readonly byte? _bank;
    private readonly HashSet<(byte Class, byte Id)> _unacknowledged = [];
    internal HidSizedProfile Profile { get; }
    internal override int ReadLength => Profile.Frame.Length;
    internal override byte ReportId => Profile.Frame.ReportId;
    internal override HidFeaturePolling Polling => Profile.Polling;
    internal override bool RequiredReply => Profile.RequiredReply;
    internal override HidDeadline Deadline => Profile.SharedDeadline ? HidDeadline.Reply : HidDeadline.Call;

    internal HidFeatureRoute(PackJson data, IReadOnlyDictionary<string, HidSizedProfile> profiles)
    {
        data.Object("profile", "bank", "unacknowledgedWrites");
        if (!profiles.TryGetValue(data["profile"].Identifier(), out var profile)) throw data.Error("unknown-profile");
        Profile = profile;
        if (data.Has("bank"))
        {
            _bank = data["bank"].Byte();
            if (!profile.Frame.AcceptsBank(_bank.Value)) throw data.Error("overlapping-transaction-bank");
        }
        if (data.Has("unacknowledgedWrites"))
        {
            if (!profile.AcknowledgeWrites) throw data.Error("redundant-unacknowledged-writes");
            foreach (var row in data["unacknowledgedWrites"].Array(1, 64))
            {
                var pair = row.Array(2, 2);
                var command = (Class: pair[0].Byte(), Id: pair[1].Byte());
                if (profile.Frame.IsGetter(command.Id) || !_unacknowledged.Add(command))
                    throw row.Error("invalid-unacknowledged-command");
            }
        }
    }

    internal override void Prepare(Span<byte> report, ref byte counter) => Profile.Frame.ApplyTransaction(report, _bank, ref counter);
    internal override byte[]? Extract(byte[] request, byte[] reply, byte[] selectors) => Profile.Frame.Extract(request, reply, selectors);
    internal override bool CanSkipReply(byte[] request) => !Profile.AcknowledgeWrites ||
        _unacknowledged.Contains((request[Profile.Frame.CommandClassOffset], request[Profile.Frame.CommandIdOffset]));
}
