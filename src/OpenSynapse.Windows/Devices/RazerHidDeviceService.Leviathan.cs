using System.ComponentModel;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    private async Task<RazerHidDeviceDefinition> ResolveLeviathanDefinitionAsync(
        RazerHidDeviceDefinition definition,
        string devicePath,
        CancellationToken cancellationToken)
    {
        if (definition.ProductId != LeviathanV2XProtocol.ProductId)
        {
            return definition;
        }

        try
        {
            var request = LeviathanV2XProtocol.CreateGetEditionInfo(definition);
            var response = await _transport.QueryPreparedForProductAsync(
                devicePath, definition.ProductId, request, definition.DeviceWait, cancellationToken).ConfigureAwait(false);
            var edition = LeviathanV2XProtocol.ReadEditionInfo(response).Edition;
            return definition.WithDisplayName(LeviathanV2XProtocol.GetEditionDisplayName(edition));
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or
            InvalidOperationException or NotSupportedException or InvalidDataException or UnauthorizedAccessException)
        {
            WriteDiagnostic(definition.ProductId,
                $"optional edition read failed: {exception.GetType().Name}: {exception.Message}");
            return definition;
        }
    }
}
