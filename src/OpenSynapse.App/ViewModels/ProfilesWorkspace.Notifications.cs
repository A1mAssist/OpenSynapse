using OpenSynapse.Core.Profiles;

namespace OpenSynapse.App.ViewModels;

public sealed partial class ProfilesWorkspace
{
    private string? _switchNotificationProfileName;

    internal event Action<string, string>? SwitchNotificationRequested;
    internal bool SwitchNotificationPending => _switchNotificationProfileName is not null;

    private void QueueSwitchNotification(string previousProfileName)
    {
        if (!StringComparer.OrdinalIgnoreCase.Equals(previousProfileName, ActiveProfileName))
            _switchNotificationProfileName = ActiveProfileName;
    }

    private void CompleteSwitchNotification(IReadOnlyList<string> errors, bool hasDevices)
    {
        var name = _switchNotificationProfileName;
        _switchNotificationProfileName = null;
        if (name is null || !StringComparer.OrdinalIgnoreCase.Equals(name, ActiveProfileName)) return;

        NotifySwitchResult(name, !hasDevices && errors.Count == 0
            ? [AppStrings.FormatText("ProfileSavedOffline", name)]
            : errors);
    }

    internal void NotifyAutomaticSwitchResult(
        IReadOnlyList<DeviceApplicationSwitchChange> changes, IReadOnlyList<string> errors, bool transition)
    {
        if (!transition || changes.Count == 0 || SwitchNotificationPending) return;
        NotifySwitchResult(string.Join(", ", changes.Select(change => change.ProfileName)
            .Distinct(StringComparer.OrdinalIgnoreCase)), errors);
    }

    internal void NotifySwitchResult(string profileName, IReadOnlyList<string> errors)
    {
        var failed = errors.Count > 0;
        SwitchNotificationRequested?.Invoke(
            AppStrings.Text(failed ? "OsdProfileSwitchFailedTitle" : "OsdProfileSwitchedTitle"),
            failed
                ? AppStrings.FormatText("OsdProfileSwitchFailedBody", profileName,
                    string.Join("; ", errors.Distinct()))
                : AppStrings.FormatText("OsdProfileSwitchedBody", profileName));
    }
}
