using static OpenSynapse.Windows.Protocols.RazerBleProtocol30;

namespace OpenSynapse.Windows.Devices;

internal sealed class RazerBleResponseBuffer(byte[] request)
{
    private readonly List<byte> _bytes = [];
    private int _headerLength;

    private bool Matches(ReadOnlySpan<byte> bytes) => bytes.Length >= RequestHeaderLength && Transaction(bytes) == Transaction(request);

    private static bool HasHeaderPadding(ReadOnlySpan<byte> bytes) =>
        !bytes[RequestHeaderLength..Math.Min(bytes.Length, ResponseHeaderLength)].ContainsAnyExcept((byte)0);

    internal byte[]? Append(byte[] fragment)
    {
        if (_bytes.Count >= RequestHeaderLength && Transaction(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_bytes)) != Transaction(request)
            && Matches(fragment))
            _bytes.Clear();
        if (_bytes.Count == 0 && Matches(fragment) && HasReservedCommand(fragment))
        {
            var size = PayloadLength(fragment);
            if (size > MaximumPayloadLength)
                throw new InvalidOperationException("BLE response exceeds the maximum frame length.");
            // Legacy sends a header alone; V2 can include all data in the same notification.
            if (fragment.Length == RequestHeaderLength)
                _headerLength = fragment.Length;
            else if (fragment.Length == RequestHeaderLength + size && !HasHeaderPadding(fragment))
                return fragment;
        }
        _bytes.AddRange(fragment);
        if (_bytes.Count > ResponseHeaderLength + MaximumPayloadLength)
            throw new InvalidOperationException("BLE response exceeds the maximum frame length.");
        var bytes = _bytes.ToArray();
        if (bytes.Length == ResponseHeaderLength && Matches(bytes) && HasHeaderPadding(bytes))
            _headerLength = ResponseHeaderLength;
        if (_headerLength == RequestHeaderLength)
        {
            var expected = _headerLength + PayloadLength(bytes);
            if (bytes.Length < expected) return null;
            if (bytes.Length == expected || fragment.Length == PayloadChunkLength)
                return bytes[..expected];
            _headerLength = 0;
        }
        while (TryGetCompleteResponseLength(bytes, out var length))
        {
            _bytes.RemoveRange(0, length);
            if (Matches(bytes)) return bytes[..length];
            bytes = bytes[length..];
        }
        return null;
    }

    internal byte[]? Finish()
    {
        // A truncated long reply can have just the right size to look like a complete compact one.
        if (_headerLength == ResponseHeaderLength && _bytes.Count > _headerLength) return null;
        var frame = _bytes.ToArray();
        if (!Matches(frame)) return null;
        try { _ = ParseResponse(frame); return frame; }
        catch (InvalidOperationException) { return null; }
    }
}
