namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerKeyboardViewModel
{
    private bool _restoringProfile;

    internal object KeyboardAutoApplyContext =>
        (this, _getProfile?.Invoke(), ProfileNameOverride?.Invoke() ?? _getProfile?.Invoke().ActiveProfileName);

    internal Func<Task<string?>>? PrepareGameModeAutoApply(CancellationToken token) =>
        PrepareKeyboardAutoApply(GameModeEnabled, _appliedGameMode, _hasGameMode,
            value => GameModeEnabled = value, ApplyGameModeAsync, token);

    internal Func<Task<string?>>? PrepareModTapAutoApply(CancellationToken token) =>
        PrepareKeyboardAutoApply(ModTapEnabled, _confirmedModTapEnabled,
            SupportsModTap && _modTapKnown, value => ModTapEnabled = value,
            ApplyModTapAsync, token);

    internal Func<Task<string?>>? PrepareGameModeOptionsAutoApply(CancellationToken token) =>
        PrepareKeyboardAutoApply(
            new GameModeOptionsState(
                GameModeDisableWindowsKey, GameModeDisableAltTab, GameModeDisableAltF4),
            new GameModeOptionsState(
                _appliedGameModeDisableWindowsKey, _appliedGameModeDisableAltTab, _appliedGameModeDisableAltF4),
            GameModeOptionsVisibility == Microsoft.UI.Xaml.Visibility.Visible && CanEditPresetSettings,
            value =>
            {
                GameModeDisableWindowsKey = value.DisableWindowsKey;
                GameModeDisableAltTab = value.DisableAltTab;
                GameModeDisableAltF4 = value.DisableAltF4;
            },
            ApplyGameModeOptionsAsync, token, ActivePreset);

    internal Func<Task<string?>>? PreparePollingAutoApply(CancellationToken token) =>
        PrepareKeyboardAutoApply(SelectedPollingIndex, _appliedPollingIndex, _hasPolling && CanEditPresetSettings,
            value => SelectedPollingIndex = value, ApplyPollingAsync, token, ActivePreset);

    internal Func<Task<string?>>? PrepareBrightnessAutoApply(CancellationToken token) =>
        double.IsFinite(Brightness) && Brightness is >= 0 and <= 100
            ? PrepareKeyboardAutoApply((int)Math.Round(Brightness), _appliedBrightness, _hasBrightness,
                value => Brightness = value, ApplyBrightnessAsync, token)
            : null;

    private Func<Task<string?>>? PrepareKeyboardAutoApply<T>(T draft, T confirmed, bool supported,
        Action<T> restoreDraft, Func<CancellationToken, Task> apply, CancellationToken token, byte? preset = null)
    {
        if (!supported || IsBusy || _restoringProfile || EqualityComparer<T>.Default.Equals(draft, confirmed))
            return null;
        var profile = _getProfile?.Invoke();
        var profileName = ProfileNameOverride?.Invoke() ?? profile?.ActiveProfileName;
        return async () =>
        {
            if (token.IsCancellationRequested || IsBusy || _restoringProfile ||
                preset.HasValue && preset != ActivePreset ||
                !ReferenceEquals(profile, _getProfile?.Invoke()) ||
                profileName != (ProfileNameOverride?.Invoke() ?? profile?.ActiveProfileName))
                return AppStrings.Text("SettingAutoApplyCancelled");
            restoreDraft(draft);
            await apply(token);
            if (!string.IsNullOrEmpty(ErrorText)) return ErrorText;
            return token.IsCancellationRequested || string.IsNullOrEmpty(OperationStatusText)
                ? AppStrings.Text("SettingAutoApplyCancelled") : null;
        };
    }
}
