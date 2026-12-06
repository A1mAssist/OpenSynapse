using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Input;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidWorkspace
{
    private KeyboardMappingStartupPolicy? _keyboardMappingPolicy;

    internal KeyboardMappingStartupPolicy KeyboardMappingPolicy => _keyboardMappingPolicy ??= new(
        _getMachineSettings,
        token => SaveKeyboardMappingSettingsAsync(token),
        WindowsLogonSession.ReadId());

    private async Task<bool> SaveKeyboardMappingSettingsAsync(CancellationToken token)
    {
        var saved = false;
        await RunOnDispatcherAsync(async () => saved = await _saveMachineSettingsAsync(token));
        return saved;
    }
}
