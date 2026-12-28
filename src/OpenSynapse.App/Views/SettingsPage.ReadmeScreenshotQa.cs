#if DEBUG
namespace OpenSynapse.App.Views;

public sealed partial class SettingsPage
{
    internal bool ReadmeKeyboardGamepadReady => _keyboardGamepadUiReady;

    internal Microsoft.UI.Xaml.Controls.ToggleSwitch ShowTrayPerformanceToggle()
    {
        _sections!.Select("SettingsGroupDisplay");
        return TrayPerformanceToggle;
    }

    internal string ReadmeScreenshotLiteState =>
        $"liteToggle={LiteModeToggle.IsOn},liteSetting={Host.BehaviorSettings.LiteModeEnabled}";

    internal async Task RefreshReadmeKeyboardGamepadAsync()
    {
        while (_keyboardGamepadBusy)
        {
            await Task.Delay(50);
        }
        _keyboardGamepadUiReady = false;
        await RefreshKeyboardGamepadUiAsync();
        for (var attempt = 0; attempt < 400 && !_keyboardGamepadUiReady; attempt++)
        {
            await Task.Delay(50);
        }
    }
}
#endif
