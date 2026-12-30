namespace OpenSynapse.Core.DevicePacks;

internal readonly record struct HidFeatureCommand(byte Size, byte Class, byte Id)
{
    internal static HidFeatureCommand Parse(PackJson command)
    {
        command.Object("size", "class", "id");
        return new((byte)command["size"].Integer(0, 80), command["class"].Byte(), command["id"].Byte());
    }
}
