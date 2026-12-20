using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerKeyboardViewModel
{
    private bool _gameModeDisableWindowsKey;
    private bool _gameModeDisableAltTab;
    private bool _gameModeDisableAltF4;
    private bool _appliedGameModeDisableWindowsKey;
    private bool _appliedGameModeDisableAltTab;
    private bool _appliedGameModeDisableAltF4;

    private readonly record struct GameModeOptionsState(bool DisableWindowsKey, bool DisableAltTab, bool DisableAltF4);

    /// <summary>
    /// 02D0's Synapse profile stores Win, Alt+Tab and Alt+F4 independently; the
    /// Menu key is always blocked while game mode is active.
    /// </summary>
    public Visibility GameModeOptionsVisibility =>
        RazerProductAliases.Canonical(_connection.ProductId) == 0x02D0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public bool GameModeDisableWindowsKey
    {
        get => _gameModeDisableWindowsKey;
        set => SetField(ref _gameModeDisableWindowsKey, value);
    }

    public bool GameModeDisableAltTab
    {
        get => _gameModeDisableAltTab;
        set => SetField(ref _gameModeDisableAltTab, value);
    }

    public bool GameModeDisableAltF4
    {
        get => _gameModeDisableAltF4;
        set => SetField(ref _gameModeDisableAltF4, value);
    }

    public async Task ApplyGameModeOptionsAsync(CancellationToken cancellationToken = default)
    {
        if (GameModeOptionsVisibility != Visibility.Visible) return;
        var previous = new GameModeOptionsState(
            _appliedGameModeDisableWindowsKey, _appliedGameModeDisableAltTab, _appliedGameModeDisableAltF4);
        var current = new GameModeOptionsState(
            GameModeDisableWindowsKey, GameModeDisableAltTab, GameModeDisableAltF4);
        if (current == previous) return;
        if (_getProfile is null || _saveProfile is null || IsExcludedFromActiveProfile())
        {
            (_appliedGameModeDisableWindowsKey, _appliedGameModeDisableAltTab, _appliedGameModeDisableAltF4) =
                current;
            UpdateGameModeSuppression();
            return;
        }

        var saved = await SaveKeyboardSettingAsync(
            settings =>
            {
                settings.GameModeDisableWindowsKey = current.DisableWindowsKey;
                settings.GameModeDisableAltTab = current.DisableAltTab;
                settings.GameModeDisableAltF4 = current.DisableAltF4;
            },
            settings =>
            {
                settings.GameModeDisableWindowsKey = previous.DisableWindowsKey;
                settings.GameModeDisableAltTab = previous.DisableAltTab;
                settings.GameModeDisableAltF4 = previous.DisableAltF4;
            },
            () =>
            {
                GameModeDisableWindowsKey = previous.DisableWindowsKey;
                GameModeDisableAltTab = previous.DisableAltTab;
                GameModeDisableAltF4 = previous.DisableAltF4;
                UpdateGameModeSuppression();
            },
            revertHardware: null,
            cancellationToken);
        if (!saved) return;
        (_appliedGameModeDisableWindowsKey, _appliedGameModeDisableAltTab, _appliedGameModeDisableAltF4) =
            current;
        UpdateGameModeSuppression();
    }

    private void ApplyGameModeOptionsFromProfile(KeyboardProfileSettings keyboard)
    {
        GameModeDisableWindowsKey = keyboard.GameModeDisableWindowsKey ?? false;
        GameModeDisableAltTab = keyboard.GameModeDisableAltTab ?? false;
        GameModeDisableAltF4 = keyboard.GameModeDisableAltF4 ?? false;
        _appliedGameModeDisableWindowsKey = GameModeDisableWindowsKey;
        _appliedGameModeDisableAltTab = GameModeDisableAltTab;
        _appliedGameModeDisableAltF4 = GameModeDisableAltF4;
        UpdateGameModeSuppression();
    }

    private void UpdateGameModeSuppression()
    {
        if (GameModeOptionsVisibility != Visibility.Visible) return;
        var options = _appliedGameMode
            ? new GameModeSuppressionOptions(
                GameModeDisableWindowsKey,
                DisableMenuKey: true,
                GameModeDisableAltTab,
                GameModeDisableAltF4)
            : (GameModeSuppressionOptions?)null;
        SetGameModeSuppression(options);
    }

    internal void ReleaseGameModeSuppression()
    {
        if (GameModeOptionsVisibility != Visibility.Visible) return;
        SetGameModeSuppression(null);
    }

    private void SetGameModeSuppression(GameModeSuppressionOptions? options)
    {
        try
        {
            GameModeKeyboardSuppressor.SetDeviceOptions(
                $"keyboard:{_connection.DevicePath}", options);
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or
            InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            _diagnostic?.Invoke($"game mode keyboard filter unavailable: {exception.Message}");
        }
    }
}
