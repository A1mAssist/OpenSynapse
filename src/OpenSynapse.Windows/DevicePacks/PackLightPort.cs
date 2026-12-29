using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.DevicePacks;

// Only the in-memory protocol has a verified acquisition and release contract.
internal sealed class PackLightPort(PackLighting definition, string instanceId)
{
    internal static bool Admitted(PackLighting? light) => light is { Order: "GRB", Fps: <= 20, Leds.Count: 4 } &&
        light.Leds.All(led => (led.Id, led.Zone, led.Index) is ("logo", 1, 0) or ("wheel", 0, 1) or ("edge-l", 2, 3) or ("edge-r", 2, 2));
    internal string Id { get; } = instanceId;
    internal PackLighting Definition { get; } = definition;
    private readonly Lock _gate = new();
    private PackStaticColor _preset = new(32, 64, 96, 160);
    private object? _owner;
    private bool _closed;
    private byte[]? _frame;
    private TimeSpan _next;
    internal PackStaticColor Preset { get { lock (_gate) return _preset; } }
    internal bool Owned { get { lock (_gate) return _owner is not null; } }
    internal event Action? Changed;
    internal bool Set(PackStaticColor value)
    {
        lock (_gate)
        {
            if (_closed || !Definition.Static || _owner is not null) return false;
            _preset = value;
        }
        Changed?.Invoke();
        return true;
    }

    internal bool Acquire(object owner)
    {
        lock (_gate)
        {
            if (_closed || Definition.Fps == 0 || _owner is not null && _owner != owner) return false;
            if (_owner == owner) return true;
            _next = TimeSpan.Zero;
            _owner = owner;
        }
        Changed?.Invoke();
        return true;
    }

    internal bool Due(object owner, TimeSpan elapsed)
    {
        lock (_gate) return !_closed && _owner == owner && elapsed >= _next;
    }

    internal bool Present(object owner, TimeSpan elapsed, IReadOnlyList<RazerRgb> colors)
    {
        byte[] frame;
        lock (_gate)
        {
            if (_closed || _owner != owner || elapsed < _next || colors.Count != Definition.Leds.Count) return false;
            frame = new byte[colors.Count * 3];
            for (var i = 0; i < colors.Count; i++)
            {
                var rgb = colors[i];
                (frame[i * 3], frame[i * 3 + 1], frame[i * 3 + 2]) = (rgb.Green, rgb.Red, rgb.Blue);
            }
            _frame = frame;
            _next = elapsed + TimeSpan.FromSeconds(1d / Definition.Fps);
        }
#if DEBUG
        Presented?.Invoke(elapsed, frame);
#endif
        return true;
    }
#if DEBUG
    internal byte[]? Frame { get { lock (_gate) return _frame; } }
    internal Action<TimeSpan, byte[]>? Presented { get; set; }
    internal Func<ValueTask<IReadOnlyList<RazerRgb>>>? BeforeFrame { get; set; }
#endif
    internal void Release(object owner)
    {
        lock (_gate)
        {
            if (_owner != owner) return;
            // The temporary frame overlays the saved preset. Release reveals it without a black write.
            _frame = null;
            _owner = null;
        }
        Changed?.Invoke();
    }

    internal void Close()
    {
        object? owner;
        lock (_gate)
        {
            _closed = true;
            owner = _owner;
        }
        if (owner is not null) Release(owner);
    }
}
