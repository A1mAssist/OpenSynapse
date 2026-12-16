using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Input;

/// <summary>
/// Host-side actions verified in the Layla (0566) bundle. The Pod never exposes
/// OLED commands; lighting brightness is the Chroma brightness of attached devices,
/// and the audio assignment cycles Windows playback endpoints in the bundle's order.
/// </summary>
public sealed class RazerLaylaHostActions
{
    public const int CycleUp = -1;
    public const int CycleDown = 1;

    private readonly SemaphoreSlim _brightnessGate = new(1, 1);
    private readonly Action<string>? _diagnostic;
    private int _lastNonZeroBrightness = 100;

    public RazerLaylaHostActions(Action<string>? diagnostic = null) =>
        _diagnostic = diagnostic;

    public Task CycleSoundDeviceAsync(int direction, CancellationToken token)
    {
        if (direction is not (CycleUp or CycleDown))
            throw new ArgumentOutOfRangeException(nameof(direction));
        return Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            WindowsCoreAudioMuteEventSource.CyclePlaybackDevice(direction);
        }, token);
    }

    public async Task GlobalBrightnessAsync(RazerLaylaAction action, CancellationToken token)
    {
        if (action is not (RazerLaylaAction.GlobalBrightnessUp or
            RazerLaylaAction.GlobalBrightnessDown or RazerLaylaAction.GlobalBrightnessToggle))
            throw new ArgumentOutOfRangeException(nameof(action));
        if (LightingHardwareControlPolicy.IsDisabled)
            throw new InvalidOperationException(
                "Lighting hardware control is disabled in Settings.");

        await _brightnessGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var connections = await RazerChromaStandardService
                .FindAllAsync(_diagnostic, token).ConfigureAwait(false);
            var targets = new List<(RazerChromaStandardService Service, byte Previous)>();
            foreach (var connection in connections)
            {
                if (connection.ProductId == 0x0566 ||
                    connection.Channel == RazerChromaChannel.None)
                    continue;
                var service = new RazerChromaStandardService(
                    new RazerFeatureTransport(),
                    connection.DevicePath,
                    TimeSpan.FromMilliseconds(20),
                    _diagnostic,
                    connection.Channel,
                    connection.ProductId);
                try
                {
                    var state = await service.ReadStateAsync(token).ConfigureAwait(false);
                    if (state.BrightnessPercent is { } previous)
                        targets.Add((service, previous));
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    _diagnostic?.Invoke(
                        $"Layla brightness skipped {connection.ProductId:X4}: {exception.Message}");
                }
            }

            if (targets.Count == 0)
                throw new InvalidOperationException(
                    "No connected Chroma lighting device supports global brightness.");

            var current = targets[0].Previous;
            if (current > 0) _lastNonZeroBrightness = current;
            var target = action switch
            {
                RazerLaylaAction.GlobalBrightnessUp => Math.Min(100, current + 1),
                RazerLaylaAction.GlobalBrightnessDown => Math.Max(0, current - 1),
                RazerLaylaAction.GlobalBrightnessToggle => current > 0 ? 0 : _lastNonZeroBrightness,
                _ => current,
            };
            if (target > 0) _lastNonZeroBrightness = target;

            var applied = new List<(RazerChromaStandardService Service, byte Previous)>();
            try
            {
                foreach (var item in targets)
                {
                    if (item.Previous == target) continue;
                    await item.Service.SetBrightnessAsync((byte)target, token).ConfigureAwait(false);
                    applied.Add(item);
                }
            }
            catch
            {
                foreach (var item in applied.AsEnumerable().Reverse())
                {
                    try
                    {
                        await item.Service.SetBrightnessAsync(
                            item.Previous, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception exception) when (IsExpected(exception))
                    {
                        _diagnostic?.Invoke(
                            $"Layla global brightness restore failed: {exception.Message}");
                    }
                }
                throw;
            }
        }
        finally
        {
            _brightnessGate.Release();
        }
    }

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or TimeoutException or UnauthorizedAccessException or
            ArgumentException or System.ComponentModel.Win32Exception;
}
