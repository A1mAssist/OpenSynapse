using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal sealed class RazerLegacyMouseHardwareControl
{
    private readonly RazerLegacyKeypadIdentity _identity;
    private readonly Func<string, byte[], int, uint, byte[]> _transfer;

    internal RazerLegacyMouseHardwareControl(RazerLegacyKeypadIdentity identity,
        Func<string, byte[], int, uint, byte[]>? transfer = null)
    {
        if (!RazerLegacyMouseHardwareProtocol.Supports(identity.ProductId))
            throw new ArgumentOutOfRangeException(nameof(identity));
        _identity = identity;
        _transfer = transfer ?? Transfer;
    }

    internal RazerLegacyMouseHardwareSnapshot ReadSnapshot(byte? profileId = null)
    {
        var slot = profileId ?? RazerHidP2Protocol.ParseActiveProfile(
            ReadP2(RazerHidP2Protocol.CreateReadActiveProfilePacket()))[0];
        var result = new RazerLegacyMouseHardwareSnapshot(_identity.ProductId, slot,
            RazerHidP2Protocol.ParseProfileData(ReadP2(RazerHidP2Protocol.CreateReadProfileDataPacket(slot))));
        RazerLegacyMouseHardwareProtocol.Validate(result);
        return result;
    }

    internal RazerLegacyMouseHardwarePlan Prepare(RazerLegacyMouseHardwareSnapshot before, IReadOnlyList<byte[]> records)
    {
        RequireIdentity(before);
        return RazerLegacyMouseHardwareProtocol.Prepare(before, records);
    }

    // The caller journals the original profile and exact owned driver records before writing.
    internal void Apply(RazerLegacyMouseHardwarePlan plan)
    {
        RazerLegacyMouseHardwareProtocol.ValidatePlan(plan);
        RequireIdentity(plan.Before);
        if (plan.Sources.Count == 0) return;
        var current = ReadSnapshot(plan.Before.ProfileId);
        var data = current.Data.ToArray();
        foreach (var source in plan.Sources)
        {
            var (offset, length) = RazerLegacyMouseHardwareProtocol.Field(_identity.ProductId, source);
            if (!current.Data.AsSpan(offset, length).SequenceEqual(plan.Before.Data.AsSpan(offset, length)))
                throw new IOException("Another application changed this mouse hardware mapping. Rescan before applying.");
            plan.After.Data.AsSpan(offset, length).CopyTo(data.AsSpan(offset, length));
        }
        if (data.AsSpan().SequenceEqual(current.Data)) return;
        var expected = current with { Data = data };
        Write(expected);
        var actual = ReadSnapshot(expected.ProfileId);
        foreach (var source in plan.Sources)
        {
            var (offset, length) = RazerLegacyMouseHardwareProtocol.Field(_identity.ProductId, source);
            if (!actual.Data.AsSpan(offset, length).SequenceEqual(expected.Data.AsSpan(offset, length)))
                throw new IOException("Legacy mouse hardware mapping readback did not match the write.");
        }
    }

    internal void Restore(RazerLegacyMouseHardwareSnapshot original, RazerLegacyMouseHardwareSnapshot expected,
        IReadOnlyCollection<byte> sources)
    {
        RazerLegacyMouseHardwareProtocol.ValidateRecovery(original, expected, sources);
        RequireIdentity(original);
        if (sources.Count == 0) return;
        var current = ReadSnapshot(original.ProfileId);
        var data = current.Data.ToArray();
        var selected = new List<byte>();
        foreach (var source in sources)
        {
            var (offset, length) = RazerLegacyMouseHardwareProtocol.Field(_identity.ProductId, source);
            if (!current.Data.AsSpan(offset, length).SequenceEqual(expected.Data.AsSpan(offset, length))) continue;
            original.Data.AsSpan(offset, length).CopyTo(data.AsSpan(offset, length));
            selected.Add(source);
        }
        Apply(new(current, current with { Data = data }, selected));
    }

    private byte[] ReadP2(byte[] packet)
    {
        var request = RazerHidP2Protocol.CreateTransportFrame(packet);
        return RazerLegacyMouseHardwareProtocol.ParseP2Response(
            _transfer(_identity.Path, request, request.Length, RazerLegacyMouseHardwareProtocol.ReadP2Ioctl), request);
    }

    private void Write(RazerLegacyMouseHardwareSnapshot snapshot)
    {
        var request = RazerLegacyMouseHardwareProtocol.CreateP2WriteFrame(snapshot);
        // Match CRzIoctl::SetFeatureP2's firmware settling interval before each set.
        Thread.Sleep(RazerLegacyMouseHardwareProtocol.SettleMs);
        _ = RazerLegacyMouseHardwareProtocol.ParseP2Response(
            _transfer(_identity.Path, request, request.Length, RazerLegacyMouseHardwareProtocol.WriteP2Ioctl), request);
    }

    private void RequireIdentity(RazerLegacyMouseHardwareSnapshot snapshot)
    {
        RazerLegacyMouseHardwareProtocol.Validate(snapshot);
        if (snapshot.ProductId != _identity.ProductId) throw new ArgumentException("Hardware snapshot belongs to another mouse.");
    }

    private static byte[] Transfer(string path, byte[] input, int outputLength, uint controlCode)
    {
        using var handle = CreateFile(path, 0xC0000000u, 3, 0, 3, 0, 0);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not open the legacy mouse hardware endpoint.");
        var output = new byte[outputLength];
        if (!DeviceIoControl(handle, controlCode, input, input.Length, outputLength == 0 ? null : output, outputLength, out var returned, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Legacy mouse IOCTL 0x{controlCode:X8} failed.");
        if (returned > outputLength) throw new InvalidDataException("The hardware reply exceeded its buffer.");
        if (returned < outputLength) Array.Resize(ref output, (int)returned);
        return output;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint creation, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputLength, byte[]? output, int outputLength, out uint returned, nint overlapped);
}
