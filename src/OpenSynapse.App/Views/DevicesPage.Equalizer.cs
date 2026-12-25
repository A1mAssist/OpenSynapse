using Microsoft.UI.Xaml;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private readonly DispatcherTimer _devicePollTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool _devicePolling;
    private bool _triggerRefreshQueued;

    private void InitializeDevicePolling()
    {
        _devicePollTimer.Tick += async (_, _) => await PollVisibleDeviceAsync(triggersOnly: false);
        Loaded += (_, _) => { _devicePollTimer.Start(); QueueTriggerRefresh(); };
        Unloaded += (_, _) => _devicePollTimer.Stop();
        foreach (var element in new FrameworkElement[] { this, KeyboardPanel, RazerHidDevicePanel, KeyboardTriggers, HidTriggers })
            element.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => QueueTriggerRefresh());
        KeyboardTriggers.DataContextChanged += (_, _) => QueueTriggerRefresh();
        HidTriggers.DataContextChanged += (_, _) => QueueTriggerRefresh();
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
                await hid.RefreshLiveAnalogKeysAsync(() => CanRefreshTriggers(HidTriggers, hid), timeout.Token);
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
