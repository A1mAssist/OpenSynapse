using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// Implements the Monitor Stand Chroma button's firmware defaults on top of
/// the verified class-0x0F lighting channel. Brightness toggle never rewrites
/// the effect; cycling skips unsupported quick-effect ids and preserves the
/// last usable colour palette.
/// </summary>
internal sealed class RazerMonitorStandLightingActions : IDisposable
{
    // Official quick-effect order from both 0F59 and 0F5A, filtered to the
    // effects implemented by the shared class-0x0F service. AudioMeter, Fire
    // and Tidal are not accepted by that protocol and are intentionally absent.
    private static readonly RazerChromaEffect[] QuickEffects =
    [
        RazerChromaEffect.Breathing,
        RazerChromaEffect.Spectrum,
        RazerChromaEffect.Starlight,
        RazerChromaEffect.Static,
        RazerChromaEffect.Wave,
    ];

    private readonly IRazerHeadsetLightingService _lighting;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private byte[] _lastColors = [0, 255, 0];
    private byte _lastOnBrightness = 100;

    internal RazerMonitorStandLightingActions(IRazerHeadsetLightingService lighting)
    {
        _lighting = lighting ?? throw new ArgumentNullException(nameof(lighting));
    }

    internal byte LastOnBrightness => _lastOnBrightness;

    internal async Task BrightnessToggleAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await _lighting.ReadStateAsync(cancellationToken).ConfigureAwait(false);
            await ToggleBrightnessCoreAsync(state, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    internal async Task CycleQuickEffectAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await _lighting.ReadStateAsync(cancellationToken).ConfigureAwait(false);
            if (state.BrightnessPercent is null)
            {
                throw new InvalidOperationException("Monitor stand brightness could not be read.");
            }
            if (state.BrightnessPercent == 0)
            {
                // Vendor handler delegates to handleBrightnessToggle when off.
                await ToggleBrightnessCoreAsync(state, cancellationToken).ConfigureAwait(false);
                return;
            }
            RememberColors(state.Colors);
            var currentIndex = state.Effect is { } current
                ? Array.IndexOf(QuickEffects, current)
                : -1;
            var next = QuickEffects[(currentIndex + 1) % QuickEffects.Length];
            var nextColors = ColorsFor(next);
            try
            {
                await _lighting.SetEffectAsync(next, nextColors, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception updateException) when (IsExpected(updateException))
            {
                if (state.Effect is not { } previousEffect)
                {
                    throw;
                }
                try
                {
                    await _lighting
                        .SetEffectAsync(previousEffect, state.Colors.ToArray(), CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch (Exception restoreException) when (IsExpected(restoreException))
                {
                    throw new InvalidOperationException(
                        "Monitor stand effect update failed and the previous effect could not be restored.",
                        new AggregateException(updateException, restoreException));
                }
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ToggleBrightnessCoreAsync(
        RazerChromaStandardState state,
        CancellationToken cancellationToken)
    {
        if (state.BrightnessPercent is not { } current)
        {
            throw new InvalidOperationException("Monitor stand brightness could not be read.");
        }
        if (state.Colors.Count >= 3) RememberColors(state.Colors);
        if (current > 0) _lastOnBrightness = current;
        var restoreBrightness = _lastOnBrightness > 0 ? _lastOnBrightness : (byte)100;
        var target = current > 0 ? (byte)0 : restoreBrightness;
        if (target == current) return;
        try
        {
            await _lighting.SetBrightnessAsync(target, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception updateException) when (IsExpected(updateException))
        {
            try
            {
                await _lighting.SetBrightnessAsync(current, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception restoreException) when (IsExpected(restoreException))
            {
                throw new InvalidOperationException(
                    "Monitor stand brightness update failed and the previous brightness could not be restored.",
                    new AggregateException(updateException, restoreException));
            }
            throw;
        }
    }

    private void RememberColors(IReadOnlyList<byte> colors)
    {
        if (colors.Count >= 3 && colors.Count % 3 == 0)
        {
            _lastColors = colors.Take(6).ToArray();
        }
    }

    private byte[] ColorsFor(RazerChromaEffect effect) => effect switch
    {
        RazerChromaEffect.Static => _lastColors.Length >= 3 ? _lastColors[..3] : [0, 255, 0],
        RazerChromaEffect.Breathing => _lastColors.Length >= 6
            ? _lastColors[..6]
            : _lastColors.Length >= 3 ? _lastColors[..3] : [0, 255, 0],
        RazerChromaEffect.Starlight => _lastColors.Length >= 6
            ? _lastColors[..6]
            : _lastColors.Length >= 3 ? _lastColors[..3] : [0, 255, 0],
        _ => [],
    };

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or TimeoutException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or ArgumentException or OperationCanceledException;

    public void Dispose() => _gate.Dispose();
}
