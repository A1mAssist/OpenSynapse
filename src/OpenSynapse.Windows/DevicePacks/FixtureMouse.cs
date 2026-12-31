#if DEBUG
using System.Buffers.Binary;
using System.Collections.Immutable;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.DevicePacks;

// A memory-only protocol. No path, native handle or vendor transport exists here.
internal sealed class FixtureMouse : IPackTableWriter, IPackPollingWriter
{
    private byte[] _table;
    private int _rate = 500;
    internal readonly List<string> Trace = [];
    internal bool Closed { get; private set; }

    internal static bool AdmitsLighting(PackLighting? light) => light is { Order: "GRB", Fps: <= 20, Leds.Count: 4 } &&
        light.Leds.All(led => (led.Id, led.Zone, led.Index) is ("logo", 1, 0) or ("wheel", 0, 1) or ("edge-l", 2, 3) or ("edge-r", 2, 2));

    internal static bool Supports(DevicePack pack)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")) ||
            pack is not { ProtocolId: "fixture.mouse", ProtocolMajor: 1, IsOfflineProtocol: false,
                Matches: [{ Transport: "fixture", Model: var model }] }) return false;
        var caps = pack.Capabilities;
        if (model == "spectrum") return caps is { BatteryUnit: PackBatteryUnit.Percent, PollingRate: false, Stages: null,
            CurrentDpi: null, WriteDpi: null } && AdmitsLighting(pack.Lighting);
        if (model is "dual" or "xy" or "ack") return DualMouse.Supports(model, caps);
        if (caps.WriteDpi is not null) return false;
        if (model == "live-dpi") return caps is { Battery: false, Stages: null, StageSwitch: PackStageSwitch.None,
            PollingRate: false, PollingRates.Count: 0 } && caps.CurrentDpi == LiveDpiMouse.Limits;
        if (caps.CurrentDpi is not null) return false;
        if (model == "selector") return caps is { BatteryUnit: PackBatteryUnit.None or PackBatteryUnit.Level,
            PollingRate: false, PollingRates.Count: 0, StageSwitch: PackStageSwitch.None or PackStageSwitch.DedicatedCommand } &&
            (caps.Stages is null || caps.Stages == SelectorMouse.Range);
        return model == "sixstage" && caps.BatteryUnit is PackBatteryUnit.None or PackBatteryUnit.Percent &&
            caps.StageSwitch is PackStageSwitch.None or PackStageSwitch.WriteTable &&
            (caps.Stages is not { } range ||
                range is { MinCount: 1, MaxCount: 6, MinDpi: >= 100, MaxDpi: <= 26000, IndependentAxes: false } &&
                range.MinDpi % 50 == 0 && range.StepDpi % 50 == 0) &&
            caps.PollingRates.All(hz => hz is 125 or 250 or 500 or 1000);
    }

    internal static IReadOnlyList<PackEndpoint> Endpoints(DevicePack pack) => pack.Matches[0].Model switch
    {
        "spectrum" => [Endpoint(pack.Name, "spectrum"), Endpoint(pack.Name, "spectrum-b")],
        "dual" or "xy" or "ack" => [Endpoint(pack.Name, pack.Matches[0].Model!) with { Open = () => new DualMouse() }],
        "live-dpi" => [Endpoint(pack.Name, "D") with { Open = () => new LiveDpiMouse() }],
        "selector" => [Endpoint(pack.Name, "S") with { Open = () => new SelectorMouse() }],
        "sixstage" => [Endpoint(pack.Name, "A"), Endpoint(pack.Name, "B")],
        _ => [],
    };

    internal static PackEndpoint Endpoint(string name, string instance) => new(
        new($"pack:fixture:{instance}", $"{name} · {instance}", 0, 0, DeviceAccessState.Available,
            DeviceCapabilityState.PendingValidation, 0, 0, 0, DeviceProtocolFamilies.DevicePack,
            DeviceCategory.Mouse, $"fixture-{instance}"), instance, () => new FixtureMouse(instance));

    internal FixtureMouse(string instance) => _table =
        [(byte)(instance == "A" ? 3 : 2), 6, 0x90, 1, 0x20, 3, 0xe2, 4, 0xe2, 4, 0x80, 12, 0, 25];

    internal static byte[] Encode(PackStageTable stages)
    {
        var bytes = new byte[14];
        bytes[0] = stages.ActiveStage;
        bytes[1] = checked((byte)stages.Stages.Length);
        foreach (var row in stages.Stages)
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2 * row.Number), checked((ushort)row.X));
        return bytes;
    }

    public Task<PackMouseState> ReadAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Trace.Add($"read:{_table[0]}:{_rate}");
        var rows = ImmutableArray.CreateBuilder<PackDpiStage>(_table[1]);
        for (byte n = 1; n <= _table[1]; n++)
        {
            var dpi = BinaryPrimitives.ReadUInt16LittleEndian(_table.AsSpan(2 * n));
            rows.Add(new(n, dpi, dpi));
        }
        return Task.FromResult(new PackMouseState(73, false, new(_table[0], rows.MoveToImmutable()), _rate));
    }

    public Task WriteTableAsync(PackStageTable table, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _table = Encode(table);
        Trace.Add($"table:{table.ActiveStage}");
        return Task.CompletedTask;
    }

    public Task WritePollingAsync(int hertz, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _rate = hertz;
        Trace.Add($"rate:{hertz}");
        return Task.CompletedTask;
    }

    public void Dispose() => Closed = true;
}

internal sealed class LiveDpiMouse : IPackMouseReader
{
    internal static readonly PackDpiLimits Limits = new(100, 26000, 50, true);
    public Task<PackMouseState> ReadAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(new PackMouseState(CurrentDpi: (1600, 1200)));
    }
    public void Dispose() { }
}

internal sealed class SelectorMouse : IPackStageSelector
{
    internal static readonly PackDpiRange Range = new(4, 4, 100, 3200, 100, false);
    private PackStageTable _table = new(2, [new(1, 400, 400), new(2, 800, 800), new(3, 800, 800), new(4, 3200, 3200)]);
    internal readonly List<string> Trace = [];

    public Task<PackMouseState> ReadAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Trace.Add($"read:{_table.ActiveStage}");
        return Task.FromResult(new PackMouseState(Stages: _table, ChargeLevel: PackChargeLevel.Full));
    }

    public Task SelectStageAsync(byte stage, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (stage is < 1 or > 4) throw new ArgumentOutOfRangeException(nameof(stage));
        Trace.Add($"select:{stage}");
        _table = _table with { ActiveStage = stage };
        return Task.CompletedTask;
    }

    public void Dispose() { }
}
#endif
