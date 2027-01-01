using System.Collections.ObjectModel;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

/// <summary>One device that rejected a frame or failed to restore its own lighting.</summary>
public sealed record StudioOutputFailure(string DeviceName, string Error, bool Restore);

/// <summary>Per-device layer snapshots and the HID frame pump.</summary>
public sealed partial class LightingStudioViewModel
{
    private readonly Dictionary<(ushort ProductId, string InstanceId, int Rows, int Columns, StudioSceneRole Role, bool ProfileOutput),
        StudioLayerRender[]>
        _layerCache = new();


    /// <summary>Latest failure per device and operation, observable without hiding the global status.</summary>
    public ObservableCollection<StudioOutputFailure> OutputFailures => _playback.OutputFailures;

    public bool CanApply => !_isBusy && !_onboardSlotWritePending && GetOutputChoices().Any(device => device.IsOnline && device.IsSelected);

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

    private IReadOnlyList<StudioDeviceMatch> ConnectedMatches()
    {
        var matches = Devices
            .Where(device => device.PackPort is null && device.HasMatrix && device.EffectiveProductId != 0 &&
                !string.IsNullOrWhiteSpace(device.EffectiveInstanceId))
            .Select(device => new StudioDeviceMatch(
                device.EffectiveProductId, device.EffectiveInstanceId!, LayoutFor(device)))
            .ToList();
        var products = matches.Select(match => match.ProductId).ToHashSet();
        foreach (var descriptor in _devices().Where(device =>
            device.Access == DeviceAccessState.Available &&
            device.ProductId != StudioArgbDevice.ProductId &&
            !products.Contains(device.ProductId)))
        {
            matches.Add(new StudioDeviceMatch(descriptor.ProductId, descriptor.Id, LayoutFor(descriptor.Id)));
        }

        return matches;
    }

    private StudioLedLayout? LayoutFor(StudioDeviceOption device) =>
        LayoutFor(device.EffectiveInstanceId) ?? device.Layout;

    private StudioLedLayout? LayoutFor(string? instanceId) =>
        string.IsNullOrWhiteSpace(instanceId)
            ? null
            : DeviceVisuals.FirstOrDefault(visual =>
                string.Equals(visual.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase))?.Layout;

    /// <summary>Renders one frame per matrix device for the canvas preview.</summary>
    public IReadOnlyDictionary<string, StudioDeviceFrame> RenderDeviceFrames(TimeSpan elapsed)
    {
        EnsureWorld();
        var worldFrames = _world.Active ? _world.RenderDeviceFrames(elapsed) : null;
        Dictionary<string, StudioDeviceFrame>? frames = null;
        _previewSeconds = Math.Max(0, elapsed.TotalSeconds);
        var scope = PendingScope;
        foreach (var device in Devices)
        {
            if (!device.HasMatrix || !ScopeIncludes(scope, device)) continue;
            var id = device.EffectiveInstanceId ?? string.Empty;
            if (worldFrames?.ContainsKey(id) == true) continue;
            // Do not copy the renderer's snapshot unless a per-device frame needs adding.
            frames ??= worldFrames is null ? new(StringComparer.OrdinalIgnoreCase) : new(worldFrames, StringComparer.OrdinalIgnoreCase);
            var (rows, columns) = FrameSize(device);
            frames[id] = new StudioDeviceFrame(rows, columns, RenderDevicePreview(device, rows, columns));
        }
        return frames ?? worldFrames ?? new Dictionary<string, StudioDeviceFrame>(StringComparer.OrdinalIgnoreCase);
    }


}
