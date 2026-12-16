using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerMxicHeadsetService
{
    private byte[] CreateAudioDndRead() =>
        _dialect == MxicDialect.Protocol40
            ? RazerProtocol40HeadsetProtocol.CreateGetDnd()
            : RazerMxicHeadsetProtocol.CreateGetAudioDnd(_productId);

    private byte[] CreateAudioDndWrite(bool enabled) =>
        _dialect == MxicDialect.Protocol40
            ? RazerProtocol40HeadsetProtocol.CreateSetDnd(enabled)
            : RazerMxicHeadsetProtocol.CreateSetAudioDnd(_productId, enabled);

    private byte[] AudioDndReadHeader => _dialect switch
    {
        MxicDialect.Protocol40 => [],
        MxicDialect.Class18 => RazerMxicHeadsetProtocol.AudioDndHeaderClass18,
        MxicDialect.ValkyrieT3 => [],
        _ => RazerMxicHeadsetProtocol.AudioDndHeader,
    };

    private byte[] SetAudioDndHeader => _dialect switch
    {
        MxicDialect.Protocol40 => [],
        MxicDialect.Class18 => RazerMxicHeadsetProtocol.AudioDndHeaderClass18,
        MxicDialect.ValkyrieT3 => [],
        _ => RazerMxicHeadsetProtocol.SetAudioDndHeader,
    };

    private bool ReadAudioDndValue(ReadOnlySpan<byte> value) =>
        _dialect == MxicDialect.Protocol40
            ? RazerProtocol40HeadsetProtocol.ReadDnd(value)
            : RazerMxicHeadsetProtocol.ReadAudioDnd(_productId, value);

    private async Task<bool?> ReadAudioDndAsync(
        List<string> errors,
        CancellationToken cancellationToken)
    {
        var dnd = await ProbeAsync(
            "audio DND",
            CreateAudioDndRead(),
            AudioDndReadHeader,
            ReadAudioDndValue,
            errors,
            cancellationToken).ConfigureAwait(false);
        return dnd.Ok ? dnd.Value : null;
    }

    /// <summary>
    /// Reads before writing, verifies the requested value on readback and restores
    /// the previous state when a write or readback fails.
    /// </summary>
    public async Task SetAudioDndAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        if (_dialect == MxicDialect.Joliet ||
            (_dialect == MxicDialect.Protocol40 &&
             !RazerProtocol40HeadsetProtocol.SupportsDnd(_productId)))
        {
            throw new NotSupportedException(
                _dialect == MxicDialect.Protocol40
                    ? "This protocol40 headset does not expose DND controls."
                    : "The Joliet bundle does not expose a DND setter.");
        }

        await WriteAsync(
            CreateAudioDndRead(),
            AudioDndReadHeader,
            ReadAudioDndValue,
            enabled,
            CreateAudioDndWrite,
            SetAudioDndHeader,
            value => value == enabled,
            "audio DND",
            cancellationToken).ConfigureAwait(false);
    }
}
