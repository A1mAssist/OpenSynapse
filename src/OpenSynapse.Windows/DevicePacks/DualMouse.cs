#if DEBUG
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.DevicePacks;

internal sealed class DualMouse : IPackDpiWriter, IPackTableWriter
{
    private PackStageTable _table = new(1, [new(1, 800, 800), new(2, 1200, 1600)]);
    internal (int X, int Y) Dpi = (800, 800);
    internal readonly List<string> Trace = [];
    internal int Slot = 1;
    internal Func<bool>? Acknowledge;
    internal bool IgnoreWrites;
    internal static bool Supports(string model, PackCapabilities caps) => caps.WriteDpi == LiveDpiMouse.Limits &&
        !caps.Battery && caps.PollingRates.Count == 0 && model switch
        {
            "ack" => caps.CurrentDpi is null && caps.Stages is null && caps.PollingRate && !caps.VolatileDpi,
            "xy" => caps.Stages is null && caps.CurrentDpi == LiveDpiMouse.Limits && caps.VolatileDpi && !caps.PollingRate,
            "dual" => caps.StageSwitch == PackStageSwitch.TableThenCurrent && !caps.VolatileDpi && !caps.PollingRate &&
                caps.Stages == new PackDpiRange(2, 2, 100, 26000, 50, true) && caps.CurrentDpi == LiveDpiMouse.Limits,
            _ => false,
        };

    public Task<PackMouseState> ReadAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Trace.Add("read");
        return Task.FromResult(new PackMouseState(Stages: _table, CurrentDpi: Dpi, PollingRate: 500, Slot: Slot));
    }

    public Task WriteTableAsync(PackStageTable table, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Trace.Add($"table:{table.ActiveStage}");
        if (!IgnoreWrites) _table = table;
        return Task.CompletedTask;
    }

    public Task<bool> SetDpiAsync(int x, int y, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Trace.Add($"dpi:{x}:{y}");
        if (Acknowledge?.Invoke() == false) return Task.FromResult(false);
        if (!IgnoreWrites) Dpi = (x, y);
        return Task.FromResult(true);
    }

    public void Dispose() { }
}
#endif
