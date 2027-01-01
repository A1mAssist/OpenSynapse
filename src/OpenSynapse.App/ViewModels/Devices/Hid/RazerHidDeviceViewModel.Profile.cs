using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    private DeviceProfileSettings? ResolveDeviceProfileSettings(ProfileDefinition? profile = null, string? dpiKey = null)
    {
        var active = profile ?? _getActiveProfile?.Invoke();
        if (active is null)
        {
            return null;
        }

        var key = ProfileResolver.GetDeviceKey(Connection.ToDescriptor());
        if (ProfileDeviceBindings.IsExcluded(active, key) || dpiKey is not null && ProfileDeviceBindings.IsExcluded(active, dpiKey))
        {
            return null;
        }
        key = dpiKey ?? key;
        if (!active.Devices.TryGetValue(key, out var settings))
        {
            settings = new DeviceProfileSettings();
            active.Devices[key] = settings;
        }

        return settings;
    }

    private T ReadProfile<T>(Func<DeviceProfileSettings, T> read, ProfileDefinition? profile = null, string? dpiKey = null)
    {
        var active = profile ?? _getActiveProfile?.Invoke();
        if (active is null)
        {
            return default!;
        }

        var key = dpiKey ?? ProfileResolver.GetDeviceKey(Connection.ToDescriptor());
        return active.Devices.TryGetValue(key, out var settings) ? read(settings) : default!;
    }

    private bool IsKeyboard => Connection.Definition.Category == DeviceCategory.Keyboard;

    private static string ToProfileScrollMode(byte mode) => mode switch
    {
        1 => MouseScrollMode.FreeSpin.ToString(),
        2 => MouseScrollMode.MicroTactile.ToString(),
        _ => MouseScrollMode.Tactile.ToString(),
    };

    /// <summary>
    /// Persists a setting after its hardware write succeeded. A failed save restores
    /// the in-memory profile, the edited property, and the previous hardware value.
    /// </summary>
    private async Task SaveProfileAsync(
        Action<DeviceProfileSettings> edit,
        Action<DeviceProfileSettings> revert,
        Action? revertUi,
        Func<CancellationToken, Task>? revertHardware,
        CancellationToken cancellationToken,
        ProfileDefinition? profile = null, string? dpiKey = null)
    {
        if (_getActiveProfile is null || _saveProfileAsync is null)
        {
            return;
        }

        if (ResolveDeviceProfileSettings(profile, dpiKey) is not { } settings)
        {
            return;
        }
        edit(settings);
        var saved = false;
        try
        {
            saved = await _saveProfileAsync(cancellationToken);
        }
        catch (Exception exception) when (RuntimeErrors.IsExpected(exception) || exception is OperationCanceledException)
        {
            // Cancellation or a storage exception must restore hardware just like a
            // failed validation. The device write has already succeeded.
        }
        if (saved)
        {
            _operationStatusOverride = AppStrings.Text("RazerHidOperationSaved");
            return;
        }

        revert(settings);
        revertUi?.Invoke();
        var rollbackFailed = false;
        if (revertHardware is not null)
        {
            try
            {
                await revertHardware(CancellationToken.None);
            }
            catch
            {
                rollbackFailed = true;
            }
        }

        throw new RazerHidSettingProfileSaveException(
            "RazerHid setting could not be saved.",
            rollbackFailed);
    }
}

internal sealed class RazerHidSettingProfileSaveException(
    string message,
    bool rollbackFailed = false) : IOException(message)
{
    public bool RollbackFailed { get; } = rollbackFailed;
}
