using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.Protocols;

/// <summary>Semantic mode names used by the product-specific command-dial tables.</summary>
public enum RazerKnobModeKind
{
    KeyboardLightingBrightness,
    WindowsZoom,
    SwitchApps,
    TrackJogging,
    TrackSelector,
    VerticalScroll,
    HorizontalScroll,
    SwitchBrowserTabs,
    Volume,
    OledBrightness,
}

/// <summary>One mode in a product's firmware command-dial table.</summary>
public readonly record struct RazerKnobModeDefinition(
    byte ModeId,
    RazerKnobModeKind Kind,
    byte StateFlagIndex)
{
    public string ResourceKey => $"RazerHidKnobMode{Kind}";
}

public sealed record RazerKnobModeTable(IReadOnlyList<RazerKnobModeDefinition> Modes)
{
    public RazerKnobModeDefinition? Find(byte modeId)
    {
        foreach (var mode in Modes)
        {
            if (mode.ModeId == modeId)
            {
                return mode;
            }
        }

        return null;
    }
}

public readonly record struct RazerKnobActiveMode(
    byte ModeId,
    byte DisplayOrder,
    byte TotalEnabledFunctions);

/// <summary>One six-byte knob configuration row: disabled, stage, mode and RGB.</summary>
public readonly record struct RazerKnobStage(
    byte Disabled,
    byte Stage,
    byte ModeId,
    byte Red,
    byte Green,
    byte Blue);

public sealed record RazerKnobConfiguration(
    byte ProfileId,
    byte KnobId,
    IReadOnlyList<RazerKnobStage> Stages);

public readonly record struct RazerKnobModeState(
    byte ProfileId,
    byte KnobId,
    RazerKnobStage Stage);

/// <summary>
/// Protocol 25 class 0x03 knob commands from the keyboard middleware. Every bundle
/// with a command dial registers:
/// get configuration [50, 3, 146], set configuration [50, 3, 18],
/// get mode [8, 3, 147], set mode [8, 3, 19].
/// The first two payload bytes are the onboard profile id and the knob id (0x24),
/// followed by eight six-byte rows. They are not an LED class: the middleware calls
/// getCurrentKnobMode(profileIdList[o], 36) once per onboard profile.
/// </summary>
public static class RazerKnobProtocol
{
    public const int StageCount = 8;
    public const int StageSize = 6;
    public const int ModeStateFlagCount = 10;

    /// <summary>The default onboard profile every dial write targets.</summary>
    public const byte DefaultProfileId = 0x01;
    public const byte KnobId = 0x24;
    private static readonly PackJson Layout = RazerAccessoryWire.Data["knob"].Object("config", "setConfig", "mode", "setMode",
        "selectors", "rows", "rowFields", "eight", "nine");
    private static readonly HidFeatureCommand Config = HidFeatureCommand.Parse(Layout["config"]),
        SetConfig = HidFeatureCommand.Parse(Layout["setConfig"]), Mode = HidFeatureCommand.Parse(Layout["mode"]),
        SetMode = HidFeatureCommand.Parse(Layout["setMode"]);
    private static readonly int Rows = Layout["rows"].Integer(2, Mode.Size - StageSize);
    private static readonly int[] Selectors = RazerAccessoryWire.Fields(Layout["selectors"], 2, Rows),
        Fields = RazerAccessoryWire.Fields(Layout["rowFields"], StageSize, StageSize);
    private static readonly RazerKnobModeTable EightStageModes = Modes(Layout["eight"], 8), NineStageModes = Modes(Layout["nine"], 9);

    static RazerKnobProtocol()
    {
        if (Rows + StageSize * StageCount != Config.Size || Config.Size != SetConfig.Size ||
            Rows + StageSize != Mode.Size || Mode.Size != SetMode.Size) throw Layout.Error("invalid-knob-layout");
    }

    private static RazerKnobModeTable Modes(PackJson table, int count)
    {
        // The firmware mode id is the position in the product-specific table, not the semantic enum value.
        var entries = table.Array(count, count).Select((item, index) =>
        {
            var pair = item.Array(2, 2);
            var name = pair[0].Text();
            if (!Enum.TryParse<RazerKnobModeKind>(name, out var kind) || Enum.GetName(kind) != name)
                throw pair[0].Error("unknown-knob-mode");
            return new RazerKnobModeDefinition((byte)index, kind, (byte)pair[1].Integer(0, ModeStateFlagCount - 1));
        }).ToArray();
        if (entries.DistinctBy(x => x.Kind).Count() != count || entries.DistinctBy(x => x.StateFlagIndex).Count() != count)
            throw table.Error("duplicate-knob-mode");
        return new(entries);
    }

