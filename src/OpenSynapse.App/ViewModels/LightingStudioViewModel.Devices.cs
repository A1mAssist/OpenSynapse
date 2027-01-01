using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.Lighting;

namespace OpenSynapse.App.ViewModels;

/// <summary>Device list, per-device matrix dimensions, and canvas visuals.</summary>
public sealed partial class LightingStudioViewModel
{
    public ObservableCollection<StudioDeviceVisual> DeviceVisuals { get; } = new();
    private CancellationTokenSource? _imagesCancellation;

    public Visibility NoPixelOutputVisibility =>
        _selectedDevice?.HasNoPixelOutput == true ? Visibility.Visible : Visibility.Collapsed;
    public void RefreshDevices()
    {
        if (_disposed != 0) return;
        InvalidateWorld();
        var previous = _selectedDevice?.EffectiveInstanceId;
        Devices.Clear();
        var matrixDevices = _matrixDevices?.Invoke();
        if (matrixDevices is { Count: > 0 })
        {
            foreach (var device in matrixDevices) Devices.Add(device);
        }
        else
        {
            foreach (var descriptor in _devices())
            {
                if (StudioBladeDevices.Resolve(descriptor) is not { } profile) continue;
                Devices.Add(new StudioDeviceOption(
                    descriptor.Name,
                    descriptor,
                    descriptor.Id,
                    descriptor.ProductId,
                    profile.Rows,
                    profile.Columns,
                    IsBlade: true,
                    BladeFrameMode: profile.Mode));
            }
        }

        if (Devices.Count == 0)
        {
            Devices.Add(new StudioDeviceOption(AppStrings.Text("LightingStudioNoDevice"), null));
        }

        var live = new Dictionary<string, StudioDeviceOption>(StringComparer.OrdinalIgnoreCase);
        foreach (var option in Devices)
        {
            if (option.EffectiveInstanceId is { } instanceId)
            {
                live[instanceId] = option;
            }
        }
        ReconcileKeyboards(_project);
        if (_replay is not null) ReconcileKeyboards(_replay);
        foreach (var instanceId in _onboardSlotSnapshots.Keys
                     .Where(id => !live.TryGetValue(id, out var d) || !d.IsOutputAvailable).ToArray())
        {
            _onboardSlotSnapshots.Remove(instanceId);
        }
        _onboardDetachedDevices.RemoveWhere(id => !live.ContainsKey(id));
        for (var index = DeviceVisuals.Count - 1; index >= 0; index--)
        {
            var visual = DeviceVisuals[index];
            if (!live.TryGetValue(visual.InstanceId, out var option) ||
                option.EffectiveProductId != visual.ProductId || option.EditionId != visual.EditionId || option.Name != visual.Name ||
                option.PackPort is not null && option.Layout != visual.Layout)
            {
                _hidRouter?.SetLayout(visual.InstanceId, null);
                DeviceVisuals.RemoveAt(index);
            }
        }

        SelectedDevice = Devices.FirstOrDefault(option =>
            string.Equals(option.EffectiveInstanceId, previous, StringComparison.OrdinalIgnoreCase)) ?? Devices[0];
        foreach (var id in _previewKeys.Keys.Where(id => !live.ContainsKey(id)).ToArray())
            _previewKeys.Remove(id);
        foreach (var key in _hiddenWorldKeys.Keys.Where(key => !live.ContainsKey(key.InstanceId)).ToArray())
            _hiddenWorldKeys.Remove(key);
        PrunePreviewClocks();

        OnPropertyChanged(nameof(CanApply));
        NotifyOutputScope();
        OnPropertyChanged(nameof(PreviewRows));
        OnPropertyChanged(nameof(PreviewColumns));
        OnPropertyChanged(nameof(DeviceVisuals));
        OnPropertyChanged(nameof(DeviceSummary));
        NotifyOnboardBindingChanged();
        UpdateOnboardProfileWatch();
        _ = LoadAllVisualsAsync();
        if (_previewActive) _ = LoadDeviceImagesAsync();
        _ = EnsureInputAsync();
        RefreshWorldSources();
        _ = RetryPendingRestoresAsync();
        if (IsApplied)
        {
            RefreshHidSnapshots();
            if (_argbRouter is not null) RefreshArgbSnapshots(_argbRouter.GetTargets());
            if (_headsetRouter is not null) _headsetRouter.Update(BuildHeadsetLayers);
            if (_chromaRouter is not null) RefreshChromaSnapshots(_chromaRouter.GetTargets());
            if (_coolingPadRouter is not null) RefreshCoolingPadSnapshots(_coolingPadRouter.GetTargets());
            if (_iotRouter is not null) RefreshIotSnapshots(_iotRouter.GetTargets());
            if (_asrockRouter is not null) RefreshAsRockSnapshots(_asrockRouter.GetTargets());
            if (_activeScene is not null)
            {
                StatusText = AppStrings.FormatText(
                    "LightingStudioStatusSceneResync", AppStrings.Text(_activeScene.NameKey));
            }
        }
    }

