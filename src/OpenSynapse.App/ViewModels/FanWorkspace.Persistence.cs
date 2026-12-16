using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;

namespace OpenSynapse.App.ViewModels;

public sealed partial class FanWorkspace
{
    private string FanProfileName()
    {
        var blade = _deviceDescriptors().FirstOrDefault(device =>
            DeviceProtocolFamilies.IsBlade(device.ProtocolFamily));
        return blade is not null && _getDeviceProfileName is not null
            ? _getDeviceProfileName(blade) : _getProfile().ActiveProfileName;
    }

    private ProfileDocument SelectedFanDocument()
    {
        var document = _getProfile();
        var name = FanProfileName();
        return document.ActiveProfileName == name ? document : DeviceProfileSelection.For(document, name);
    }

    private BladeProfileSettings EditableFanProfile()
    {
        if (_getDeviceProfileName is null) return _editablePerformanceBladeProfile();
        var profile = _getProfile().Profiles[FanProfileName()];
        return _selectedPerformancePowerState() switch
        {
            PowerSourceKind.FullPowerAdapter => profile.PluggedIn.Blade,
            PowerSourceKind.LowPowerAdapter => profile.LowPowerAdapter.Blade,
            PowerSourceKind.Battery => profile.OnBattery.Blade,
            _ => profile.Global.Blade,
        };
    }

    private async Task PersistBladeFanEditAsync(BladeFanProfileEdit edit, DeviceDescriptor? blade,
        ProfileDocument document, string profileName, PowerSourceKind power,
        CancellationToken cancellationToken, string activeFailureMessage)
    {
        bool IsActive() => ReferenceEquals(document, _getProfile()) &&
            FanProfileName() == profileName && _currentPowerSource() == power;
        var active = IsActive();
        var previousOwner = _bladeFanControlFingerprint;
        var hadRunningControl = _bladeFanControlCompletion is { IsCompleted: false };
        var saved = false;
        try
        {
            // Save the user's curve before touching the EC; a transient hardware
            // failure must not erase the curve from the next launch.
            await edit.SaveAsync(_saveProfileAsync, cancellationToken,
                active ? activeFailureMessage : AppStrings.Text("Text_CC12A6F5"));
            saved = true;
            if (active && IsActive())
            {
                var applied = await ApplyProfileAsync(blade, power, cancellationToken,
                    document: DeviceProfileSelection.For(document, profileName));
                if (applied.Error is not null) throw new InvalidOperationException(applied.Error);
            }
        }
        catch (Exception failure)
        {
            if (!saved) edit.Restore();
            _refreshBladePerformanceEditor();
            if (active && IsActive())
            {
                // A cancelled save must still release its newly started control. Only a
                // control that was actually running may be restarted, not a stored fixed target.
                var restoreError = await StopAsync("fan-edit-failed");
                if (restoreError is null && hadRunningControl && blade is not null &&
                    IsActive())
                {
                    var selected = DeviceProfileSelection.For(document, profileName);
                    var restored = ProfileResolver.Resolve(selected, blade, power).Blade;
                    if (BladeFanProfileFingerprint.Create(restored, blade.Id, power, profileName) == previousOwner)
                        restoreError = (await ApplyProfileAsync(blade, power, CancellationToken.None, document: selected)).Error;
                }
                _requestDeviceRefresh();
                if (restoreError is not null)
                    throw new AggregateException(failure, new InvalidOperationException(restoreError));
            }
            throw;
        }
    }
}
