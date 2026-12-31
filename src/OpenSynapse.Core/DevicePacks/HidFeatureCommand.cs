namespace OpenSynapse.Core.DevicePacks;

internal readonly record struct HidFeatureCommand(byte Size, byte Class, byte Id)
{
    internal static HidFeatureCommand Parse(PackJson command, int capacity = 80)
    {
        command.Object("size", "class", "id");
        return new((byte)command["size"].Integer(0, Math.Min(capacity, byte.MaxValue)), command["class"].Byte(), command["id"].Byte());
    }
}
