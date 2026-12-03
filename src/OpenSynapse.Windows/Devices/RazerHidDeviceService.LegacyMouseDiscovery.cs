using System.Collections.Frozen;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    private async Task<RazerHidDeviceConnection?> ProbeLegacyMouseMappingConnectionAsync(
        RazerHidDeviceDefinition definition, WindowsHidDiscovery.HidInterfaceDescriptor[] candidates,
        IReadOnlyList<WindowsHidDiscovery.HidInterfaceDescriptor> interfaces, string physicalDeviceKey,
        bool restartPending, CancellationToken cancellationToken)
    {
        if (restartPending || RazerLegacyMouseMappingCatalog.Find(definition.ProductId) is null) return null;
        try
        {
            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var identity = RazerRzUddTransport.Select(RazerRzUddTransport.Enumerate(), definition.ProductId);
                if (identity is null) return null;
                var connection = CreateLegacyMouseMappingConnection(definition, candidates, interfaces, physicalDeviceKey);
                if (connection is null) return null;
                _ = new RazerLegacyMouseMappingControl(identity.Value).Read();
                return connection;
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            WriteDiagnostic(definition.ProductId, $"legacy mouse mapping channel unavailable: {error.Message}");
            return null;
        }
    }

    internal static RazerHidDeviceConnection? CreateLegacyMouseMappingConnection(
        RazerHidDeviceDefinition definition, IReadOnlyList<WindowsHidDiscovery.HidInterfaceDescriptor> candidates,
        IReadOnlyList<WindowsHidDiscovery.HidInterfaceDescriptor> interfaces, string physicalDeviceKey)
    {
        if (RazerLegacyMouseMappingCatalog.Find(definition.ProductId) is null || candidates.Count == 0) return null;
        var instances = interfaces.Where(item => item.ProductId == definition.ProductId)
            .Select(item => string.IsNullOrWhiteSpace(item.PhysicalDeviceKey)
                ? WindowsHidDiscovery.GetPhysicalDeviceKey(item.DevicePath) : item.PhysicalDeviceKey)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (instances.Length != 1 || !StringComparer.OrdinalIgnoreCase.Equals(instances[0], physicalDeviceKey)) return null;
        // Input-only legacy devices need no modern 91-byte HID channel for their rzudd mapping table.
        return new(definition, candidates[0].DevicePath, physicalDeviceKey, RazerHidEndpointState.Resolved,
            MappingCapabilities, FrozenDictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities>.Empty, null);
    }
}
