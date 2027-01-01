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

internal sealed partial class StudioPlaybackSession
{
    private readonly Dictionary<(ushort ProductId, string InstanceId, int Rows, int Columns, StudioSceneRole Role, bool ProfileOutput),
        StudioLayerRender[]>
        _layerCache = new();

    /// <summary>Latest failure per device and operation, observable without hiding the global status.</summary>
    public ObservableCollection<StudioOutputFailure> OutputFailures { get; } = new();


    private StudioLayerRender[] BuildLayersFor(StudioDeviceOption device, bool output = false)
    {
        var (rows, columns) = FrameSize(device);
        return BuildLayersFor(
            device.EffectiveProductId, device.EffectiveInstanceId, rows, columns, RoleFor(device), output);
    }

    private static StudioSceneRole RoleFor(StudioDeviceOption device)
    {
        if (device.PackPort is not null) return StudioSceneRole.Mouse;
        if (device.IsBlade) return StudioSceneRole.Keyboard;
        if (device.IsArgb) return StudioSceneRole.Argb;
        if (device.IsSingleZone || (device.Rows == 1 && device.Columns == 1)) return StudioSceneRole.SingleZone;
        if (device.Rows > 1) return StudioSceneRole.Keyboard;
        return device.Columns >= 20 ? StudioSceneRole.Mousepad : StudioSceneRole.Mouse;
    }

