using Microsoft.UI.Xaml;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Macros;
using OpenSynapse.Windows.Input;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private readonly DispatcherTimer _devicePollTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool _devicePolling;
    private bool _triggerRefreshQueued;
    private readonly DispatcherTimer _dpiHint = new() { Interval = TimeSpan.FromMilliseconds(100) };

    private void InitializeDevicePolling()
    {
        _devicePollTimer.Tick += async (_, _) => await PollVisibleDeviceAsync(triggersOnly: false);
        _dpiHint.Tick += (_, _) => { _dpiHint.Stop(); QueueTriggerRefresh(); };
        Loaded += (_, _) =>
        {
            RazerPrivateKeyInput.Observed += ObserveDpiKey;
            _devicePollTimer.Start();
            QueueTriggerRefresh();
        };
        Unloaded += (_, _) =>
        {
            RazerPrivateKeyInput.Observed -= ObserveDpiKey;
            _devicePollTimer.Stop();
            _dpiHint.Stop();
        };
        foreach (var element in new FrameworkElement[] { this, KeyboardPanel, RazerHidDevicePanel, KeyboardTriggers, HidTriggers })
            element.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => QueueTriggerRefresh());
        KeyboardTriggers.DataContextChanged += (_, _) => QueueTriggerRefresh();
        HidTriggers.DataContextChanged += (_, _) => QueueTriggerRefresh();
        HidDpiStagesAutoApply.DataContextChanged += (_, _) => QueueTriggerRefresh();
        BleDpiAutoApply.DataContextChanged += (_, _) => QueueTriggerRefresh();
    }

    private void ObserveDpiKey(MacroInput input, bool down)
    {
        if (!down || input.DeviceId is <= 0 or > ushort.MaxValue || string.IsNullOrEmpty(input.InstanceId) ||
            !RazerSpecialKeyMap.TryGetLabels((ushort)input.DeviceId, out var keys) ||
            !keys.TryGetValue(input.RazerKeyCode, out var key) ||
            key is not ("SensitivityStageUp" or "SensitivityStageDown" or "CycleUpSensitivityStages")) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (SelectedRazerHidDevice is not { } mouse || !CanRefreshTriggers(HidDpiStagesAutoApply, mouse) ||
                mouse.Connection.Definition.ProductId != input.DeviceId ||
                !StringComparer.OrdinalIgnoreCase.Equals(mouse.InstanceId, input.InstanceId)) return;
            _dpiHint.Stop();
            _dpiHint.Start();
        });
    }

    private void QueueTriggerRefresh()
    {
        if (_triggerRefreshQueued || !IsLoaded) return;
        _triggerRefreshQueued = DispatcherQueue.TryEnqueue(async () =>
        {
            _triggerRefreshQueued = false;
            await PollVisibleDeviceAsync(triggersOnly: true);
        });
    }

    private bool CanRefreshTriggers(FrameworkElement editor, object? model) => model is not null &&
        ReferenceEquals(editor.DataContext, model) && CanPollDevice() && SettingAutoApply.CanRefreshValues(editor);

    private bool CanPollDevice() => IsLoaded && Visibility == Visibility.Visible && Host is { IsMainWindowVisible: true } &&
        DataContext is MainViewModel && !Lifetime.IsCancellationRequested;

    private async Task PollVisibleDeviceAsync(bool triggersOnly)
    {
        if (_devicePolling || !CanPollDevice()) return;
        bool DpiVisible(FrameworkElement editor, object? model) =>
            CanRefreshTriggers(editor, model) && ViewModel.Refresh.IsDisplayAvailable && !ViewModel.Refresh.IsDeviceIoPaused;
        var interval = DpiVisible(HidDpiStagesAutoApply, SelectedRazerHidDevice) || DpiVisible(BleDpiAutoApply, ViewModel.SelectedBle)
            ? TimeSpan.FromMilliseconds(850) : TimeSpan.FromSeconds(2);
        if (_devicePollTimer.Interval != interval) _devicePollTimer.Interval = interval;
        _devicePolling = true;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Lifetime);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            if (KeyboardPanel.Visibility == Visibility.Visible && ViewModel.Accessories.SelectedKeyboard is { } keyboard)
            {
                bool Visible() => CanRefreshTriggers(KeyboardTriggers, keyboard.Analog);
                if (!triggersOnly) await keyboard.RefreshLiveStateAsync(timeout.Token, Visible);
                else if (keyboard.Analog is { SupportsAnalog: true } && Visible())
                    await keyboard.RefreshAnalogProfileAsync(timeout.Token, Visible);
            }
            else if (RazerHidDevicePanel.Visibility == Visibility.Visible && SelectedRazerHidDevice is { } hid)
            {
                if (DpiVisible(HidDpiStagesAutoApply, hid))
                    await hid.RefreshDpiStageAsync(timeout.Token, triggersOnly, () => DpiVisible(HidDpiStagesAutoApply, hid));
                else await hid.RefreshLiveAnalogKeysAsync(() => CanRefreshTriggers(HidTriggers, hid), timeout.Token);
            }
            else if (ViewModel.SelectedBle is { IsLayla: false } ble && DpiVisible(BleDpiAutoApply, ble))
                await ble.RefreshDpiStagesIfDueAsync(timeout.Token, force: triggersOnly, visible: () => DpiVisible(BleDpiAutoApply, ble));
            else if (triggersOnly) return;
            else if (HeadsetAudioPanel.Visibility == Visibility.Visible)
                await HeadsetAudioPanel.PollEqualizerAsync(CanPollDevice, timeout.Token);
            else if (AwBleHeadsetPanel.Visibility == Visibility.Visible && ViewModel.SelectedAwBleHeadset is { } aw)
                await aw.PollEqualizerAsync(() => CanPollDevice() &&
                    AwBleHeadsetPanel.Visibility == Visibility.Visible && ReferenceEquals(ViewModel.SelectedAwBleHeadset, aw), timeout.Token);
            else if (ApBleHeadsetPanel.Visibility == Visibility.Visible && ViewModel.SelectedApBleHeadset is { } ap)
                await ap.PollEqualizerAsync(() => CanPollDevice() &&
                    ApBleHeadsetPanel.Visibility == Visibility.Visible && ReferenceEquals(ViewModel.SelectedApBleHeadset, ap), timeout.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
        finally { _devicePolling = false; }
    }
}
