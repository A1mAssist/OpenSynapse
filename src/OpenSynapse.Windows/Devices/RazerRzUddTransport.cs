using System.Buffers.Binary;
using System.ComponentModel;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal sealed class RazerRzUddTransport(RazerLegacyKeypadIdentity identity,
    Func<string, byte[], int, uint, byte[]>? transfer = null)
{
    private readonly Func<string, byte[], int, uint, byte[]> _transfer = transfer ?? RazerFilterControlTransport.Transfer;
    internal RazerLegacyKeypadIdentity Identity { get; } = identity;

    internal byte[] Control(byte[] request, int outputLength, string device = "Legacy keypad")
    {
        var reply = _transfer(Identity.Path, request, outputLength, RazerRzUddProtocol.ControlIoctl);
        RazerRzUddProtocol.CheckStatus(reply, device);
        return reply;
    }

    internal IReadOnlyList<RazerLegacyKeypadIdentity> EnumerateDevices() => Enumerate(_transfer);

    internal static IReadOnlyList<RazerLegacyKeypadIdentity> Enumerate(
        Func<string, byte[], int, uint, byte[]>? transfer = null)
    {
        transfer ??= RazerFilterControlTransport.Transfer;
        var devices = new List<RazerLegacyKeypadIdentity>();
        for (uint index = 0; index < 128; index++)
        {
            byte[] reply;
            try
            {
                reply = transfer(@"\\.\RzUdd", RazerRzUddProtocol.Enumerate(index), 32, RazerRzUddProtocol.EnumerateIoctl);
            }
            catch (Win32Exception error) when (error.NativeErrorCode == 31) { return devices; }
            catch (Win32Exception error) when (index == 0 && error.NativeErrorCode is 2 or 3) { return devices; }
            if (RazerRzUddProtocol.Status(reply) == unchecked((int)0xC0000001)) return devices;
            RazerRzUddProtocol.CheckStatus(reply);
            if (reply.Length < 18) throw new InvalidDataException("The legacy device identity reply is truncated.");
            var found = new RazerLegacyKeypadIdentity(BinaryPrimitives.ReadUInt64LittleEndian(reply.AsSpan(8)),
                BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(16)));
            if (found.Value == 0) throw new InvalidDataException("The legacy device identity is empty.");
            devices.Add(found);
        }
        throw new InvalidDataException("The legacy device enumeration did not terminate.");
    }

    internal static RazerLegacyKeypadIdentity? Select(IReadOnlyList<RazerLegacyKeypadIdentity> devices, ushort productId)
    {
        var matches = devices.Where(device => device.ProductId == productId).ToArray();
        if (matches.Length == 0) return null;
        if (matches.Length != 1 || devices.Count(device => (uint)device.Value == (uint)matches[0].Value) != 1)
            throw new RazerKeypadMappingUnavailableException(RazerKeypadMappingUnavailableReason.AmbiguousDevice,
                "The legacy keypad driver identity is ambiguous.");
        return matches[0];
    }

    internal static bool IsPresent(IReadOnlyList<RazerLegacyKeypadIdentity> devices, RazerLegacyKeypadIdentity identity)
    {
        if (!devices.Contains(identity)) return false;
        if (devices.Count(device => (uint)device.Value == (uint)identity.Value) != 1)
            throw new IOException("The legacy keypad endpoint identity is ambiguous.");
        return true;
    }
}