    private async Task LoadAllVisualsAsync()
    {
        if (_disposed != 0) return;
#if OPENSYNAPSE_PRIVATE_QA
        if (OfflineVisuals)
        {
            foreach (var device in Devices)
                if (FallbackVisual(device) is { } visual) AddVisual(visual);
            return;
        }
#endif
        CancelVisualLoad(ref _visualsCancellation);
        var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        _visualsCancellation = cancellation;
        var devices = Devices.ToArray();
        // Every device is editable before the first device's offline or network work starts.
        foreach (var device in devices)
            if (!DeviceVisuals.Any(visual => StudioLedSelection.SameInstance(visual.InstanceId, device.EffectiveInstanceId)) &&
                FallbackVisual(device) is { } grid) AddVisual(grid);
        foreach (var device in devices)
        {
            if (cancellation.IsCancellationRequested) return;
            if (device.EffectiveProductId == 0) continue;
            var instanceId = device.EffectiveInstanceId ?? string.Empty;
            // A plain grid is only a placeholder; a cancelled batch must not leave the
            // device stuck on it, so only a real manifest visual ends the retry.
            if (DeviceVisuals.Any(visual =>
                string.Equals(visual.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase) &&
                visual.EditionId == device.EditionId && visual.UsesSvg)) continue;
            if ((device.IsArgb || device.PackPort is not null) && device.Layout is not null)
                continue;

            // A device that cannot address LEDs must not borrow a per-key manifest:
            // one cell is the only promise the canvas can keep.
            if (device.IsSingleZone && device.EffectiveInstanceId != RazerCoolingPadViewModel.StudioInstanceId) continue;

            try
            {
                var packaged = await LoadPackagedVisualAsync(device, cancellation.Token);
                if (!IsCurrentVisualRequest(device, cancellation)) return;
                if (packaged is not null) AddVisual(packaged);
                if (device.IsSingleZone) continue;
                var visual = await _visualLoader.LoadAsync(
                    device.EffectiveProductId, instanceId, device.Name, cancellation.Token, device.EditionId);
                if (!IsCurrentVisualRequest(device, cancellation)) return;
                if ((visual ?? packaged ?? FallbackVisual(device)) is { } fallback) AddVisual(fallback);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception exception) when (IsExpected(exception))
            {
            }
        }
    }

    private bool IsCurrentVisualRequest(StudioDeviceOption device, CancellationTokenSource cancellation) =>
        _disposed == 0 && !cancellation.IsCancellationRequested && Devices.Contains(device);

    private async Task<StudioDeviceVisual?> LoadPackagedVisualAsync(StudioDeviceOption device, CancellationToken token)
    {
        var visual = await _visualLoader.LoadOfflineVisualAsync(device.EffectiveProductId,
            device.EffectiveInstanceId ?? string.Empty, device.Name, token, device.EditionId);
        return device.EffectiveInstanceId == RazerCoolingPadViewModel.StudioInstanceId
            ? await Task.Run(() => StudioDeviceVisualBuilder.BuildCoolingPadStrip(visual), token)
            : visual;
    }

