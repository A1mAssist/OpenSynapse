namespace OpenSynapse.Core.DevicePacks;

internal sealed class HidAssignmentLayout
{
    internal int Id { get; }
    internal int Mode { get; }
    internal int Action { get; }
    internal int Size { get; }
    internal int Data { get; }
    internal int MaxData { get; }
    internal int ThresholdL { get; }
    internal int ThresholdH { get; }
    internal int Stride => Data + MaxData;

    internal HidAssignmentLayout(PackJson json, bool analog = false)
    {
        json.Object("selectorOffsets", "thresholdOffsets", "actionOffset", "sizeOffset", "dataOffset", "maxData");
        Data = json["dataOffset"].Integer(analog ? 6 : 4, 79);
        MaxData = json["maxData"].Integer(1, 79 - Data);
        var selectors = json["selectorOffsets"].Array(2, 2);
        Id = selectors[0].Integer(0, Data - 1);
        Mode = selectors[1].Integer(0, Data - 1);
        Action = json["actionOffset"].Integer(0, Data - 1);
        Size = json["sizeOffset"].Integer(0, Data - 1);
        HashSet<int> fields = [Id, Mode, Action, Size];
        if (fields.Count != 4 || json.Has("thresholdOffsets") != analog) throw json.Error("assignment-layout");
        if (analog)
        {
            var thresholds = json["thresholdOffsets"].Array(2, 2);
            ThresholdL = thresholds[0].Integer(0, Data - 1);
            ThresholdH = thresholds[1].Integer(0, Data - 1);
            if (!fields.Add(ThresholdL) || !fields.Add(ThresholdH)) throw json.Error("overlap");
        }
    }

    internal void WriteSelector(Span<byte> slot, byte id, byte mode)
    {
        slot[Id] = id;
        slot[Mode] = mode;
    }

    internal void Write(Span<byte> slot, byte id, byte mode, byte action, byte size, ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxData) throw new ArgumentOutOfRangeException(nameof(data));
        WriteSelector(slot, id, mode);
        slot[Action] = action;
        slot[Size] = size;
        data.CopyTo(slot[Data..]);
    }

    internal byte[] ReadData(ReadOnlySpan<byte> slot, int size)
    {
        if (size > MaxData || slot.Length < Data + size)
            throw new InvalidDataException("HID report returned an invalid assignment data length.");
        return slot.Slice(Data, size).ToArray();
    }
}
