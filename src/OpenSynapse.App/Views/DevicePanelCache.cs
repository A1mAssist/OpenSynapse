using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views;

/// <summary>Keep recently visited controls warm, independently of the small section hosts.</summary>
internal sealed class DevicePanelCache
{
    internal const int IdleMilliseconds = 3 * 60 * 1000;
    private readonly Dictionary<FrameworkElement, Entry> _entries = [];
    private readonly DispatcherQueueTimer _timer;
    private readonly Func<bool> _canRelease;
    private readonly Func<FrameworkElement, bool> _hasDraft;
    private readonly Action<FrameworkElement> _unload;
    private readonly Action _releasePage;
    private long? _pageHidden;
    private bool _stopped;

    internal DevicePanelCache(DispatcherQueue queue, Func<bool> canRelease, Func<FrameworkElement, bool> hasDraft,
        Action<FrameworkElement> unload, Action releasePage)
    {
        _canRelease = canRelease;
        _hasDraft = hasDraft;
        _unload = unload;
        _releasePage = releasePage;
        _timer = queue.CreateTimer();
        _timer.IsRepeating = false;
        _timer.Tick += OnTimer;
    }

    private void OnTimer(DispatcherQueueTimer sender, object args) => Trim(Environment.TickCount64);

    internal bool Visible => !_stopped && _pageHidden is null;

    // New x:Load hosts can report the default Visibility.Visible before their first
    // binding pass. Check the actual capability even on that first transition.
    internal static void LoadWhenAvailable(FrameworkElement host, Func<MainViewModel, bool> available, Action load)
    {
        if (host.DataContext is MainViewModel model && available(model)) { load(); return; }
        long token = 0;
        token = host.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => TryLoad());
        host.DataContextChanged += ContextChanged;
        void ContextChanged(FrameworkElement sender, DataContextChangedEventArgs args) => TryLoad();
        void TryLoad()
        {
            if (host.DataContext is not MainViewModel current || !available(current)) return;
            host.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, token);
            host.DataContextChanged -= ContextChanged;
            load();
        }
    }

#if DEBUG
    internal FrameworkElement? Loaded(string name) => _entries.Keys.SingleOrDefault(body => body.Name == name);
#endif

    internal void Track(FrameworkElement body, Func<bool> visible, Action forget)
    {
        var entry = new Entry(visible, forget);
        _entries.Add(body, entry);
        // A flyout or invalid NumberBox text may not yet have reached the view model.
        // A draft belongs to this binding, not to every future device reusing the card.
        body.DataContextChanged += (_, _) => entry.Interacted = false;
        body.GotFocus += (_, _) => entry.Interacted = true;
        body.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => entry.Interacted = true), true);
    }

    internal void SetVisible(bool visible)
    {
        _pageHidden = visible ? null : Environment.TickCount64;
        Update();
    }

    internal void Update()
    {
        if (_stopped) return;
        var now = Environment.TickCount64;
        var pending = _pageHidden.HasValue && !_entries.Values.Any(e => e.Interacted);
        foreach (var entry in _entries.Values)
        {
            if (entry.Interacted || entry.IsVisible()) entry.Hidden = null;
            else { entry.Hidden ??= now; pending = true; }
        }
        if (!pending) _timer.Stop();
        else if (!_timer.IsRunning)
        {
            _timer.Interval = TimeSpan.FromMilliseconds(IdleMilliseconds);
            _timer.Start();
        }
    }

    internal void Trim(long now)
    {
        if (_stopped) return;
        _timer.Stop();
        if (_canRelease())
        {
            if (_pageHidden is { } since && now - since >= IdleMilliseconds &&
                _entries.All(pair => !pair.Value.Interacted && !Protected(pair.Key)))
            {
                _releasePage();
                if (_stopped) return;
            }
            foreach (var (body, entry) in _entries.ToArray())
            {
                if (entry.Interacted || entry.Hidden is not { } hidden || now - hidden < IdleMilliseconds ||
                    entry.IsVisible() || Protected(body)) continue;
                entry.Forget();
                _entries.Remove(body);
                _unload(body);
            }
        }
        Update();
    }

    private bool Protected(FrameworkElement body) => _hasDraft(body) || body.DataContext switch
    {
        PeripheralFirmwareViewModel firmware => firmware.IsBusy,
        SurfaceCalibrationViewModel surface => surface.IsBusy || surface.HasPendingSave || surface.IsSessionActive,
        RazerGamepadViewModel gamepad => gamepad.IsBusy || gamepad.IsCalibrationSampling,
        RazerKeyboardViewModel keyboard => keyboard.IsBusy || keyboard.IsOnboardRecording,
        RazerHidMappingViewModel mapping => mapping.IsBusy || mapping.IsMappingOperationActive,
        RazerHidDeviceViewModel hid => hid.IsBasicBusy || hid.IsDpiBusy || hid.IsDpiStagesBusy ||
            hid.IsOnboardProfileBusy || hid.IsMappingOperationActive || hid.IsLightingBusy,
        RazerHidKrakenViewModel kraken => kraken.IsBusy,
        RazerChromaViewModel chroma => chroma.IsBusy,
        RazerCoolingPadViewModel pad => pad.IsBusy,
        RazerKiyoViewModel camera => camera.IsBusy,
        PhilipsHueViewModel hue => hue.IsBusy,
        RazerIotWorkspace iot => iot.IsScanning,
        BlackSharkHeadsetViewModel blackShark => blackShark.IsBusy,
        RazerApBleHeadsetViewModel ap => ap.IsBusy,
        RazerAwBleHeadsetViewModel aw => aw.IsBusy,
        RazerBleDeviceViewModel ble => ble.IsBusy,
        PackMouseViewModel mouse => mouse.IsEditing,
        RazerHeadsetAudioViewModel headset => headset.IsBusy,
        _ => false,
    };

    internal void Stop()
    {
        _stopped = true;
        _timer.Stop();
        _timer.Tick -= OnTimer;
        _entries.Clear();
    }

    private sealed class Entry(Func<bool> visible, Action forget)
    {
        internal Func<bool> IsVisible { get; } = visible;
        internal Action Forget { get; } = forget;
        internal long? Hidden;
        internal bool Interacted;
    }
}