    private void AddVisual(StudioDeviceVisual visual)
    {
        var existing = DeviceVisuals.FirstOrDefault(item =>
            StudioLedSelection.SameInstance(item.InstanceId, visual.InstanceId));
        if (ReferenceEquals(existing, visual)) return;
        if (existing is null) DeviceVisuals.Add(visual);
        else DeviceVisuals[DeviceVisuals.IndexOf(existing)] = visual;
        InvalidateWorld();
        _hidRouter?.SetLayout(visual.InstanceId, visual.Layout);
        if (IsApplied && _hidRouter is not null) RefreshHidSnapshots();
        RefreshWorldSources();
        if (string.Equals(visual.InstanceId, _selectedDevice?.EffectiveInstanceId,
                StringComparison.OrdinalIgnoreCase))
        {
            ShowSelectedVisual(visual);
            OnPropertyChanged(nameof(PreviewRows));
            OnPropertyChanged(nameof(PreviewColumns));
        }

        OnPropertyChanged(nameof(DeviceVisuals));
    }

    /// <summary>Turns the selected device 90° on the canvas; the placement is what the project stores.</summary>
    /// <param name="x">Current canvas position; defaults would move an unplaced device.</param>
    public void RotateSelectedDevice(double x, double y)
    {
        if (_project.SelectedProfile is not { } profile) return;
        var instanceId = _selectedDevice?.EffectiveInstanceId;
        if (string.IsNullOrEmpty(instanceId)) return;
        var placement = profile.Devices.FirstOrDefault(item =>
            StudioLedSelection.SameInstance(item.InstanceId, instanceId));
        if (placement is null)
        {
            placement = NewPlacement(instanceId, x, y);
            profile.Devices.Add(placement);
        }
        else if (!placement.HasPosition)
        {
            placement.X = x;
            placement.Y = y;
        }

        placement.Rotation = (placement.Rotation + 90) % 360;
        _history?.Capture();
        OnPropertyChanged(nameof(Profile));
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        NotifyDocumentChanged();
    }

    /// <summary>Fills old placements that were saved before device identity was stored.</summary>
    private void EnsurePlacementIdentity()
    {
        foreach (var profile in _project.Profiles)
        foreach (var placement in profile.Devices)
        {
            var option = Devices.FirstOrDefault(device =>
                StudioLedSelection.SameInstance(device.EffectiveInstanceId, placement.InstanceId));
            if (option is not null)
            {
                if (placement.ProductId == 0) placement.ProductId = option.EffectiveProductId;
                if (string.IsNullOrWhiteSpace(placement.Category)) placement.Category = option.Category;
                if (string.IsNullOrWhiteSpace(placement.ProductName)) placement.ProductName = option.Name;
            }

            var visual = DeviceVisuals.FirstOrDefault(item =>
                StudioLedSelection.SameInstance(item.InstanceId, placement.InstanceId));
            if (visual is { UsesSvg: true })
            {
                if (placement.Width <= 0 && visual.Width > 0) placement.Width = visual.Width;
                if (placement.Height <= 0 && visual.Height > 0) placement.Height = visual.Height;
            }

            if (string.IsNullOrWhiteSpace(placement.LedRefJson) && visual?.Layout is { } layout)
            {
                placement.LedRefJson = StudioLedRefJson.Serialize(layout);
                if (string.IsNullOrWhiteSpace(placement.LedsJson)) placement.LedsJson = placement.LedRefJson;
            }
        }
    }

    private StudioDevicePlacement NewPlacement(string instanceId, double x = 5000, double y = 5000)
    {
        var option = Devices.FirstOrDefault(device =>
            StudioLedSelection.SameInstance(device.EffectiveInstanceId, instanceId));
        return new StudioDevicePlacement
        {
            InstanceId = instanceId,
            X = x,
            Y = y,
            ProductId = option?.EffectiveProductId ?? 0,
            Category = option?.Category,
            ProductName = option?.Name,
        };
    }

