using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;

namespace OpenSynapse.App;

public partial class App
{
    private readonly BladeShortcutFeedback _performanceFeedback = new("performance-mode", "Text_98C30F5D");
    private readonly BladeShortcutFeedback _gamingFeedback = new("gaming-mode", "Text_EED40F9C");
    private readonly BladeShortcutFeedback _touchpadFeedback = new("touchpad", "Text_19D052FF");
    private readonly BladeShortcutFeedback _chargeFeedback = new("one-time-charge", "Text_6F8CB285");
    private readonly BladeShortcutFeedback _refreshFeedback = new("refresh-rate", "Text_8423206D");

    private string PerformanceModeName(BladePerformanceMode mode) =>
        AppStrings.Text(BladeWorkspace.BladePerformanceModeTextKey(mode, _activeBladeProductId));

    private static string SwitchingTo(string? target) => target is null
        ? AppStrings.Text("SettingAutoApplyApplying")
        : AppStrings.FormatText("ShortcutSwitchingTo", target);

    private static string Toggling(bool? current) => AppStrings.Text(current switch
    {
        true => "ShortcutDisabling",
        false => "ShortcutEnabling",
        null => "SettingAutoApplyApplying",
    });

    internal BladeShortcutFeedback.Request RequestPerformanceShortcut(
        BladeWorkspace blade, BladePerformanceMode? mode, CancellationToken token)
    {
        var target = mode ?? blade.NextPerformanceMode();
        if (mode is null && target == BladePerformanceMode.Hyperboost) target = null; // Pending adapter check.
        return _performanceFeedback.Begin(this, SwitchingTo(target is { } next ? PerformanceModeName(next) : null),
            token, blade);
    }

    internal sealed class BladeShortcutFeedback(string tag, string titleKey)
    {
        private readonly AsyncLocal<Request?> _executing = new();
        private Request? _pending;

        internal Request Begin(App app, string body, CancellationToken token, BladeWorkspace? performance = null)
        {
            var request = _pending = new Request(this, app, token, performance);
            app.ShowModeNotification(AppStrings.Text(titleKey), body, tag);
            return request;
        }

        internal void Confirm(App app, string title, string body)
        {
            // Ignore an unrelated readback, but keep ordinary UI notifications outside a shortcut.
            if (_pending is null ? _executing.Value is not null : !_pending.CanConfirm) return;
            _pending = null;
            app.ShowModeNotification(title, body, tag);
        }

        private void Finish(App app, Request request, bool cancelled)
        {
            if (_pending != request) return;
            _pending = null;
            if (cancelled) app._notificationOsd?.Dismiss(tag);
            else app.ShowModeNotification(AppStrings.Text(titleKey), AppStrings.Text("ShortcutApplyFailed"), tag);
        }

        internal sealed class Request(BladeShortcutFeedback owner, App app, CancellationToken token, BladeWorkspace? performance)
        {
            private bool _started;
            internal bool Failed { get; private set; }

            // LatestWriteQueue can run a write in the previous caller's context. Performance
            // confirmations are already version-checked by BladeWorkspace once a write starts.
            internal bool CanConfirm => !token.IsCancellationRequested &&
                (performance is null ? owner._executing.Value == this : _started);

            internal void Cancel() => owner.Finish(app, this, cancelled: true);

            internal async Task RunAsync(Func<Task> apply)
            {
                if (owner._pending != this) return;
                _started = true;
                if (performance is null) owner._executing.Value = this;
                var version = performance?.PerformanceModeEditVersion;
                try
                {
                    token.ThrowIfCancellationRequested();
                    var write = apply();
                    version = performance?.PerformanceModeEditVersion;
                    await write;
                }
                catch (OperationCanceledException)
                {
                    Cancel();
                    throw;
                }
                finally
                {
                    // RunDeviceOperationAsync catches device errors; only the event confirms success.
                    var cancelled = token.IsCancellationRequested || version != performance?.PerformanceModeEditVersion;
                    Failed = owner._pending == this && !cancelled;
                    owner.Finish(app, this, cancelled);
                }
            }
        }
    }
}
