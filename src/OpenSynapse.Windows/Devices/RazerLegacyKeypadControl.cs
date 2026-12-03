using System.Buffers.Binary;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal readonly record struct RazerLegacyKeypadIdentity(ulong Value, ushort ProductId)
{
    internal string Path => RazerRzUddProtocol.DevicePath(Value);
}

internal sealed class RazerLegacyKeypadControl(RazerLegacyKeypadIdentity identity,
    Func<string, byte[], int, uint, byte[]>? transfer = null,
    Func<ushort, bool>? isHidPresent = null)
{
    private readonly RazerRzUddTransport _transport = new(identity, transfer);
    private readonly Func<ushort, bool> _isHidPresent = isHidPresent ?? RazerFilterEndpointDiscovery.IsHidProductPresent;
    internal RazerLegacyKeypadIdentity Identity { get; } = identity;

    internal static RazerLegacyKeypadControl Discover(string featurePath, ushort productId,
        CancellationToken cancellationToken)
    {
        if (!RazerKeypadInputCatalog.IsLegacy(productId)) throw new ArgumentOutOfRangeException(nameof(productId));
        if (!RazerFilterEndpointDiscovery.IsOnlyHidContainer(featurePath, productId, cancellationToken))
            throw new RazerKeypadMappingUnavailableException(RazerKeypadMappingUnavailableReason.AmbiguousDevice,
                "Legacy keypad mapping requires exactly one connected device of this model.");
        var selected = Select(Enumerate(), productId)
            ?? throw new RazerKeypadMappingUnavailableException(RazerKeypadMappingUnavailableReason.DriverMissing,
                "Keypad mapping requires this model's Razer rzudd filter driver.");
        return new(selected);
    }

    internal static RazerLegacyKeypadIdentity? Select(IReadOnlyList<RazerLegacyKeypadIdentity> devices, ushort productId)
        => RazerRzUddTransport.Select(devices, productId);

    internal static IReadOnlyList<RazerLegacyKeypadIdentity> Enumerate(
        Func<string, byte[], int, uint, byte[]>? transfer = null)
        => RazerRzUddTransport.Enumerate(transfer);

    internal void RequireAvailable()
    {
        if (!IsPresent(_transport.EnumerateDevices(), Identity)) throw new IOException("The legacy keypad was disconnected or replaced.");
        if (QueryCapture(false) || (Identity.ProductId == 0x0111 && QueryCapture(true)))
            throw new RazerKeypadMappingUnavailableException(RazerKeypadMappingUnavailableReason.DriverInUse,
                "Another application is already capturing this keypad. Exit Razer Synapse before enabling mapping.");
    }

    internal static bool IsPresent(IReadOnlyList<RazerLegacyKeypadIdentity> devices, RazerLegacyKeypadIdentity identity)
        => RazerRzUddTransport.IsPresent(devices, identity);

    internal void Enable()
    {
        if (!IsPresent(_transport.EnumerateDevices(), Identity)) throw new IOException("The legacy keypad was disconnected or replaced.");
        SetCapture(false, true);
        if (Identity.ProductId == 0x0111) SetCapture(true, true);
    }

    internal void Restore()
    {
        var devices = _transport.EnumerateDevices();
        if (!IsPresent(devices, Identity))
        {
            // ERROR_GEN_FAILURE also ends enumeration after internal driver errors.
            if (!devices.Any(device => device.ProductId == Identity.ProductId) && _isHidPresent(Identity.ProductId))
                throw new IOException("The connected keypad is missing from driver enumeration; recovery remains pending.");
            return;
        }
        var errors = new List<Exception>();
        try { SetCapture(false, false); } catch (Exception error) { errors.Add(error); }
        if (Identity.ProductId == 0x0111)
        {
            try { SetCapture(true, false); } catch (Exception error) { errors.Add(error); }
        }
        if (errors.Count != 0) throw new AggregateException("Legacy keypad capture could not be restored.", errors);
    }

    private bool QueryCapture(bool mouse)
    {
        var reply = Command(mouse ? 28u : 21u);
        if (reply.Length < 12) throw new InvalidDataException("The legacy keypad capture reply is truncated.");
        return BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(8)) != 0;
    }

    private void SetCapture(bool mouse, bool enabled)
    {
        Command(mouse ? enabled ? 29u : 30u : enabled ? 22u : 23u);
        if (QueryCapture(mouse) != enabled) throw new IOException("The legacy keypad capture state did not change.");
    }

    private byte[] Command(uint command) => _transport.Control(RazerLegacyKeypadInputProtocol.CaptureCommand(command), 16);
}
