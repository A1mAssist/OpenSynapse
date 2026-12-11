namespace OpenSynapse.Windows.Lifecycle;

public readonly record struct KeyboardGamepadState(bool Present, bool Disabled);

public static partial class OpenSynapseServiceClient
{
    /// <summary>
    /// Returns null when the machine service is unavailable or predates this
    /// operation. The UI then explains that the installed service is required.
    /// </summary>
    public static async Task<KeyboardGamepadState?> TryGetKeyboardGamepadStatusAsync(
        CancellationToken cancellationToken = default)
    {
        var request = new OpenSynapseServiceRequest(
            OpenSynapseServiceProtocol.Version,
            OpenSynapseServiceProtocol.KeyboardGamepadStatusOperation,
            Enabled: null);

        var response = await SendForResponseAsync(request, cancellationToken).ConfigureAwait(false);
        if (response?.KeyboardGamepadPresent is not { } present ||
            response.KeyboardGamepadDisabled is not { } disabled)
        {
            return null;
        }

        return new KeyboardGamepadState(present, disabled);
    }

    /// <summary>
    /// Null means the service is unavailable, so the caller must not claim the
    /// device changed. False means the service ran and Windows refused the write.
    /// </summary>
    public static async Task<bool?> TrySetKeyboardGamepadEnabledAsync(
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        var request = new OpenSynapseServiceRequest(
            OpenSynapseServiceProtocol.Version,
            OpenSynapseServiceProtocol.SetKeyboardGamepadOperation,
            enabled);

        var response = await SendForResponseAsync(request, cancellationToken).ConfigureAwait(false);
        return response is { Handled: true }
            ? response.Outcome == DedicatedGpuSwitchOutcome.Success
            : null;
    }
}
