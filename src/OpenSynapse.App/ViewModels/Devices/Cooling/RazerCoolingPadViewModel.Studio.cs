using Microsoft.UI.Dispatching;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

/// <summary>Lighting Studio target and single colour output for the cooling pad's light strip.</summary>
public sealed partial class RazerCoolingPadViewModel
{
    internal const string StudioInstanceId = "coolingpad:1532:0F43";
    private const byte StudioStaticEffectId = 0x01;
    private StudioCoolingPadOutputRouter? _studioRouter;
    private DispatcherQueue? _studioDispatcher;

    internal bool HasStudioLighting => _service is not null && _hasLighting;
    internal bool IsStudioOwned => _service is { } service && _studioRouter?.Owns(service) == true;

    /// <summary>Changes when the pad joins or leaves the Studio device list.</summary>
    internal string StudioSignature => _service is { } service && _hasLighting
        ? $"{StudioInstanceId}:{service.DevicePath}:{service.ProductId:X4}"
        : string.Empty;

    internal StudioDeviceOption CreateStudioOption() => new(
        Name, null, StudioInstanceId, RazerCoolingPadProtocol.ProductId, 1, 1,
        IsSingleZone: true, Category: "coolingpad");

    internal StudioCoolingPadOutputRouter CreateStudioRouter(
        Func<int, int, StudioEffectInput>? inputProvider = null)
    {
        _studioDispatcher = DispatcherQueue.GetForCurrentThread();
        return _studioRouter = new StudioCoolingPadOutputRouter(
            GetStudioTargets,
            CaptureStudioBaselineAsync,
            RestoreStudioBaselineAsync,
            WriteStudioColorAsync,
            inputProvider) { OwnershipChanged = ReportStudioOwnership };
    }

    private IReadOnlyList<RazerCoolingPadStudioTarget> GetStudioTargets() =>
        Volatile.Read(ref _service) is { LightingRetired: false } service && _hasLighting
            ? [new RazerCoolingPadStudioTarget(StudioInstanceId, service, Name)]
            : [];

    private async Task<RazerCoolingPadStudioBaseline> CaptureStudioBaselineAsync(
        RazerCoolingPadStudioTarget target,
        CancellationToken cancellationToken)
    {
        var state = await target.Service.ReadLightingAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Cooling pad lighting is unavailable.");
        return new RazerCoolingPadStudioBaseline(
            state.BrightnessPercent, state.EffectId, state.Flags, state.Rate, state.Colors.ToArray());
    }

    private async Task WriteStudioColorAsync(
        RazerCoolingPadStudioTarget target,
        RazerCoolingPadStudioBaseline baseline,
        RazerRgb color,
        CancellationToken cancellationToken)
    {
        var state = await target.Service.SetLightingAsync(
            baseline.BrightnessPercent,
            StudioStaticEffectId,
            0,
            0,
            [color.Red, color.Green, color.Blue],
            cancellationToken).ConfigureAwait(false);
        PublishStudioLightingState(target.Service, state);
    }

    private async Task RestoreStudioBaselineAsync(
        RazerCoolingPadStudioTarget target,
        RazerCoolingPadStudioBaseline baseline,
        CancellationToken cancellationToken)
    {
        var state = await target.Service.SetLightingAsync(
            baseline.BrightnessPercent,
            baseline.EffectId,
            baseline.Flags,
            baseline.Rate,
            baseline.Colors.ToArray(),
            cancellationToken).ConfigureAwait(false);
        PublishStudioLightingState(target.Service, state);
    }

    private void ReportStudioOwnership()
    {
        void Report()
        {
            if (_studioRouter is { IsDisposed: true }) _studioRouter = null;
            if (_disposed) return;
            OnPropertyChanged(nameof(CanSelectLighting));
            OnPropertyChanged(nameof(CanApplyLighting));
        }
        if (_studioDispatcher is { } dispatcher && !dispatcher.HasThreadAccess)
            dispatcher.TryEnqueue(Report);
        else
            Report();
    }

    private void PublishStudioLightingState(
        RazerCoolingPadService service, RazerCoolingPadLightingState state)
    {
        void Apply()
        {
            if (_disposed || !ReferenceEquals(_service, service)) return;
            ApplyLightingState(state);
        }
        if (_studioDispatcher is { } dispatcher && !dispatcher.HasThreadAccess)
            dispatcher.TryEnqueue(Apply);
        else
            Apply();
    }
}
