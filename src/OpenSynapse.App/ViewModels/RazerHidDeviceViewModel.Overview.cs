using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    public async Task LoadSoundbarAsync(CancellationToken cancellationToken = default)
    {
        if (Soundbar is not null) await Soundbar.ReadStateAsync(cancellationToken);
        if (Speaker is not null) await Speaker.LoadNommoAsync(cancellationToken);
    }

    internal static IReadOnlyList<DeviceProtocolDetailViewModel> BuildProtocolDetails(
        RazerHidDeviceConnection connection,
        IReadOnlySet<RazerHidBackendCapability>? unsupported = null,
        IReadOnlyDictionary<string, string>? errors = null)
    {
        if (connection.EndpointState != RazerHidEndpointState.Resolved)
        {
            return [];
        }

        // The diagnostics page only needs the checks that need attention. Listing every
        // declared capability made one mouse look like a wall of protocol rows.
        return connection.Capabilities
            .OrderBy(capability => capability.ToString(), StringComparer.Ordinal)
            .Select(capability =>
            {
                var unsupportedCapability = unsupported?.Contains(capability) ?? false;
                string? reason = null;
                var failed = errors is not null &&
                    errors.TryGetValue(capability.ToString(), out reason);
                var available = !unsupportedCapability && !failed;
                var detail = RazerEndpointContentionException.IsLightingConflict(reason)
                    ? AppStrings.Text("RazerHidLightingContention")
                    : reason ?? AppStrings.Text("DiagnosticProtocolUnavailable");

                return new DeviceProtocolDetailViewModel(
                    $"RazerHidCapability{capability}",
                    available,
                    detail,
                    failed: failed);
            })
            .Where(detail => !detail.IsAvailable)
            .ToArray();
    }
}
