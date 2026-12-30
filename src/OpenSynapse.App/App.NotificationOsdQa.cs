#if DEBUG
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.Runtime;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Sensors;

namespace OpenSynapse.App;

public partial class App
{
    private Window? _notificationQaWindow;

    private bool TryLaunchNotificationOsdQa()
    {
        var output = Environment.GetEnvironmentVariable("OPENSSYNAPSE_NOTIFICATION_QA_OUT");
        if (string.IsNullOrWhiteSpace(output)) return false;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("Notification QA requires an isolated instance.");
        var checks = new List<string>();
        // OPENSSYNAPSE_NOTIFICATION_QA_FLOOD=<ticks> runs an auto-exiting stress pass.
        var floodIterations = int.TryParse(
            Environment.GetEnvironmentVariable("OPENSSYNAPSE_NOTIFICATION_QA_FLOOD"),
            out var parsedFlood) ? parsedFlood : 0;
        var root = new StackPanel { Padding = new Thickness(24), Spacing = 14, Background = (Brush)Resources["CanvasBrush"] };
        root.Children.Add(new TextBlock { Text = "OSD · isolated QA", FontSize = 24 });
        var status = new TextBlock { Text = "STARTING", TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(status, "NotificationQaStatus");
        root.Children.Add(status);
        _notificationOsd = new NotificationOsdWindow();

        void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
            checks.Add(message);
        }
        void Report(string text)
        {
            status.Text = text;
            var osd = WinRT.Interop.WindowNative.GetWindowHandle(_notificationOsd).ToInt64();
            File.WriteAllText(output, JsonSerializer.Serialize(new { status = text, checks, pid = Environment.ProcessId, osd },
                new JsonSerializerOptions { WriteIndented = true }));
        }
        void AddButton(string title, string id, Action action)
        {
            var button = new Button { Content = title };
            AutomationProperties.SetAutomationId(button, id);
            button.Click += (_, _) =>
            {
                try { action(); Report("READY · " + id); }
                catch (Exception error) { Report("FAILED · " + error); }
            };
            root.Children.Add(button);
        }
        AddButton("Rapid mode switches", "QaOsdModes", () =>
        {
            var foreground = QaOsdGetForegroundWindow();
            OnBladePerformanceModeChangedByUser(BladePerformanceMode.Balanced);
            OnBladePerformanceModeChangedByUser(BladePerformanceMode.Silent);
            OnBladePerformanceModeChangedByUser(BladePerformanceMode.Performance);
            Check(_notificationOsd.CurrentNotifications.Count(item => item.Tag == "performance-mode") == 1, "Rapid mode switches replace the previous mode");
            Check(_notificationOsd.CurrentNotifications[0].Body == AppStrings.Text("Text_C1DB7AE1"), "The latest performance mode is displayed");
            Check(QaOsdGetForegroundWindow() == foreground, "Showing the OSD preserves the foreground window");
            var work = Microsoft.UI.Windowing.DisplayArea.Primary.WorkArea;
            var scale = QaOsdGetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(_notificationOsd)) / 96d;
            var margin = (int)Math.Round(16 * scale);
            Check(_notificationOsd.AppWindow.Position.X + _notificationOsd.AppWindow.Size.Width == work.X + work.Width - margin &&
                _notificationOsd.AppWindow.Position.Y + _notificationOsd.AppWindow.Size.Height == work.Y + work.Height - margin,
                "OSD is anchored to the primary work area's bottom-right, above the taskbar");
            var center = new global::Windows.Graphics.PointInt32(
                _notificationOsd.AppWindow.Position.X + _notificationOsd.AppWindow.Size.Width / 2,
                _notificationOsd.AppWindow.Position.Y + _notificationOsd.AppWindow.Size.Height / 2);
            Check(QaOsdGetAncestor(QaOsdWindowFromPoint(center), 2) != WinRT.Interop.WindowNative.GetWindowHandle(_notificationOsd),
                "Native hit-testing passes through the OSD");
        });
        AddButton("Combined changes", "QaOsdCombined", () =>
        {
            OnBladePerformanceModeChangedByUser(BladePerformanceMode.Silent);
            OnBladeGamingModeChangedByUser(true);
            OnInternalDisplayRefreshRateChangedByUser(240);
            Check(_notificationOsd.CurrentNotifications.Count == 3, "Different setting changes share one bounded panel");
        });
        AddButton("Macro started", "QaOsdMacro", () =>
            OnMacroContinuousPlaybackStarted("持续宏正在运行", "按住循环已开始。按 Ctrl + Shift + Esc 停止宏播放。"));
        AddButton("Peripheral low battery", "QaOsdBattery", () =>
            ShowNotification(AppStrings.Text("PeripheralLowBatteryTitle"),
                AppStrings.FormatText("PeripheralLowBatteryBody", "Razer Viper V3 Pro", 10), "battery-qa"));
        AddButton("Profile changed", "QaOsdProfile", () => OnProfileSwitchNotificationRequested(
            AppStrings.Text("OsdProfileSwitchedTitle"), AppStrings.FormatText("OsdProfileSwitchedBody", "游戏配置 · FPS")));
        AddButton("Notifications disabled", "QaOsdDisabled", () =>
        {
            var before = _notificationOsd.CurrentNotifications.ToArray();
            _behaviorSettings.ModeChangeNotificationsEnabled = false;
            _behaviorSettings.MacroPlaybackNotificationsEnabled = false;
            OnBladePerformanceModeChangedByUser(BladePerformanceMode.Balanced);
            OnProfileSwitchNotificationRequested("disabled", "disabled");
            OnMacroContinuousPlaybackStarted("disabled", "disabled");
            Check(before.SequenceEqual(_notificationOsd.CurrentNotifications), "Disabled mode, profile and macro notifications do not publish");
            _behaviorSettings.ModeChangeNotificationsEnabled = true;
            _behaviorSettings.MacroPlaybackNotificationsEnabled = true;
        });
        AddButton("Verify expired", "QaOsdExpired", () =>
        {
            Check(_notificationOsd.CurrentNotifications.Count == 0, "Expired notifications are removed");
            Check(!_notificationOsd.IsExpiryTimerRunning, "Hidden OSD has no running timer");
            Check(!QaOsdIsWindowVisible(WinRT.Interop.WindowNative.GetWindowHandle(_notificationOsd)), "OSD hides after the expiry deadline");
        });
        AddButton("Standard size", "QaOsdStandard", () =>
        {
            _behaviorSettings.NotificationOsdCompact = false;
            PreviewNotificationOsd();
            var scale = QaOsdGetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(_notificationOsd)) / 96d;
            Check(_notificationOsd.AppWindow.Size.Width == (int)Math.Ceiling(360 * scale), "Standard size uses a 360 DIP card");
        });
        AddButton("Compact with custom duration", "QaOsdCustom", () =>
        {
            _behaviorSettings.NotificationOsdCompact = true;
            _behaviorSettings.NotificationOsdDurationSeconds = 3;
            PreviewNotificationOsd();
            var scale = QaOsdGetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(_notificationOsd)) / 96d;
            Check(_notificationOsd.AppWindow.Size.Width == (int)Math.Ceiling(300 * scale), "Compact size uses a 300 DIP card");
            var remaining = _notificationOsd.CurrentNotifications.Single(item => item.Tag == "osd-preview").ExpiresAt - Environment.TickCount64;
            Check(remaining is > 2500 and <= 3000, "Preview honors the chosen display duration");
        });
        _notificationQaWindow = new Window { Title = "OpenSynapse Notification QA", Content = root };
        _notificationQaWindow.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(510, 700));
        _notificationQaWindow.Closed += (_, _) => CloseNotificationOsd();
        root.Loaded += async (_, _) =>
        {
            try
            {
                var state = new OsdNotificationState();
                Check(state.Publish("mode", "mode", "old", 0, 2000), "A new notification requests a paint");
                Check(state.Publish("mode", "mode", "latest", 1000, 2000), "Changed text requests a paint");
                Check(!state.RemoveExpired(2000), "An early timer tick removes nothing");
                Check(state.Items.Count == 1 && state.Items[0].Body == "latest", "An old timer deadline cannot dismiss a newer mode");
                Check(state.Remaining(2000) == TimeSpan.FromSeconds(1), "Replacement restarts the display duration");
                var dedup = new OsdNotificationState();
                Check(dedup.Publish("mode", "mode", "same", 1000, 2000), "A new notification requests a paint");
                Check(!dedup.Publish("mode", "mode", "same", 1500, 2000), "Repeating the visible notification skips the paint");
                Check(dedup.Remaining(1500) == TimeSpan.FromSeconds(2), "A repeated notification extends its deadline");
                var stale = new OsdNotificationState();
                stale.Publish("old", "title", "old", 0, 1000);
                stale.Publish("top", "title", "top", 500, 2000);
                Check(stale.Publish("top", "title", "top", 1500, 2000),
                    "A repeated top notification still repaints when an older row expired");
                state.Publish("battery", "battery", "10%", 2000, 4000);
                state.RemoveExpired(3000);
                Check(state.Items.Count == 1 && state.Items[0].Tag == "battery", "Battery notification keeps its independent deadline");
                state.RemoveExpired(6000);
                Check(state.Remaining(6000) is null, "An empty panel requests no timer");
                for (var i = 0; i < 20; i++) state.Publish(i.ToString(), "title", "body", 7000, 2000);
                Check(state.Items.Count == 3 && state.Items[0].Tag == "19", "Bursts are bounded and retain the latest messages without a queue");
                state.Clear();
                Check(state.Items.Count == 0, "Closing clears all retained notifications");
                var handle = WinRT.Interop.WindowNative.GetWindowHandle(_notificationOsd);
                var style = QaOsdGetWindowLongPtr(handle, -20).ToInt64();
                Check((style & 0x080800A0) == 0x080800A0, "OSD is non-activating, click-through, layered and hidden from switchers");
                Report("READY");
                if (floodIterations > 0)
                {
                    // The first OSD measures its contents. Leave the QA window's Loaded layout pass first.
                    await Task.Yield();
                    await CheckShortcutFeedbackAsync(Check);
                    var floodStarted = Environment.TickCount64;
                    var tick = 0;
                    var timer = _notificationQaWindow.DispatcherQueue.CreateTimer();
                    timer.Interval = TimeSpan.FromMilliseconds(5);
                    timer.IsRepeating = true;
                    timer.Tick += (_, _) =>
                    {
                        try
                        {
                            tick++;
                            switch (tick % 6)
                            {
                                case 0: OnBladePerformanceModeChangedByUser(BladePerformanceMode.Balanced); break;
                                case 1: OnBladeTouchpadChangedByUser(true); break;
                                case 2: OnInternalDisplayRefreshRateChangedByUser(240); break;
                                case 3: OnBladePerformanceModeChangedByUser(BladePerformanceMode.Silent); break;
                                case 4: OnBladeTouchpadChangedByUser(false); break;
                                default: OnInternalDisplayRefreshRateChangedByUser(60); break;
                            }
                            if (tick < floodIterations) return;
                            timer.Stop();
                            var osd = _notificationOsd!;
                            var osdHandle = WinRT.Interop.WindowNative.GetWindowHandle(osd);
                            Check(QaOsdIsWindowVisible(osdHandle),
                                "Rapid OSD updates keep the panel visible");
                            var center = new global::Windows.Graphics.PointInt32(
                                osd.AppWindow.Position.X + osd.AppWindow.Size.Width / 2,
                                osd.AppWindow.Position.Y + osd.AppWindow.Size.Height / 2);
                            Check(QaOsdGetAncestor(QaOsdWindowFromPoint(center), 2) != osdHandle,
                                "Rapid OSD updates stay click-through");
                            Check(osd.DebugRenderCount < tick,
                                "Rapid OSD updates are coalesced into fewer paints than requests");
                            Check(osd.DebugTopmostCount == 1 && osd.DebugHideCount == 0,
                                "Rapid updates do not toggle the topmost or visibility state");
                            Check(osd.DebugEntranceCount == (new global::Windows.UI.ViewManagement.UISettings().AnimationsEnabled ? 1 : 0) &&
                                osd.DebugEntranceSettled && QaOsdGetLayeredWindowAttributes(osdHandle, out _, out var alpha, out _) && alpha == 255,
                                "OSD respects system motion, reaches full opacity and never restarts on rapid updates");
                            var work = Microsoft.UI.Windowing.DisplayArea.Primary.WorkArea;
                            var scale = QaOsdGetDpiForWindow(osdHandle) / 96d;
                            var margin = (int)Math.Round(16 * scale);
                            Check(osd.AppWindow.Position.X + osd.AppWindow.Size.Width == work.X + work.Width - margin &&
                                osd.AppWindow.Position.Y + osd.AppWindow.Size.Height == work.Y + work.Height - margin &&
                                osd.AppWindow.Size.Height < work.Height,
                                "Rapid OSD updates stay bottom-right aligned at content height");
                            Report($"FLOOD DONE ticks={tick} elapsed={Environment.TickCount64 - floodStarted} " +
                                $"render={osd.DebugRenderCount} hide={osd.DebugHideCount} " +
                                $"move={osd.DebugMoveResizeCount} topmost={osd.DebugTopmostCount} " +
                                $"size={osd.AppWindow.Size.Width}x{osd.AppWindow.Size.Height}");
                            var exit = _notificationQaWindow.DispatcherQueue.CreateTimer();
                            exit.Interval = TimeSpan.FromMilliseconds(3500);
                            exit.IsRepeating = false;
                            exit.Tick += async (_, _) =>
                            {
                                try
                                {
                                    osd = _notificationOsd!;
                                    Check(!QaOsdIsWindowVisible(WinRT.Interop.WindowNative.GetWindowHandle(osd)) &&
                                        osd.DebugHideCount == 1,
                                        "The stress run hides once after the final deadline");
                                    var summary = $"FLOOD SETTLED render={osd.DebugRenderCount} hide={osd.DebugHideCount} " +
                                        $"move={osd.DebugMoveResizeCount} topmost={osd.DebugTopmostCount} visible=False";
                                    osd.ShowNotification("Retry", "", "retry");
                                    if (new global::Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
                                        Check(!osd.DebugEntranceSettled && QaOsdGetLayeredWindowAttributes(osdHandle, out _, out var initial, out _) && initial is > 0 and < 255,
                                            "A fresh OSD starts translucent after the previous one expired");
                                    osd.Dismiss("retry");
                                    Check(osd.DebugEntranceSettled && !osd.IsExpiryTimerRunning && !QaOsdIsWindowVisible(osdHandle),
                                        "Dismissing mid-entrance stops both timers and clears the offset");
                                    OnBladePerformanceModeChangedByUser(BladePerformanceMode.Balanced);
                                    await Task.Delay(250);
                                    await CaptureElementAsync((FrameworkElement)osd.Content, Path.ChangeExtension(output, ".png"),
                                        osd.AppWindow.Size.Width, osd.AppWindow.Size.Height);
                                    osd.Dismiss("performance-mode");
                                    if (new global::Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
                                    {
                                        await Task.Delay(65);
                                        Check(QaOsdGetLayeredWindowAttributes(osdHandle, out _, out var fading, out _) && fading is > 0 and < 255 &&
                                            osd.DebugExitingWithContent && osd.CurrentNotifications.Count == 0,
                                            "The last row stays painted while the empty OSD slides down and fades");
                                        OnBladePerformanceModeChangedByUser(BladePerformanceMode.Silent);
                                        Check(QaOsdGetLayeredWindowAttributes(osdHandle, out _, out var resumed, out _) && resumed == fading,
                                            "A notification during fade-out resumes from the current opacity");
                                        await Task.Delay(250);
                                        Check(osd.DebugHideCount == 2 && osd.DebugEntranceSettled && QaOsdIsWindowVisible(osdHandle) &&
                                            osd.CurrentNotifications.Single().Body == PerformanceModeName(BladePerformanceMode.Silent),
                                            "The replaced exit never hides the new mode");
                                        osd.Dismiss("performance-mode");
                                        await Task.Delay(220);
                                    }
                                    Check(osd.DebugHideCount == 3 && osd.DebugEntranceSettled && !osd.IsExpiryTimerRunning && !QaOsdIsWindowVisible(osdHandle),
                                        "The last dismissal hides once and leaves both timers stopped");
                                    Report(summary);
                                }
                                catch (Exception settledError)
                                {
                                    Report("FLOOD FAILED · " + settledError);
                                    Environment.Exit(1);
                                }
                                Environment.Exit(0);
                            };
                            exit.Start();
                        }
                        catch (Exception floodError)
                        {
                            timer.Stop();
                            Report("FLOOD FAILED · " + floodError);
                            Environment.Exit(1);
                        }
                    };
                    timer.Start();
                }
            }
            catch (Exception error)
            {
                Report("FAILED · " + error);
                if (floodIterations > 0) Environment.Exit(1);
            }
        };
        if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_QA_NO_FOREGROUND") == "1")
        {
            _notificationQaWindow.AppWindow.IsShownInSwitchers = false;
            _notificationQaWindow.AppWindow.Move(new global::Windows.Graphics.PointInt32(-20000, -20000));
        }
        _notificationQaWindow.AppWindow.Show(false);
        return true;
    }

    private async Task CheckShortcutFeedbackAsync(Action<bool, string> check)
    {
        await CheckOneTimeChargeAsync(check);
        await using var model = new MainViewModel(
            DispatchProxy.Create<IDeviceDiscovery, ProfileSwitchQaNoIo>(),
            DispatchProxy.Create<IRazerDeviceTelemetryReader, ProfileSwitchQaNoIo>(),
            DispatchProxy.Create<IPerformanceMonitor, ProfileSwitchQaNoIo>(), liteMode: true);
        var rows = _notificationOsd!.CurrentNotifications;
        check(BladeWorkspace.NextRefreshRate(60, [60, 120], new HashSet<int> { 240 }) == 120 &&
            BladeWorkspace.NextRefreshRate(60, [], null) is null, "A changed panel cannot break the shortcut cycle");
        var rate = _refreshFeedback.Begin(this, SwitchingTo("240 Hz"), default);
        check(rows[0].Title == AppStrings.Text("Text_8423206D") && rows[0].Body.Contains("240 Hz"),
            "The requested refresh rate is pending, not reported as applied");
        await rate.RunAsync(async () =>
        {
            await Task.Yield();
            OnInternalDisplayRefreshRateChangedByUser(120);
        });
        check(rows.Single().Body == AppStrings.FormatText("RefreshRateNotification", 120),
            "The actual rate replaces the prediction in the same row");

        model.Blade.State._bladeOneTimeFullChargeEnabled = false;
        await _chargeFeedback.Begin(this, Toggling(false), default).RunAsync(() => model.Blade.ToggleOneTimeFullChargeAsync());
        check(model.HasDeviceError && rows[0].Body == AppStrings.Text("ShortcutApplyFailed"),
            "A caught device error replaces pending feedback with failure");

        var old = RequestPerformanceShortcut(model.Blade, default);
        var release = new TaskCompletionSource();
        var executing = old.RunAsync(async () =>
        {
            await release.Task;
            OnBladePerformanceModeChangedByUser(BladePerformanceMode.Silent);
        });
        var latest = RequestPerformanceShortcut(model.Blade, default);
        release.SetResult();
        await executing;
        check(!old.Failed && rows.All(row => row.Tag != "performance-mode"),
            "Neither a queued hotkey nor an older confirmation announces a mode");
        await latest.RunAsync(async () =>
        {
            await Task.Delay(900);
            check(rows.All(row => row.Tag != "performance-mode"), "A slow mode switch stays silent until confirmed");
            OnBladePerformanceModeChangedByUser(BladePerformanceMode.Balanced);
        });
        var confirmed = rows.Single(row => row.Tag == "performance-mode");
        check(confirmed.Title == AppStrings.Text("Text_98C30F5D") && confirmed.Body == PerformanceModeName(BladePerformanceMode.Balanced),
            "Only the confirmed mode name is announced");

        var replaced = RequestPerformanceShortcut(model.Blade, default);
        var pending = new TaskCompletionSource();
        var waiting = replaced.RunAsync(() => pending.Task);
        await model.Blade.ApplyActivePerformanceModeAsync(BladePerformanceMode.Balanced, default);
        pending.SetResult();
        await waiting;
        check(!replaced.Failed && rows.Contains(confirmed), "A superseded shortcut leaves the last confirmed mode alone");
        var failed = RequestPerformanceShortcut(model.Blade, default);
        await failed.RunAsync(() => Task.CompletedTask);
        check(failed.Failed && rows.Single(row => row.Tag == "performance-mode").Body == AppStrings.Text("ShortcutApplyFailed"),
            "A failed mode switch still reports the error");

        using var stop = new CancellationTokenSource();
        var cancelled = _gamingFeedback.Begin(this, Toggling(true), stop.Token);
        await cancelled.RunAsync(() => { stop.Cancel(); return Task.CompletedTask; });
        check(!cancelled.Failed && rows.All(row => row.Tag != "gaming-mode"), "Cancellation removes only the pending row");
        var before = rows.ToArray();
        _behaviorSettings.ModeChangeNotificationsEnabled = false;
        await _touchpadFeedback.Begin(this, Toggling(true), default).RunAsync(() =>
        {
            OnBladeTouchpadChangedByUser(false);
            return Task.CompletedTask;
        });
        await _gamingFeedback.Begin(this, Toggling(false), default).RunAsync(() => Task.CompletedTask);
        _behaviorSettings.ModeChangeNotificationsEnabled = true;
        check(before.SequenceEqual(rows), "Disabled shortcuts stay silent for pending, confirmed and failed writes");
    }

    private static async Task CheckOneTimeChargeAsync(Action<bool, string> check)
    {
        var reader = DispatchProxy.Create<IRazerDeviceTelemetryReader, ChargeQaReader>();
        var hardware = (ChargeQaReader)reader;
        await using var model = new MainViewModel(
            DispatchProxy.Create<IDeviceDiscovery, ProfileSwitchQaNoIo>(), reader,
            DispatchProxy.Create<IPerformanceMonitor, ProfileSwitchQaNoIo>(), liteMode: true);
        var blade = model.Blade;
        var on = new RazerDeviceTelemetry(null, null, null, null, 80, null, null, null, null, null,
            [], DateTimeOffset.Now, BladeOneTimeFullChargeEnabled: true);
        blade.ApplyTelemetry(on);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scan = model.Refresh.RunDeviceOperationAsync(_ => release.Task, default);
        var turnOff = blade.ApplyOneTimeFullChargeAsync(false);
        blade.ApplyTelemetry(on);
        release.SetResult();
        check(!blade.OneTimeFullChargeEnabled && !blade.CanApplyOneTimeFullCharge && !turnOff.IsCompleted,
            "A refresh cannot overwrite a pending charge switch");
        await Task.WhenAll(scan, turnOff);
        await blade.ApplyOneTimeFullChargeAsync(false);
        check(hardware.Writes is [false] && blade.ConfirmedOneTimeFullCharge == false,
            "One click clears the override exactly once, even when a scan owns the gate");
        await blade.ToggleOneTimeFullChargeAsync();
        blade.ApplyTelemetry(on with { BladeChargeLimitPercent = 100 });
        check(blade.CanApplyOneTimeFullCharge, "An active override can still be cleared without a limit");
        hardware.Fail = true;
        await blade.ApplyOneTimeFullChargeAsync(false);
        check(model.HasDeviceError && blade.OneTimeFullChargeEnabled && blade.CanApplyOneTimeFullCharge,
            "A failed charge change restores the confirmed state and allows retry");
        hardware.Fail = false;
        await blade.ApplyOneTimeFullChargeAsync(false);
        check(hardware.Writes is [false, true, false, false] && !blade.CanSetOneTimeFullCharge,
            "The shortcut and UI agree; a disabled limiter blocks re-enabling the override");
    }

    public class ChargeQaReader : ProfileSwitchQaNoIo
    {
        internal List<bool> Writes { get; } = [];
        internal bool Fail;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name != nameof(IRazerDeviceTelemetryReader.SetBladeOneTimeFullChargeAsync))
                return base.Invoke(targetMethod, args);
            var enabled = (bool)args![1]!;
            Writes.Add(enabled);
            if (Fail) throw new InvalidOperationException("QA charge write failed");
            return ValueTask.FromResult(enabled);
        }
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr QaOsdGetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "GetLayeredWindowAttributes")]
    private static extern bool QaOsdGetLayeredWindowAttributes(IntPtr window, out uint key, out byte alpha, out uint flags);
    [DllImport("user32.dll", EntryPoint = "IsWindowVisible")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QaOsdIsWindowVisible(IntPtr window);
    [DllImport("user32.dll", EntryPoint = "GetForegroundWindow")]
    private static extern IntPtr QaOsdGetForegroundWindow();
    [DllImport("user32.dll", EntryPoint = "GetDpiForWindow")]
    private static extern uint QaOsdGetDpiForWindow(IntPtr window);
    [DllImport("user32.dll", EntryPoint = "WindowFromPoint")]
    private static extern IntPtr QaOsdWindowFromPoint(global::Windows.Graphics.PointInt32 point);
    [DllImport("user32.dll", EntryPoint = "GetAncestor")]
    private static extern IntPtr QaOsdGetAncestor(IntPtr window, uint flags);
}
#endif
