using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lighting;
using Windows.UI;

namespace OpenSynapse.App.ViewModels;

public sealed record StudioEffectChoice(StudioEffectKind Kind, string Label);

public sealed record StudioBlendChoice(StudioBlendMode Mode, string Label);

public sealed record StudioColorChoice(string Label, string Hex, SolidColorBrush Brush);

/// <summary>
/// State and commands for the lighting studio page. Preview rendering is pulled
/// by the page timer; the hardware frame source renders the same layer list on
/// its own cadence with its own playback clocks.
/// </summary>
public sealed partial class LightingStudioViewModel : INotifyPropertyChanged, IDisposable
{
    private static readonly (string Label, string Hex)[] Palette =
    [
        ("LightingStudioColorRazerGreen", "#44D62C"),
        ("LightingStudioColorCyan", "#00D4D4"),
        ("LightingStudioColorBlue", "#0066FF"),
        ("LightingStudioColorPurple", "#8A2BE2"),
        ("LightingStudioColorRed", "#FF2B2B"),
        ("LightingStudioColorOrange", "#FF7A00"),
        ("LightingStudioColorYellow", "#FFD400"),
        ("LightingStudioColorWhite", "#FFFFFF"),
    ];

    private readonly OpenSynapse.App.Runtime.StudioPlaybackSession _playback;
    private readonly bool _ownsPlayback;
    private readonly Func<IReadOnlyList<DeviceDescriptor>> _devices;
    private readonly Func<IReadOnlyList<StudioDeviceOption>>? _matrixDevices;
    private readonly StudioInputSampler? _inputSampler;
    private readonly StudioWorldRenderer _world;
    private readonly DispatcherQueue? _dispatcher;
    private readonly Dictionary<StudioEffectParams, string?> _loadedMedia = new(ReferenceEqualityComparer.Instance);
    private SemaphoreSlim _outputUpdateGate => _playback._outputUpdateGate;
    private SemaphoreSlim _outputLifecycleGate => _playback._outputLifecycleGate;
    private StudioHidOutputRouter? _hidRouter => _playback._hidRouter;
    private StudioBladeFrameSourceV2? _source => _playback._source;
    private StudioDeviceOption? _appliedBlade => _playback._appliedBlade;
    private StudioWorldRenderer _outputWorld => _playback._outputWorld;
    private bool _isBusy => _playback.IsBusy;
    private StudioProject _project;
    private StudioHistory? _history;
    private StudioLayerItem? _selectedLayer;
    private bool _syncing;
    private StudioDeviceOption? _selectedDevice;
    private readonly StudioDeviceVisualLoader _visualLoader = new();

    private StudioDeviceVisual? _deviceVisual;
    private CancellationTokenSource? _visualCancellation;
    private CancellationTokenSource? _visualsCancellation;
    private string _statusText = AppStrings.Text("LightingStudioStatusHint");

    private bool _worldDirty = true;
    private (StudioLayerRender Layer, double Seconds)[] _previewLayers = [];

    private int _disposed;
    private CancellationTokenSource? _importCancellation;

    internal void RefreshLocalization()
    {
        LoadLocalizedChoices();
        foreach (var card in SceneCards) card.RefreshLocalization();
        OnPropertyChanged(nameof(EditButtonText));
        OnPropertyChanged(nameof(EffectChoices));
        OnPropertyChanged(nameof(BlendChoices));
        OnPropertyChanged(nameof(ColorChoices));
        OnPropertyChanged(nameof(SelectedEffectChoice));
        OnPropertyChanged(nameof(SelectedBlendChoice));
        foreach (var row in LayerRows)
        {
            row.Layer.NotifyEffectChanged();
        }
        OnPropertyChanged(nameof(OnboardSlotChoices));
        NotifyOnboardBindingChanged();
        RefreshRegionChoices();
        StatusText = AppStrings.Text("LightingStudioStatusHint");
    }

