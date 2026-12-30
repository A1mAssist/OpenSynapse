using System.Collections.Frozen;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceCatalog
{
    private static void ApplyKeyboardPollingCapabilities(
        Dictionary<ushort, RazerHidDeviceDefinition> devices)
    {
        foreach (var (productId, definition) in devices.ToArray())
        {
            if (definition.Category != DeviceCategory.Keyboard) continue;
            var polling = RazerKeyboardPollingCapabilities.ForProduct(productId);
            var capabilities = definition.SourceCapabilities.ToHashSet(StringComparer.Ordinal);
            var transactions = definition.Transactions.ToDictionary();
            if (polling.IsSupported)
            {
                capabilities.UnionWith(["get_poll_rate", "set_poll_rate", "get_supported_poll_rates"]);
                // Existing high-bank dongle transactions remain intact. These additions
                // admit 0293 / 02EB from their own middleware polling declarations.
                transactions.TryAdd(polling.ReadBuilder, RazerKeyboardPollingCapabilities.DefaultTransaction);
                transactions.TryAdd(polling.WriteBuilder, RazerKeyboardPollingCapabilities.DefaultTransaction);
            }
            else
            {
                capabilities.ExceptWith(["get_poll_rate", "set_poll_rate", "get_supported_poll_rates"]);
                transactions.Remove(RazerHidMouseProtocol.PollingData.Standard.Get.Name);
                transactions.Remove(RazerHidMouseProtocol.PollingData.Standard.Set.Name);
                transactions.Remove(RazerHidMouseProtocol.PollingData.Extended.Get.Name);
                transactions.Remove(RazerHidMouseProtocol.PollingData.Extended.Set.Name);
            }
            devices[productId] = definition
                .WithPollingRates(Array.AsReadOnly(polling.Rates.Reverse().ToArray()))
                .WithCapabilitiesAndTransactions(
                    capabilities.ToFrozenSet(StringComparer.Ordinal), transactions.ToFrozenDictionary());
        }
    }
}
