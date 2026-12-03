using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

// Preserve the original PID-specific test/entry contract; shared sessions use the product catalog.
internal sealed class RazerOuroborosMappingControl : RazerLegacyMouseMappingControl
{
    internal RazerOuroborosMappingControl(RazerLegacyKeypadIdentity identity,
        Func<string, byte[], int, uint, byte[]>? transfer = null) : base(Validate(identity), transfer) { }

    private static RazerLegacyKeypadIdentity Validate(RazerLegacyKeypadIdentity identity) =>
        identity.ProductId == RazerOuroborosMappingProtocol.ProductId ? identity :
            throw new ArgumentOutOfRangeException(nameof(identity));
}