    private StudioLayerRender[] BuildLayersFor(
        ushort productId, string? instanceId, int rows, int columns, StudioSceneRole role, bool output = false)
    {
        if (UsesWorld(instanceId, output)) return (output ? _outputWorld : _world).Canvas?.Layers ?? [];

        var snapshot = output ? OutputSnapshot : null;
        if ((snapshot is null ? _activeScene : _profileEffect is null ? _replayScene : null) is { } scene)
            return StudioSceneRenderer.Render(scene, role);

        var key = (productId, instanceId ?? string.Empty, rows, columns, role, snapshot is not null);
        if (_layerCache.TryGetValue(key, out var cached)) return cached;

        var profile = snapshot ?? _project.SelectedProfile;
        if (profile is null || rows <= 0 || columns <= 0) return [];

        var layers = new List<StudioLayerRender>();
        foreach (var layer in profile.EnumerateLayers())
        {
            if (layer.IsGroup) continue;
            // .chroma is a keyboard matrix animation; a 1-row target has no
            // meaningful frame to show, so mice and single-LED devices stay dark.
            if (layer.Params.Effect == StudioEffectKind.ChromaFile && rows <= 1) continue;
            if (layer.Regions.Count == 0)
            {
                layers.Add(new StudioLayerRender(
                    layer.Params, null, layer.Opacity, layer.Blend, layer.Visible, layer.Id));
                continue;
            }

            foreach (var region in layer.Regions)
            {
                // Import leaves an empty region when the device it named is not
                // connected. It has no target; painting it full-canvas would wash
                // the other devices with that region's color.
                if (region.Devices.Count == 0) continue;
                if (region.Params.Effect == StudioEffectKind.ChromaFile && rows <= 1) continue;

                var targetsDevice = false;
                foreach (var target in region.Devices)
                {
                    if (target.ProductId != productId) continue;
                    if (!string.IsNullOrWhiteSpace(target.InstanceId) &&
                        !string.Equals(target.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    targetsDevice = true;
                    break;
                }

                if (!targetsDevice) continue;

                var mask = StudioMaskBuilder.BuildRegion(region, productId, instanceId, rows, columns);
                if (!HasMask(mask)) continue;
                layers.Add(new StudioLayerRender(
                    region.Params, mask, layer.Opacity, layer.Blend, layer.Visible, region.PlaybackId, TimebaseId: layer.Id));
            }
        }

        var result = layers.ToArray();
        _layerCache[key] = result;
        return result;
    }

    private static bool HasMask(byte[] mask)
    {
        foreach (var value in mask)
        {
            if (value != 0) return true;
        }

        return false;
    }

    private readonly PackStudioOutputRouter _packOutputs;
    private void PackOutputFailed(StudioDeviceOption device, PackStudioOutput lease, Exception error) =>
        _dispatcher?.TryEnqueue(async () =>
        {
            await _outputLifecycleGate.WaitAsync();
            try
            {
                if (_disposed != 0 || device.PackPort is not { } port || !_packOutputs.Remove(port, lease)) return;
                _appliedNames.Remove(port.Id);
                if (_appliedNames.Count == 0 && _onboardDetachedDevices.Count == 0)
                    await StopOutputCoreAsync(preserveAppliedState: true);
                NotifyOutputScope();
                OnOutputWriteFailed(device.Name, error);
            }
            finally { _outputLifecycleGate.Release(); }
        });

    private void RefreshWorldSources()
    {
        if (_disposed != 0) return;
        if (_packOutputs.Count != 0) _packOutputs.Refresh(_activeScope, null);
        if (!IsApplied || _source is null || _appliedBlade is null) return;
        EnsureWorld(output: true);
        _source.Update(BuildLayersFor(_appliedBlade, output: true));
    }


    private readonly List<StudioDeviceVisual> _visuals = [];
    private readonly HashSet<(int Row, int Column)> _bladeHeld = [];
    private StudioWorldRenderer _world => _outputWorld;
    private StudioScene? _activeScene => _replayScene;
    private bool UsesWorld(string? id, bool output = true) => _outputWorld.Active && _outputWorld.Canvas?.HasDevice(id) == true;
    private void InvalidateWorld() { _outputWorldDirty = true; _layerCache.Clear(); }
    private void EnsureWorld(bool output = true)
    {
        if (!_outputWorldDirty) return;
        _outputWorldDirty = false;
        var world = _outputWorld;
        var scope = _activeScope;
        var profile = OutputSnapshot;
        if (profile is null) { world.Update(null); return; }
        var devices = new List<StudioWorldCanvasDevice>();
        foreach (var option in Devices)
        {
            var instanceId = option.EffectiveInstanceId;
            var deferredOutput = ScopeIncludes(scope, option);
            if (!option.HasMatrix || (!option.IsOutputAvailable && !deferredOutput) ||
                option.HasNoPixelOutput ||
                option.EffectiveProductId == 0 ||
                string.IsNullOrWhiteSpace(instanceId) || !ScopeIncludes(scope, option))
            {
                continue;
            }

            var visual = _visuals.FirstOrDefault(item =>
                StudioLedSelection.SameInstance(item.InstanceId, instanceId)) ?? FallbackVisual(option);
            if (visual is null) continue;

            var layout = visual.Layout;
            // Blade's source owns the logical size; the manifest layout can be the
            // device geometry instead of the 7 x 16 canvas.
            var matrixRows = option.IsBlade
                ? option.Rows
                : layout is { MatrixRows: > 0, MatrixColumns: > 0 } ? layout.MatrixRows : option.Rows;
            var matrixColumns = option.IsBlade
                ? option.Columns
                : layout is { MatrixRows: > 0, MatrixColumns: > 0 } ? layout.MatrixColumns : option.Columns;
            var deviceRows = option.IsBlade
                ? option.Rows
                : layout is { DeviceRows: > 0, DeviceColumns: > 0 } ? layout.DeviceRows : option.Rows;
            var deviceColumns = option.IsBlade
                ? option.Columns
                : layout is { DeviceRows: > 0, DeviceColumns: > 0 } ? layout.DeviceColumns : option.Columns;
            if (matrixRows <= 0 || matrixColumns <= 0 || deviceRows <= 0 || deviceColumns <= 0)
            {
                continue;
            }

            var placement = profile.Devices.FirstOrDefault(item =>
                StudioLedSelection.SameInstance(item.InstanceId, instanceId));
            double? x = placement is { } placedX && double.IsFinite(placedX.X) ? placedX.X : null;
            double? y = placement is { } placedY && double.IsFinite(placedY.Y) ? placedY.Y : null;
            devices.Add(new StudioWorldCanvasDevice(
                instanceId,
                option.EffectiveProductId,
                visual,
                x,
                y,
                placement?.Rotation ?? 0,
                matrixRows,
                matrixColumns,
                deviceRows,
                deviceColumns,
                placement is { Width: > 0 } savedWidth ? savedWidth.Width : null,
                placement is { Height: > 0 } savedHeight ? savedHeight.Height : null));
        }

        world.Update(StudioWorldCanvas.Build(devices, profile));
        _layerCache.Clear();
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
            var strip = _visuals.FirstOrDefault(v => v.InstanceId == option.EffectiveInstanceId && v.UsesSvg &&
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
        var layout = _visuals.FirstOrDefault(visual =>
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


    private void RestoreBladeHeldKeys(StudioDeviceOption blade, int rows, int columns) =>
        _source?.RestoreHeldKeys(_bladeHeld.Where(key => (uint)key.Row < rows && (uint)key.Column < columns));

    internal void HandleMappingInput(BladeMappingInputEvent input)
    {
        if (input.Kind != BladeMappingInputKind.Keyboard) return;
        var blade = _appliedBlade ?? Devices.FirstOrDefault(device => device.IsBlade);
        var layout = FindLayout(blade?.EffectiveInstanceId);
        if (layout is null) return;
        var matches = layout.Inputs.Where(key => key.InputType == "kbd" && key.InputCode == input.Code &&
            key.InputModifier == (input.Extended ? 2 : 0)).Select(key => (key.MatrixRow, key.MatrixCol)).Distinct().ToArray();
        if (matches.Length != 1) return;
        var (row, column) = matches[0];
        if (input.IsDown) _bladeHeld.Add((row, column)); else _bladeHeld.Remove((row, column));
        _source?.HandleInput(new(row, column, input.IsDown), Math.Max(0, _inputClock.Elapsed.TotalSeconds));
    }
}
