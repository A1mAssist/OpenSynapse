using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// Request builders and decoders for the Blade 16 2023 standard lighting reports.
///
/// This generation is a single-zone, whole-keyboard surface: brightness has its own
/// report and effects carry no per-key matrix. The stored effect RGB is not readable,
/// so no color readback is offered and only firmware-rendered effects are admitted.
///
/// Every report is prefixed with the store (0x01) and keyboard region (0x05) selector.
/// </summary>
public static class BladeLighting2023Protocol
{
    private static readonly byte Store = BladeWire.Selectors["store"].Byte(), KeyboardRegion = BladeWire.Selectors["keyboard"].Byte();
    public static readonly byte VcLedRegion = BladeWire.Selectors["vcLed"].Byte();
    private static readonly OpenSynapse.Core.DevicePacks.HidFeatureCommand
        BrightnessGet = BladeWire.Chroma(CapabilityIds.KeyboardBrightnessGet),
        BrightnessSet = BladeWire.Chroma(CapabilityIds.KeyboardBrightnessSet),
        EffectGet = BladeWire.Chroma(CapabilityIds.KeyboardEffectGet),
        EffectSet = BladeWire.Chroma(CapabilityIds.KeyboardEffectSet);
    private static readonly byte SelectorDataSize = BrightnessGet.Size;

    /// <summary>
    /// The Wave report carries a fixed rightward direction byte this model cannot change,
    /// which is why the direction control stays hidden for this generation.
    /// </summary>
    // The middleware maps WAVE_DIRECTION.RIGHT to 2 and leaves 1 for the default
    // (leftward) direction.
    private static readonly byte WaveDirectionRightward = BladeWire.Selectors["waveRight"].Byte();

    /// <summary>Raw brightness is a single byte; every value in the byte range is admitted.</summary>
    public const int BrightnessMaximum = 255;

    public const byte EffectOff = 0x00;
    public const byte EffectStatic = 0x01;
    public const byte EffectBreathing = 0x02;
    public const byte EffectSpectrum = 0x03;
    public const byte EffectWave = 0x04;

    public static byte[] CreateGetBrightnessRequest() =>
        RazerFeatureReport.CreateRequest(BladeWire.Lighting, BrightnessGet,
            [Store, KeyboardRegion, 0x00]);

    public static byte[] CreateSetBrightnessRequest(byte brightness) =>
        RazerFeatureReport.CreateRequest(BladeWire.Lighting, BrightnessSet,
            [Store, KeyboardRegion, brightness]);

    /// <summary>
    /// Blade 18's vapour-chamber LED is brightness region 38. The bundle reads it
    /// with profile 0 and writes it with profile 1; both use the same 03:83/03:03 frame.
    /// </summary>
    public static byte[] CreateGetVcLedRequest() =>
        RazerFeatureReport.CreateRequest(BladeWire.Lighting, BrightnessGet,
            [0x00, VcLedRegion, 0x00]);

    public static byte[] CreateSetVcLedRequest(bool enabled) =>
        RazerFeatureReport.CreateRequest(BladeWire.Lighting, BrightnessSet,
            // The middleware sends the raw state byte (1 on, 0 off), not a
            // brightness level: setVcLedState(1, enabled, 38).
            [Store, VcLedRegion, enabled ? (byte)0x01 : (byte)0x00]);

    public static bool ParseVcLed(ReadOnlySpan<byte> response)
    {
        var request = CreateGetVcLedRequest();
        if (!RazerFeatureReport.IsSuccessfulResponse(
                request, response, SelectorDataSize, allowRemainingPacketsMismatch: true))
        {
            throw new InvalidOperationException("Blade VC LED returned an invalid feature report.");
        }

        var arguments = response[RazerFeatureReport.ArgumentsOffset..];
        if (arguments[0] != 0x00 || arguments[1] != VcLedRegion)
        {
            throw new InvalidOperationException("Blade returned an unexpected VC LED selector.");
        }

        return arguments[2] != 0;
    }

    public static byte[] CreateGetEffectRequest() =>
        RazerFeatureReport.CreateRequest(BladeWire.Lighting, EffectGet,
            [Store, KeyboardRegion, 0x00]);

    /// <summary>
    /// Every admitted effect is stored under the same selector, so the effect byte and its
    /// effect-specific trailing parameters are supplied together.
    /// </summary>
    public static byte[] CreateSetEffectRequest(byte effect, ReadOnlySpan<byte> parameters)
    {
        // The middleware's 0F:02 effect frame is
        // [profile, region, effect, flags, rate, colorCount, colors...]. Simple
        // effects still carry the three trailing control bytes as zero.
        if (parameters.Length > EffectSet.Size - SelectorDataSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(parameters),
                "Blade effects have room for flags, rate and color count.");
        }

        var payload = new byte[EffectSet.Size];
        payload[0] = Store;
        payload[1] = KeyboardRegion;
        payload[2] = effect;
        parameters.CopyTo(payload.AsSpan(SelectorDataSize));
        return RazerFeatureReport.CreateRequest(BladeWire.Lighting, EffectSet,
            payload);
    }

    public static byte[] CreateOffRequest() =>
        CreateSetEffectRequest(EffectOff, ReadOnlySpan<byte>.Empty);

    public static byte[] CreateBreathingRequest() =>
        CreateSetEffectRequest(EffectBreathing, ReadOnlySpan<byte>.Empty);

    public static byte[] CreateSpectrumRequest() =>
        CreateSetEffectRequest(EffectSpectrum, ReadOnlySpan<byte>.Empty);

    public static byte[] CreateWaveRequest() =>
        CreateSetEffectRequest(EffectWave, [WaveDirectionRightward]);

    public static byte ParseBrightness(ReadOnlySpan<byte> response)
    {
        var arguments = ReadSelector(
            response,
            CreateGetBrightnessRequest(),
            "keyboard brightness");
        return arguments[2];
    }

    /// <summary>
    /// Decodes the stored effect. Trailing parameter bytes are effect specific and are
    /// deliberately not interpreted: this model does not admit a color readback.
    /// </summary>
    public static BladeLighting2023Effect ParseEffect(ReadOnlySpan<byte> response)
    {
        var arguments = ReadSelector(response, CreateGetEffectRequest(), "keyboard effect");
        return arguments[2] switch
        {
            EffectOff => BladeLighting2023Effect.Off,
            EffectStatic => BladeLighting2023Effect.Static,
            EffectBreathing => BladeLighting2023Effect.Breathing,
            EffectSpectrum => BladeLighting2023Effect.Spectrum,
            EffectWave => BladeLighting2023Effect.Wave,
            var value => throw new InvalidOperationException(
                $"Blade returned an unsupported keyboard effect: 0x{value:X2}."),
        };
    }

    private static ReadOnlySpan<byte> ReadSelector(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request,
        string feature)
    {
        if (!RazerFeatureReport.IsSuccessfulResponse(
                request, response, SelectorDataSize, allowRemainingPacketsMismatch: true))
        {
            throw new InvalidOperationException(
                $"Blade {feature} returned an invalid or out-of-order feature report.");
        }

        var arguments = response[RazerFeatureReport.ArgumentsOffset..];
        if (arguments[0] != Store || arguments[1] != KeyboardRegion)
        {
            throw new InvalidOperationException(
                $"Blade returned an unexpected {feature} selector.");
        }

        return arguments;
    }
}
