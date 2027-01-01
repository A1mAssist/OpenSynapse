using System.Collections.ObjectModel;
using System.Diagnostics;
using Microsoft.UI.Dispatching;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Runtime;

internal sealed partial class StudioPlaybackSession : IAsyncDisposable
{

    private readonly IBladeLightingController? _lighting;
    private readonly Func<IReadOnlyList<DeviceDescriptor>> _devices;
    private readonly Func<IReadOnlyList<StudioDeviceOption>>? _matrixDevices;
    internal readonly StudioHidOutputRouter? _hidRouter;
    internal readonly StudioArgbOutputRouter? _argbRouter;
    internal readonly StudioHeadsetOutputRouter? _headsetRouter;
    internal readonly StudioChromaStandardOutputRouter? _chromaRouter;
    internal readonly StudioIotOutputRouter? _iotRouter;
    internal readonly StudioASRockOutputRouter? _asrockRouter;
    internal readonly StudioCoolingPadOutputRouter? _coolingPadRouter;
    internal readonly StudioInputSampler? _inputSampler;
    internal readonly StudioWorldRenderer _outputWorld;
    private readonly Func<IReadOnlyCollection<string>, Task>? _restoreAfterExternal;
    private readonly DispatcherQueue? _dispatcher;
    private readonly StudioDeviceVisualLoader _visualLoader = new();
    private readonly CancellationTokenSource _lifetime = new();
    internal readonly SemaphoreSlim _outputUpdateGate = new(1, 1);
    private CancellationTokenSource? _outputCancellation;
    private Task? _outputTask;
    internal StudioBladeFrameSourceV2? _source;
    internal StudioDeviceOption? _appliedBlade;
    private StudioProject _project = StudioProject.CreateDefault();
    private readonly Stopwatch _inputClock = new();
    private bool _outputWorldDirty = true;
    private bool _isBusy, _isApplied, _isPlaying, _applyingOutput;
    private int _disposed, _revision;
    internal event Action? Changed;
    internal event Action<string, StudioTriggerInput>? InputObserved;
    internal Action<string>? Log { get; set; }
    internal List<StudioDeviceOption> Devices { get; } = [];
    internal bool IsBusy { get => _isBusy; private set { _isBusy = value; NotifyChanged(); } }
    internal bool IsApplied { get => _isApplied; private set { _isApplied = value; NotifyChanged(); } }
    internal bool IsPlaying { get => _isPlaying; set { _isPlaying = value; NotifyChanged(); } }
    internal string StatusText { get; private set; } = string.Empty;
    internal StudioProfile? CurrentProfile => OutputSnapshot;
    internal StudioProfile? SelectedProfile => _project.SelectedProfile;
    internal StudioDeviceOption? OnboardBindingTarget { get; set; }
    internal static readonly StudioProjectStore Files = new(AppDataPaths.Combine("lighting-studio"));
    internal static bool HasAppliedProject => Files.HasPlayback;
    private static bool IsExpected(Exception error) => StudioErrors.IsExpected(error);
    private void NotifyChanged(string? unused = null)
    {
        if (_dispatcher is { HasThreadAccess: false }) _dispatcher.TryEnqueue(() => Changed?.Invoke());
        else Changed?.Invoke();
    }
    internal StudioPlaybackSession(
        IBladeLightingController? lighting,
        Func<IReadOnlyList<DeviceDescriptor>> devices,
        Func<IReadOnlyList<StudioDeviceOption>>? matrixDevices = null,
        StudioHidOutputRouter? hidRouter = null,
        StudioInputSampler? inputSampler = null,
        StudioArgbOutputRouter? argbRouter = null,
        StudioHeadsetOutputRouter? headsetRouter = null,
        StudioChromaStandardOutputRouter? chromaRouter = null,
        Func<IReadOnlyCollection<string>, Task>? restoreAfterExternal = null,
        StudioIotOutputRouter? iotRouter = null,
        StudioASRockOutputRouter? asrockRouter = null,
        Func<string, ushort, CancellationToken, Task<byte?>>? onboardProfileReader = null,
        StudioCoolingPadOutputRouter? coolingPadRouter = null)
    {
        _lighting = lighting;
        _devices = devices ?? throw new ArgumentNullException(nameof(devices));
        _matrixDevices = matrixDevices;
        _hidRouter = hidRouter;
        _argbRouter = argbRouter;
        _headsetRouter = headsetRouter;
        _chromaRouter = chromaRouter;
        _iotRouter = iotRouter;
        _asrockRouter = asrockRouter;
        _coolingPadRouter = coolingPadRouter;
        _inputSampler = inputSampler;
        _readOnboardProfileAsync = onboardProfileReader;
        _outputWorld = new StudioWorldRenderer(
            (rows, columns) => _inputSampler?.Sample(rows, columns) ?? default);
        _packOutputs = new(Devices, _outputWorld, _inputSampler,
            device => { EnsureWorld(output: true); return BuildLayersFor(device, output: true); },
            (output, interval, ct) => RunOutputRouteAsync(("pack", interval, output.PresentAsync), ct), PackOutputFailed);
        _restoreAfterExternal = restoreAfterExternal;
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        if (_hidRouter is not null)
        {
            _hidRouter.AttachWorld(_outputWorld);
            _hidRouter.RestoreTargetsAsync = restoreAfterExternal is null ? null : RestoreOwnedTargetsAsync;
            _hidRouter.WriteFailed += OnOutputWriteFailed;
            _hidRouter.RestoreFailed += OnHidRestoreFailed;
            _hidRouter.InputObserved += (id, input) => InputObserved?.Invoke(id, input);
        }
        if (_argbRouter is not null)
        {
            _argbRouter.AttachWorld(_outputWorld);
            _argbRouter.RestoreTargetsAsync = restoreAfterExternal is null ? null : RestoreOwnedTargetsAsync;
            _argbRouter.WriteFailed += OnOutputWriteFailed;
            _argbRouter.RestoreFailed += OnHidRestoreFailed;
        }
        if (_headsetRouter is not null)
        {
            _headsetRouter.AttachWorld(_outputWorld);
            _headsetRouter.RestoreTargetsAsync = restoreAfterExternal is null ? null : RestoreOwnedTargetsAsync;
            _headsetRouter.WriteFailed += OnOutputWriteFailed;
            _headsetRouter.RestoreFailed += OnHidRestoreFailed;
        }
        if (_chromaRouter is not null)
        {
            _chromaRouter.AttachWorld(_outputWorld);
            _chromaRouter.RestoreTargetsAsync = restoreAfterExternal is null ? null : RestoreOwnedTargetsAsync;
            _chromaRouter.WriteFailed += OnOutputWriteFailed;
            _chromaRouter.RestoreFailed += OnHidRestoreFailed;
        }
        if (_iotRouter is not null)
        {
            _iotRouter.AttachWorld(_outputWorld);
            _iotRouter.WriteFailed += OnOutputWriteFailed;
            _iotRouter.RestoreFailed += OnHidRestoreFailed;
        }
        if (_asrockRouter is not null)
        {
            _asrockRouter.AttachWorld(_outputWorld);
            _asrockRouter.RestoreTargetsAsync = restoreAfterExternal is null ? null : RestoreOwnedTargetsAsync;
            _asrockRouter.WriteFailed += OnOutputWriteFailed;
            _asrockRouter.RestoreFailed += OnHidRestoreFailed;
        }
        if (_coolingPadRouter is not null)
        {
            _coolingPadRouter.AttachWorld(_outputWorld);
            _coolingPadRouter.WriteFailed += OnOutputWriteFailed;
            _coolingPadRouter.RestoreFailed += OnHidRestoreFailed;
        }
        if (_lighting is not null) _lighting.RestoreFailed += OnHidRestoreFailed;


        RefreshDevices();
    }

