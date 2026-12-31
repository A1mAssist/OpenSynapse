#if DEBUG
using System.Reflection;
using System.Text;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lifecycle;
using OpenSynapse.Windows.Protocols;
using static OpenSynapse.Windows.Lifecycle.TaskbarStatusNative;

namespace OpenSynapse.App;

public partial class App
{
    internal static string? StartupQaMode { get; private set; }

    private bool TryLaunchTaskbarStartupQa()
    {
        var mode = Environment.GetEnvironmentVariable("OPENSSYNAPSE_TASKBAR_STARTUP_QA");
        if (mode is not ("1" or "visible" or "silent" or "release" or "components" or "setup")) return false;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("Taskbar startup QA requires isolated storage.");
        StartupQaMode = mode;
        if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_QA_DIALOG_LANGUAGE") is { Length: > 0 } language)
        {
            AppLanguageSettings.Save(language);
            AppStrings.Reset();
        }
        _ = VerifyTaskbarStartupAsync();
        return true;
    }

    private async Task VerifyTaskbarStartupAsync()
    {
        var log = new LocalDiagnosticLog();
        var discovery = new TaskbarStartupDiscovery();
        await using var model = new MainViewModel(discovery,
            DispatchProxy.Create<IRazerDeviceTelemetryReader, ProfilesPage.ProfileUiNoIo>(),
            DispatchProxy.Create<IPerformanceMonitor, ProfilesPage.ProfileUiNoIo>(),
            diagnosticLog: log, liteMode: true);
        model.Macros.Dispose();
        model.Refresh.IsMediaPlaybackActive = static () => true; // Keep the simulated receiver awake during the retry.
        typeof(RefreshWorkspace).GetField("_refreshAccessoriesAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(model.Refresh, (Func<CancellationToken, Task>)(_ => Task.CompletedTask));
        var settings = new AppBehaviorSettings { TaskbarStatusEnabled = true };
        var window = new MainWindow(model, settings, silentLaunch: StartupQaMode != "visible");
        if (StartupQaMode == "setup")
        {
            await RunSetupQaAsync(window);
            return;
        }
        if (StartupQaMode == "components")
        {
            await RunComponentsQaAsync(window);
            return;
        }
        if (StartupQaMode == "release")
        {
            await RunLaunchDialogQaAsync(window);
            return;
        }
        if (StartupQaMode == "visible")
        {
            try
            {
                var elapsed = await window.VerifySlowStartupQaAsync();
                if (discovery.Scans != 1 || discovery.FirstScanCancelled.Task.IsCompleted)
                    throw new InvalidOperationException("Expected one outstanding scan during navigation.");
                window.Close();
                await discovery.FirstScanCancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));
                if (discovery.RetryStarted.Task.IsCompleted) throw new InvalidOperationException("Scan restarted after close.");
                log.TryWrite("taskbar-startup-qa", $"PASS: launch overlay dismissed in {elapsed}ms; navigated during blocked discovery; close cancelled it.");
                Environment.Exit(0);
            }
            catch (Exception error)
            {
                log.TryWrite("taskbar-startup-qa", $"FAIL: scans={discovery.Scans}, error={model.ErrorText}; {error}");
                Environment.Exit(1);
            }
            return;
        }
        var activated = false;
        window.Activated += (_, _) => activated = true;
        using var presenter = StartupQaMode == "silent" ? null : new TaskbarStatusPresenter(model, settings, log,
            () => throw new InvalidOperationException("QA must not activate the main window."));
        var exitCode = 1;
        try
        {
            VerifyTaskbarAlpha();
            window.StartHiddenLaunch();
            await discovery.FirstScanCancelled.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await discovery.RetryStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            if (!model.CanRefresh || discovery.Scans != 2)
                throw new InvalidOperationException("Expected a single retry and an unlocked refresh button.");
            if (presenter is not null) await VerifyRecoveredBatteryAsync(presenter);
            if (activated || window.AppWindow.IsVisible)
                throw new InvalidOperationException("The silent main window became visible.");
            log.TryWrite("taskbar-startup-qa", presenter is null
                ? "PASS: cancelled startup scan retried without activating the window (no native taskbar)."
                : "PASS: cancelled startup scan retried; native battery strip visible with main window never activated; recovery stops when ready or disabled, expires only before any reading, and backs off after a lost reading");
            exitCode = 0;
        }
        catch (Exception error)
        {
            log.TryWrite("taskbar-startup-qa", $"FAIL: scans={discovery.Scans}, activated={activated}, error={model.ErrorText}; {error}");
        }
        finally
        {
            presenter?.Dispose();
            window.Close();
        }
        Environment.Exit(exitCode);

