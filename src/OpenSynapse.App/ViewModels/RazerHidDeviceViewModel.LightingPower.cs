using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    private bool _lightingOffWhenDisplayOff = true;
    private bool _lightingIdleEnabled;
    private int _lightingIdleMinutes = 3;
    private bool _isLightingPowerBusy;
    private ProfileDefinition? _loadedLightingPowerProfile;
    private string _lightingPowerStatusText = string.Empty;
    internal Func<ProfileDefinition>? LightingPowerProfile { get; set; }
    public string LightingPowerStatusText { get => _lightingPowerStatusText; private set => SetField(ref _lightingPowerStatusText, value); }

    public Visibility LightingPowerVisibility => VisibleWhen(
        Connection.Definition.Category == DeviceCategory.Mouse &&
        !RazerGlitterLightingProtocol.UsesSoftwareBrightness(Connection.Definition.ProductId) &&
        (Connection.LightingZones.Values.Any(zone => zone.CanReadBrightness && zone.CanWriteBrightness) ||
         RazerMouseFeatureCatalog.HasSharedLighting(Connection.Definition.ProductId)));
    public bool CanEditLightingPower => IsReady && !RequiresRescan && !_isLightingPowerBusy && _saveProfileAsync is not null &&
        !OpenSynapse.Core.Storage.LightingHardwareControlPolicy.IsDisabled;
    public bool LightingOffWhenDisplayOff { get => _lightingOffWhenDisplayOff; set => SetField(ref _lightingOffWhenDisplayOff, value); }
    public bool LightingIdleEnabled { get => _lightingIdleEnabled; set => SetField(ref _lightingIdleEnabled, value); }
    public int LightingIdleMinutes { get => _lightingIdleMinutes; set => SetField(ref _lightingIdleMinutes, Math.Clamp(value, 1, 15)); }

    internal void LoadLightingPower()
    {
        _loadedLightingPowerProfile = LightingPowerProfile?.Invoke() ?? _getActiveProfile?.Invoke();
        var saved = ReadProfile(settings => settings.Viper.LightingPower, _loadedLightingPowerProfile) ?? new MouseLightingPowerProfile();
        LightingOffWhenDisplayOff = saved.OffWhenDisplayOff;
        LightingIdleEnabled = saved.IdleEnabled;
        LightingIdleMinutes = saved.IdleMinutes;
    }

    internal void RefreshLightingPowerProfile()
    {
        if (!_isLightingPowerBusy && !ReferenceEquals(_loadedLightingPowerProfile,
                LightingPowerProfile?.Invoke() ?? _getActiveProfile?.Invoke()))
        {
            LoadLightingPower();
            LightingPowerStatusText = AppStrings.Text("MouseLightingPowerProfileChanged");
        }
    }

    [ProfileSetting("mouse.lighting-power", DeviceCategory.Mouse)]
    public async Task ApplyLightingPowerAsync(CancellationToken cancellationToken = default)
    {
        if (!CanEditLightingPower) return;
        _isLightingPowerBusy = true;
        OnPropertyChanged(nameof(CanEditLightingPower));
        try
        {
            var profile = LightingPowerProfile?.Invoke() ?? _getActiveProfile?.Invoke();
            if (!ReferenceEquals(profile, _loadedLightingPowerProfile))
            {
                LoadLightingPower();
                LightingPowerStatusText = AppStrings.Text("MouseLightingPowerProfileChanged");
                return;
            }
            var previous = ReadProfile(settings => settings.Viper.LightingPower, profile);
            await SaveProfileAsync(
                settings => settings.Viper.LightingPower = new MouseLightingPowerProfile
                {
                    OffWhenDisplayOff = LightingOffWhenDisplayOff,
                    IdleEnabled = LightingIdleEnabled,
                    IdleMinutes = LightingIdleMinutes,
                },
                settings => settings.Viper.LightingPower = previous, LoadLightingPower, null, cancellationToken, profile);
            LightingPowerStatusText = AppStrings.Text("RazerHidOperationSaved");
        }
        catch (Exception error) when (RuntimeErrors.IsExpected(error)) { LightingPowerStatusText = ErrorText = error.Message; }
        finally
        {
            _isLightingPowerBusy = false;
            OnPropertyChanged(nameof(CanEditLightingPower));
        }
    }
}
