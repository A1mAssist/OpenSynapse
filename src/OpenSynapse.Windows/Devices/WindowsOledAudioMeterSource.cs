using OpenSynapse.Windows.Lighting;

namespace OpenSynapse.Windows.Devices;

internal interface IOledAudioMeterSource : IAsyncDisposable
{
    /// <summary>
    /// Height the publisher scales the bands to. The original middleware rescales the
    /// visualizer whenever the audio layout changes, so the publisher sets this before
    /// every read.
    /// </summary>
    byte MaximumAmplitude { get; set; }

    ValueTask StartAsync(CancellationToken cancellationToken);
    ValueTask StopAsync();
    byte[]? ReadChangedAmplitudes();
}

/// <summary>
/// Local Windows WASAPI loopback adapter for the verified 02B3 class-17 audio meter
/// command. The wire range follows the middleware: 44 when media information is
/// enabled (64 - 20 reserved rows) and 64 otherwise; the band source is
/// OpenSynapse's own loopback FFT rather than Razer's audCapNative.dll, so the visual
/// weighting still needs hardware review.
/// </summary>
internal sealed class WindowsOledAudioMeterSource : IOledAudioMeterSource
{
    public const byte FullHeightAmplitude = 64;
    public const byte MediaInformationAmplitude = 44;

    /// <summary>
    /// Height the publisher scales the bands to. The original middleware calls
    /// setAmplitudeValidRange(0, mediaState === ENABLED ? height - 20 : height), so the
    /// caller must set this whenever the audio layout changes; the default matches a
    /// layout with media information enabled.
    /// </summary>
    public byte MaximumAmplitude { get; set; } = MediaInformationAmplitude;

    /// <summary>
    /// Picks the wire range the original middleware would use for this layout: the
    /// media-information row reserves 20 of the 64 rows.
    /// </summary>
    public static byte ResolveMaximumAmplitude(bool mediaInformationEnabled) =>
        mediaInformationEnabled ? MediaInformationAmplitude : FullHeightAmplitude;

    private readonly WasapiAudioMeterAdapter _adapter;
    private byte[]? _last;

    internal WindowsOledAudioMeterSource() => _adapter = new WasapiAudioMeterAdapter();

    public async ValueTask StartAsync(CancellationToken cancellationToken)
    {
        _last = null;
        await _adapter.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    public ValueTask StopAsync() => _adapter.StopAsync();

    public byte[]? ReadChangedAmplitudes()
    {
        var frame = _adapter.ReadSample();
        var current = MapBandsToAmplitudes(frame.Bands, MaximumAmplitude);
        if (_last is not null && _last.AsSpan().SequenceEqual(current))
            return null;
        _last = current;
        return current;
    }

    public ValueTask DisposeAsync() => _adapter.DisposeAsync();

    internal static byte[] MapBandsToAmplitudes(
        ReadOnlySpan<float> bands,
        byte maximumAmplitude = FullHeightAmplitude)
    {
        if (bands.Length == 0)
            throw new ArgumentException("Audio bands are empty.", nameof(bands));
        if (maximumAmplitude == 0)
            throw new ArgumentOutOfRangeException(
                nameof(maximumAmplitude), maximumAmplitude,
                "The OLED audio meter range must be at least one row.");
        var result = new byte[32];
        for (var index = 0; index < result.Length; index++)
        {
            var position = index * (bands.Length - 1) / (double)(result.Length - 1);
            var lower = (int)Math.Floor(position);
            var upper = Math.Min(lower + 1, bands.Length - 1);
            var weight = position - lower;
            var value = bands[lower] * (1 - weight) + bands[upper] * weight;
            if (!double.IsFinite(value)) value = 0;
            var amplitude = Math.Round(Math.Clamp(value, 0, 1) * maximumAmplitude);
            result[index] = checked((byte)Math.Clamp(amplitude, 0, (double)maximumAmplitude));
        }
        return result;
    }
}
