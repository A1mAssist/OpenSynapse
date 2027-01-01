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
        StudioCoolingPadOutputRouter? coolingPadRouter = null,
        OpenSynapse.App.Runtime.StudioPlaybackSession? playbackSession = null)
    {
        _ownsPlayback = playbackSession is null;
        _playback = playbackSession ?? new(lighting, devices, matrixDevices, hidRouter, inputSampler,
            argbRouter, headsetRouter, chromaRouter, restoreAfterExternal, iotRouter, asrockRouter,
            onboardProfileReader, coolingPadRouter);
        _devices = devices ?? throw new ArgumentNullException(nameof(devices));
        _matrixDevices = matrixDevices;
        _inputSampler = _playback._inputSampler;
        _readOnboardProfileAsync = onboardProfileReader;
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        _documents = new StudioDocumentSession(_dispatcher, () => OnPropertyChanged(nameof(StatusText)));
        _world = new StudioWorldRenderer(SamplePreviewInput);
        _playback.Changed += OnPlaybackChanged;
        _playback.InputObserved += OnHidInputObserved;
        _playback.OnboardFollowed += OnPlaybackFollowed;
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
