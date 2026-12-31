using System.Buffers.Binary;
using System.Numerics;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Macros;

public enum OnboardMacroItemKind
{
    Key,
    MouseButton,
    Wheel,
    Delay,
    Cursor,
}

/// <summary>
/// One decoded entry of a firmware macro stream. Key items keep the raw HID usage
/// in Scancode so an unsupported key can still be written back unchanged.
/// </summary>
public sealed record OnboardMacroItem(OnboardMacroItemKind Kind)
{
    public int Scancode { get; init; }
    public bool Released { get; init; }
    public int MouseButton { get; init; }
    public bool MousePressed { get; init; }
    public int WheelDelta { get; init; }
    public int DelayMilliseconds { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
}

/// <summary>
/// Encodes and decodes the firmware macro stream built by Synapse's
/// macroItemToFWData/fwDataToMacroItem pair.
/// </summary>
public static class RazerOnboardMacroCodec
{
    private static readonly PackJson Wire = RazerOnboardMacroProtocol.Definition["items"].Object(
        "keyMake", "keyBreak", "mouseButton", "buttonMasks", "wheel", "wheelUp", "wheelDown", "wheelNotch",
        "delayOpcodes", "delayWriteMaxBytes", "cursor");
    private static readonly byte KeyMake = Wire["keyMake"].Byte();
    private static readonly byte KeyBreak = Wire["keyBreak"].Byte();
    private static readonly byte Button = Wire["mouseButton"].Byte();
    private static readonly byte[] ButtonMasks = ReadButtonMasks();
    private static readonly byte ScrollWheel = Wire["wheel"].Byte();
    private static readonly byte WheelUp = Wire["wheelUp"].Byte();
    private static readonly byte WheelDown = Wire["wheelDown"].Byte();
    private static readonly int WheelNotch = Wire["wheelNotch"].Integer(1, int.MaxValue);
    private static readonly byte[] DelayOpcodes = Wire["delayOpcodes"].Array(1, sizeof(int)).Select(x => x.Byte()).ToArray();
    private static readonly int DelayWriteMaxBytes = Wire["delayWriteMaxBytes"].Integer(1, Math.Min(3, DelayOpcodes.Length));
    private static readonly PackJson CursorLayout = Wire["cursor"].Object("opcode", "length", "xOffset", "yOffset");
    private static readonly byte Cursor = CursorLayout["opcode"].Byte();
    private static readonly int CursorLength = CursorLayout["length"].Integer(1 + 2 * sizeof(ushort), byte.MaxValue);
    private static readonly int CursorX = CursorLayout["xOffset"].Integer(1, CursorLength - sizeof(ushort));
    private static readonly int CursorY = CursorLayout["yOffset"].Integer(1, CursorLength - sizeof(ushort));

    static RazerOnboardMacroCodec()
    {
        if (DelayOpcodes.Concat([KeyMake, KeyBreak, Button, ScrollWheel, Cursor]).Distinct().Count() != DelayOpcodes.Length + 5 ||
            WheelUp == WheelDown || Math.Abs(CursorX - CursorY) < sizeof(ushort))
            throw Wire.Error("overlapping-macro-items");
    }

    public static IReadOnlyList<OnboardMacroItem> Decode(ReadOnlySpan<byte> data)
    {
        var items = new List<OnboardMacroItem>();
        var held = 0;
        var offset = 0;
        while (offset < data.Length)
        {
            var opcode = data[offset];
            switch (opcode)
            {
                case var key when key == KeyMake || key == KeyBreak:
                {
                    EnsureAvailable(data, offset, 2);
                    items.Add(DecodeKey(data[offset + 1], opcode == KeyBreak));
                    offset += 2;
                    break;
                }

                case var button when button == Button:
                {
                    EnsureAvailable(data, offset, 2);
                    var mask = data[offset + 1];
                    AppendButtonChanges(items, ref held, mask);
                    offset += 2;
                    break;
                }

                case var wheel when wheel == ScrollWheel:
                {
                    EnsureAvailable(data, offset, 2);
                    var delta = data[offset + 1] switch
                    {
                        var value when value == WheelUp => WheelNotch,
                        var value when value == WheelDown => -WheelNotch,
                        _ => throw new InvalidDataException(
                            $"Onboard macro wheel byte 0x{data[offset + 1]:X2} is not a supported notch."),
                    };
                    items.Add(new OnboardMacroItem(OnboardMacroItemKind.Wheel) { WheelDelta = delta });
                    offset += 2;
                    break;
                }

                case var cursor when cursor == Cursor:
                {
                    EnsureAvailable(data, offset, CursorLength);
                    items.Add(new OnboardMacroItem(OnboardMacroItemKind.Cursor)
                    {
                        X = BinaryPrimitives.ReadUInt16BigEndian(data[(offset + CursorX)..]),
                        Y = BinaryPrimitives.ReadUInt16BigEndian(data[(offset + CursorY)..]),
                    });
                    offset += CursorLength;
                    break;
                }

                default:
                {
                    var width = Array.IndexOf(DelayOpcodes, opcode) + 1;
                    if (width == 0)
                        throw new InvalidDataException(
                            $"Onboard macro opcode 0x{opcode:X2} at offset {offset} is not supported.");
                    EnsureAvailable(data, offset, width + 1);
                    var milliseconds = 0;
                    for (var index = 1; index <= width; index++)
                        milliseconds = (milliseconds << 8) | data[offset + index];
                    items.Add(new OnboardMacroItem(OnboardMacroItemKind.Delay) { DelayMilliseconds = milliseconds });
                    offset += width + 1;
                    break;
                }
            }
        }

        return items;
    }

