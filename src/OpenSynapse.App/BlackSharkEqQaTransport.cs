#if DEBUG || BLACKSHARK_EQ_TESTS
using OpenSynapse.Core.Audio;
using OpenSynapse.Windows.Audio;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App;

internal sealed class BlackSharkEqQaTransport : IRazerHeadsetHidTransport
{
    internal Dictionary<byte, byte[]> Orders { get; } = new()
    {
        [0] = [0, 0, 1, 1, 0, 0], [3] = [3, 7, 0, 0, 2, 0], [8] = [8, 6, 1, 0, 14, 1],
    };
    internal Dictionary<byte, byte[]> Gains { get; } = new()
    {
        [0] = new byte[10], [3] = [1, 2, 0, 0, 1, 0x81, 0x81, 3, 3, 3], [8] = new byte[10],
    };
    internal List<byte[]> Writes { get; } = [];
    internal bool DropNextCurve { get; set; }
    internal bool DropNextMicBands { get; set; }
    internal bool DropNextHyperSpeed { get; set; }
    internal byte FirmwareEnabled { get; set; } = 1;
    internal byte MicPreset { get; set; } = 0x22;
    internal byte[] MicBands { get; set; } = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
    internal byte HyperSpeedMode { get; set; }
    internal string Serial { get; set; } = string.Empty;
    internal bool Online { get; set; } = true;

    public Task<byte[]?> QueryAsync(byte[] frame, Func<byte[], bool> isMatch, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Online) return Task.FromResult<byte[]?>(null);
        var position = frame[13];
        var reply = new byte[64];
        reply[0] = 2; reply[1] = 2; reply[2] = frame[2]; reply[10] = frame[10]; reply[11] = 1;
        if (frame[10] is 0x95 or 0xE0 or 0xE1 or 0x9E or 0x99 or 0x92 or 0xE4 or
            0x96 or 0x97 or 0xDF)
            Writes.Add(frame.ToArray());
        switch (frame[10])
        {
            case 0x00: System.Text.Encoding.ASCII.GetBytes(Serial).CopyTo(reply, 13); break;
            case 0x60: (Orders.GetValueOrDefault(position) ?? [0xFF]).CopyTo(reply, 13); break;
            case 0x15: reply[13] = position; Gains[position].CopyTo(reply, 14); break;
            case 0xE0: Orders[position] = frame[13..19]; break;
            case 0x95:
                if (!DropNextCurve) Gains[position] = frame[14..24];
                DropNextCurve = false;
                break;
            case 0xE1: break;
            case 0x1E: reply[13] = FirmwareEnabled; break;
            case 0x9E: FirmwareEnabled = position; break;
            case 0x21: reply[13] = 77; break;
            case 0x2A: case 0x19: case 0x12: case 0xE5: case 0xE4: break;
            case 0x16: reply[13] = MicPreset; break;
            case 0x96: MicPreset = frame[13]; reply[13] = 1; break;
            case 0x17: MicBands.CopyTo(reply, 13); break;
            case 0x97:
                if (!DropNextMicBands) MicBands = frame[13..23];
                DropNextMicBands = false;
                reply[13] = 1;
                break;
            case 0x5F: reply[13] = HyperSpeedMode; break;
            case 0xDF:
                if (!DropNextHyperSpeed) HyperSpeedMode = frame[13];
                DropNextHyperSpeed = false;
                reply[13] = 1;
                break;
            default: throw new InvalidOperationException($"Unexpected QA command 0x{frame[10]:X2}.");
        }
        return Task.FromResult<byte[]?>(isMatch(reply) ? reply : null);
    }

    public Task SendAsync(byte[] report, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Online) throw new IOException("The QA headset transport is offline.");
        Writes.Add(report.ToArray());
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class BlackSharkEqQaThx : IThxAudioController
{
    internal ThxAudioState State = new(ThxAudioEndpoint.Headphones, true, false, "custom",
        [new("custom", "Custom"), new("music", "Music")], ThxHeadsetHelperSession.ToBands(new double[10]),
        new Dictionary<string, IReadOnlyList<double>>(), null, null, true);
    internal List<string> Writes { get; } = [];
    internal Action<string>? AfterWrite { get; set; }

    public Task<ThxAudioStatus> ReadAsync(ThxAudioEndpoint endpoint, CancellationToken token = default) =>
        Task.FromResult(new ThxAudioStatus(ThxAudioAvailability.Available, null, State));
    public Task<ThxAudioStatus> SetEqualizerAsync(ThxAudioEndpoint endpoint, bool enabled, CancellationToken token = default) =>
        Write("eq", State with { EqualizerEnabled = enabled }, token);
    public Task<ThxAudioStatus> SelectPresetAsync(ThxAudioEndpoint endpoint, string id, IReadOnlyList<double> gains, CancellationToken token = default) =>
        Write("preset", State with { SelectedPresetId = id, EqualizerBands = ThxHeadsetHelperSession.ToBands(gains) }, token);
    public Task<ThxAudioStatus> SetSpatialAsync(ThxAudioEndpoint endpoint, bool enabled, CancellationToken token = default) =>
        Write("spatial", State with { SpatialEnabled = enabled }, token);
    private Task<ThxAudioStatus> Write(string operation, ThxAudioState state, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Writes.Add(operation);
        State = state;
        AfterWrite?.Invoke(operation);
        return ReadAsync(ThxAudioEndpoint.Headphones, token);
    }
    public Task<ThxAudioStatus> SetEnhancementAsync(ThxAudioEndpoint endpoint, ThxAudioEnhancementKind kind, bool enabled, int? level, CancellationToken token = default) => throw new NotSupportedException();
    public Task<ThxAudioStatus> InstallComponentsAsync(ThxAudioEndpoint endpoint, CancellationToken token = default) => throw new NotSupportedException();
    public Task<ThxAudioStatus> InstallNativeComponentAsync(ThxAudioEndpoint endpoint, CancellationToken token = default) => throw new NotSupportedException();
    public bool CanInstallComponents => false;
}
#endif
