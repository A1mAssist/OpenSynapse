using OpenSynapse.Windows.Protocols;
using Wire = OpenSynapse.Windows.Protocols.RazerMakoXProtocol;

namespace OpenSynapse.Windows.Devices;

internal readonly record struct RazerMakoXPowerState(bool Enabled, int Minutes);

/// <summary>
/// Mako X auto-sleep over rzDeviceJolie class 0x07. The bundle calls these
/// commands "Silence Detection Control"; its UI exposes a 15-60 minute window.
/// </summary>
internal sealed class RazerMakoXPowerService
{
    private readonly string _devicePath;
    private readonly Action<string>? _diagnostic;

    internal RazerMakoXPowerService(string devicePath, Action<string>? diagnostic = null)
    {
        _devicePath = devicePath;
        _diagnostic = diagnostic;
    }

    internal async Task<RazerMakoXPowerState> ReadAsync(CancellationToken cancellationToken = default)
    {
        var enabled = await QueryAsync(Wire.GetAutoSleep(), "read auto sleep", cancellationToken).ConfigureAwait(false);
        var duration = await QueryAsync(Wire.GetSleepTime(), "read sleep time", cancellationToken).ConfigureAwait(false);

        return ParseState(enabled, duration);
    }

    internal async Task SetAsync(
        bool enabled,
        int minutes,
        CancellationToken cancellationToken = default)
    {
        await SendAsync(
            CreateSleepTime(minutes),
            "set sleep time",
            cancellationToken).ConfigureAwait(false);
        await SendAsync(
            CreateAutoSleep(enabled),
            "set auto sleep",
            cancellationToken).ConfigureAwait(false);
    }

    internal static byte[] CreateAutoSleep(bool enabled) => Wire.SetAutoSleep(enabled);
    internal static byte[] CreateSleepTime(int minutes) => Wire.SetSleepTime(minutes);

    internal static RazerMakoXPowerState ParseState(ReadOnlySpan<byte> enabled, ReadOnlySpan<byte> duration)
    {
        var state = Wire.ReadPower(enabled, duration);
        return new(state.Enabled, state.Minutes);
    }

    private async Task SendAsync(byte[] report, string label, CancellationToken cancellationToken)
    {
        await using var transport = new RazerValkyrieT3Transport(_devicePath, RazerValkyrieT3Protocol.JolietMask);
        _diagnostic?.Invoke(
            $"mako-x power {label}: {Wire.Describe(report)}");
        await transport.SendAsync(report, cancellationToken).ConfigureAwait(false);
    }

    private async Task<byte[]> QueryAsync(
        Wire.Query query,
        string label,
        CancellationToken cancellationToken)
    {
        await using var transport = new RazerValkyrieT3Transport(_devicePath, RazerValkyrieT3Protocol.JolietMask);
        _diagnostic?.Invoke(
            $"mako-x power {label}: {Wire.Describe(query.Report)}");
        return await transport.QueryAsync(query.Report, query.Header, cancellationToken).ConfigureAwait(false) ??
            throw new InvalidOperationException($"Mako X {label} returned no matching response.");
    }
}
