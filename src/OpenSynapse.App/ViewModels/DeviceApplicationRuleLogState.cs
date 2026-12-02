using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Profiles;

namespace OpenSynapse.App.ViewModels;

internal sealed class DeviceApplicationRuleLogState
{
    private HashSet<DeviceApplicationSwitchChange> _lastAttempts = [];

    internal DiagnosticLogLevel Observe(
        IReadOnlyList<DeviceApplicationSwitchChange> changes, bool reset)
    {
        var level = reset || changes.Any(change => !_lastAttempts.Contains(change))
            ? DiagnosticLogLevel.Info : DiagnosticLogLevel.Debug;
        _lastAttempts = changes.ToHashSet();
        return level;
    }
}
