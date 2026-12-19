using System.Collections.Concurrent;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    private readonly ConcurrentDictionary<string, long> _keyboardMappingRevisions =
        new(StringComparer.OrdinalIgnoreCase);
    private long _keyboardMappingEpoch;

    public void InvalidateKeyboardMappingReplay() =>
        Interlocked.Increment(ref _keyboardMappingEpoch);

    internal (long Epoch, long Revision, long LinkGeneration) KeyboardMappingRevision(RazerHidDeviceConnection connection) =>
        (Volatile.Read(ref _keyboardMappingEpoch), _keyboardMappingRevisions.GetValueOrDefault(connection.InstanceId),
            GetCalibrationConnectionGeneration(connection));

    private void TrackKeyboardMappingWrite(RazerHidDeviceConnection connection, RazerHidRequest request)
    {
        // Invalidate before sending: a failed write can still have reached firmware. Include
        // analog tables and onboard slot changes, regardless of which UI/runtime issued them.
        if (connection.Definition.Category == DeviceCategory.Keyboard &&
            request.Report[8] < 0x80 && request.Report[7] is 0x02 or 0x05)
            _keyboardMappingRevisions.AddOrUpdate(connection.InstanceId, 1, static (_, value) => value + 1);
    }
}
