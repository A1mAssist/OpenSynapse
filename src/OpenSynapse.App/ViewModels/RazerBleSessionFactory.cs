using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;

namespace OpenSynapse.App.ViewModels;

/// <summary>Creates Razer BLE sessions without coupling connection setup to the view model.</summary>
public sealed class RazerBleSessionFactory
{
    public RazerBleDeviceViewModel Create(
        RazerBleDevice device,
        Action<string>? diagnostic = null,
        Func<ProfileDocument>? getProfile = null,
        Func<CancellationToken, Task<bool>>? saveProfile = null,
        Func<IReadOnlyList<MacroDefinition>>? localMacros = null,
        Func<string, MacroInput, MacroTriggerMode, MacroPlaybackMode, int, bool,
            MacroSoftwareBinding?, CancellationToken, Task<string?>>? softwareMacroBinder = null,
        Func<string, MacroInput, bool, CancellationToken, Task<string?>>? softwareMacroClearer = null,
        Func<IReadOnlyList<MacroDefinition>>? systemMacros = null,
        RazerLaylaHostActions? laylaHostActions = null) =>
        new(device, diagnostic, getProfile, saveProfile, localMacros,
            softwareMacroBinder, softwareMacroClearer, systemMacros, laylaHostActions, this);

    internal Task<RazerBleDeviceService> OpenAsync(
        RazerBleDevice device,
        Action<string>? diagnostic,
        CancellationToken cancellationToken,
        int? discoveredEditionId) =>
        RazerBleDeviceService.OpenAsync(device, diagnostic, cancellationToken, discoveredEditionId);
}
