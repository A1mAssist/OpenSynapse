using OpenSynapse.Core.Audio;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Audio;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lighting;

namespace OpenSynapse.App.Runtime;

internal sealed class HeadsetAudioRuntime(RazerHeadsetAudioConnection connection, Action<string>? diagnostic) : IAsyncDisposable
{
    internal static DeviceDescriptor CreateProfileDescriptor(RazerHeadsetAudioConnection connection) =>
        new($"1532:{connection.ProductId:X4}", connection.Name, 0x1532, connection.ProductId,
            DeviceAccessState.Available, DeviceCapabilityState.PendingValidation,
            connection.FeatureReportByteLength, 1, 2, "headset-audio", DeviceCategory.Headset);

    internal HeadsetLightingRuntime Lighting { get; } = new(connection, diagnostic);
    internal WindowsThxHeadsetController? ThxController { get; set; }
    internal WindowsThxHeadsetController GetThxController()
    {
        lock (_stopGate)
        {
            ObjectDisposedException.ThrowIf(_stop is not null, this);
            return ThxController ??= new(connection.ProductId, connection.ContainerId);
        }
    }

    internal async Task<bool> RecoverThxAsync(bool? desired, bool reset, CancellationToken token,
        Func<bool>? canApply = null, Action<ThxAudioStatus>? accept = null)
    {
        var controller = GetThxController();
        if (reset) await controller.ResetEndpointAsync();
        var live = await controller.ReadAsync(ThxAudioEndpoint.Headphones, token);
        token.ThrowIfCancellationRequested();
        if (canApply?.Invoke() == false) return false;
        ThxAudioStatus status;
        try
        {
            status = await HeadsetAudioProfileApplier.RecoverSpatialAsync(
                controller, connection, live, desired, diagnostic, token);
        }
        catch when (!token.IsCancellationRequested && live.State is not null)
        {
            accept?.Invoke(live);
            throw;
        }
        token.ThrowIfCancellationRequested();
        diagnostic?.Invoke($"thx recovery pid={connection.ProductId:X4} target={desired} before={live.State?.SpatialEnabled} after={status.State?.SpatialEnabled} error={status.Error}");
        accept?.Invoke(status);
        return status.Error is "ThxNativeMissing" or "ThxServiceMissing" ||
            status.IsAvailable && status.State is { } state && (desired is null || desired == state.SpatialEnabled);
    }

    private readonly object _stopGate = new();
    private Task? _stop;

    public ValueTask DisposeAsync()
    {
        lock (_stopGate) return new(_stop ??= StopAsync());
    }

    private async Task StopAsync()
    {
        try { await Lighting.DisposeAsync().ConfigureAwait(false); }
        finally
        {
            var controller = ThxController;
            ThxController = null;
            if (controller is not null) await controller.DisposeAsync().ConfigureAwait(false);
        }
    }
}
