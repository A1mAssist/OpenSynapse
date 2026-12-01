using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Lifecycle;

namespace OpenSynapse.Windows.Audio;

internal sealed class ThxRebootMarkerStore(string? path = null, Func<uint?>? readBootId = null)
    : DeviceRebootMarkerStore(path ?? AppDataPaths.Combine("thx-reboot-pending.json"), readBootId);
