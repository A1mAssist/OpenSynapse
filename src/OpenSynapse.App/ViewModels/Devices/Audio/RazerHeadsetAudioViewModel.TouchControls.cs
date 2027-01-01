using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHeadsetAudioViewModel
{
    private ushort? _tapSpeed;
    private bool _hasTapSpeed;
    private int _selectedTapSpeedIndex;

    private static readonly string[] TapSpeedKeys =
    [
        "RazerHeadsetTapSpeedFast",
        "RazerHeadsetTapSpeedNormal",
        "RazerHeadsetTapSpeedSlow",
        "RazerHeadsetTapSpeedSlowest",
    ];

    private bool SupportsTouchControls =>
        IsProtocol40 && RazerProtocol40HeadsetProtocol.SupportsTouchControls(_connection.ProductId);

    public Visibility TapSpeedVisibility =>
        SupportsTouchControls && _hasTapSpeed ? Visibility.Visible : Visibility.Collapsed;

    public bool CanEditTapSpeed => CanEdit && SupportsTouchControls && _hasTapSpeed;

    public IReadOnlyList<string> TapSpeedOptions =>
        RazerProtocol40HeadsetProtocol.TapSpeeds.Select((value, index) =>
            $"{AppStrings.Text(TapSpeedKeys[index])} ({value} ms)").ToArray();

    public int SelectedTapSpeedIndex
    {
        get => _selectedTapSpeedIndex;
        set
        {
            if (value is >= 0 and <= 3) SetField(ref _selectedTapSpeedIndex, value);
        }
    }

    private void ApplyTapSpeed(ushort milliseconds)
    {
        var index = Array.IndexOf(RazerProtocol40HeadsetProtocol.TapSpeeds, milliseconds);
        if (index < 0) return;
        _tapSpeed = milliseconds;
        _hasTapSpeed = true;
        SelectedTapSpeedIndex = index;
        ConfirmAudioSetting(HeadsetAudioSetting.TapSpeed, index);
        OnPropertyChanged(nameof(TapSpeedVisibility));
        OnPropertyChanged(nameof(CanEditTapSpeed));
    }

    [ProfileSetting("headset.tap-speed", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplyTapSpeedAsync(CancellationToken cancellationToken = default)
    {
        if (!CanEditTapSpeed || _tapSpeed is not ushort previous) return;
        var previousIndex = Array.IndexOf(RazerProtocol40HeadsetProtocol.TapSpeeds, previous);
        var requested = RazerProtocol40HeadsetProtocol.TapSpeeds[SelectedTapSpeedIndex];
        if (!await RunMxicWriteAsync(
                (service, token) => ((RazerMxicHeadsetService)service).SetTapSpeedAsync(requested, token),
                cancellationToken))
        {
            SelectedTapSpeedIndex = previousIndex;
            return;
        }

        ApplyTapSpeed(requested);
        await SaveSettingAsync(
            previous,
            requested,
            value => ApplyTapSpeed(value),
            (settings, value) => settings.TapSpeed = value,
            async token =>
            {
                await using var service = OpenMxicService();
                await ((RazerMxicHeadsetService)service).SetTapSpeedAsync(previous, token);
            },
            cancellationToken);
    }

    private async Task WriteProtocol40GestureAsync(CancellationToken cancellationToken)
    {
        var previous = ConfirmedAudioValue(HeadsetAudioSetting.Advanced,
            (Dnd, AutoPause, GestureControl, Dolby, NightMode, VoicePrompts)).GestureControl;
        if (!await RunMxicWriteAsync(
                (service, token) => ((RazerMxicHeadsetService)service).SetAudioGestureControlAsync(
                    GestureControl, token),
                cancellationToken))
        {
            GestureControl = previous;
            return;
        }

        ConfirmAudioSetting(HeadsetAudioSetting.Advanced,
            (Dnd, AutoPause, GestureControl, Dolby, NightMode, VoicePrompts));
        await SaveSettingAsync(
            previous,
            GestureControl,
            value =>
            {
                GestureControl = value;
                ConfirmAudioSetting(HeadsetAudioSetting.Advanced,
                    (Dnd, AutoPause, GestureControl, Dolby, NightMode, VoicePrompts));
            },
            (settings, value) => settings.GestureControl = value,
            async token =>
            {
                await using var service = OpenMxicService();
                await ((RazerMxicHeadsetService)service).SetAudioGestureControlAsync(previous, token);
            },
            cancellationToken);
    }

    private async Task WriteProtocol40DndAndGestureAsync(CancellationToken cancellationToken)
    {
        var previous = ConfirmedAudioValue(HeadsetAudioSetting.Advanced,
            (Dnd, AutoPause, GestureControl, Dolby, NightMode, VoicePrompts));
        var targetDnd = Dnd;
        var targetGesture = GestureControl;
        if (!await RunMxicWriteAsync(async (service, token) =>
                {
                    var dndChanged = targetDnd != previous.Dnd;
                    if (dndChanged) await service.SetAudioDndAsync(targetDnd, token);
                    if (targetGesture == previous.GestureControl) return;
                    try
                    {
                        await ((RazerMxicHeadsetService)service).SetAudioGestureControlAsync(
                            targetGesture, token);
                    }
                    catch when (dndChanged)
                    {
                        try
                        {
                            await service.SetAudioDndAsync(previous.Dnd, CancellationToken.None);
                        }
                        catch (Exception exception) when (IsExpectedException(exception))
                        {
                            _diagnostic?.Invoke(
                                $"headset gesture rollback DND failed: {exception.Message}");
                        }
                        throw;
                    }
                },
                cancellationToken))
        {
            Dnd = previous.Dnd;
            GestureControl = previous.GestureControl;
            return;
        }

        ConfirmAudioSetting(HeadsetAudioSetting.Advanced,
            (Dnd, AutoPause, GestureControl, Dolby, NightMode, VoicePrompts));
        await SaveHeadsetSettingAsync(
            settings => { settings.Dnd = targetDnd; settings.GestureControl = targetGesture; },
            settings => { settings.Dnd = previous.Dnd; settings.GestureControl = previous.GestureControl; },
            () =>
            {
                Dnd = previous.Dnd;
                GestureControl = previous.GestureControl;
                ConfirmAudioSetting(HeadsetAudioSetting.Advanced, previous);
            },
            async token =>
            {
                await using var service = OpenMxicService();
                Exception? failure = null;
                if (targetDnd != previous.Dnd)
                {
                    try
                    {
                        await service.SetAudioDndAsync(previous.Dnd, token);
                    }
                    catch (Exception exception) when (IsExpectedException(exception))
                    {
                        failure = exception;
                    }
                }
                if (targetGesture != previous.GestureControl)
                {
                    try
                    {
                        await ((RazerMxicHeadsetService)service).SetAudioGestureControlAsync(
                            previous.GestureControl, token);
                    }
                    catch (Exception exception) when (IsExpectedException(exception))
                    {
                        failure = failure is null
                            ? exception
                            : new AggregateException(failure, exception);
                    }
                }
                if (failure is not null) throw failure;
            },
            cancellationToken);
    }
}