        async Task VerifyRecoveredBatteryAsync(TaskbarStatusPresenter strip)
        {
            var definition = RazerHidDeviceCatalog.BuiltIn.Find(0x1532, 0x00C5)!;
            var row = new RazerHidDeviceRowViewModel(new(definition, "qa-taskbar", "qa-taskbar",
                RazerHidEndpointState.Resolved,
                new HashSet<RazerHidBackendCapability> { RazerHidBackendCapability.BatteryRead },
                new Dictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities>(), null));
            row.SetBatteryPercent(72);
            model.RazerHid.Devices.Add(row);
            for (var attempt = 0; attempt < 50 && !HasVisibleQaTaskbarStrip(); attempt++)
                await Task.Delay(100);
            if (!HasVisibleQaTaskbarStrip())
                throw new InvalidOperationException("The native battery strip did not become visible.");
            if (!log.SnapshotRecentLines().Any(line => line.Contains("strip shows", StringComparison.Ordinal) &&
                    line.Contains("72%", StringComparison.Ordinal)))
                throw new InvalidOperationException("The taskbar did not receive the recovered battery.");
            VerifyTaskbarStartupRetryGuards(strip, model);
        }
    }

    private static void VerifyTaskbarAlpha()
    {
        // Transparent gap, opaque black, half-covered black, and a white ClearType edge.
        if (TaskbarStatusWindow.ToColorRef(0) != 0 ||
            TaskbarStatusWindow.ComposePixel(0xFFFFFF, 0, 0) != 0 ||
            (uint)TaskbarStatusWindow.ComposePixel(0, 0, 0) != 0xFF000000 ||
            (uint)TaskbarStatusWindow.ComposePixel(0x7F7F7F, 0, 0) != 0x80000000 ||
            (uint)TaskbarStatusWindow.ComposePixel(0xFFFFFF, 0x4080C0, 0xFFFFFF) != 0x80808080)
            throw new InvalidOperationException("The taskbar strip lost transparency or text coverage.");
    }

    private static bool HasVisibleQaTaskbarStrip()
    {
        var found = false;
        bool Check(IntPtr window, IntPtr _)
        {
            GetWindowThreadProcessId(window, out var pid);
            if (pid != Environment.ProcessId || !IsWindowVisible(window)) return true;
            var name = new StringBuilder(128);
            GetClassNameW(window, name, name.Capacity);
            found |= name.ToString().StartsWith("OpenSynapse.TaskbarStatus.", StringComparison.Ordinal);
            return true;
        }
        EnumWindows(Check, 0);
        foreach (var taskbar in TaskbarStatusWindow.EnumerateTaskbars()) EnumChildWindows(taskbar, Check, 0);
        return found;
    }

    private static void VerifyTaskbarStartupRetryGuards(TaskbarStatusPresenter presenter, MainViewModel model)
    {
        static FieldInfo Field(object target, string name) =>
            target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
        void ClearRequest() => Field(model.Refresh, "_deviceRefreshRequested").SetValue(model.Refresh, 0);
        void MakeDue()
        {
            Field(presenter, "_lastDiscoveryRetryAt").SetValue(presenter, DateTimeOffset.UtcNow.AddSeconds(-31));
            Field(presenter, "_discoveryRetryDelay").SetValue(presenter, TimeSpan.FromSeconds(30));
        }
        void SawBatteryData(bool value) => Field(presenter, "_sawBatteryData").SetValue(presenter, value);
        void CheckRequest(bool expected, string scenario)
        {
            var requested = (int)Field(model.Refresh, "_deviceRefreshRequested").GetValue(model.Refresh)! != 0;
            if (requested != expected) throw new InvalidOperationException("Unexpected discovery request: " + scenario);
        }

        ClearRequest();
        MakeDue();
        presenter.RefreshNow(false);
        CheckRequest(false, "battery already available");
        model.RazerHid.Devices.Clear();
        CheckRequest(true, "device not ready during startup");
        ClearRequest();
        presenter.RefreshNow(false);
        CheckRequest(false, "retry interval");
        presenter.SetEnabled(false);
        MakeDue();
        presenter.RefreshNow(false);
        CheckRequest(false, "disabled taskbar");
        Field(presenter, "_startupRecoveryUntil").SetValue(presenter, DateTimeOffset.UtcNow.AddSeconds(-1));
        SawBatteryData(false);
        presenter.SetEnabled(true);
        CheckRequest(false, "startup recovery expired before any battery was seen");
        SawBatteryData(true);
        MakeDue();
        presenter.RefreshNow(false);
        CheckRequest(true, "missing data after a good reading keeps retrying");
    }

    private sealed class TaskbarStartupDiscovery : IDeviceDiscovery
    {
        public int Scans { get; private set; }
        public TaskCompletionSource FirstScanCancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource RetryStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<DeviceSnapshot> DiscoverAsync(CancellationToken cancellationToken = default)
        {
            Scans++;
            if (Scans > 1) RetryStarted.TrySetResult();
            try
            {
                // Never reach accessory discovery or perform physical device I/O in this fixture.
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                throw new InvalidOperationException("Unreachable discovery result.");
            }
            finally
            {
                if (Scans == 1) FirstScanCancelled.TrySetResult();
            }
        }
    }
}

public sealed partial class MainWindow
{
    internal async Task<long> VerifySlowStartupQaAsync()
    {
        Activated -= OnActivated;
        Directory.CreateDirectory(AppDataPaths.Root);
        File.WriteAllText(IntroductionMarkerPath, "1");
        AppWindow.IsShownInSwitchers = false;
        AppWindow.Move(new(-20000, -20000));
        AppWindow.Show(false);
        await WaitForNextRenderAsync();
        var start = Environment.TickCount64;
        OnActivated(this, null!);
        while (LaunchContent.Visibility != Microsoft.UI.Xaml.Visibility.Collapsed)
        {
            if (Environment.TickCount64 - start >= 4000) throw new TimeoutException("Shell waited for device discovery.");
            await Task.Delay(16);
        }
        var elapsed = Environment.TickCount64 - start;
        if (_viewModel.CanRefresh || _viewModel.EmptyStateText != AppStrings.Text("LaunchScanningDevices"))
            throw new InvalidOperationException("Reported an empty device list before discovery completed.");
        await NavigateAsync("help").WaitAsync(TimeSpan.FromSeconds(2));
        if (!IsPageCurrent("help")) throw new InvalidOperationException("Navigation blocked on startup.");
        return elapsed;
    }
}
#endif