    internal void RefreshDevices()
    {
        if (_disposed != 0) return;
        var options = _matrixDevices?.Invoke();
        Devices.Clear();
        if (options is { Count: > 0 }) Devices.AddRange(options);
        else foreach (var descriptor in _devices())
            if (StudioBladeDevices.Resolve(descriptor) is { } profile)
                Devices.Add(new(descriptor.Name, descriptor, descriptor.Id, descriptor.ProductId,
                    profile.Rows, profile.Columns, IsBlade: true, BladeFrameMode: profile.Mode));
        var live = Devices.Where(d => d.EffectiveInstanceId is not null).ToDictionary(d => d.EffectiveInstanceId!, StringComparer.OrdinalIgnoreCase);
        foreach (var id in _onboardSlotSnapshots.Keys.Where(id => !live.TryGetValue(id, out var d) || !d.IsOutputAvailable).ToArray())
            _onboardSlotSnapshots.Remove(id);
        _onboardDetachedDevices.RemoveWhere(id => !live.ContainsKey(id));
        _visuals.RemoveAll(v => !live.TryGetValue(v.InstanceId, out var d) || d.EditionId != v.EditionId || d.EffectiveProductId != v.ProductId);
        foreach (var device in Devices)
            if (!_visuals.Any(v => StudioLedSelection.SameInstance(v.InstanceId, device.EffectiveInstanceId)) && FallbackVisual(device) is { } fallback)
                _visuals.Add(fallback);
        ReconcileKeyboards(PlaybackProject);
        InvalidateWorld();
        UpdateOnboardProfileWatch();
        NotifyChanged();
    }

