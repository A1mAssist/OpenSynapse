using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Lighting;

namespace OpenSynapse.Windows.Protocols;

internal static class RazerHidArgbFrame
{
    // The controller exposes six channels of 80 addressable LEDs; the wire frame
    // could carry 105, but nothing past column 80 is wired.
    internal const int MaxLeds = StudioArgbDevice.MaxLedsPerChannel;
    internal const byte MaxChannel = StudioArgbDevice.ChannelCount - 1;
    private static readonly HidRgbRowFrame Frame = ReadDefinition();

    /// <summary>
    /// RazerHid's <c>razer_send_argb_msg</c> frame, capped at the controller's 80 LEDs per channel.
    /// </summary>
    internal static byte[] Create(byte channel, IReadOnlyList<RazerHidColor> colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        if (channel > MaxChannel)
            throw new ArgumentOutOfRangeException(nameof(channel), "ARGB channel must be 0..5.");
        return RazerArgbWireData.EncodeRow(Frame, channel, colors);
    }

    private static HidRgbRowFrame ReadDefinition()
    {
        var definition = RazerArgbWireData.Wired;
        var frame = new HidRgbRowFrame(definition, MaxLeds);
        if (frame.PortCount != StudioArgbDevice.ChannelCount)
            throw definition.Error("channel-count-mismatch");
        return frame;
    }
}