    public static byte[] Encode(IReadOnlyList<OnboardMacroItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var bytes = new List<byte>(items.Count * 2);
        var held = 0;
        foreach (var item in items)
        {
            switch (item.Kind)
            {
                case OnboardMacroItemKind.Key:
                    bytes.Add(item.Released ? KeyBreak : KeyMake);
                    bytes.Add(ResolveUsage(item.Scancode));
                    break;

                case OnboardMacroItemKind.MouseButton:
                    AppendButtonMask(bytes, ref held, item);
                    break;

                case OnboardMacroItemKind.Wheel:
                    bytes.Add(ScrollWheel);
                    bytes.Add(item.WheelDelta switch
                    {
                        var value when value == WheelNotch => WheelUp,
                        var value when value == -WheelNotch => WheelDown,
                        _ => throw new InvalidOperationException(
                            $"Onboard macros carry one wheel notch per item, not {item.WheelDelta}."),
                    });
                    break;

                case OnboardMacroItemKind.Delay:
                    AppendDelay(bytes, item.DelayMilliseconds);
                    break;

                case OnboardMacroItemKind.Cursor:
                    var cursor = new byte[CursorLength];
                    cursor[0] = Cursor;
                    BinaryPrimitives.WriteUInt16BigEndian(cursor.AsSpan(CursorX), (ushort)item.X);
                    BinaryPrimitives.WriteUInt16BigEndian(cursor.AsSpan(CursorY), (ushort)item.Y);
                    bytes.AddRange(cursor);
                    break;

                default:
                    throw new InvalidOperationException($"Unknown onboard macro item kind {item.Kind}.");
            }
        }

        return [.. bytes];
    }

    private static OnboardMacroItem DecodeKey(byte usage, bool released)
    {
        var scancode = RazerHidUsageMapping.TryGetScancode(usage, out var value) ? value : usage;
        return new OnboardMacroItem(OnboardMacroItemKind.Key)
        {
            Scancode = scancode,
            Released = released,
        };
    }

    private static void AppendButtonChanges(List<OnboardMacroItem> items, ref int held, byte mask)
    {
        for (var bit = 0; bit < ButtonMasks.Length; bit++)
        {
            var set = (mask & ButtonMasks[bit]) != 0;
            var was = (held & ButtonMasks[bit]) != 0;
            if (was && !set)
            {
                items.Add(new OnboardMacroItem(OnboardMacroItemKind.MouseButton)
                {
                    MouseButton = bit + 1,
                    MousePressed = false,
                });
            }
        }

        for (var bit = 0; bit < ButtonMasks.Length; bit++)
        {
            var set = (mask & ButtonMasks[bit]) != 0;
            var was = (held & ButtonMasks[bit]) != 0;
            if (set && !was)
            {
                items.Add(new OnboardMacroItem(OnboardMacroItemKind.MouseButton)
                {
                    MouseButton = bit + 1,
                    MousePressed = true,
                });
            }
        }

        held = mask;
    }

    private static void AppendButtonMask(List<byte> bytes, ref int held, OnboardMacroItem item)
    {
        if (item.MouseButton < 1 || item.MouseButton > ButtonMasks.Length)
        {
            throw new InvalidOperationException(
                $"Onboard macros address {ButtonMasks.Length} mouse buttons, not button {item.MouseButton}.");
        }

        var bit = ButtonMasks[item.MouseButton - 1];
        held = item.MousePressed ? held | bit : held & ~bit;
        bytes.Add(Button);
        bytes.Add((byte)held);
    }

    private static void AppendDelay(List<byte> bytes, int milliseconds)
    {
        var maximum = (1 << (DelayWriteMaxBytes * 8)) - 1;
        if (milliseconds < 0 || milliseconds > maximum)
        {
            throw new InvalidOperationException(
                $"Onboard macro delays stop at {maximum} ms, not {milliseconds}.");
        }

        var width = Math.Max(1, (BitOperations.Log2((uint)milliseconds) / 8) + 1);
        bytes.Add(DelayOpcodes[width - 1]);
        for (var index = width - 1; index >= 0; index--) bytes.Add((byte)(milliseconds >> (index * 8)));
    }

    private static byte[] ReadButtonMasks()
    {
        var masks = Wire["buttonMasks"].Array(1, 8).Select(x => x.Byte()).ToArray();
        if (masks.Any(mask => !BitOperations.IsPow2((uint)mask)) || masks.Distinct().Count() != masks.Length)
            throw Wire["buttonMasks"].Error("macro-button-masks");
        return masks;
    }

    private static byte ResolveUsage(int scancode) =>
        RazerHidUsageMapping.TryGetUsage(scancode, out var usage)
            ? usage
            : throw new InvalidOperationException(
                $"Scancode 0x{scancode:X} has no HID usage in the onboard macro table.");

    private static void EnsureAvailable(ReadOnlySpan<byte> data, int offset, int size)
    {
        if (offset + size > data.Length)
        {
            throw new InvalidDataException(
                $"Onboard macro item at offset {offset} needs {size} bytes, only {data.Length - offset} remain.");
        }
    }
}