    private void LoadLocalizedChoices()
    {
        EffectChoices =
        [
            new(StudioEffectKind.Solid, AppStrings.Text("LightingStudioEffectSolid")),
            new(StudioEffectKind.Breathing, AppStrings.Text("LightingStudioEffectBreathing")),
            new(StudioEffectKind.Spectrum, AppStrings.Text("LightingStudioEffectSpectrum")),
            new(StudioEffectKind.Wave, AppStrings.Text("LightingStudioEffectWave")),
            new(StudioEffectKind.Gradient, AppStrings.Text("LightingStudioEffectGradient")),
            new(StudioEffectKind.Fire, AppStrings.Text("LightingStudioEffectFire")),
            new(StudioEffectKind.Reactive, AppStrings.Text("LightingStudioEffectReactive")),
            new(StudioEffectKind.Ripple, AppStrings.Text("LightingStudioEffectRipple")),
            new(StudioEffectKind.Starlight, AppStrings.Text("LightingStudioEffectStarlight")),
            new(StudioEffectKind.Ambient, AppStrings.Text("LightingStudioEffectAmbient")),
            new(StudioEffectKind.Audio, AppStrings.Text("LightingStudioEffectAudio")),
            new(StudioEffectKind.Wheel, AppStrings.Text("LightingStudioEffectWheel")),
            new(StudioEffectKind.ChromaGenerate, AppStrings.Text("LightingStudioEffectGenerate")),
            new(StudioEffectKind.ChromaFile, AppStrings.Text("LightingStudioEffectChromaFile")),
            new(StudioEffectKind.Tidal, AppStrings.Text("LightingStudioEffectTidal")),
            new(StudioEffectKind.Radiate, AppStrings.Text("LightingStudioEffectRadiate")),
            new(StudioEffectKind.Preset, AppStrings.Text("LightingStudioEffectPreset")),
        ];
        BlendChoices =
        [
            new(StudioBlendMode.Normal, AppStrings.Text("LightingStudioBlendNormal")),
            new(StudioBlendMode.Add, AppStrings.Text("LightingStudioBlendAdd")),
            new(StudioBlendMode.Multiply, AppStrings.Text("LightingStudioBlendMultiply")),
            new(StudioBlendMode.Screen, AppStrings.Text("LightingStudioBlendScreen")),
        ];
        ColorChoices = Palette
            .Select(item => new StudioColorChoice(
                AppStrings.Text(item.Label),
                item.Hex,
                new SolidColorBrush(ParseColor(item.Hex))))
            .ToArray();
        RebuildOnboardSlotChoices();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public event EventHandler? DocumentChanged;

    /// <summary>Layer list mirror; kept in sync with the selected profile.</summary>
    public ObservableCollection<StudioLayerItem> Layers { get; } = new();

    /// <summary>Active profile, used by the canvas for device placement.</summary>
    public StudioProfile? Profile => _project.SelectedProfile;

    internal ProfileStudioLighting? CaptureProfileLighting() => CurrentProfile is { } profile
        ? ProfileStudioLighting.Capture(profile)
        : null;

    public ObservableCollection<StudioDeviceOption> Devices { get; } = new();

    public IReadOnlyList<StudioEffectChoice> EffectChoices { get; private set; } = [];

    public IReadOnlyList<StudioBlendChoice> BlendChoices { get; private set; } = [];

    public IReadOnlyList<StudioColorChoice> ColorChoices { get; private set; } = [];

    public string DocumentName
    {
        get => _project.Name;
        set
        {
            if (_project.Name == value) return;
            _project.Name = value;
            QueueEditorSave();
            OnPropertyChanged();
        }
    }

    public StudioLayerItem? SelectedLayer
    {
        get => _selectedLayer;
        set
        {
            if (ReferenceEquals(_selectedLayer, value)) return;
            _selectedLayer = value;
            // Keep the region target with the layer; clearing it made a layer with
            // regions show "whole layer" after switching away and back.
            _selectedRegion = value?.Regions.FirstOrDefault();
            RefreshRegionChoices();
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedEffectChoice));
            _ = EnsureMediaSamplerAsync();
            OnPropertyChanged(nameof(SelectedBlendChoice));
            OnPropertyChanged(nameof(SelectedParams));
            OnPropertyChanged(nameof(SpeedMinimum));
            OnPropertyChanged(nameof(SpeedMaximum));
            OnPropertyChanged(nameof(CanRemoveLayer));
        }
    }

    /// <summary>Convenience accessor for the inspector; a selected region wins over its layer.</summary>
    public StudioEffectParams? SelectedParams => _selectedRegion?.Params ?? _selectedLayer?.Params;

    public double SpeedMinimum => SpeedRange?.Minimum ?? 0.1;

    public double SpeedMaximum => SpeedRange?.Maximum ?? 5;

    private StudioParameterRange? SpeedRange =>
        SelectedParams is { } parameters &&
        StudioEffectCatalog.Get(parameters.Effect).Ranges.TryGetValue(StudioParameterField.Speed, out var range)
            ? range
            : null;

    public StudioDeviceOption? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (_disposed != 0 || ReferenceEquals(_selectedDevice, value)) return;
            var reloadVisual = value?.HasSameIdentity(_selectedDevice) != true || value?.PackPort != _selectedDevice?.PackPort ||
                value?.EditionId != _selectedDevice?.EditionId || value?.Name != _selectedDevice?.Name;
            _selectedDevice = value;
            OnPropertyChanged();
            NotifyOnboardBindingChanged();
            OnPropertyChanged(nameof(CanApply));
            OnPropertyChanged(nameof(PreviewRows));
            OnPropertyChanged(nameof(PreviewColumns));
            OnPropertyChanged(nameof(NoPixelOutputVisibility));
            // Focus changes the inspector and preview, not the live lighting scene.
            DocumentChanged?.Invoke(this, EventArgs.Empty);
            if (reloadVisual) _ = LoadVisualAsync(value);
        }
    }

    /// <summary>Canvas geometry for the selected device, or null while it loads.</summary>
    public StudioDeviceVisual? DeviceVisual => _deviceVisual;

    public StudioEffectChoice? SelectedEffectChoice
    {
        get => EffectChoices.FirstOrDefault(choice =>
            choice.Kind == (SelectedParams?.Effect ?? StudioEffectKind.Solid));
        set
        {
            if (SelectedParams is not { } parameters || value is null || parameters.Effect == value.Kind) return;
            var previous = parameters.Effect;
            parameters.Effect = value.Kind;
            _selectedLayer?.NotifyEffectChanged();
            ApplyEffectDefaults(parameters, previous);
            _selectedLayer?.NotifyColorChanged();

            OnPropertyChanged();
            OnPropertyChanged(nameof(SpeedMinimum));
            OnPropertyChanged(nameof(SpeedMaximum));
            NotifyDocumentChanged();
            if (IsApplied) TriggerAppliedEffect();
        }
    }

    public StudioBlendChoice? SelectedBlendChoice
    {
        get => BlendChoices.FirstOrDefault(choice =>
            choice.Mode == (_selectedLayer?.Blend ?? StudioBlendMode.Normal));
        set
        {
            if (_selectedLayer is null || value is null || _selectedLayer.Blend == value.Mode) return;
            _selectedLayer.Blend = value.Mode;
            OnPropertyChanged();
            NotifyDocumentChanged();
        }
    }

    public string StatusText
    {
        get => _documents.Notice is { Length: > 0 } notice ? $"{_statusText} · {notice}" : _statusText;
        private set
        {
            if (_statusText == value) return;
            _statusText = value;
            OnPropertyChanged();
        }
    }

    public bool IsBusy => _playback.IsBusy;
    public bool IsApplied => _playback.IsApplied;
    public bool IsPlaying { get => _playback.IsPlaying; private set => _playback.IsPlaying = value; }

    public bool CanRemoveLayer => _selectedLayer is not null;

    public int PreviewRows => SelectedPreviewSize().Rows;

    public int PreviewColumns => SelectedPreviewSize().Columns;

    private (int Rows, int Columns) SelectedPreviewSize() =>
        SelectedDevice is { } device
            ? FrameSize(device)
            : (BladeLightingLayout.LogicalRows, BladeLightingLayout.LogicalColumns);

    public StudioRgb[] RenderPreview(TimeSpan elapsed)
    {
        EnsureWorld();
        var (rows, columns) = SelectedPreviewSize();
        if (SelectedDevice is not { } selected || !ScopeIncludes(PendingScope, selected))
            return new StudioRgb[rows * columns];
        _previewSeconds = Math.Max(0, elapsed.TotalSeconds);
        if (UsesWorld(selected.EffectiveInstanceId) &&
            _world.RenderDeviceFrames(elapsed).TryGetValue(selected.EffectiveInstanceId!, out var worldFrame))
            return worldFrame.Frame;
        return RenderDevicePreview(selected, rows, columns);
    }

    private StudioRgb[] RenderDevicePreview(StudioDeviceOption device, int rows, int columns)
    {
        var layers = BuildLayersFor(device.EffectiveProductId, device.EffectiveInstanceId, rows, columns, RoleFor(device));
        if (layers.Length == 0) return new StudioRgb[rows * columns];

        // Only the UI preview uses this scratch buffer; returned pixels and hardware frames are independent.
        if (_previewLayers.Length != layers.Length) _previewLayers = new (StudioLayerRender, double)[layers.Length];
        var usesKeys = false;
        for (var index = 0; index < layers.Length; index++)
        {
            var layer = layers[index];
            var state = GetPreviewClock(device.EffectiveInstanceId, layer.Id)
                .Sample(_previewSeconds, layer.Params, rows, columns);
            _previewLayers[index] = (layer with { Opacity = state.Running ? layer.Opacity : 0 }, state.LocalSeconds);
            usesKeys |= layer.Params.Effect is StudioEffectKind.Reactive or StudioEffectKind.Ripple or StudioEffectKind.Preset;
        }

        var input = SamplePreviewInput(rows, columns);
        if (usesKeys) input = input with { Keys = PreviewKeysFor(device, rows, columns).Snapshot() };
        return StudioCompositor.RenderTimedLayers(_previewLayers, rows, columns, input);
    }

    public void AddLayer()
    {
        var profile = _project.SelectedProfile;
        if (profile is null) return;
        var index = Layers.Count;
        var color = StudioRgb.FromHex(Palette[index % Palette.Length].Hex);
        var layer = StudioLayerItem.CreateLayer(
            AppStrings.FormatText("LightingStudioLayerName", index + 1),
            StudioEffectKind.Solid);
        layer.Params.Primary = color;
        profile.Items.Insert(0, layer);
        _history?.Capture();
        SyncLayersFromProfile();
        RebuildLayerRows();
        SelectedLayer = layer;
        SelectedLayerRow = LayerRows.FirstOrDefault(row => row.Layer == layer);
        StatusText = AppStrings.FormatText("LightingStudioStatusLayerAdded", layer.Title);
        NotifyDocumentChanged();
    }

    public void RemoveLayer()
    {
        if (_selectedLayer is null || _project.SelectedProfile is not { } profile) return;
        var next = profile.RemoveItem(_selectedLayer);
        SyncLayersFromProfile();
        // SyncLayersFromProfile suppresses OnLayersChanged, so the removal needs its own undo point.
        _history?.Capture();
        RebuildLayerRows();
        SelectedLayer = next;
        SelectedLayerRow = next is null ? null : LayerRows.FirstOrDefault(row => row.Layer == next);
        StatusText = AppStrings.Text("LightingStudioStatusLayerRemoved");
        NotifyDocumentChanged();
    }

    /// <summary>Moves the selected layer toward the top of the stack.</summary>
    public void MoveLayerUp() => MoveSelected(-1);

    /// <summary>Moves the selected layer toward the bottom of the stack.</summary>
    public void MoveLayerDown() => MoveSelected(1);

    /// <summary>Drops regions so the layer covers every LED of the device.</summary>
    public void ClearRegions()
    {
        if (_selectedLayer is null) return;
        _selectedLayer.Regions.Clear();
        _selectedRegion = null;
        RefreshRegionChoices();
        StatusText = AppStrings.Text("LightingStudioStatusRegionCleared");
        NotifyDocumentChanged();
    }

    /// <summary>Starts one-shot OnPress/OnSelectedKeys effects for the preview clock.</summary>
    public void TriggerPreviewEffect(double nowSeconds)
    {
        if (SelectedParams is not { } parameters || _selectedLayer is not { } layer) return;
        if (parameters.PlaybackStart is not (StudioPlaybackStart.OnPress or StudioPlaybackStart.OnSelectedKeys)) return;
        foreach (var device in Devices)
            GetPreviewClock(device.EffectiveInstanceId, layer.Id).Trigger(Math.Max(0, nowSeconds));
    }

    private void TriggerAppliedEffect()
    {
        if (SelectedParams is not { } parameters ||
            parameters.PlaybackStart is not (StudioPlaybackStart.OnPress or StudioPlaybackStart.OnSelectedKeys))
        {
            return;
        }

        _source?.TriggerPlayback(new StudioTriggerInput(0, 0), _inputClock.Elapsed.TotalSeconds);
        if (_hidRouter is null) return;
        foreach (var target in _hidRouter.GetTargets())
        {
            _hidRouter.TriggerPlayback(
                target.InstanceId,
                new StudioTriggerInput(0, 0),
                _outputWorld.OutputElapsed.TotalSeconds);
        }
    }

    public void SetPrimaryColor(string hex)
    {
        if (SelectedParams is not { } parameters) return;
        parameters.Primary = StudioRgb.FromHex(hex);
        _selectedLayer?.NotifyColorChanged();
        NotifyDocumentChanged();
    }

    public void SetSecondaryColor(string hex)
    {
        if (SelectedParams is not { } parameters) return;
        parameters.Secondary = StudioRgb.FromHex(hex);
        _selectedLayer?.NotifyColorChanged();
        NotifyDocumentChanged();
    }

    /// <summary>Called by the inspector for bindings that do not raise layer notifications.</summary>
    // Regions own their params after creation; later layer edits stay on the layer.
    public void NotifyEdited(bool captureHistory = true)
    {
        _selectedLayer?.NotifyColorChanged();
        if (captureHistory) _history?.Capture();
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        NotifyDocumentChanged();
    }

    /// <summary>Commits the current edit as one undo step after the gesture settles.</summary>
    public void CommitHistory()
    {
        _history?.Capture();
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    private bool HasAvailableOutput(StudioOutputScope scope) => Devices.Any(device =>
        device.IsOutputAvailable && !device.HasNoPixelOutput && ScopeIncludes(scope, device));

    private Task ApplyOutputCoreAsync(StudioOutputScope? scope, StudioProject? requested = null)
    {
        var snapshot = requested ?? StudioProjectCodec.Deserialize(
            StudioProjectCodec.SerializePlayback(_project, scope ?? PendingScope, _activeScene));
        _playback.UseManualSnapshot(snapshot);
        return _playback.ApplyOutputCoreAsync(scope);
    }

    /// <summary>Imports a Chroma file and reconciles its devices against this machine.</summary>
    public async Task<StudioImportResult?> ImportChromaAsync(string path)
    {
        var connected = ConnectedMatches();
        return await ImportAsync(() => StudioChromaFileService.Import(path, connected), result =>
        {
            ApplyProject(result.Project);
            QueueEditorSave();
            StatusText = result.Issues.Count == 0
                ? AppStrings.FormatText("LightingStudioStatusImported", path)
                : AppStrings.FormatText("LightingStudioStatusImportedIssues", path, result.Issues.Count);
        });
    }

    private async Task<T?> ImportAsync<T>(Func<T> read, Action<T> publish) where T : class
    {
        CancelVisualLoad(ref _importCancellation);
        using var cancellation = _importCancellation = new CancellationTokenSource();
        var project = _project;
        var profile = project.SelectedProfile;
        var revision = _documents.Revision;
        try
        {
            var result = await Task.Run(read, cancellation.Token);
            if (!ImportIsCurrent(project, profile, revision, cancellation)) return null;
            publish(result);
            return result;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return null; }
        catch (Exception exception) when (IsExpected(exception))
        {
            if (!ImportIsCurrent(project, profile, revision, cancellation)) return null;
            StatusText = AppStrings.FormatText("LightingStudioStatusLoadFailed", exception.Message);
            return null;
        }
        finally { if (ReferenceEquals(_importCancellation, cancellation)) _importCancellation = null; }
    }

    public void ExportChroma(string path, IReadOnlyCollection<string>? profileIds = null)
    {
        EnsurePlacementIdentity();
        try
        {
            StudioChromaFileService.Export(_project, path, profileIds);
            StatusText = AppStrings.FormatText("LightingStudioStatusExported", path);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            StatusText = AppStrings.FormatText("LightingStudioStatusSaveFailed", exception.Message);
        }
    }

    public void NewDocument()
    {
        var project = StudioProject.CreateDefault();
        LocalizeDefaultProject(project);
        ApplyProject(project);
        QueueEditorSave();
        StatusText = AppStrings.Text("LightingStudioStatusNew");
    }

    private void ApplyProject(StudioProject project, bool resetHistory = true)
    {
        ArgumentNullException.ThrowIfNull(project);
        _importCancellation?.Cancel();
        DetachProfile(_project.SelectedProfile);
        _project = project;

        ResetScene();
        ClearPendingOnboardApply();
        _previewKeys.Clear();
        _hiddenWorldKeys.Clear();
        InvalidateWorld();
        if (resetHistory)
        {
            _previewClocks.Clear();
            // A new document may reuse layer IDs. Drop the old world preview's clocks and effect state.
            _world.Update(null);
        }
        _selectedRegion = null;
        AttachProfile(_project.SelectedProfile);
        SyncLayersFromProfile();
        RebuildLayerRows();
        SelectedLayer = Layers.FirstOrDefault();
        SelectedLayerRow = LayerRows.FirstOrDefault();
        RefreshRegionChoices();
        if (resetHistory)
        {
            _history = new StudioHistory(_project);
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
        }

        OnPropertyChanged(nameof(DocumentName));
        OnPropertyChanged(nameof(Profile));
        OnPropertyChanged(nameof(Profiles));
        OnPropertyChanged(nameof(SelectedProfile));
        OnPropertyChanged(nameof(CanRemoveProfile));
        NotifyOnboardBindingChanged();
        NotifyDocumentChanged(edited: !resetHistory);
        UpdateOnboardProfileWatch();
    }

    private void AttachProfile(StudioProfile? profile)
    {
        if (profile is null) return;
        profile.PropertyChanged += OnProfilePropertyChanged;
    }

    private void DetachProfile(StudioProfile? profile)
    {
        if (profile is null) return;
        profile.PropertyChanged -= OnProfilePropertyChanged;
    }

    private void OnProfilePropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(StudioProfile.Title)) return;
        QueueEditorSave();
        CommitHistory();
    }

    private bool ImportIsCurrent(StudioProject project, StudioProfile? profile, int revision, CancellationTokenSource cancellation) =>
        _disposed == 0 && !cancellation.IsCancellationRequested &&
        ReferenceEquals(project, _project) && ReferenceEquals(profile, _project.SelectedProfile) &&
        revision == _documents.Revision;

    private void SyncLayersFromProfile()
    {
        _syncing = true;
        try
        {
            Layers.Clear();
            if (_project.SelectedProfile is { } profile)
            {
                foreach (var item in profile.Items) Layers.Add(item);
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private void SyncProfileFromLayers()
    {
        if (_project.SelectedProfile is not { } profile) return;
        profile.Items.Clear();
        foreach (var item in Layers) profile.Items.Add(item);
    }

    private static void LocalizeDefaultProject(StudioProject project)
    {
        project.Name = AppStrings.Text("LightingStudioUntitled");
        if (project.SelectedProfile?.Items.FirstOrDefault() is { } background)
        {
            background.Title = AppStrings.Text("LightingStudioBackgroundLayer");
        }
    }

    private static Color ParseColor(string hex)
    {
        var color = StudioRgb.FromHex(hex);
        return Color.FromArgb(255, color.R, color.G, color.B);
    }

    private void OnLayersChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (_syncing) return;
        if (args.OldItems is not null)
        {
            foreach (StudioLayerItem layer in args.OldItems) layer.PropertyChanged -= OnLayerPropertyChanged;
        }

        if (args.NewItems is not null)
        {
            foreach (StudioLayerItem layer in args.NewItems) layer.PropertyChanged += OnLayerPropertyChanged;
        }

        _history?.Capture();
        OnPropertyChanged(nameof(CanRemoveLayer));
        NotifyDocumentChanged();
    }

    private void OnLayerPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        // The color and effect forwarders are raised by the view-model's own
        // edit path, which already calls NotifyDocumentChanged once.
        if (args.PropertyName is nameof(StudioLayerItem.PrimaryColor)
            or nameof(StudioLayerItem.SecondaryColor)
            or nameof(StudioLayerItem.Effect))
        {
            return;
        }

        if (args.PropertyName is nameof(StudioLayerItem.Opacity) or nameof(StudioLayerItem.Title)) CommitHistory();
        NotifyDocumentChanged();
    }

    private void NotifyDocumentChanged(bool edited = true)
    {
        if (edited) QueueEditorSave();
        InvalidateWorld();
        PrunePreviewClocks();
        _ = EnsureMediaSamplerAsync();

        _ = EnsureInputAsync();
        NotifyOutputScope();
        DocumentChanged?.Invoke(this, EventArgs.Empty);
    }

    internal static bool IsExpected(Exception exception) =>
        OpenSynapse.App.Runtime.StudioErrors.IsExpected(exception);

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
