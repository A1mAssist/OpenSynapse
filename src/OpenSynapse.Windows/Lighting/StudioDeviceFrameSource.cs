using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Lighting;

/// <summary>
/// Renders the studio layer stack on the manifest matrix and maps the result
/// into the device's HID row/column frame. Every layer keeps its own playback
/// clock; without a layout the legacy direct device-matrix path is preserved.
/// </summary>
public class StudioDeviceFrameSource : ISoftwareLightingFrameSource
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, StudioPlaybackClock> _clocks = new();
    private readonly int _matrixRows;
    private readonly int _matrixColumns;
    private readonly int _deviceRows;
    private readonly int _deviceColumns;
    private readonly StudioLedLayout? _layout;
    private readonly Func<int, int, StudioEffectInput>? _inputProvider;
    private readonly StudioPlaybackTrigger _trigger;
    private readonly StudioKeyHeat _keys;
    private readonly StudioEffectStateCache _states = new();
    private StudioLayerRender[] _layers = [];
    private bool _usesKeys;
    private double _lastKeySeconds;
    private double _lastRenderSeconds;

    public StudioDeviceFrameSource(
        int rows, int columns, Func<int, int, StudioEffectInput>? inputProvider = null)
        : this(rows, columns, rows, columns, null, inputProvider)
    {
    }

    public StudioDeviceFrameSource(
        int matrixRows,
        int matrixColumns,
        int deviceRows,
        int deviceColumns,
        StudioLedLayout? layout,
        Func<int, int, StudioEffectInput>? inputProvider = null)
    {
        if (matrixRows < 1) throw new ArgumentOutOfRangeException(nameof(matrixRows));
        if (matrixColumns < 1) throw new ArgumentOutOfRangeException(nameof(matrixColumns));
        if ((long)matrixRows * matrixColumns > StudioCompositor.MaxPixels)
        {
            throw new ArgumentOutOfRangeException(nameof(matrixRows),
                "The logical matrix is outside the supported range.");
        }

        if (deviceRows < 1) throw new ArgumentOutOfRangeException(nameof(deviceRows));
        if (deviceColumns < 1) throw new ArgumentOutOfRangeException(nameof(deviceColumns));
        if ((long)deviceRows * deviceColumns > StudioCompositor.MaxPixels)
        {
            throw new ArgumentOutOfRangeException(nameof(deviceRows),
                "The device matrix is outside the supported range.");
        }

        if (layout is null && (deviceRows != matrixRows || deviceColumns != matrixColumns))
        {
            throw new ArgumentException("A different device matrix needs a manifest layout.", nameof(layout));
        }

        _matrixRows = matrixRows;
        _matrixColumns = matrixColumns;
        _deviceRows = deviceRows;
        _deviceColumns = deviceColumns;
        _layout = layout;
        _inputProvider = inputProvider;
        _trigger = new StudioPlaybackTrigger(GetClock);
        _keys = new StudioKeyHeat(matrixRows, matrixColumns);
    }

    public virtual void Update(IEnumerable<StudioLayerRender> layers)
    {
        ArgumentNullException.ThrowIfNull(layers);
        var snapshot = layers.ToArray();
        lock (_gate)
        {
            var active = snapshot.Select(layer => layer.Id).ToHashSet();
            foreach (var id in _clocks.Keys.Where(id => !active.Contains(id)).ToArray()) _clocks.Remove(id);
            _states.Retain(active);
            foreach (var layer in snapshot)
                if (!_clocks.ContainsKey(layer.Id))
                    _clocks[layer.Id] = CreateClock(layer.TimebaseId == Guid.Empty ? layer.Id : layer.TimebaseId);
            _trigger.Update(snapshot, _matrixRows, _matrixColumns);
            _usesKeys = Array.Exists(snapshot, static layer => layer.Params.Effect switch
            {
                StudioEffectKind.Reactive or StudioEffectKind.Ripple => true,
                StudioEffectKind.Preset => (layer.Params.PresetDefinition ?? StudioPresetCatalog.Default.Find(layer.Params.Preset))
                    ?.Layers.Any(module => module.ModuleId.StartsWith("key.", StringComparison.Ordinal)) == true,
                _ => false,
            });
            _layers = snapshot;
        }
    }

    /// <summary>
    /// Applies one key transition in matrix coordinates. The trigger shares this
    /// source's clocks, so rendered frames see the same playback state.
    /// </summary>
    public virtual int HandleInput(StudioTriggerInput input, double nowSeconds)
    {
        lock (_gate)
        {
            RecordInput(input, nowSeconds);
            return _trigger.Handle(input, nowSeconds);
        }
    }

    /// <summary>Starts playback without fabricating a held key.</summary>
    public virtual int TriggerPlayback(StudioTriggerInput input, double nowSeconds)
    {
        lock (_gate) return _trigger.Handle(input, nowSeconds);
    }

    internal virtual void RestoreHeldKeys(IEnumerable<(int Row, int Column)> keys)
    {
        foreach (var key in keys) _keys.Press(key.Row, key.Column);
    }

    public virtual ValueTask<IReadOnlyList<RazerRgb>> RenderAsync(
        TimeSpan elapsed,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<IReadOnlyList<RazerRgb>>(MapToDevice(RenderLogical(elapsed)));
    }

    internal StudioRgb[] RenderLogical(TimeSpan elapsed)
    {
        var now = Math.Max(0, elapsed.TotalSeconds);
        (StudioLayerRender Layer, double Seconds)[] timed;
        StudioKeyState? keys;
        lock (_gate)
        {
            var layers = _layers;
            timed = new (StudioLayerRender, double)[layers.Length];
            keys = SnapshotKeys(now);
            for (var index = 0; index < layers.Length; index++)
            {
                var layer = layers[index];
                var render = layer.Id == Guid.Empty
                    ? layer
                    : layer with { State = _states.For(layer.Id) };
                var state = GetClock(layer.Id).Sample(now, layer.Params, _matrixRows, _matrixColumns);
                timed[index] = (
                    render with { Opacity = state.Running ? layer.Opacity : 0 },
                    state.LocalSeconds);
            }
        }

        var input = _inputProvider?.Invoke(_matrixRows, _matrixColumns) ?? default;
        input = input with { Keys = keys };
        return StudioCompositor.RenderTimedLayers(timed, _matrixRows, _matrixColumns, input);
    }

    private RazerRgb[] MapToDevice(StudioRgb[] logical)
    {
        var colors = new RazerRgb[_deviceRows * _deviceColumns];
        if (_layout is null)
        {
            for (var index = 0; index < logical.Length; index++)
            {
                colors[index] = new RazerRgb(logical[index].R, logical[index].G, logical[index].B);
            }
        }
        else
        {
            foreach (var led in _layout.Leds)
            {
                if ((uint)led.MatrixRow >= (uint)_matrixRows ||
                    (uint)led.MatrixCol >= (uint)_matrixColumns ||
                    (uint)led.DeviceRow >= (uint)_deviceRows ||
                    (uint)led.DeviceCol >= (uint)_deviceColumns)
                {
                    continue;
                }

                var color = logical[led.MatrixRow * _matrixColumns + led.MatrixCol];
                colors[led.DeviceRow * _deviceColumns + led.DeviceCol] =
                    new RazerRgb(color.R, color.G, color.B);
            }
        }

        return colors;
    }

    // Caller holds _gate so elapsed time is applied before a new press is recorded.
    private void AdvanceKeyTime(double now)
    {
        if (!double.IsFinite(now) || now <= _lastKeySeconds) return;
        _keys.Decay(now - _lastKeySeconds);
        _lastKeySeconds = now;
    }

    internal StudioEffectStateCache EffectStates => _states;

    internal void RecordInput(StudioTriggerInput input, double nowSeconds)
    {
        lock (_gate)
        {
            AdvanceKeyTime(nowSeconds);
            if (input.IsDown) _keys.Press(input.Row, input.Column);
            else _keys.Release(input.Row, input.Column);
        }
    }

    internal StudioKeyState? SnapshotKeys(double now)
    {
        lock (_gate)
        {
            // A render-clock reset rebases elapsed time; stale input must not do so.
            if (now < _lastRenderSeconds) _lastKeySeconds = now;
            _lastRenderSeconds = now;
            // Keep recording transitions, but only materialize heat for layers that read it.
            if (!_usesKeys) return null;
            AdvanceKeyTime(now);
            return _keys.Snapshot();
        }
    }

    internal StudioPlaybackClock GetClock(Guid id)
    {
        lock (_gate)
        {
            if (_clocks.TryGetValue(id, out var clock)) return clock;
            clock = CreateClock(id);
            _clocks[id] = clock;
            return clock;
        }
    }

    private static StudioPlaybackClock CreateClock(Guid timebaseId) =>
        new(timebaseId == Guid.Empty ? 0 : (timebaseId.GetHashCode() & 0x7FFF) / 32768d);
}
