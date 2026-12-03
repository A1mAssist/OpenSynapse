using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal class RazerLegacyMouseMappingControl
{
    private readonly RazerRzUddTransport _transport;
    private readonly RazerLegacyMappingTableControl _table;
    private readonly RazerLegacyMouseHardwareControl? _hardware;
    internal RazerLegacyKeypadIdentity Identity => _transport.Identity;
    internal RazerLegacyMouseMappingProtocol Protocol { get; }

    internal RazerLegacyMouseMappingControl(RazerLegacyKeypadIdentity identity,
        Func<string, byte[], int, uint, byte[]>? transfer = null)
    {
        Protocol = RazerLegacyMouseMappingProtocol.ForProduct(identity.ProductId);
        _transport = new(identity, transfer);
        _table = new(_transport, Protocol.Table);
        if (RazerLegacyMouseHardwareProtocol.IsOrochi(identity.ProductId))
            _hardware = new(identity, transfer);
    }

    internal static RazerLegacyMouseMappingControl Discover(string featurePath, ushort productId, CancellationToken cancellationToken)
    {
        if (!RazerFilterEndpointDiscovery.IsOnlyHidContainer(featurePath, productId, cancellationToken))
            throw new InvalidOperationException("Legacy mouse mapping requires one uniquely identified device of this model.");
        var identity = RazerRzUddTransport.Select(RazerRzUddTransport.Enumerate(), productId)
            ?? throw new IOException("Legacy mouse mapping requires the Razer Synapse 2 rzudd device driver.");
        var control = new RazerLegacyMouseMappingControl(identity);
        _ = control.Read();
        return control;
    }

    internal IReadOnlyList<byte[]> Read() => _table.Read();

    internal void Set(IReadOnlyList<byte[]> records) => _table.Set(records);

    internal string CaptureHardwareSnapshot() => _hardware is null ? string.Empty :
        RazerLegacyMouseHardwareProtocol.EncodeSnapshot(_hardware.ReadSnapshot());

    private RazerLegacyMouseHardwarePlan HardwarePlan(string snapshot, IReadOnlyList<byte[]> records) =>
        _hardware!.Prepare(RazerLegacyMouseHardwareProtocol.DecodeSnapshot(snapshot), records
            .DistinctBy(record => Protocol.TryGetButton(record, out var button) ? button :
                throw new ArgumentException("Invalid owned mouse source.", nameof(records))).ToArray());

    internal void ApplyHardwareMappings(string snapshot, IReadOnlyList<byte[]> previous, IReadOnlyList<byte[]> next)
    {
        if (_hardware is null) return;
        var before = HardwarePlan(snapshot, previous);
        var after = HardwarePlan(snapshot, next);
        _hardware.Apply(new(before.After, after.After, before.Sources.Union(after.Sources).ToArray()));
    }

    // Compatibility only: new sessions must pass their exact installed records.
    internal void Restore(string snapshot, IReadOnlyCollection<byte>? buttons = null)
        => RestoreCore(snapshot, buttons, null);

    internal void Restore(string snapshot, IReadOnlyList<byte[]> expectedInstalled, IReadOnlyCollection<byte>? buttons = null,
        string hardwareSnapshot = "")
    {
        ArgumentNullException.ThrowIfNull(expectedInstalled);
        Protocol.Table.ValidateOwnedMappings(expectedInstalled);
        RestoreCore(snapshot, buttons, expectedInstalled, hardwareSnapshot);
    }

    private void RestoreCore(string snapshot, IReadOnlyCollection<byte>? buttons, IReadOnlyList<byte[]>? expectedInstalled,
        string hardwareSnapshot = "")
    {
        var originals = Protocol.DecodeSnapshot(snapshot);
        if (expectedInstalled is { Count: 0 }) return;
        var devices = _transport.EnumerateDevices();
        if (!RazerRzUddTransport.IsPresent(devices, Identity))
        {
            // Firmware mappings survive unplugging; keep the recovery marker for reconnection.
            if (hardwareSnapshot.Length != 0)
                throw new IOException("Legacy mouse hardware mapping recovery is waiting for the original device endpoint.");
            if (RazerFilterEndpointDiscovery.IsHidProductPresent(Identity.ProductId))
                throw new IOException("Legacy mouse driver identity changed; mapping recovery remains pending.");
            return;
        }
        if (_hardware is null || hardwareSnapshot.Length == 0)
        {
            _table.Restore(originals, buttons, expectedInstalled);
            return;
        }
        if (expectedInstalled is null) throw new ArgumentException("Hardware recovery requires exact driver ownership.");
        var current = _table.Read();
        var selected = Protocol.Table.SelectRestoreRecords(originals, current, buttons, expectedInstalled);
        // Either table may be the only completed write when the process dies between the two transfers.
        var hardware = HardwarePlan(hardwareSnapshot, expectedInstalled.Where(record =>
            Protocol.TryGetButton(record, out var button) && (buttons is null || buttons.Contains(button)) &&
            (Protocol.Find(current, button).AsSpan().SequenceEqual(record) ||
             Protocol.Find(current, button).AsSpan().SequenceEqual(Protocol.Find(originals, button)))).ToArray());
        Exception? hardwareError = null;
        try { _hardware.Restore(hardware.Before, hardware.After, hardware.Sources); }
        catch (Exception error) { hardwareError = error; }
        try { _table.Set(selected); }
        catch (Exception error) when (hardwareError is not null) { throw new AggregateException(hardwareError, error); }
        if (hardwareError is not null) throw hardwareError;
    }
}
