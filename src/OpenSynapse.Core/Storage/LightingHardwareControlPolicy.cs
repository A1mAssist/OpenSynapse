namespace OpenSynapse.Core.Storage;

/// <summary>
/// Process-wide switch for Razer lighting HID. It is set once during startup
/// from the saved behavior settings; changing it requires a restart so lighting
/// pumps, profile restores and Chroma hosts all start from the same state.
/// </summary>
public static class LightingHardwareControlPolicy
{
    private static int _disabled;

    public static bool IsDisabled => Volatile.Read(ref _disabled) != 0;

    public static void SetDisabled(bool disabled) =>
        Volatile.Write(ref _disabled, disabled ? 1 : 0);
}