    private StudioDeviceVisual? FallbackVisual(StudioDeviceOption option)
    {
        if (option.EffectiveProductId == 0 || option.Rows <= 0 || option.Columns <= 0) return null;
        if (option.IsArgb && option.Layout is { } argb)
            return StudioDeviceVisualBuilder.BuildGrid(option.EffectiveProductId,
                option.EffectiveInstanceId ?? string.Empty, option.Name, argb) with { EditionId = option.EditionId };
        if (option.PackPort is { } pack)
            return StudioDeviceVisualBuilder.BuildGrid(option.EffectiveProductId, pack.Id, option.Name, pack.Definition.Layout);
        if (option.IsSingleZone && option.EffectiveInstanceId == RazerCoolingPadViewModel.StudioInstanceId)
        {
            var strip = DeviceVisuals.FirstOrDefault(v => v.InstanceId == option.EffectiveInstanceId && v.UsesSvg &&
                v.ProductId == option.EffectiveProductId && v.EditionId == option.EditionId && v.Name == option.Name);
            if (strip is not null) return strip;
        }

        var leds = new List<StudioLedMap>(option.Rows * option.Columns);
        for (var row = 0; row < option.Rows; row++)
        {
            for (var column = 0; column < option.Columns; column++)
            {
                leds.Add(new StudioLedMap(row, column, row, column));
            }
        }

        var layout = StudioLedLayout.Create(
            option.Rows, option.Columns, option.Rows, option.Columns, leds);
        return StudioDeviceVisualBuilder.BuildGrid(
            option.EffectiveProductId,
            option.EffectiveInstanceId ?? string.Empty,
            option.Name,
            layout) with { EditionId = option.EditionId };
    }

