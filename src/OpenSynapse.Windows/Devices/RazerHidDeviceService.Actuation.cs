using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    internal static bool IsAnalogMappingKey(ushort productId, byte buttonId) =>
        RazerAnalogActuationCatalog.IsSupported(productId) && (productId == 0x0244
            ? RazerKeypadInputCatalog.IsAnalogButton(buttonId)
            : productId == 0x02EB ? RazerKeypadKeyCatalog.TartarusV2ProMappingIds.Contains(buttonId)
            : RazerHuntsmanV3ProKeys.TryGetHidUsage(buttonId, out _) &&
              !RazerKeyboardExtraKeyCatalog.ExtraButtonIds(productId).Contains(buttonId));

    public async Task<IReadOnlyDictionary<byte, RazerAnalogActuation>> GetMappingActuationsAsync(
        RazerHidDeviceConnection connection, IReadOnlyList<byte> buttons,
        CancellationToken cancellationToken = default)
    {
        var productId = connection.Definition.ProductId;
        var values = new Dictionary<byte, RazerAnalogActuation>();
        if (buttons.Count == 0 || !RazerAnalogActuationCatalog.IsSupported(productId) || RazerAnalogActuationCatalog.IsFirstGeneration(productId))
            return values;
        var profile = await ResolveActiveProfileIdAsync(connection, cancellationToken).ConfigureAwait(false);
        foreach (var batch in buttons.Where(button => IsAnalogMappingKey(productId, button))
                     .Distinct().Chunk(RazerAnalogKeyProtocol.MaxActuationPointsFor(productId)))
        {
            var table = await GetAnalogKeyActuationPointsAsync(connection, 0, profile, batch, cancellationToken)
                .ConfigureAwait(false);
            if (table.DataType != 0 || table.ClassId != profile)
                throw new InvalidDataException("Actuation readback returned a different profile.");
            foreach (var button in batch)
            {
                var entries = table.Points.Where(point => point.KeyId == button).ToArray();
                if (entries.Length != 1) throw new InvalidDataException("Actuation readback did not return the requested key once.");
                values.Add(button, new(entries[0].ThresholdL, entries[0].ThresholdH));
            }
        }
        return values;
    }

    public Task SetMappingActuationAsync(RazerHidDeviceConnection connection, byte button, byte mode,
        RazerAnalogActuation value, CancellationToken cancellationToken = default,
        bool mirrorActiveSlot = false)
    {
        var productId = connection.Definition.ProductId;
        if (mode > 1 || !IsAnalogMappingKey(productId, button))
            throw new NotSupportedException("This key does not have an editable analog actuation point.");
        RazerAnalogActuationCatalog.Validate(productId, value);
        return RunMappingModeSessionAsync(connection, sessionToken => RunExclusiveAsync(connection, async token =>
        {
            if (productId == 0x0244)
            {
                var runtime = await GetKeypadRuntimeAsync(connection, token).ConfigureAwait(false);
                await runtime.SetActuationAsync(button, mode, value, token).ConfigureAwait(false);
                return;
            }
            var profile = await ResolveActiveProfileIdAsync(connection, token).ConfigureAwait(false);
            if (productId is 0x0266 or 0x0282)
            {
                var current = await GetButtonAssignmentCoreAsync(connection, button, mode, token).ConfigureAwait(false);
                await RazerAnalogActuationTransaction.ApplyAsync(new(current.ThresholdL, current.ThresholdH), value,
                    (band, ct) => ExecuteWithoutResultAsync(connection, RazerHidMappingProtocol.SetAnalogKeyAssignment(
                        profile, button, mode, checked((byte)band.Press), checked((byte)band.Release),
                        current.FunctionId, current.Data.ToArray()), ct),
                    async ct =>
                    {
                        var actual = await GetButtonAssignmentCoreAsync(connection, button, mode, ct).ConfigureAwait(false);
                        if (actual.FunctionId != current.FunctionId || !actual.Data.SequenceEqual(current.Data))
                            throw new InvalidDataException("The keyboard kept a different analog assignment.");
                        return new(actual.ThresholdL, actual.ThresholdH);
                    }, token).ConfigureAwait(false);
            }
            else
            {
                async Task<RazerAnalogActuation> ReadAsync(CancellationToken ct)
                {
                    var actual = await GetAnalogKeyActuationPointsAsync(connection, 0, profile, [button], ct)
                        .ConfigureAwait(false);
                    if (actual.DataType != 0 || actual.ClassId != profile || actual.Points.Count != 1 ||
                        actual.Points[0].KeyId != button)
                        throw new InvalidDataException("Actuation readback returned a different key or profile.");
                    return new(actual.Points[0].ThresholdL, actual.Points[0].ThresholdH);
                }
                await RazerAnalogActuationTransaction.ApplyAsync(await ReadAsync(token).ConfigureAwait(false), value,
                    (band, ct) => SetAnalogKeyActuationPointsAsync(connection, 0, profile,
                        [new(button, band.Release, band.Press)], ct, mirrorActiveSlot),
                    ReadAsync, token).ConfigureAwait(false);
            }
        }, sessionToken), cancellationToken, forWrite: true);
    }
}
