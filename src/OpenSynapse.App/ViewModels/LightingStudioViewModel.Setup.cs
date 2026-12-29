using Microsoft.UI.Dispatching;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.Lighting;

namespace OpenSynapse.App.ViewModels;

public sealed partial class LightingStudioViewModel
{
    internal LightingStudioViewModel(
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
        _world = new StudioWorldRenderer(SamplePreviewInput);
        _outputWorld = new StudioWorldRenderer(
            (rows, columns) => _inputSampler?.Sample(rows, columns) ?? default);
        _packOutputs = new(Devices, _outputWorld, _inputSampler,
            device => { EnsureWorld(output: true); return BuildLayersFor(device, output: true); },
            (output, interval, ct) => RunOutputRouteAsync(("pack", interval, output.PresentAsync), ct), PackOutputFailed);
        _restoreAfterExternal = restoreAfterExternal;
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        _documents = new StudioDocumentSession(_dispatcher, () => OnPropertyChanged(nameof(StatusText)));
        if (_hidRouter is not null)
        {
            _hidRouter.AttachWorld(_outputWorld);
            _hidRouter.RestoreTargetsAsync = restoreAfterExternal is null ? null : RestoreOwnedTargetsAsync;
            _hidRouter.WriteFailed += OnOutputWriteFailed;
            _hidRouter.RestoreFailed += OnHidRestoreFailed;
            _hidRouter.InputObserved += OnHidInputObserved;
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

        _project = StudioProject.CreateDefault();
        LocalizeDefaultProject(_project);
        _history = new StudioHistory(_project);
        Layers.CollectionChanged += OnLayersChanged;
        LoadLocalizedChoices();
        LoadSceneCards();

        AttachProfile(_project.SelectedProfile);
        SyncLayersFromProfile();
        _selectedLayer = Layers.FirstOrDefault();
        EnsureLayerRows();
        RefreshRegionChoices();
        // Live capture starts when the page becomes visible or output is applied.
        _ = EnsureMediaSamplerAsync();
    }
}