    private StudioLedLayout? FindLayout(string? instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId)) return null;
        var layout = DeviceVisuals.FirstOrDefault(visual =>
            string.Equals(visual.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase))?.Layout;
        return layout is { Leds.Count: > 0 } ? layout : null;
    }

    private static (int Rows, int Columns) MatrixSize(
        StudioLedLayout? layout,
        int fallbackRows,
        int fallbackColumns) =>
        layout is { MatrixRows: > 0, MatrixColumns: > 0 }
            ? (layout.MatrixRows, layout.MatrixColumns)
            : (fallbackRows, fallbackColumns);

    private (int Rows, int Columns) MatrixSize(StudioDeviceOption device) =>
        MatrixSize(FindLayout(device.EffectiveInstanceId), device.Rows, device.Columns);

    private (int Rows, int Columns) FrameSize(StudioDeviceOption device) =>
        device.IsBlade ? (device.Rows, device.Columns) : MatrixSize(device);

    private async Task LoadVisualAsync(StudioDeviceOption? option)
    {
        if (_disposed != 0) return;
        CancelVisualLoad(ref _visualCancellation);
        if (option is null || option.EffectiveProductId == 0)
        {
            ShowSelectedVisual(null);
            return;
        }

        // A canvas press must not reinsert its own host or cancel the drag by rebuilding the canvas.
        // LoadAllVisualsAsync still upgrades placeholders in place as manifests arrive.
        var current = DeviceVisuals.FirstOrDefault(visual =>
            visual.ProductId == option.EffectiveProductId && visual.EditionId == option.EditionId &&
            StudioLedSelection.SameInstance(visual.InstanceId, option.EffectiveInstanceId));
        if (current is not null)
        {
            ShowSelectedVisual(current);
            if (_statusText == AppStrings.Text("LightingStudioStatusLoadingLayout"))
                StatusText = AppStrings.Text("LightingStudioStatusHint");
            return;
        }

        if ((option.IsArgb || option.PackPort is not null) && option.Layout is { } layout)
        {
            SetDeviceVisual(StudioDeviceVisualBuilder.BuildGrid(
                option.EffectiveProductId,
                option.EffectiveInstanceId ?? string.Empty,
                option.Name,
                layout));
            StatusText = AppStrings.Text("LightingStudioStatusHint");
            return;
        }

        if (option.IsSingleZone
#if OPENSYNAPSE_PRIVATE_QA
            || OfflineVisuals
#endif
            )
        {
            SetDeviceVisual(FallbackVisual(option));
            StatusText = AppStrings.Text("LightingStudioStatusHint");
            return;
        }

        var placeholder = FallbackVisual(option);
        if (placeholder is not null)
        {
            // Paint the editable grid before unpacking or parsing any artwork.
            SetDeviceVisual(placeholder);
        }

        // The network/manifest path is bounded below; do not leave the page on a loading
        // status if the request hangs or the CDN is unreachable.
        var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        _visualCancellation = cancellation;
        StatusText = AppStrings.Text("LightingStudioStatusLoadingLayout");
        try
        {
            var offline = await LoadPackagedVisualAsync(option, cancellation.Token);
            if (!ReferenceEquals(_visualCancellation, cancellation) || !IsCurrentVisualRequest(option, cancellation)) return;
            if (offline is not null)
            {
                placeholder = offline;
                SetDeviceVisual(offline);
                StatusText = AppStrings.Text("LightingStudioStatusHint");
            }
            var visual = await _visualLoader.LoadAsync(
                    option.EffectiveProductId,
                    option.EffectiveInstanceId ?? string.Empty,
                    option.Name,
                    cancellation.Token, option.EditionId);
            if (ReferenceEquals(_visualCancellation, cancellation) && IsCurrentVisualRequest(option, cancellation))
            {
                SetDeviceVisual(visual ?? placeholder);
                StatusText = AppStrings.Text("LightingStudioStatusHint");
            }
        }
        catch (OperationCanceledException)
        {
            if (_disposed == 0 && ReferenceEquals(_visualCancellation, cancellation) && Devices.Contains(option))
            {
                SetDeviceVisual(placeholder);
                StatusText = AppStrings.Text("LightingStudioStatusLayoutFallback");
            }
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            if (!ReferenceEquals(_visualCancellation, cancellation) || !IsCurrentVisualRequest(option, cancellation)) return;

            SetDeviceVisual(placeholder);
            StatusText = placeholder is null
                ? AppStrings.FormatText("LightingStudioStatusLayoutFailed", exception.Message)
                : AppStrings.Text("LightingStudioStatusLayoutFallback");
        }
    }

    private async Task LoadDeviceImagesAsync()
    {
        if (_disposed != 0) return;
#if OPENSYNAPSE_PRIVATE_QA
        if (OfflineVisuals) return;
#endif
        _imagesCancellation?.Cancel();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        _imagesCancellation = cancellation;
        var tasks = Devices
            .Where(device => device.EffectiveProductId != 0 && device.PackPort is null)
            .Select(device => LoadDeviceImageAsync(device, cancellation.Token))
            .ToArray();
        try
        {
            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (_imagesCancellation == cancellation) _imagesCancellation = null;
        }
    }

    private async Task LoadDeviceImageAsync(
        StudioDeviceOption device,
        CancellationToken cancellationToken)
    {
        if (device.ImageState == StudioProductImageState.Loaded) return;
        try
        {
            var image = await _visualLoader.LoadProductImageAsync(
                device.EffectiveProductId, device.Name, cancellationToken, device.EditionId);
            ApplyProductImage(device, image, cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (IsExpected(exception))
        {
        }
    }

    private void ApplyProductImage(StudioDeviceOption device, StudioProductImage image, CancellationToken cancellationToken)
    {
        void ApplyIfCurrent()
        {
            if (_disposed == 0 && _previewActive && !cancellationToken.IsCancellationRequested && Devices.Contains(device))
                device.ApplyProductImage(image);
        }

        if (_dispatcher is null || _dispatcher.HasThreadAccess)
            ApplyIfCurrent();
        else
            _dispatcher.TryEnqueue(ApplyIfCurrent);
    }

    private void SetDeviceVisual(StudioDeviceVisual? visual)
    {
        if (visual is not null) AddVisual(visual);
        else ShowSelectedVisual(null);
    }

    private void ShowSelectedVisual(StudioDeviceVisual? visual)
    {
        if (ReferenceEquals(_deviceVisual, visual)) return;
        _deviceVisual = visual;
        OnPropertyChanged(nameof(DeviceVisual));
    }
}
