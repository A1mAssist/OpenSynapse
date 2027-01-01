using System.Collections.Concurrent;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Input;

internal sealed class MouseRotationCapture : IDisposable
{
    private readonly string _instanceId;
    private readonly Action<MouseRotationCapture> _completed;
    private readonly Func<string, string> _resolveIdentity;
    private readonly ConcurrentDictionary<string, string> _identities = new(StringComparer.OrdinalIgnoreCase);
    private readonly MouseRotationCalibrator _calibrator = new();
    private IDisposable? _subscription;
    private int _finished, _disposed;

    internal MouseRotationCapture(string instanceId, Action<MouseRotationCapture> completed)
        : this(instanceId, completed, action => RawInputRouter.Subscribe(action, includeMouse: true),
            WindowsHidDiscovery.ResolveInputDeviceKey) { }

    internal MouseRotationCapture(string instanceId, Action<MouseRotationCapture> completed,
        Func<Action<RawInputFrame>, IDisposable> subscribe, Func<string, string> resolveIdentity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        _instanceId = instanceId;
        _completed = completed;
        _resolveIdentity = resolveIdentity;
        _subscription = subscribe(OnFrame);
        if (Volatile.Read(ref _disposed) != 0) Interlocked.Exchange(ref _subscription, null)?.Dispose();
    }

    internal double? AverageAngleDegrees => _calibrator.AverageAngleDegrees;

    private void OnFrame(RawInputFrame frame)
    {
        if (!frame.IsMouse || Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _finished) != 0 ||
            string.IsNullOrWhiteSpace(frame.DevicePath)) return;
        if (!_identities.TryGetValue(frame.DevicePath, out var identity))
        {
            identity = _resolveIdentity(frame.DevicePath);
            // A missing PnP node can become readable while the capture is running.
            if (identity.StartsWith("container:", StringComparison.OrdinalIgnoreCase) ||
                identity.StartsWith("usb-parent:", StringComparison.OrdinalIgnoreCase))
                _identities.TryAdd(frame.DevicePath, identity);
        }
        if (!StringComparer.OrdinalIgnoreCase.Equals(identity, _instanceId)) return;
        if ((frame.MouseFlags & 0x0001) != 0) _calibrator.BeginStroke();
        if (frame.DeltaX != 0 || frame.DeltaY != 0) _calibrator.AddDelta(frame.DeltaX, frame.DeltaY);
        if ((frame.MouseFlags & 0x0002) != 0) _calibrator.EndStroke();
        if ((frame.MouseFlags & 0x0004) != 0 && Interlocked.Exchange(ref _finished, 1) == 0) _completed(this);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0) Interlocked.Exchange(ref _subscription, null)?.Dispose();
    }
}
