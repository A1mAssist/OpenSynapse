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
    private bool _gameModeOptionsAvailable;

    private readonly record struct GameModeOptionsState(bool DisableWindowsKey, bool DisableAltTab, bool DisableAltF4);

    /// <summary>
    /// 02D0's Synapse profile stores Win, Alt+Tab and Alt+F4 independently; the
    /// Menu key is always blocked while game mode is active.
    /// </summary>
    public Visibility GameModeOptionsVisibility =>
        RazerProductAliases.Canonical(_connection.ProductId) == 0x02D0 && _gameModeOptionsAvailable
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

    public Task ApplyGameModeOptionsAsync(CancellationToken cancellationToken = default) =>
        RunOnUiThreadAsync(() => ApplyGameModeOptionsCoreAsync(cancellationToken));

    private async Task ApplyGameModeOptionsCoreAsync(CancellationToken cancellationToken)
    {
        if (GameModeOptionsVisibility != Visibility.Visible || IsFactoryPresetActive) return;
        var preset = ActivePreset;
        GameModeDisableWindowsKey = true;
        var previous = new GameModeOptionsState(
            true, _appliedGameModeDisableAltTab, _appliedGameModeDisableAltF4);
        var current = new GameModeOptionsState(
            true, GameModeDisableAltTab, GameModeDisableAltF4);
        if (current == previous) return;
        AdvanceGameModeVersion();
        var desired = new RazerKeyboardGameModeOptions(
            DisableWindowsKey: true,
            current.DisableAltTab,
            current.DisableAltF4);
        if (!await RunWriteResultAsync(
                (service, token) => service.SetGameModeOptionsAsync(desired, token, preset),
                cancellationToken).ConfigureAwait(true))
        {
            AdvanceGameModeVersion();
            GameModeDisableWindowsKey = previous.DisableWindowsKey;
            GameModeDisableAltTab = previous.DisableAltTab;
            GameModeDisableAltF4 = previous.DisableAltF4;
            UpdateGameModeSuppression();
            return;
        }

        AdvanceGameModeVersion();
        (_appliedGameModeDisableWindowsKey, _appliedGameModeDisableAltTab, _appliedGameModeDisableAltF4) =
            current;
        UpdateGameModeSuppression();
        if (_getProfile is null || _saveProfile is null || IsExcludedFromActiveProfile()) return;

        await SaveKeyboardSettingAsync(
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
                AdvanceGameModeVersion();
                GameModeDisableWindowsKey = previous.DisableWindowsKey;
                GameModeDisableAltTab = previous.DisableAltTab;
                GameModeDisableAltF4 = previous.DisableAltF4;
                (_appliedGameModeDisableWindowsKey, _appliedGameModeDisableAltTab, _appliedGameModeDisableAltF4) =
                    previous;
                UpdateGameModeSuppression();
            },
            async token =>
            {
                await RunWriteResultAsync(
                    (service, rollbackToken) => service.SetGameModeOptionsAsync(
                        new RazerKeyboardGameModeOptions(
                            previous.DisableWindowsKey, previous.DisableAltTab, previous.DisableAltF4),
                        rollbackToken, preset),
                    token);
                AdvanceGameModeVersion();
            },
            cancellationToken);
    }

    private Task ApplyGameModeOptionsFromProfileAsync(
        KeyboardProfileSettings keyboard,
        CancellationToken cancellationToken,
        List<string>? errors = null) =>
        RunOnUiThreadAsync(() => ApplyGameModeOptionsFromProfileCoreAsync(keyboard, cancellationToken, errors));

    private Task ApplyGameModeFromProfileAsync(
        bool gameMode,
        CancellationToken cancellationToken,
        List<string>? errors = null) =>
        RunOnUiThreadAsync(async () =>
        {
            AdvanceGameModeVersion();
            GameModeEnabled = gameMode;
            if (await WriteProfileSettingAsync(
                    "keyboard.game-mode",
                    (service, token) => service.SetGameModeAsync(gameMode, token),
                    cancellationToken,
                    errors))
            {
                _appliedGameMode = gameMode;
                AdvanceGameModeVersion();
            }
            else
            {
                GameModeEnabled = _appliedGameMode;
            }
        });

    private async Task ApplyGameModeOptionsFromProfileCoreAsync(
        KeyboardProfileSettings keyboard,
        CancellationToken cancellationToken,
        List<string>? errors)
    {
        if (!_gameModeOptionsAvailable || IsFactoryPresetActive ||
            keyboard.GameModeDisableWindowsKey is null &&
            keyboard.GameModeDisableAltTab is null &&
            keyboard.GameModeDisableAltF4 is null)
        {
            return;
        }
        var desired = new RazerKeyboardGameModeOptions(
            DisableWindowsKey: true,
            keyboard.GameModeDisableAltTab ?? GameModeDisableAltTab,
            keyboard.GameModeDisableAltF4 ?? GameModeDisableAltF4);
        if (desired.DisableWindowsKey == _appliedGameModeDisableWindowsKey &&
            desired.DisableAltTab == _appliedGameModeDisableAltTab &&
            desired.DisableAltF4 == _appliedGameModeDisableAltF4)
        {
            return;
        }
        AdvanceGameModeVersion();
        if (!await WriteProfileSettingAsync(
                "keyboard.game-mode-options",
                (service, token) => service.SetGameModeOptionsAsync(desired, token, ActivePreset),
                cancellationToken,
                errors))
        {
            return;
        }
        AdvanceGameModeVersion();
        GameModeDisableWindowsKey = desired.DisableWindowsKey;
        GameModeDisableAltTab = desired.DisableAltTab;
        GameModeDisableAltF4 = desired.DisableAltF4;
        _appliedGameModeDisableWindowsKey = GameModeDisableWindowsKey;
        _appliedGameModeDisableAltTab = GameModeDisableAltTab;
        _appliedGameModeDisableAltF4 = GameModeDisableAltF4;
        UpdateGameModeSuppression();
    }

    private void AdvanceGameModeVersion() => Interlocked.Increment(ref _gameModeWriteVersion);

    private void ApplyObservedGameModeOptions(RazerKeyboardGameModeOptions options)
    {
        _gameModeOptionsAvailable = true;
        GameModeDisableWindowsKey = true;
        GameModeDisableAltTab = options.DisableAltTab;
        GameModeDisableAltF4 = options.DisableAltF4;
        _appliedGameModeDisableWindowsKey = true;
        _appliedGameModeDisableAltTab = options.DisableAltTab;
        _appliedGameModeDisableAltF4 = options.DisableAltF4;
        OnPropertyChanged(nameof(GameModeOptionsVisibility));
        UpdateGameModeSuppression();
    }

    private void UpdateGameModeSuppression()
    {
        if (GameModeOptionsVisibility != Visibility.Visible) return;
        // 02D0 executes these shortcuts in firmware; a host hook would mask the real state
        // and keep blocking keys when the app is closed.
        SetGameModeSuppression(null);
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
