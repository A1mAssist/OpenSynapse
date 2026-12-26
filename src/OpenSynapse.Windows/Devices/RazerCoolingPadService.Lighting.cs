using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerCoolingPadService
{
    private static bool LightingHardwareControlDisabled =>
        OpenSynapse.Core.Storage.LightingHardwareControlPolicy.IsDisabled;

    private RazerCoolingPadLightingState? _lightingState;
    internal RazerCoolingPadLightingState? LightingState => _lightingState;

    // A rediscovered HID path can already refer to a different pad. Revoke queued
    // strip requests, including compensation, without revoking fan or button cleanup.
    private readonly CancellationTokenSource _lightingLifetime = new();
    internal bool LightingRetired => _lightingLifetime.IsCancellationRequested;
    internal void RetireLighting() => _lightingLifetime.Cancel();

    public async Task<RazerCoolingPadLightingState?> ReadLightingAsync(
        CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlDisabled)
        {
            return null;
        }

        try
        {
            // Only the capability list is stable for a connection. Physical buttons can change the values.
            if (_lightingState is not { } previous)
            {
                var regions = RazerCoolingPadProtocol.ParseLightingRegions(await QueryAsync(
                    RazerCoolingPadProtocol.CreateGetLightingRegionsRequest(), "read lighting regions",
                    cancellationToken).ConfigureAwait(false));
                var region = regions.FirstOrDefault(item => item.RegionId != 0).RegionId;
                if (region == 0) return null;
                var ids = RazerCoolingPadProtocol.ParseLightingEffectIds(await QueryAsync(
                    RazerCoolingPadProtocol.CreateGetLightingEffectsRequest(region), "read lighting effects",
                    cancellationToken).ConfigureAwait(false), region);
                return _lightingState = await ReadLightingValuesAsync(region, ids, cancellationToken).ConfigureAwait(false);
            }
            return _lightingState = await ReadLightingValuesAsync(previous.RegionId, previous.EffectIds, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"cooling pad lighting unavailable: {exception.Message}");
            // An established region is still supported after a transient failure. Let the
            // caller report the failed read instead of treating it as a missing feature.
            if (_lightingState is not null && exception is not NotSupportedException) throw;
            _lightingState = null;
            return null;
        }
    }

    private async Task<RazerCoolingPadLightingState> ReadLightingValuesAsync(
        byte region, IReadOnlyList<byte> ids, CancellationToken token)
    {
        var brightness = RazerCoolingPadProtocol.ParseLightingBrightness(await QueryAsync(
            RazerCoolingPadProtocol.CreateGetLightingBrightnessRequest(region), "read lighting brightness", token)
            .ConfigureAwait(false), region);
        var effect = RazerCoolingPadProtocol.ParseLightingEffect(await QueryAsync(
            RazerCoolingPadProtocol.CreateGetLightingEffectRequest(region), "read lighting effect", token)
            .ConfigureAwait(false), region);
        return new(region, brightness, effect.EffectId, effect.Flags, effect.Rate, effect.Colors, ids);
    }

    public async Task<RazerCoolingPadLightingState> SetLightingAsync(
        int brightnessPercent,
        byte effectId,
        byte flags,
        byte rate,
        IReadOnlyList<byte> colors,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(colors);
        if (LightingHardwareControlDisabled)
        {
            return _lightingState ?? new RazerCoolingPadLightingState(
                0, brightnessPercent, effectId, flags, rate, colors.ToArray(), []);
        }

        if (colors.Count % 3 != 0)
        {
            throw new ArgumentException("RGB colors must be triples.", nameof(colors));
        }

        var previous = _lightingState ?? await ReadLightingAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Cooling pad lighting is unavailable.");
        var region = previous.RegionId;
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (previous.BrightnessPercent != brightnessPercent)
                await QueryAsync(RazerCoolingPadProtocol.CreateSetLightingBrightnessRequest(region, brightnessPercent),
                    "set lighting brightness", cancellationToken).ConfigureAwait(false);
            await QueryAsync(
                RazerCoolingPadProtocol.CreateSetLightingEffectRequest(
                    region, effectId, flags, rate, colors.ToArray()),
                $"set lighting effect={effectId} flags={flags} rate={rate} region={region}",
                cancellationToken).ConfigureAwait(false);

            var actual = await ReadLightingValuesAsync(region, previous.EffectIds, cancellationToken).ConfigureAwait(false);
            if (actual.BrightnessPercent == brightnessPercent && actual.EffectId == effectId &&
                actual.Flags == flags && actual.Rate == rate && actual.Colors.SequenceEqual(colors))
                return _lightingState = actual;

            throw new InvalidOperationException(
                $"Cooling pad lighting readback mismatch: effect={actual.EffectId} flags={actual.Flags} rate={actual.Rate} brightness={actual.BrightnessPercent}.");
        }
        catch (Exception exception) when (IsExpected(exception) || exception is TimeoutException or OperationCanceledException)
        {
            if (LightingRetired) throw;
            try
            {
                await QueryAsync(
                    RazerCoolingPadProtocol.CreateSetLightingBrightnessRequest(
                        region, previous.BrightnessPercent),
                    "restore lighting brightness",
                    CancellationToken.None).ConfigureAwait(false);
                await QueryAsync(
                    RazerCoolingPadProtocol.CreateSetLightingEffectRequest(
                        region, previous.EffectId, previous.Flags, previous.Rate, previous.Colors.ToArray()),
                    "restore lighting effect",
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception restoreException) when (IsExpected(restoreException) || restoreException is TimeoutException)
            {
                _lightingState = null;
                _diagnostic?.Invoke($"cooling pad lighting restore failed: {restoreException.Message}");
            }

            if (exception is OperationCanceledException) throw;
            throw new InvalidOperationException($"Cooling pad lighting update failed: {exception.Message}", exception);
        }
    }
}