    /// <summary>
    /// The middleware uses different dial tables even between the two BlackWidow V4 Pro
    /// sizes; never infer a mode byte from a shared enum.
    /// </summary>
    public static RazerKnobModeTable? GetModeTable(ushort productId) =>
        RazerProductAliases.Canonical(productId) switch
        {
            0x028D or 0x02C4 => EightStageModes,
            0x02B3 => NineStageModes,
            _ => null,
        };

    public static byte[] CreateModeStateFlags(
        RazerKnobModeTable table,
        IReadOnlyList<RazerKnobStage> stages)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(stages);
        var flags = new byte[ModeStateFlagCount];
        foreach (var stage in stages)
        {
            if (stage.Disabled != 0 || table.Find(stage.ModeId) is not { } mode)
            {
                continue;
            }

            flags[mode.StateFlagIndex] = 1;
        }

        return flags;
    }

    public static RazerKnobActiveMode? FindActiveMode(
        RazerKnobModeTable table,
        IReadOnlyList<RazerKnobStage> stages,
        byte modeId)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(stages);
        var enabled = stages
            .Where(stage => stage.Disabled == 0 && table.Find(stage.ModeId) is not null)
            .OrderBy(stage => stage.Stage)
            .ToArray();
        for (var index = 0; index < enabled.Length; index++)
        {
            if (enabled[index].ModeId == modeId)
            {
                return new RazerKnobActiveMode(
                    modeId,
                    (byte)(index + 1),
                    (byte)enabled.Length);
            }
        }

        return null;
    }

    public static byte[] CreateGetConfigurationRequest(byte transactionId, byte profileId, byte knobId) =>
        RazerAccessoryWire.Encode(transactionId, Config, Selectors, [profileId, knobId]);

    public static byte[] CreateSetConfigurationRequest(
        byte transactionId, byte profileId, byte knobId, ReadOnlySpan<RazerKnobStage> stages)
    {
        if (stages.Length > StageCount)
            throw new ArgumentOutOfRangeException(nameof(stages), stages.Length,
                $"Knob configuration carries at most {StageCount} stages.");
        return Encode(transactionId, SetConfig, profileId, knobId, stages);
    }

    public static byte[] CreateGetModeRequest(byte transactionId, byte profileId, byte knobId) =>
        RazerAccessoryWire.Encode(transactionId, Mode, Selectors, [profileId, knobId]);

    public static byte[] CreateSetModeRequest(byte transactionId, byte profileId, byte knobId, RazerKnobStage stage) =>
        Encode(transactionId, SetMode, profileId, knobId, [stage]);

    private static byte[] Encode(byte tx, HidFeatureCommand command, byte profile, byte knob, ReadOnlySpan<RazerKnobStage> stages)
    {
        Span<byte> data = stackalloc byte[command.Size];
        data.Clear();
        data[Selectors[0]] = profile;
        data[Selectors[1]] = knob;
        for (var i = 0; i < stages.Length; i++)
        {
            var stage = stages[i];
            var row = data.Slice(Rows + i * StageSize, StageSize);
            row[Fields[0]] = stage.Disabled;
            row[Fields[1]] = stage.Stage;
            row[Fields[2]] = stage.ModeId;
            row[Fields[3]] = stage.Red;
            row[Fields[4]] = stage.Green;
            row[Fields[5]] = stage.Blue;
        }
        return RazerFeatureReport.CreateRequest(tx, command, data);
    }

    public static RazerKnobConfiguration ParseConfiguration(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        Validate(response, request, Config.Size, "Knob configuration");
        var data = response[RazerFeatureReport.ArgumentsOffset..];
        var stages = new RazerKnobStage[StageCount];
        for (var i = 0; i < StageCount; i++) stages[i] = Stage(data.Slice(Rows + i * StageSize, StageSize));
        return new(data[Selectors[0]], data[Selectors[1]], stages);
    }

    public static RazerKnobModeState ParseMode(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        Validate(response, request, Mode.Size, "Current knob mode");
        var data = response[RazerFeatureReport.ArgumentsOffset..];
        return new(data[Selectors[0]], data[Selectors[1]], Stage(data.Slice(Rows, StageSize)));
    }

    private static RazerKnobStage Stage(ReadOnlySpan<byte> row) =>
        new(row[Fields[0]], row[Fields[1]], row[Fields[2]], row[Fields[3]], row[Fields[4]], row[Fields[5]]);

    private static void Validate(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request,
        byte minimumArguments,
        string feature)
    {
        if (!RazerFeatureReport.IsSuccessfulResponse(request, response, minimumArguments))
        {
            throw new InvalidOperationException(
                $"{feature} returned an invalid or out-of-order feature report.");
        }
    }
}
