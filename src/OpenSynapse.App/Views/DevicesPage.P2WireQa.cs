#if DEBUG
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyP2WireData()
    {
        var active = RazerHidP2Protocol.CreateReadActiveProfilePacket();
        Check(active.SequenceEqual(Convert.FromHexString("0505010000000000000000")), "P2 active slot packet");
        var profile = RazerHidP2Protocol.CreateReadProfileDataPacket(3);
        var name = RazerHidP2Protocol.CreateReadProfileNamePacket(3);
        var callback = RazerHidP2Protocol.CreateReadCallbackStatePacket();
        Check(profile.Length == 78 && profile.AsSpan(0, 7).SequenceEqual(Convert.FromHexString("06480100000003")) &&
            name.Length == 47 && name.AsSpan(0, 7).SequenceEqual(Convert.FromHexString("22290100000003")) &&
            callback.SequenceEqual(Convert.FromHexString("29010100000000")), "P2 read command sizes and selectors");

        byte[] metadata = [0x29, 1, 1, 0x12, 0x34, 0x56, 1];
        Check(RazerHidP2Protocol.CreateTransportFrame(metadata).SequenceEqual(Envelope("00010001290134125601")), "P2 request envelope");
        var reply = Envelope("00027B01290134125601");
        Check(RazerHidP2Protocol.ParseCallbackState(RazerHidP2Protocol.ParseTransportFrame(reply, metadata)), "P2 canonical reply");
        reply[89] ^= 0x7B;
        Check(RazerHidP2Protocol.ParseTransportFrame(reply, metadata).SequenceEqual(metadata), "P2 alternate XOR and metadata order");
        foreach (var offset in new[] { 0, 1, 3, 4, 5, 89 })
        {
            var invalid = reply.ToArray();
            invalid[offset] ^= 0x40;
            if (offset is >= 3 and < 89) invalid[89] ^= 0x40;
            Reject<InvalidDataException>(() => RazerHidP2Protocol.ParseTransportFrame(invalid, metadata), $"P2 bad reply at {offset}");
        }
        Reject<InvalidDataException>(() => RazerHidP2Protocol.ParseTransportFrame(reply[..^1], metadata), "P2 truncated reply");
        var wrongLength = metadata.ToArray();
        wrongLength[1]++;
        Reject<ArgumentException>(() => RazerHidP2Protocol.CreateTransportFrame(wrongLength), "P2 read guard rejects wrong length");
        Reject<InvalidDataException>(() => RazerHidP2Protocol.ParseProfileName(profile), "P2 profile data is not a name");
        Check(RazerHidP2Protocol.ParseProfileName(name).SequenceEqual(new byte[40]), "P2 name excludes selector");
        metadata[2] = 0;
        Reject<ArgumentException>(() => RazerHidP2Protocol.CreateTransportFrame(metadata), "P2 read guard rejects write flag");

        var data = Enumerable.Range(0, 72).Select(i => (byte)(i + 3)).ToArray();
        var write = RazerLegacyMouseHardwareProtocol.CreateP2WriteFrame(new(0x0013, 3, data));
        Check(write.SequenceEqual(Envelope("000100000648000000" + Convert.ToHexString(data))), "Orochi P2 profile write");
        var acknowledgement = write.ToArray();
        acknowledgement[2] = 2;
        var decoded = RazerLegacyMouseHardwareProtocol.ParseP2Response(acknowledgement, write);
        Check(decoded.AsSpan(6).SequenceEqual(data) && decoded[2] == 0, "Orochi P2 write ACK");
        acknowledgement[89] ^= 2;
        Reject<InvalidDataException>(() => RazerLegacyMouseHardwareProtocol.ParseP2Response(acknowledgement, write), "Orochi requires canonical XOR");
        var read = RazerHidP2Protocol.CreateTransportFrame(profile);
        var readReply = Envelope("000102010648000000" + Convert.ToHexString(data));
        Check(RazerHidP2Protocol.ParseProfileData(RazerLegacyMouseHardwareProtocol.ParseP2Response(readReply, read)).SequenceEqual(data), "Orochi P2 profile readback");
        readReply[2] = 0;
        Reject<InvalidDataException>(() => RazerLegacyMouseHardwareProtocol.ParseP2Response(readReply, read), "Orochi must see success at status byte 2");

        // Another owner changed the first action after the snapshot. Neither apply nor recovery may overwrite it.
        var changed = data.ToArray();
        changed[21] ^= 1;
        var reads = 0;
        var hardware = new RazerLegacyMouseHardwareControl(new(1, 0x13), (_, request, capacity, code) =>
        {
            Check(code == 0x8888303C && capacity == 91 && request.SequenceEqual(read), "Orochi must only reread slot 3");
            reads++;
            return Envelope("000102010648000000" + Convert.ToHexString(changed));
        });
        var plan = hardware.Prepare(new(0x13, 3, data), [RazerLegacyMouseMappingProtocol.ForProduct(0x13).Armed(1)]);
        Reject<IOException>(() => hardware.Apply(plan), "Orochi must reject a stale action before writing");
        hardware.Restore(plan.Before, plan.After, plan.Sources);
        Check(reads == 2, "Orochi rechecks ownership independently for apply and recovery");

        static byte[] Envelope(string prefix)
        {
            var frame = new byte[91];
            Convert.FromHexString(prefix).CopyTo(frame, 0);
            foreach (var value in frame.AsSpan(3, 86)) frame[89] ^= value;
            frame[90] = 1;
            return frame;
        }

        static void Reject<T>(Action parse, string check) where T : Exception
        {
            try { parse(); }
            catch (T) { return; }
            Check(false, check);
        }
    }
}
#endif
