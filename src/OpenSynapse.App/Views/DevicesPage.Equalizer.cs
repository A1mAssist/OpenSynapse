using Microsoft.UI.Xaml;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Macros;
using OpenSynapse.Windows.Input;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private readonly DispatcherTimer _devicePollTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private CancellationTokenSource? _devicePoll;
    private bool _refreshAfterPoll;
    private bool _observingDpi;
    private bool _triggerRefreshQueued;
    private readonly DispatcherTimer _dpiHint = new() { Interval = TimeSpan.FromMilliseconds(100) };
#if DEBUG
    internal bool PollingForQa => _devicePollTimer.IsEnabled && _observingDpi;
#endif

    private void InitializeDevicePolling()
    {
#if DEBUG
        if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_NAVIGATION_QA") == "empty") _razerDriversRequested = true;
#endif
        _devicePollTimer.Tick += async (_, _) => await PollVisibleDeviceAsync(triggersOnly: false);
        _dpiHint.Tick += (_, _) => { _dpiHint.Stop(); QueueTriggerRefresh(); };
        Loaded += (_, _) => UpdateDevicePolling();
        Unloaded += (_, _) => UpdateDevicePolling(false);
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => UpdateDevicePolling());
    }

    internal void UpdateDevicePolling(bool visible = true)
    {
        var active = visible && CanPollDevice() && _deviceRoute is "keyboard" or "razer-hid" or "ble"
            or "headsetaudio" or "awbleheadset" or "apbleheadset" or "pack-mouse";
        var observe = active && _deviceRoute == "razer-hid";
        if (Host is not null && DataContext is MainViewModel model)
            model.RazerHid.SetSelectionVisible(observe, observe ? Lifetime : default);
        if (observe != _observingDpi)
        {
            _observingDpi = observe;
            if (observe) RazerPrivateKeyInput.Observed += ObserveDpiKey;
            else RazerPrivateKeyInput.Observed -= ObserveDpiKey;
            _dpiHint.Stop();
        }
        if (!active)
        {
            _devicePollTimer.Stop();
            _refreshAfterPoll = false;
            _devicePoll?.Cancel();
            _devicePoll = null;
        }
        else if (!_devicePollTimer.IsEnabled)
        {
            _devicePollTimer.Start();
            QueueTriggerRefresh();
        }
    }

    private void ObserveTriggerEditor(FrameworkElement? editor)
    {
        if (editor is null) return;
        editor.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => QueueTriggerRefresh());
        editor.DataContextChanged += (_, _) => QueueTriggerRefresh();
        editor.Loaded += (_, _) => QueueTriggerRefresh();
        if (editor.IsLoaded) QueueTriggerRefresh();
    }

    private void ObserveDpiKey(MacroInput input, bool down)
    {
        if (!down || input.DeviceId is <= 0 or > ushort.MaxValue || string.IsNullOrEmpty(input.InstanceId) ||
            !RazerSpecialKeyMap.TryGetLabels((ushort)input.DeviceId, out var keys) ||
            !keys.TryGetValue(input.RazerKeyCode, out var key) ||
            key is not ("SensitivityStageUp" or "SensitivityStageDown" or "CycleUpSensitivityStages")) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_observingDpi || SelectedRazerHidDevice is not { } mouse || !CanRefreshTriggers(HidDpiStagesAutoApply, mouse) ||
                mouse.Connection.Definition.ProductId != input.DeviceId ||
                !StringComparer.OrdinalIgnoreCase.Equals(mouse.InstanceId, input.InstanceId)) return;
            _dpiHint.Stop();
            _dpiHint.Start();
        });
    }

    private void QueueTriggerRefresh()
    {
        if (_triggerRefreshQueued || !_devicePollTimer.IsEnabled) return;
        _triggerRefreshQueued = DispatcherQueue.TryEnqueue(async () =>
        {
            _triggerRefreshQueued = false;
            await PollVisibleDeviceAsync(triggersOnly: true);
        });
    }

    private bool CanRefreshTriggers(FrameworkElement? editor, object? model) => model is not null && editor is not null &&
        ReferenceEquals(editor.DataContext, model) && CanPollDevice() && SettingAutoApply.CanRefreshValues(editor);

    private bool CanPollDevice() => IsLoaded && IsEnabled && Visibility == Visibility.Visible &&
        Host is { IsMainWindowVisible: true } && DataContext is MainViewModel model &&
        !Lifetime.IsCancellationRequested && model.Refresh.CanReadTelemetry;

    private async Task PollVisibleDeviceAsync(bool triggersOnly)
    {
        if (!_devicePollTimer.IsEnabled || !CanPollDevice()) return;
        if (_devicePoll is not null) { _refreshAfterPoll |= triggersOnly; return; }
        var revision = _deviceSelectionRevision;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Lifetime);
        bool Current() => !timeout.IsCancellationRequested && revision == _deviceSelectionRevision && CanPollDevice();
        bool BleDpiVisible(object? model) => CanRefreshTriggers(BleDpiAutoApply, model) ||
            CanRefreshTriggers(BleDpiStagesAutoApply, model);
        var packVisible = _deviceRoute == "pack-mouse" && PackMouseControls is { CanRefresh: true };
        var interval = packVisible || _deviceRoute == "razer-hid" && CanRefreshTriggers(HidDpiStagesAutoApply, SelectedRazerHidDevice) ||
            _deviceRoute == "ble" && BleDpiVisible(ViewModel.SelectedBle)
            ? TimeSpan.FromMilliseconds(850) : TimeSpan.FromSeconds(2);
        if (_devicePollTimer.Interval != interval) _devicePollTimer.Interval = interval;
        _devicePoll = timeout;
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            if (packVisible && !triggersOnly && PackMouseControls.DataContext is PackMouseViewModel { Editor: PackMouseEditor mouse })
                await mouse.Session.RefreshAsync(timeout.Token);
            else if (_deviceRoute == "keyboard" && ViewModel.Accessories.SelectedKeyboard is { } keyboard)
            {
                bool Visible() => Current() && ReferenceEquals(ViewModel.Accessories.SelectedKeyboard, keyboard) &&
                    CanRefreshTriggers(KeyboardTriggers, keyboard.Analog);
                bool DeadZoneVisible() => Current() && ReferenceEquals(ViewModel.Accessories.SelectedKeyboard, keyboard) &&
                    CanRefreshTriggers(KeyboardDeadZone, keyboard.Analog);
                if (Current() && CanRefreshTriggers(KeyboardPresetProfiles, keyboard))
                    await keyboard.LoadPresetProfilesAsync(timeout.Token);
                if (!triggersOnly) await keyboard.RefreshLiveStateAsync(timeout.Token, Visible, DeadZoneVisible);
                else if (keyboard.Analog is { SupportsAnalog: true } && (Visible() || DeadZoneVisible()))
                    await keyboard.RefreshAnalogProfileAsync(timeout.Token, Visible, DeadZoneVisible);
            }
            else if (_deviceRoute == "razer-hid" && SelectedRazerHidDevice is { ReadingBaseline: false } hid)
            {
                bool Visible(FrameworkElement? editor) => Current() && ReferenceEquals(SelectedRazerHidDevice, hid) &&
                    CanRefreshTriggers(editor, hid);
                if (Visible(HidDpiStagesAutoApply))
                    await hid.RefreshDpiStageAsync(timeout.Token, triggersOnly, () => Visible(HidDpiStagesAutoApply));
                else if (Visible(HidTriggers)) await hid.RefreshLiveAnalogKeysAsync(() => Visible(HidTriggers), timeout.Token);
            }
            else if (_deviceRoute == "ble" && ViewModel.SelectedBle is { IsLayla: false } ble && BleDpiVisible(ble))
                await ble.RefreshDpiStagesIfDueAsync(timeout.Token, force: triggersOnly,
                    visible: () => Current() && ReferenceEquals(ViewModel.SelectedBle, ble) && BleDpiVisible(ble));
            else if (_deviceRoute == "headsetaudio" && HeadsetAudioPanel is { IsLoaded: true } headset)
                await headset.PollEqualizerAsync(Current, timeout.Token);
            else if (_deviceRoute == "awbleheadset" && ViewModel.SelectedAwBleHeadset is { } aw)
                await aw.PollEqualizerAsync(() => Current() && ReferenceEquals(ViewModel.SelectedAwBleHeadset, aw), timeout.Token);
            else if (_deviceRoute == "apbleheadset" && ViewModel.SelectedApBleHeadset is { } ap)
                await ap.PollEqualizerAsync(() => Current() && ReferenceEquals(ViewModel.SelectedApBleHeadset, ap), timeout.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_devicePoll, timeout))
            {
                _devicePoll = null;
                if (_refreshAfterPoll) QueueTriggerRefresh();
                _refreshAfterPoll = false;
            }
        }
    }
}
