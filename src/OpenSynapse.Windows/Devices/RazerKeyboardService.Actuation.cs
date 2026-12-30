using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerKeyboardService
{
    public async Task<IReadOnlyDictionary<byte, RazerAnalogActuation>> GetMappingActuationsAsync(
        IReadOnlyList<byte> buttons, CancellationToken cancellationToken = default, byte? profileId = null)
    {
        var values = new Dictionary<byte, RazerAnalogActuation>();
        if (buttons.Count == 0 || RazerProductAliases.IsBleAlias(_requestedProductId) ||
            !RazerAnalogActuationCatalog.IsSupported(_productId)) return values;
        var profile = await AnalogProfileAsync(profileId, cancellationToken).ConfigureAwait(false);
        foreach (var batch in buttons.Where(button => RazerHidDeviceService.IsAnalogMappingKey(_productId, button))
                     .Distinct().Chunk(RazerAnalogKeyProtocol.MaxActuationPointsFor(_productId)))
        {
            var response = await QueryPreparedAsync(RazerAnalogKeyProtocol.CreateGetMultiAnalogKeyActuationPointRequest(
                NextTransactionId(), 0, profile, batch), "analog actuation 02:99", cancellationToken).ConfigureAwait(false);
            var table = RazerAnalogKeyProtocol.ParseMultiAnalogKeyActuationPoints(response);
            if (table.DataType != 0 || table.ClassId != profile || table.Points.Count != batch.Length)
                throw new InvalidDataException("Actuation readback returned a different profile or key count.");
            foreach (var button in batch)
            {
                var entries = table.Points.Where(point => point.KeyId == button).ToArray();
                if (entries.Length != 1) throw new InvalidDataException("Actuation readback did not return the requested key once.");
                values.Add(button, new(entries[0].ThresholdL, entries[0].ThresholdH));
            }
        }
        return values;
    }

    public async Task SetMappingActuationAsync(byte button, byte mode, RazerAnalogActuation value,
        CancellationToken cancellationToken = default, byte? profileId = null)
    {
        if (mode > 1 || RazerProductAliases.IsBleAlias(_requestedProductId) ||
            !RazerHidDeviceService.IsAnalogMappingKey(_productId, button))
            throw new NotSupportedException("This key does not have an editable analog actuation point.");
        RazerAnalogActuationCatalog.Validate(_productId, value);
        var profile = await AnalogProfileAsync(profileId, cancellationToken).ConfigureAwait(false);
        EnsureWritableProfile(profile);
        async Task<RazerAnalogActuation> ReadAsync(CancellationToken ct)
        {
            var response = await QueryPreparedAsync(RazerAnalogKeyProtocol.CreateGetMultiAnalogKeyActuationPointRequest(
                NextTransactionId(), 0, profile, [button]), "analog actuation 02:99", ct).ConfigureAwait(false);
            var table = RazerAnalogKeyProtocol.ParseMultiAnalogKeyActuationPoints(response);
            if (table.DataType != 0 || table.ClassId != profile || table.Points.Count != 1 || table.Points[0].KeyId != button)
                throw new InvalidDataException("Actuation readback returned a different key or profile.");
            return new(table.Points[0].ThresholdL, table.Points[0].ThresholdH);
        }
        await RazerAnalogActuationTransaction.ApplyAsync(await ReadAsync(cancellationToken).ConfigureAwait(false), value,
            async (band, ct) =>
            {
                await QueryPreparedAsync(RazerAnalogKeyProtocol.CreateSetMultiAnalogKeyActuationPointRequest(
                    NextTransactionId(), 0, profile, [new(button, band.Release, band.Press)]),
                    "analog actuation 02:19", ct).ConfigureAwait(false);
            }, ReadAsync, cancellationToken).ConfigureAwait(false);
    }
}
