using System.Buffers.Binary;
using System.Collections.Immutable;

namespace OpenSynapse.Core.DevicePacks;

internal sealed class HidDenseDpiTable(HidReportSequence reports, PackDpiRange range, HidDenseDpiTable.ProfileField profile,
    HidDenseDpiTable.RowsField rows, HidDenseDpiTable.PageField? colors, int verifyStep, HidDenseDpiTable.RateField? rate)
{
    internal sealed record ProfileField(int Step, int Slot, int Slots, int Active, int ActiveBase, int? Count);
    internal sealed record PageField(int Step, int Offset);
    internal sealed record RowsField(PageField Page, int Axes, int Scale, int Bias);
    internal sealed record RateField(int Step, HidByteLookup Lookup);

    internal byte EncodeStage(byte oneBased) => (byte)(oneBased - 1 + profile.ActiveBase);

    internal static HidDenseDpiTable Parse(PackJson operation, PackDpiRange range, bool hasRate)
    {
        operation.Object("steps", "profile", "rows", "colors", "verifyStep", "pollingRate");
        if (operation.Has("pollingRate") != hasRate) throw operation.Error("capability-mismatch");
        var reports = HidReportSequence.Parse(operation["steps"], false, 8);
        var status = operation["profile"].Object("step", "slotOffset", "slots", "activeOffset", "activeBase", "countOffset");
        var start = status["step"].Integer(0, reports.Count - 1);
        var verify = operation["verifyStep"].Integer(start + 1, reports.Count - 1);
        var profileLength = Math.Min(reports.LengthAt(start), reports.LengthAt(verify));
        int ProfileOffset(string key)
        {
            var offset = status[key].Integer(0, profileLength - 1);
            if (!reports.OccupiedAt(start).Add(offset) || !reports.OccupiedAt(verify).Add(offset))
                throw status[key].Error("overlap");
            return offset;
        }
        var profile = new ProfileField(start, ProfileOffset("slotOffset"), status["slots"].Integer(1, 256),
            ProfileOffset("activeOffset"), status["activeBase"].Integer(0, 1),
            range.MinCount == range.MaxCount && !status.Has("countOffset") ? null : ProfileOffset("countOffset"));

        PageField Page(PackJson field, int width)
        {
            var step = field["step"].Integer(start + 1, verify - 1);
            var size = width * range.MaxCount;
            var offset = field["offset"].Integer(0, reports.LengthAt(step) - size);
            for (int i = offset; i < offset + size; i++)
                if (!reports.OccupiedAt(step).Add(i)) throw field["offset"].Error("overlap");
            return new(step, offset);
        }
        var data = operation["rows"].Object("step", "offset", "type", "scale", "bias");
        var axes = data["type"].Text() switch
        {
            "u16le" => 1,
            "u16le-xy" => 2,
            _ => throw data["type"].Error("unsupported-value"),
        };
        if (range.IndependentAxes && axes != 2) throw data["type"].Error("independent-axes-required");
        var rows = new RowsField(Page(data, 2 * axes), axes, data["scale"].Integer(1, 255), data["bias"].Integer(0, 255));
        var colors = operation.Has("colors") ? Page(operation["colors"].Object("step", "offset"), 3) : null;
        RateField? rate = null;
        if (hasRate)
        {
            var field = operation["pollingRate"].Object("step", "result");
            var step = field["step"].Integer(start + 1, verify - 1);
            rate = new(step, HidByteLookup.Parse(field["result"], reports.LengthAt(step), 1, 8000, reports.OccupiedAt(step)));
        }
        return new(reports, range, profile, rows, colors, verify, rate);
    }

    internal HidReportSequence Compile()
    {
        (int Slot, int Active, int Count) Status(byte[] frame)
        {
            var count = profile.Count is int offset ? frame[offset] : range.MaxCount;
            var active = frame[profile.Active] + 1 - profile.ActiveBase;
            var slot = frame[profile.Slot];
            if (slot >= profile.Slots || count < range.MinCount || count > range.MaxCount || active < 1 || active > count)
                throw new InvalidDataException("response.profile");
            return (slot, active, count);
        }

        return reports.OnPage((state, step, frame) =>
        {
            if (step == profile.Step) state.Profile = Status(frame);
            var status = state.Profile;
            if (step == rows.Page.Step)
            {
                var stages = ImmutableArray.CreateBuilder<PackDpiStage>(status.Count);
                int Dpi(int i) => (BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(i)) + rows.Bias) * rows.Scale;
                for (byte stage = 1; stage <= status.Count; stage++)
                {
                    var offset = rows.Page.Offset + (stage - 1) * 2 * rows.Axes;
                    var x = Dpi(offset);
                    stages.Add(new(stage, x, rows.Axes == 2 ? Dpi(offset + 2) : x));
                }
                var table = new PackStageTable((byte)status.Active, stages.MoveToImmutable());
                if (!table.Fits(range)) throw new InvalidDataException("response.dpi");
                state.Mouse = state.Mouse with { Stages = table };
            }
            if (colors is { } color && step == color.Step)
                state.Colors = [.. Enumerable.Range(0, status.Count).Select(i => color.Offset + 3 * i)
                    .Select(i => (frame[i], frame[i + 1], frame[i + 2]))];
            if (rate is { } field && step == field.Step)
                state.Mouse = state.Mouse with { PollingRate = field.Lookup.Read(frame) ?? throw new InvalidDataException("response.hz") };
            if (step == verifyStep)
            {
                if (status != Status(frame)) throw new InvalidDataException("response.profile-changed");
                state.Mouse = state.Mouse with { Stages = state.Mouse.Stages! with { Colors = state.Colors } };
            }
        });
    }
}
