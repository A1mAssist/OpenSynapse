using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

internal static class RazerArgbWireData
{
    private static readonly PackJson Definition = TrustedHidData.Load("razer-argb")
        .Object("wired", "wireless", "mode");
    private static readonly PackJson Mode = Definition["mode"].Object("command", "arguments", "effectOffset");
    private static readonly HidFeatureCommand ModeCommand = HidFeatureCommand.Parse(Mode["command"]);
    private static readonly byte[] ModeArguments = Mode["arguments"].Array(1, ModeCommand.Size)
        .Select(value => value.Byte()).ToArray();

    internal static PackJson Wired => Definition["wired"];
    internal static PackJson Wireless => Definition["wireless"].Object("rows", "counts");
    internal static byte CustomFrameEffectId { get; } =
        ModeArguments[Mode["effectOffset"].Integer(0, ModeArguments.Length - 1)];

    internal static byte[] CreateModeRequest(byte transactionId) => CreateRequest(transactionId, ModeCommand, ModeArguments);

    internal static byte[] CreateRequest(byte transactionId, HidFeatureCommand command, ReadOnlySpan<byte> arguments) =>
        RazerFeatureReport.CreateRequest(transactionId, command.Size, command.Class, command.Id, arguments);

    internal static byte[] EncodeRow(HidRgbRowFrame frame, int port, IReadOnlyList<RazerHidColor> colors) =>
        frame.Encode(port, colors, static color => (color.Red, color.Green, color.Blue));
}
