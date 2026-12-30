using OpenSynapse.Windows.Protocols;
using Wire = OpenSynapse.Windows.Protocols.RazerMakoXProtocol;

namespace OpenSynapse.Windows.Devices;

internal interface IHeadsetFrameOutput : IAsyncDisposable
{
    int FrameLedCount { get; }
    Task SetCustomFrameEffectAsync(CancellationToken cancellationToken);
    Task SetFrameAsync(IReadOnlyList<byte> colors, CancellationToken cancellationToken);
}

/// <summary>
/// Mako X lighting over the rzDeviceJolie class 0x0F commands on the same 64-byte
/// feature report as its audio page. Ten LEDs are exposed as one region. The
/// firmware only implements Off, Static, Breathing, Spectrum, Wave and the
/// per-LED CustomFrame mode; probes of 0x00-0x7F answer status 0x05 (and blank
/// the strip) for every other id, so Starlight/Fire/Audio Meter are streamed as
/// frames by the app instead of being sent as firmware effects.
/// </summary>
internal sealed class RazerMakoXChromaService : IRazerHeadsetLightingService, IHeadsetFrameOutput
{
    internal const int LedCount = Wire.StripLength;
    public int FrameLedCount => Wire.LedCount;
    private static bool LightingHardwareControlDisabled =>
        OpenSynapse.Core.Storage.LightingHardwareControlPolicy.IsDisabled;

    private readonly string _devicePath;
    private readonly Action<string>? _diagnostic;
    private readonly bool _keepOpen;
    private RazerValkyrieT3Transport? _transport;

    internal RazerMakoXChromaService(
        string devicePath,
        Action<string>? diagnostic = null,
        bool keepOpen = false)
    {
        _devicePath = devicePath;
        _diagnostic = diagnostic;
        _keepOpen = keepOpen;
    }

    public async Task<RazerChromaStandardState> ReadStateAsync(
        CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlDisabled)
        {
            return new(null, null, [], null, null, null, null, []);
        }

        byte? brightness = null;
        RazerChromaEffect? effect = null;
        byte[] colors = [];
        var errors = new List<string>();

        try
        {
            var value = await QueryAsync(Wire.GetBrightness(), "read brightness", cancellationToken)
                .ConfigureAwait(false);
            brightness = Wire.ReadBrightness(value);
        }
        catch (Exception exception) when (IsExpected(exception) || exception is InvalidDataException)
        {
            errors.Add(exception.Message);
        }

        try
        {
            var value = await QueryAsync(Wire.GetEffect(), "read effect", cancellationToken)
                .ConfigureAwait(false);
            _diagnostic?.Invoke(
                $"mako-x lighting effect readback: {Convert.ToHexString(value, 0, Math.Min(value.Length, 12))}");
            (effect, colors) = Wire.ReadEffect(value);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            errors.Add(exception.Message);
        }

        return new RazerChromaStandardState(
            brightness, effect, colors, null, null, null, null, errors);
    }

    public Task SetBrightnessAsync(byte percent, CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlDisabled)
        {
            return Task.CompletedTask;
        }

        return SendAsync(Wire.SetBrightness(percent), "set brightness", cancellationToken);
    }

    public Task SetEffectAsync(
        RazerChromaEffect effect,
        IReadOnlyList<byte> colors,
        CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlDisabled)
        {
            return Task.CompletedTask;
        }

        return SendAsync(Wire.SetEffect(effect, colors), "set effect", cancellationToken);
    }

    internal Task SetEffectAsync(
        RazerChromaEffect effect,
        IReadOnlyList<byte> colors,
        byte flags,
        byte rate,
        CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlDisabled)
        {
            return Task.CompletedTask;
        }

        return SendAsync(Wire.SetEffect(effect, colors, flags, rate), "set effect", cancellationToken);
    }

    public Task SetCustomFrameEffectAsync(CancellationToken cancellationToken = default) =>
        SetEffectAsync(RazerChromaEffect.CustomFrame, [], cancellationToken);

    public Task SetFrameAsync(IReadOnlyList<byte> colors, CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlDisabled)
        {
            return Task.CompletedTask;
        }

        // A 25 fps effect pump would otherwise write one log line per frame, and
        // a missed ACK must not stop the pump, so frames are fire-and-forget.
        return SendAsync(
            Wire.SetFrame(colors), "set frame", cancellationToken, log: false, waitForAck: false);
    }

    internal static byte[] CreateEffectPayload(RazerChromaEffect effect, IReadOnlyList<byte> colors, byte flags, byte rate) =>
        Wire.EffectPayload(effect, colors, flags, rate);

    internal static bool IsFirmwareEffect(RazerChromaEffect effect) => Wire.IsFirmwareEffect(effect);
    internal static byte ToFirmwareEffectId(RazerChromaEffect effect) => Wire.ToFirmwareEffectId(effect);
    internal static RazerChromaEffect? FromFirmwareEffectId(byte effect) => Wire.FromFirmwareEffectId(effect);
    internal static byte[] CreateFramePayload(IReadOnlyList<byte> colors) => Wire.Frame(colors).Payload;

    private RazerValkyrieT3Transport GetTransport() =>
        _keepOpen
            ? _transport ??= new RazerValkyrieT3Transport(_devicePath, RazerValkyrieT3Protocol.JolietMask)
            : new RazerValkyrieT3Transport(_devicePath, RazerValkyrieT3Protocol.JolietMask);

    private async Task SendAsync(
        byte[] report,
        string label,
        CancellationToken cancellationToken,
        bool log = true,
        bool waitForAck = true)
    {
        var transport = GetTransport();
        try
        {
            if (log)
            {
                var size = report[RazerFeatureReport.DataSizeOffset];
                var payloadLength = Math.Min(size, (byte)12);
                var payload = payloadLength > 0
                    ? $" payload={Convert.ToHexString(report, RazerFeatureReport.ArgumentsOffset, payloadLength)}"
                    : string.Empty;
                _diagnostic?.Invoke(
                    $"mako-x lighting {label}: {Wire.Describe(report)} size=0x{size:X2}{payload}");
            }

            if (waitForAck)
            {
                await transport.SendAsync(report, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await transport.SendOnlyAsync(report, cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            if (_keepOpen)
            {
                _transport = null;
                await transport.DisposeAsync().ConfigureAwait(false);
            }
            throw;
        }
        finally
        {
            if (!_keepOpen) await transport.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task<byte[]> QueryAsync(
        Wire.Query query,
        string label,
        CancellationToken cancellationToken)
    {
        var transport = GetTransport();
        try
        {
            _diagnostic?.Invoke($"mako-x lighting {label}: {Wire.Describe(query.Report)}");
            return await transport.QueryAsync(query.Report, query.Header, cancellationToken).ConfigureAwait(false) ??
                throw new InvalidOperationException($"Mako X {label} returned no matching response.");
        }
        catch
        {
            if (_keepOpen)
            {
                _transport = null;
                await transport.DisposeAsync().ConfigureAwait(false);
            }
            throw;
        }
        finally
        {
            if (!_keepOpen) await transport.DisposeAsync().ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_transport is { } transport)
        {
            _transport = null;
            await transport.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidOperationException or TimeoutException or
            UnauthorizedAccessException or System.ComponentModel.Win32Exception;
}
