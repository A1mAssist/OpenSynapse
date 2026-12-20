using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerKeyboardService
{
    public static bool SupportsModTap(ushort productId) =>
        RazerKeyboardModTap.SupportsLegacy(productId);

    private bool SupportsModTapSettings => RazerKeyboardModTap.SupportsLegacy(_productId);

    public async Task<byte> ResolveModTapProfileIdAsync(
        CancellationToken cancellationToken = default)
    {
        using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(_devicePath);
        var response = await QueryAsync(
            RazerKeyboardProtocol.GetActiveProfile,
            "read active profile for Mod Tap",
            cancellationToken).ConfigureAwait(false);
        var profileId = RazerKeyboardProtocol.ReadActiveProfileId(response);
        if (profileId == 0)
        {
            throw new InvalidDataException("The keyboard returned onboard profile slot 0.");
        }
        _profileId = profileId;
        return profileId;
    }

    public async Task<RazerAnalogKeyModTapTable> GetModTapAssignmentsAsync(
        byte profileId,
        CancellationToken cancellationToken = default)
    {
        RequireModTapSettings(profileId);
        var request = RazerAnalogKeyProtocol.CreateGetMultiModTapKeyAssignmentRequest(
            NextTransactionId(),
            profileId,
            RazerKeyboardModTap.GetKeyIds(_productId, layoutId: null));
        var response = await QueryPreparedAsync(
            request, "keyboard mod tap 02:9B", cancellationToken).ConfigureAwait(false);
        var table = RazerAnalogKeyProtocol.ParseMultiModTapKeyAssignments(response);
        if (table.ClassId != profileId)
        {
            throw new InvalidDataException(
                "Mod Tap readback returned a different onboard profile.");
        }
        return table;
    }

    public async Task SetModTapAssignmentsAsync(
        byte profileId,
        IReadOnlyList<RazerAnalogModTapAssignment> assignments,
        CancellationToken cancellationToken = default)
    {
        RequireModTapSettings(profileId);
        ArgumentNullException.ThrowIfNull(assignments);
        if (assignments.Count > RazerAnalogKeyProtocol.MaxModTapAssignments)
        {
            throw new ArgumentOutOfRangeException(
                nameof(assignments), "Too many Mod Tap assignments.");
        }
        var keys = new HashSet<byte>();
        foreach (var assignment in assignments)
        {
            if (assignment.KeyId == 0 || !keys.Add(assignment.KeyId))
            {
                throw new ArgumentException(
                    "Mod Tap assignments require distinct, nonzero key ids.",
                    nameof(assignments));
            }
        }

        var request = RazerAnalogKeyProtocol.CreateSetMultiModTapKeyAssignmentRequest(
            NextTransactionId(), profileId, assignments);
        await QueryPreparedAsync(
            request, "keyboard mod tap 02:1B", cancellationToken).ConfigureAwait(false);
    }

    private void RequireModTapSettings(byte profileId)
    {
        if (!SupportsModTapSettings)
        {
            throw new NotSupportedException(
                "Mod Tap settings are enabled only for Huntsman V3 Pro Mini 8KHz (02D1).");
        }
        if (profileId == 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(profileId), "A verified onboard profile id is required.");
        }
    }
}
