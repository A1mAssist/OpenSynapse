using System.Security.Principal;
using OpenSynapse.Core.Profiles;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidWorkspace
{
    private KeyboardMappingStartupPolicy? _keyboardMappingPolicy;

    internal KeyboardMappingStartupPolicy KeyboardMappingPolicy => _keyboardMappingPolicy ??= new(
        _getMachineSettings,
        token => SaveKeyboardMappingSettingsAsync(token),
        ReadLogonId());

    private async Task<bool> SaveKeyboardMappingSettingsAsync(CancellationToken token)
    {
        var saved = false;
        await RunOnDispatcherAsync(async () => saved = await _saveMachineSettingsAsync(token));
        return saved;
    }

    private string? ReadLogonId()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.Groups?.Select(group => group.Value)
            .FirstOrDefault(value => value.StartsWith("S-1-5-5-", StringComparison.Ordinal));
    }
}
