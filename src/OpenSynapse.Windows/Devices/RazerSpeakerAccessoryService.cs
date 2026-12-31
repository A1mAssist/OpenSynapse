using OpenSynapse.Core.DevicePacks;
using Speaker = OpenSynapse.Windows.Protocols.RazerSpeakerAccessoryProtocol;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal sealed partial class RazerSpeakerAccessoryService : IAsyncDisposable
{
    private readonly RazerAccessoryCommandClient? _client;

    internal RazerSpeakerAccessoryService(RazerAccessoryCommandClient client) => _client = client;

    internal ushort ProductId => _nommoProductId ?? _client!.ProductId;
    internal int ReportLength => _nommoProductId is not null ? RazerAccessoryProtocol.ReportLength91 : _client!.ReportLength;

    internal static async Task<RazerSpeakerAccessoryService?> ConnectAsync(
        ushort productId,
        Action<string>? diagnostic = null,
        CancellationToken cancellationToken = default)
    {
        var preferred = productId == Speaker.ShortReport ? RazerAccessoryProtocol.ReportLength65 : RazerAccessoryProtocol.ReportLength91;
        var connection = await RazerAccessoryDiscovery.FindAsync(
            productId,
            preferred,
            diagnostic,
            cancellationToken).ConfigureAwait(false);
        if (connection is null)
        {
            connection = await RazerAccessoryDiscovery.FindAsync(
                productId,
                preferred == RazerAccessoryProtocol.ReportLength65 ? RazerAccessoryProtocol.ReportLength91 : RazerAccessoryProtocol.ReportLength65,
                diagnostic,
                cancellationToken).ConfigureAwait(false);
        }

        return connection is null
            ? null
            : new RazerSpeakerAccessoryService(
                new RazerAccessoryCommandClient(connection, diagnostic));
    }

    internal async Task<RazerSpeakerState> ReadStateAsync(CancellationToken cancellationToken = default)
    {
        if (_nommoProductId is not null) return await ReadNommoStateAsync(cancellationToken).ConfigureAwait(false);
        var errors = new List<string>();
        var volume = await TryReadAsync(
            "volume", Speaker.GetVolume, Speaker.ReadScalar,
            errors, cancellationToken).ConfigureAwait(false);
        var muted = await TryReadAsync(
            "mute", Speaker.GetMute, Speaker.ReadBool,
            errors, cancellationToken).ConfigureAwait(false);
        var bass = await TryReadAsync(
            "bass", Speaker.GetBass, Speaker.ReadScalar,
            errors, cancellationToken).ConfigureAwait(false);
        var eq = await TryReadAsync(
            "EQ preset", Speaker.GetEqPreset, Speaker.ReadScalar,
            errors, cancellationToken).ConfigureAwait(false);
        var input = await TryReadAsync(
            "input source", Speaker.GetInputSource, Speaker.ReadScalar,
            errors, cancellationToken).ConfigureAwait(false);
        var output = await TryReadAsync(
            "output source", Speaker.GetOutputSource, Speaker.ReadScalar,
            errors, cancellationToken).ConfigureAwait(false);
        var micVolume = await TryReadAsync(
            "mic volume", Speaker.GetMicVolume, Speaker.ReadScalar,
            errors, cancellationToken).ConfigureAwait(false);
        var micMuted = await TryReadAsync(
            "mic mute", Speaker.GetMicMute, Speaker.ReadBool,
            errors, cancellationToken).ConfigureAwait(false);

        return new RazerSpeakerState(
            volume,
            muted,
            bass,
            eq,
            input,
            output,
            micVolume,
            micMuted,
            errors.Count == 0 ? null : string.Join("; ", errors));
    }

    internal Task SetVolumeAsync(int value, CancellationToken cancellationToken = default) =>
        _nommoProductId is not null ? SetEndpointAsync(value, null, cancellationToken) : WriteScalarAsync(
            Speaker.SetVolume,
            Speaker.GetVolume,
            value,
            cancellationToken);

    internal Task SetBassAsync(int value, CancellationToken cancellationToken = default) =>
        WriteScalarAsync(
            Speaker.SetBass,
            Speaker.GetBass,
            value,
            cancellationToken);

    internal Task SetEqPresetAsync(int value, CancellationToken cancellationToken = default) =>
        WriteScalarAsync(
            Speaker.SetEqPreset,
            Speaker.GetEqPreset,
            value,
            cancellationToken);

    internal Task SetInputSourceAsync(int value, CancellationToken cancellationToken = default) =>
        WriteScalarAsync(
            Speaker.SetInputSource,
            Speaker.GetInputSource,
            value,
            cancellationToken);

    internal Task SetOutputSourceAsync(int value, CancellationToken cancellationToken = default) =>
        WriteScalarAsync(
            Speaker.SetOutputSource,
            Speaker.GetOutputSource,
            value,
            cancellationToken);

    internal Task SetMicVolumeAsync(int value, CancellationToken cancellationToken = default) =>
        WriteScalarAsync(
            Speaker.SetMicVolume,
            Speaker.GetMicVolume,
            value,
            cancellationToken);

    internal async Task SetMuteAsync(bool value, CancellationToken cancellationToken = default)
    {
        if (_nommoProductId is not null)
        {
            await SetEndpointAsync(null, value, cancellationToken).ConfigureAwait(false);
            return;
        }
        await QueryAsync(Speaker.SetMute, value ? 1 : 0, cancellationToken).ConfigureAwait(false);
        var actual = await ReadAsync(
            Speaker.GetMute,
            Speaker.ReadBool,
            cancellationToken).ConfigureAwait(false);
        if (actual != value)
        {
            throw new InvalidOperationException("Speaker mute readback did not match.");
        }
    }

    internal async Task SetMicMuteAsync(bool value, CancellationToken cancellationToken = default)
    {
        await QueryAsync(Speaker.SetMicMute, value ? 1 : 0, cancellationToken).ConfigureAwait(false);
        var actual = await ReadAsync(
            Speaker.GetMicMute,
            Speaker.ReadBool,
            cancellationToken).ConfigureAwait(false);
        if (actual != value)
        {
            throw new InvalidOperationException("Speaker microphone mute readback did not match.");
        }
    }

    internal async Task SetEqBandsAsync(
        IReadOnlyList<int> bands,
        CancellationToken cancellationToken = default)
    {
        if (_nommoProductId is not null && (ProductId != Speaker.Pro || bands.Count != Speaker.ProBands ||
            bands.Any(value => value is < 0 or > 100))) throw new ArgumentOutOfRangeException(nameof(bands));
        var payload = Speaker.EqPayload(bands);
        await QueryAsync(Speaker.SetEqSetting, payload, cancellationToken).ConfigureAwait(false);
        if (_nommoProductId is null) return;
        var actual = await ReadNommoBandsAsync(cancellationToken).ConfigureAwait(false);
        if (!actual.SequenceEqual(bands)) throw new InvalidOperationException("Speaker EQ readback did not match.");
    }

    private async Task WriteScalarAsync(
        HidFeatureCommand setCommand,
        HidFeatureCommand getCommand,
        int value,
        CancellationToken cancellationToken)
    {
        await QueryAsync(setCommand, value, cancellationToken).ConfigureAwait(false);
        Func<byte[], int> parse = _nommoProductId is not null ? ReadNommoScalar : Speaker.ReadScalar;
        var actual = await ReadAsync(getCommand, parse, cancellationToken).ConfigureAwait(false);
        if (_nommoProductId is not null ? actual != value : Math.Abs(actual - value) > 1)
        {
            throw new InvalidOperationException(
                $"Speaker readback was {actual}, expected {value}.");
        }
    }

    private Task<byte[]> QueryAsync(HidFeatureCommand command, int value, CancellationToken ct) =>
        QueryAsync(command, Speaker.Scalar(command, value), ct);

    private Task<byte[]> QueryAsync(HidFeatureCommand command, byte[] payload, CancellationToken ct) =>
        _nommoProductId is not null
            ? QueryNommoAsync(RazerFeatureReport.CreateRequest(RazerHeadsetAudioWire.TransactionMax,
                checked((byte)payload.Length), command.Class, command.Id, payload), ct)
            : _client!.QueryAsync(command.Class, command.Id, payload, ct);

    private async Task<T> ReadAsync<T>(HidFeatureCommand command, Func<byte[], T> parse, CancellationToken ct) =>
        parse(await QueryAsync(command, 0, ct).ConfigureAwait(false));

    private async Task<int?> TryReadAsync(
        string label,
        HidFeatureCommand command,
        Func<byte[], int> parse,
        List<string> errors,
        CancellationToken cancellationToken)
    {
        try
        {
            return await ReadAsync(command, parse, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            errors.Add($"{label}: {exception.Message}");
            return null;
        }
    }

    private async Task<bool?> TryReadAsync(
        string label,
        HidFeatureCommand command,
        Func<byte[], bool> parse,
        List<string> errors,
        CancellationToken cancellationToken)
    {
        try
        {
            return await ReadAsync(command, parse, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            errors.Add($"{label}: {exception.Message}");
            return null;
        }
    }

    public ValueTask DisposeAsync() => _client?.DisposeAsync() ?? ValueTask.CompletedTask;

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or TimeoutException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException or ArgumentException;
}