    internal async Task RefreshLayoutsAsync()
    {
        foreach (var device in Devices.ToArray())
        {
            if (_disposed != 0) return;
            if (device.IsSingleZone || device.PackPort is not null || device.Layout is not null) continue;
            if (_visuals.Any(v => v.InstanceId == device.EffectiveInstanceId && v.ProductId == device.EffectiveProductId &&
                v.EditionId == device.EditionId && v.UsesSvg)) continue;
            var visual = await _visualLoader.LoadOfflineVisualAsync(device.EffectiveProductId,
                device.EffectiveInstanceId ?? string.Empty, device.Name, _lifetime.Token, device.EditionId);
            if (_disposed != 0 || !Devices.Contains(device)) return;
            if (visual is null) continue;
            _visuals.RemoveAll(v => v.InstanceId == visual.InstanceId);
            _visuals.Add(visual);
            _hidRouter?.SetLayout(visual.InstanceId, visual.Layout);
            InvalidateWorld();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        var failures = new List<Exception>();
        void Cleanup(Action cleanup)
        {
            try { cleanup(); }
            catch (Exception error) { failures.Add(error); }
        }
        async ValueTask DisposePartAsync(IAsyncDisposable? resource)
        {
            if (resource is null) return;
            try { await resource.DisposeAsync(); }
            catch (Exception error) { failures.Add(error); }
        }
        Cleanup(_lifetime.Cancel);
        Cleanup(StopOnboardProfileWatch);
        await _outputLifecycleGate.WaitAsync();
        try
        {
            try { await StopOutputCoreAsync(preserveAppliedState: true, failures); }
            catch (Exception error) { failures.Add(error); }
            Cleanup(CancelMediaLoads);
            await DisposePartAsync(_inputSampler);
            await DisposePartAsync(_hidRouter);
            await DisposePartAsync(_argbRouter);
            await DisposePartAsync(_headsetRouter);
            await DisposePartAsync(_chromaRouter);
            await DisposePartAsync(_coolingPadRouter);
            await DisposePartAsync(_iotRouter);
            await DisposePartAsync(_asrockRouter);
            if (_lighting is not null) Cleanup(() => _lighting.RestoreFailed -= OnHidRestoreFailed);
            Cleanup(_visualLoader.Dispose);
        }
        finally { _outputLifecycleGate.Release(); Cleanup(_lifetime.Dispose); }
        if (failures.Count > 0) throw new AggregateException("Studio session shutdown failed.", failures);
    }
}
