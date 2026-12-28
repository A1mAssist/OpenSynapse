using System.Diagnostics;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

/// <summary>Shares physical key transitions with preview and device playback.</summary>
public sealed partial class LightingStudioViewModel
{
    private readonly Dictionary<(string Device, Guid Layer), StudioPlaybackClock> _previewClocks = new();
    private readonly Stopwatch _inputClock = new();
    private readonly Stopwatch _previewKeyClock = Stopwatch.StartNew();
    private readonly Dictionary<string, (StudioKeyHeat Heat, double At)> _previewKeys =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string InstanceId, int Row, int Column), bool> _hiddenWorldKeys = new();
    private double _previewSeconds;

    // Static colors still need a clock when a key or a finite run controls their visibility.
    internal bool NeedsPreviewTimer => HasPreviewTarget && CurrentProfile is { } profile &&
        profile.EnumerateLayers().Any(static layer => !layer.IsGroup && layer.Visible && layer.Opacity > 0 &&
            (layer.Regions.Count == 0 ? NeedsClock(layer.Params) :
                layer.Regions.Any(static region => region.Devices.Count != 0 && NeedsClock(region.Params))));

    private static bool NeedsClock(StudioEffectParams parameters) =>
        parameters.Effect is not (StudioEffectKind.Solid or StudioEffectKind.Gradient or StudioEffectKind.Radiate) ||
        parameters.PlaybackStart != StudioPlaybackStart.Random || parameters.PlaybackEnd != StudioPlaybackEnd.Never;

    public void TogglePlayback()
    {
        IsPlaying = !IsPlaying;
        if (IsPlaying) _ = EnsureInputAsync();
    }

    private StudioPlaybackClock GetPreviewClock(string? instanceId, Guid id)
    {
        var key = (instanceId ?? string.Empty, id);
        if (_previewClocks.TryGetValue(key, out var clock)) return clock;
        var phase = id == Guid.Empty ? 0 : (id.GetHashCode() & 0x7FFF) / 32768d;
        _previewClocks[key] = clock = new StudioPlaybackClock(phase);
        return clock;
    }

    private void PrunePreviewClocks()
    {
        var devices = Devices.Select(device => device.EffectiveInstanceId ?? string.Empty)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var layers = new HashSet<Guid>();
        // CurrentProfile also exposes scene timebase IDs, matching the scene renderer.
        if (CurrentProfile is { } profile)
        {
            foreach (var layer in profile.EnumerateLayers().Where(layer => !layer.IsGroup))
            {
                layers.Add(layer.Id);
                foreach (var region in layer.Regions) layers.Add(region.PlaybackId);
            }
        }

        foreach (var key in _previewClocks.Keys
            .Where(key => !devices.Contains(key.Device) || !layers.Contains(key.Layer)).ToArray())
            _previewClocks.Remove(key);
    }

    private void RestoreBladeHeldKeys(StudioDeviceOption blade, int rows, int columns) =>
        _source?.RestoreHeldKeys(PreviewKeysFor(blade, rows, columns).Snapshot().Presses
            .Where(press => press.Held).Select(press => (press.Row, press.Column)));

    internal int HandleMappingInput(BladeMappingInputEvent input, TimeSpan previewElapsed)
    {
        if (input.Kind != BladeMappingInputKind.Keyboard) return 0;

        var blade = _appliedBlade ?? Devices.FirstOrDefault(device => device.IsBlade);
        if (blade is null) return 0;

        var layout = FindLayout(blade.EffectiveInstanceId);
        if (layout is null)
        {
            StatusText = AppStrings.FormatText(
                "LightingStudioStatusInputLayoutMissing", blade.Name);
            return 0;
        }

        StudioTriggerInput? match = null;
        foreach (var key in layout.Inputs)
        {
            if (key.InputType != "kbd" || key.InputCode != input.Code ||
                key.InputModifier != (input.Extended ? 2 : 0)) continue;
            if (match is { } previous && (previous.Row != key.MatrixRow || previous.Column != key.MatrixCol)) return 0;
            match = new StudioTriggerInput(key.MatrixRow, key.MatrixCol, input.IsDown);
        }
        if (match is not { } point) return 0;
        _source?.HandleInput(point, Math.Max(0, _inputClock.Elapsed.TotalSeconds));
        return HandlePreviewInput(blade, point, previewElapsed.TotalSeconds);
    }

    private void OnHidInputObserved(string instanceId, StudioTriggerInput input)
    {
        void Apply()
        {
            if (_disposed != 0) return;
            var device = Devices.FirstOrDefault(device => string.Equals(
                device.EffectiveInstanceId, instanceId, StringComparison.OrdinalIgnoreCase));
            if (device is not null) HandlePreviewInput(device, input, _previewSeconds);
        }

        if (_dispatcher is { } dispatcher) dispatcher.TryEnqueue(Apply);
        else Apply();
    }

    private int HandlePreviewInput(StudioDeviceOption device, StudioTriggerInput input, double seconds)
    {
        var (rows, columns) = FrameSize(device);
        if ((uint)input.Row >= (uint)rows || (uint)input.Column >= (uint)columns) return 0;
        var keys = PreviewKeysFor(device, rows, columns);
        if (input.IsDown) keys.Press(input.Row, input.Column);
        else keys.Release(input.Row, input.Column);

        if (!_previewActive)
        {
            if (device.EffectiveInstanceId is { } id)
                _hiddenWorldKeys[(id, input.Row, input.Column)] = input.IsDown;
            return 0;
        }

        EnsureWorld();
        if (UsesWorld(device.EffectiveInstanceId))
        {
            return _world.HandlePreviewInput(device.EffectiveInstanceId, input, seconds);
        }

        if (!input.IsDown) return 0;
        var trigger = new StudioPlaybackTrigger(id => GetPreviewClock(device.EffectiveInstanceId, id));
        trigger.Update(BuildLayersFor(device), rows, columns);
        return trigger.Handle(input, Math.Max(0, seconds));
    }

    private void SyncHiddenWorldKeys()
    {
        if (_hiddenWorldKeys.Count == 0) return;
        foreach (var ((id, row, column), down) in _hiddenWorldKeys)
            _world.RecordPreviewInput(id, new(row, column, down), _previewSeconds);
        _hiddenWorldKeys.Clear();
    }

    private StudioKeyHeat PreviewKeysFor(StudioDeviceOption device, int rows, int columns)
    {
        var id = device.EffectiveInstanceId ?? string.Empty;
        var now = _previewKeyClock.Elapsed.TotalSeconds;
        if (!_previewKeys.TryGetValue(id, out var entry) ||
            entry.Heat.Rows != rows || entry.Heat.Columns != columns)
        {
            entry = (new StudioKeyHeat(rows, columns), now);
        }

        entry.Heat.Decay(now - entry.At);
        _previewKeys[id] = (entry.Heat, now);
        return entry.Heat;
    }
}
