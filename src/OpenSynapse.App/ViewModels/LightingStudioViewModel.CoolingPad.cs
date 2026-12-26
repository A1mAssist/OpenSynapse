using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.Lighting;

namespace OpenSynapse.App.ViewModels;

/// <summary>Routes the studio stack to the cooling pad's single colour light strip.</summary>
public sealed partial class LightingStudioViewModel
{
    private readonly StudioCoolingPadOutputRouter? _coolingPadRouter;

    /// <summary>
    /// Sleep, a wireless idle timeout or a display power change lets the firmware
    /// forget the frame it was showing. Dropping each router's dedup and latch
    /// state makes the next pump tick re-arm the effect and rewrite the current
    /// frame instead of leaving the device dark.
    /// </summary>
    internal Task InvalidateOutputStateAsync()
    {
        // Flags only: this runs on the UI thread while the pump may hold a router
        // gate and be waiting on the UI thread.
        _hidRouter?.InvalidateOutputState();
        _argbRouter?.InvalidateOutputState();
        _headsetRouter?.InvalidateOutputState();
        _chromaRouter?.InvalidateOutputState();
        _coolingPadRouter?.InvalidateOutputState();
        _iotRouter?.InvalidateOutputState();
        _asrockRouter?.InvalidateOutputState();
        return Task.CompletedTask;
    }

    private async Task ApplyCoolingPadAsync(List<string> applied)
    {
        if (_coolingPadRouter is null || !await _coolingPadRouter.RefreshAsync().ConfigureAwait(true)) return;
        var targets = _coolingPadRouter.GetTargets();
        if (targets.Count == 0) return;
        RefreshCoolingPadSnapshots(targets);
        StartOutputPump();
        applied.AddRange(targets.Select(target => target.DisplayName).Distinct(StringComparer.OrdinalIgnoreCase));
    }

    private void RefreshCoolingPadSnapshots(IReadOnlyList<RazerCoolingPadStudioTarget> targets)
    {
        if (_coolingPadRouter is null) return;
        EnsureWorld(output: true);
        var snapshots = new Dictionary<string, StudioLayerRender[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in targets)
        {
            var device = Devices.FirstOrDefault(item =>
                StudioLedSelection.SameInstance(item.EffectiveInstanceId, target.InstanceId));
            snapshots[target.InstanceId] = device is not null
                ? BuildLayersFor(device, output: true)
                : BuildLayersFor(
                    target.ProductId, target.InstanceId, 1, 1,
                    StudioSceneRole.SingleZone, output: true);
        }

        _coolingPadRouter.Update(target =>
            snapshots.TryGetValue(target.InstanceId, out var layers) ? layers : []);
    }
}
