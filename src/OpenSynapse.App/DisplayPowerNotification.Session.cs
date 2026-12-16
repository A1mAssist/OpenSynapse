namespace OpenSynapse.App;

internal sealed partial class DisplayPowerNotification
{
    internal static bool? GetSessionLockState(uint message, nint change)
    {
        const uint wmWtsSessionChange = 0x02B1;
        if (message != wmWtsSessionChange) return null;

        // WM_WTSSESSION_CHANGE uses 7/8 for lock/unlock. Values 1/2 are
        // console connect/disconnect and must not change the lock state.
        return change switch
        {
            0x7 => true,
            0x8 => false,
            _ => null,
        };
    }
}
