#if DEBUG
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using System.Reflection;

namespace OpenSynapse.App;

public partial class App
{
    private Window? _navigationPaneQaWindow;

    private bool TryLaunchNavigationPaneQa()
    {
        var mode = Environment.GetEnvironmentVariable("OPENSSYNAPSE_NAVIGATION_QA");
        if (mode is not ("1" or "startup" or "preexpanded" or "empty")) return false;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("Navigation QA requires an isolated data instance.");
        if (mode == "empty" && Environment.GetEnvironmentVariable("OPENSSYNAPSE_NAVIGATION_QA_OUT") is { Length: > 0 } output)
            UnhandledException += (_, e) => File.WriteAllText(output, "FAIL " + e.Exception);
        var transport = new RazerHidDeviceViewModel.KeyboardAutoApplyQaTransport(reply =>
        {
            if ((reply[7], reply[8]) is (0x03, 0x80)) reply[11] = 1;
            else if ((reply[7], reply[8]) is (0x00, 0x88)) reply[9] = 1;
            else throw new InvalidOperationException("Unexpected navigation QA command.");
            reply[1] = 2;
            reply[89] = RazerFeatureReport.CalculateCrc(reply);
            return reply;
        });
        var model = mode == "empty" ? new MainViewModel(
            DispatchProxy.Create<IDeviceDiscovery, ProfileSwitchQaNoIo>(),
            DispatchProxy.Create<IRazerDeviceTelemetryReader, ProfileSwitchQaNoIo>(),
            DispatchProxy.Create<IPerformanceMonitor, ProfileSwitchQaNoIo>(),
            razerHidDeviceService: new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn, transport),
            profileStore: new ProfileStore(), macroInputSink: new KeypadQaSink()) : null;
        _navigationPaneQaWindow = new MainWindow(AppBehaviorSettings.Load(), model, transport);
        if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_QA_NO_FOREGROUND") == "1")
        {
            // Keep the verification window off-screen and out of the taskbar.
            _navigationPaneQaWindow.AppWindow.IsShownInSwitchers = false;
            _navigationPaneQaWindow.AppWindow.Move(new global::Windows.Graphics.PointInt32(-20000, -20000));
            _navigationPaneQaWindow.AppWindow.Show(false);
        }
        else
        {
            _navigationPaneQaWindow.Activate();
        }
        return true;
    }
}

public sealed partial class MainWindow
{
    private Func<object, Task>? _deviceBoundQa;

    private async Task VerifyNavigationRaceAsync(RazerHidDeviceViewModel.KeyboardAutoApplyQaTransport transport)
    {
        var devices = _viewModel.RazerHid.Devices;
        var a = devices[0];
        var b = devices[1];
        void AssertSelected(RazerHidDeviceRowViewModel expected)
        {
            if (!ReferenceEquals(_displayedDeviceSource, expected) || DevicesPage.CurrentDeviceRoute() != "razer-hid" ||
                !DevicesPage.IsEnabled || _viewModel.RazerHid.SelectedDevice is not { } detail ||
                !ReferenceEquals(expected.Detail, detail) || detail.InstanceId != expected.Connection.InstanceId ||
                !ReferenceEquals(RootNavigationView.SelectedItem, FindDeviceNavigationItem(expected)))
                throw new InvalidOperationException("The selected device and the bound HID controls disagree.");
        }
        await NavigateAsync("devices", a);
        AssertSelected(a);
        var bound = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _deviceBoundQa = source =>
        {
            if (!ReferenceEquals(source, b)) return Task.CompletedTask;
            bound.TrySetResult();
            return resume.Task;
        };
        try
        {
            var first = NavigateAsync("devices", b);
            await bound.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (!ReferenceEquals(_viewModel.RazerHid.SelectedDevice, b.Detail) || b.Detail is null)
                throw new InvalidOperationException("B was not bound before selecting A.");
            var obsolete = DeviceSelectionToken;
            await NavigateAsync("devices", a).WaitAsync(TimeSpan.FromSeconds(5));
            AssertSelected(a);
            if (!obsolete.IsCancellationRequested || first.IsCompleted)
                throw new InvalidOperationException("A did not supersede the blocked binding for B.");
            resume.TrySetResult();
            await first;
        }
        finally { _deviceBoundQa = null; resume.TrySetResult(); }
        AssertSelected(a);
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.BeforeReply = (path, token) =>
        {
            if (path != b.Connection.DevicePath) return Task.CompletedTask;
            started.TrySetResult(token);
            return release.Task; // Simulate an in-flight native read that cannot be interrupted.
        };
        try
        {
            var timeout = TimeSpan.FromSeconds(5);
            await NavigateAsync("devices", b).WaitAsync(timeout);
            var read = await started.Task.WaitAsync(timeout);
            AssertSelected(b);
            var late = b.Detail!;
            if (!late.CanWrite || !late.IsGameModeBusy || late.CanEditGameMode)
                throw new InvalidOperationException("An optional card blocked the page or unlocked before readback.");
            await NavigateAsync("devices", a).WaitAsync(timeout);
            await a.Detail!.SelectionRead.WaitAsync(timeout);
            if (!read.IsCancellationRequested || !a.Detail.GameModeEnabled || !a.Detail.CanEditGameMode)
                throw new InvalidOperationException("The new device did not finish independently of the obsolete read.");
            release.TrySetResult();
            await late.SelectionRead.WaitAsync(timeout);
            if (late.GameModeEnabled) throw new InvalidOperationException("Cancelled card read published a late result.");
            AssertSelected(a);
        }
        finally { transport.BeforeReply = null; release.TrySetResult(); }

        void Gate(object model, string field, int value, bool polling)
        {
            // Exercise the UI notification without starting the real device watch / power callbacks.
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            model.GetType().GetField(field, flags)!.SetValue(model, value);
            var owner = model == _viewModel.Refresh ? (object)_viewModel : _viewModel.RazerHid;
            owner.GetType().GetMethod("OnPropertyChanged", flags)!.Invoke(owner,
                [model == _viewModel.Refresh ? nameof(RefreshWorkspace.CanReadTelemetry) : nameof(RazerHidWorkspace.IsDeviceIoPaused)]);
            if (DevicesPage.PollingForQa != polling) throw new InvalidOperationException($"Polling gate failed: {field}={value}.");
        }
        Gate(_viewModel.Refresh, "_sessionLocked", 1, false);
        Gate(_viewModel.Refresh, "_displayAvailable", 0, false);
        Gate(_viewModel.Refresh, "_sessionLocked", 0, false);
        Gate(_viewModel.Refresh, "_displayAvailable", 1, true);
        Gate(_viewModel.RazerHid, "_deviceIoPaused", 1, false);
        Gate(_viewModel.RazerHid, "_deviceIoPaused", 0, true);
        await NavigateAsync("overview");
        if (DevicesPage.PollingForQa) throw new InvalidOperationException("Hidden device page kept polling.");
        await NavigateAsync("devices", a);
        if (!DevicesPage.PollingForQa) throw new InvalidOperationException("Visible device page did not resume polling.");
        async Task RescanAsync(RazerHidDeviceRowViewModel expected)
        {
            _viewModel.PrepareReadmeScreenshotDevices();
            RefreshDeviceNavigation();
            for (var i = 0; i < 100 && _navigationPending; i++) await Task.Delay(10);
            AssertSelected(expected);
            await expected.Detail!.SelectionRead.WaitAsync(TimeSpan.FromSeconds(5));
        }
        var old = a.Connection;
        var replacement = new RazerHidDeviceRowViewModel(old);
        devices[0] = replacement;
        await RescanAsync(replacement);
        if (!ReferenceEquals(a.Detail, replacement.Detail)) throw new InvalidOperationException("Live detail was reloaded.");
        old.IsDisconnected = true;
        devices.RemoveAt(0);
        await RescanAsync(b);
        var returned = new RazerHidDeviceRowViewModel(new(old.Definition, old.DevicePath, old.InstanceId,
            old.EndpointState, old.Capabilities, old.LightingZones, old.Error) { MouseSerial = old.MouseSerial });
        devices.Insert(0, returned);
        await RescanAsync(returned);
        if (ReferenceEquals(a.Detail, returned.Detail)) throw new InvalidOperationException("Disconnected detail was reused.");
    }

    // Load the production shell without starting discovery or hardware writes.
    internal MainWindow(AppBehaviorSettings settings, MainViewModel? emptyModel,
        RazerHidDeviceViewModel.KeyboardAutoApplyQaTransport transport)
    {
        var mode = Environment.GetEnvironmentVariable("OPENSSYNAPSE_NAVIGATION_QA");
        var startup = mode is "startup" or "preexpanded";
        _viewModel = emptyModel!;
        _behaviorSettings = settings;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread()
            ?? throw new InvalidOperationException("Navigation QA requires a UI dispatcher.");
        _syncingDeviceNavigation = true;
        InitializeComponent();
        InitializeNavigationPaneResize();
        InitializeDeviceNavigationPointerDrag();
        Title = "OpenSynapse Navigation QA";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        LaunchVeil.Visibility = LaunchBackdrop.Visibility = LaunchContent.Visibility = Visibility.Collapsed;
        TitleBarLogo.Opacity = TitleBarTitleText.Opacity = TitleBarSubtitleText.Opacity = 1;
        RootNavigationView.IsPaneOpen = true;
        if (emptyModel is not null)
        {
            RootNavigationView.DataContext = _viewModel;
            _syncingDeviceNavigation = false;
            InitializePageHost();
            RefreshDeviceNavigation();
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel.RazerHid.PropertyChanged += OnViewModelPropertyChanged;
            Localized.RefreshTree(RootLayout);
            var checks = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
            Grid.SetRow(checks, 1);
            RootLayout.Children.Add(checks);
            var result = new TextBlock { Text = "READY", VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAutomationId(result, "EmptyDeviceQaResult");
            checks.Children.Add(result);
            void AddCheck(string id, Action action)
            {
                var button = new Button { Content = id };
                AutomationProperties.SetAutomationId(button, id);
                button.Click += (_, _) =>
                {
                    try { action(); result.Text = "PASS " + id; }
                    catch (Exception error) { result.Text = "FAIL " + error.Message; }
                };
                checks.Children.Add(button);
            }
            void SetDevices(bool connected, bool two = false, bool resolved = false)
            {
                var definitions = RazerHidDeviceCatalog.BuiltIn.Devices
                    .Where(definition => definition.Category == DeviceCategory.Keyboard)
                    .Take(two ? 2 : 1)
                    .ToArray();
                var devices = _viewModel.RazerHid.Devices;
                devices.Clear();
                if (connected)
                    foreach (var definition in definitions)
                        devices.Add(new RazerHidDeviceRowViewModel(new(definition,
                            $"qa-{definition.ProductId:X4}", $"qa-{definition.ProductId:X4}",
                            resolved ? RazerHidEndpointState.Resolved : RazerHidEndpointState.RecognizedButUnresolved,
                            resolved ? new HashSet<RazerHidBackendCapability> { RazerHidBackendCapability.GameModeRead,
                                RazerHidBackendCapability.GameModeWrite } : RazerHidDeviceService.GetCapabilities(definition),
                            resolved ? new Dictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities>() :
                                RazerHidDeviceService.GetLightingZoneCapabilities(definition), null) { MouseSerial = "QA-ONLY" }));
                _viewModel.PrepareReadmeScreenshotDevices();
                RefreshDeviceNavigation();
                DevicesNavigationItem.IsExpanded = devices.Count > 0;
            }
            var race = new Button { Content = "A→B→A" };
            AutomationProperties.SetAutomationId(race, "CheckDeviceRace");
            async Task RunRaceAsync()
            {
                try
                {
                    await NavigateAsync("overview");
                    SetDevices(true, two: true, resolved: true);
                    await VerifyNavigationRaceAsync(transport);
                    result.Text = "PASS CheckDeviceRace";
                }
                catch (Exception error) { result.Text = "FAIL " + error; }
            }
            race.Click += async (_, _) => await RunRaceAsync();
            if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_NAVIGATION_QA_OUT") is { Length: > 0 } navigationOutput)
                RootLayout.Loaded += async (_, _) =>
                {
                    string outcome;
                    try
                    {
                        await RunRaceAsync();
                        outcome = result.Text;
                        await NavigateAsync("overview");
                        await StopQaAsync();
                        // Flush the final bindings and queued navigation callbacks while the dispatcher is live.
                        await WaitForNextRenderAsync();
                    }
                    catch (Exception error) { outcome = "FAIL " + error; }
                    Close();
                    File.WriteAllText(navigationOutput, outcome);
                };
            checks.Children.Add(race);
            void VerifyTelemetry()
            {
                var telemetry = new SystemTelemetryViewModel();
                var sensors = new CpuSensorData { MaxCoreVolts = 1.1, HottestCoreCelsius = 53 };
                var sample = new PerformanceSnapshot("CPU", null, 55, null, null, "GPU",
                    null, null, null, null, null, null, null, null, null, null, DateTimeOffset.UtcNow,
                    CpuSensors: sensors);
                var updates = 0;
                telemetry.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(telemetry.CpuLiveText)) updates++;
                };
                telemetry.Apply(sample);
                var first = telemetry.CpuLiveText;
                telemetry.Apply(sample);
                if (updates != 1 || !telemetry.HasCpuSensorDetails || telemetry.CpuReadings.Hottest != "53°C" ||
                    telemetry.CpuReadings.Voltage != telemetry.CpuVoltageText || telemetry.CpuReadings.Ppt is not null)
                    throw new InvalidOperationException("Identical readings notified twice or failed to populate.");
                sensors.MaxCoreVolts = 1.2;
                sensors.HottestCoreCelsius = null;
                sensors.PerformanceClockMhz = 4200;
                telemetry.Apply(sample);
                if (updates != 2 || telemetry.CpuLiveText == first || telemetry.CpuReadings.Hottest is not null ||
                    telemetry.CpuReadings.Performance != $"{4.2:0.00} GHz")
                    throw new InvalidOperationException("An updated reading on the same sample was missed.");
                telemetry.Apply(sample with { CpuSensors = null });
                if (updates != 3 || telemetry.HasCpuSensorDetails || telemetry.CpuReadings != default || telemetry.CpuLiveText != telemetry.CpuTemperatureText)
                    throw new InvalidOperationException("Losing sensor data removed the standard reading or left stale details.");

                var row = new DeviceProtocolDetailViewModel("rpm", true, "2500");
                var brush = row.StatusBrush;
                var changes = new List<string?>();
                row.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
                row.UpdateFrom(new("rpm", true, "2700"));
                row.UpdateFrom(new("rpm", true, "2700"));
                if (!changes.SequenceEqual([nameof(row.Detail)]) || row.StatusBrush != brush)
                    throw new InvalidOperationException("Changing only RPM invalidated the status or redrew an unchanged reading.");
                row.UpdateFrom(new("rpm", false, "—", suspended: true));
                if (!row.IsAvailable || row.StatusBrush == brush || !changes.Contains(nameof(row.StatusBrush)))
                    throw new InvalidOperationException("A paused reading did not switch to neutral status.");
                var paused = row.StatusBrush;
                row.UpdateFrom(new("rpm", false, "—", failed: true));
                if (row.IsAvailable || row.StatusBrush == paused || !changes.Contains(nameof(row.IsAvailable)))
                    throw new InvalidOperationException("A failed reading retained its previous status.");
            }
            AddCheck("Telemetry", VerifyTelemetry);
            if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_TELEMETRY_QA_OUT") is { Length: > 0 } output)
                _dispatcherQueue.TryEnqueue(() =>
                {
                    try { VerifyTelemetry(); File.WriteAllText(output, "PASS: telemetry and diagnostic row updates"); }
                    catch (Exception error) { File.WriteAllText(output, "FAIL " + error); }
                    finally { Close(); }
                });
            AddCheck("ConnectDevice", () => SetDevices(true));
            AddCheck("DisconnectDevices", () => SetDevices(false));
            AddCheck("ConnectTwoDevices", () => SetDevices(true, two: true));
            AddCheck("CheckDeviceNavigation", () =>
            {
                var empty = DevicesNavigationItem.MenuItems.Count == 0;
                if (_currentPage != "devices" || DevicesNavigationItem.SelectsOnInvoked != empty ||
                    _devicesPage?.IsEnabled != true ||
                    (empty ? _devicesPage.CurrentDeviceRoute().Length != 0 ||
                        !ReferenceEquals(RootNavigationView.SelectedItem, DevicesNavigationItem)
                        : _devicesPage.CurrentDeviceRoute() != "razer-hid" ||
                          !ReferenceEquals(RootNavigationView.SelectedItem, DevicesNavigationItem.MenuItems[0])))
                    throw new InvalidOperationException("Navigation did not settle on the expected device state.");
            });
            AddCheck("CheckReorderControls", () =>
            {
                var items = DevicesNavigationItem.MenuItems.OfType<NavigationViewItem>().ToList();
                if (items.Count != 2) throw new InvalidOperationException($"Expected two devices, found {items.Count}.");
                if (!_deviceNavigationPointerDragInitialized)
                    throw new InvalidOperationException("The row drag gesture is not attached.");
                foreach (var item in items)
                {
                    if (item.CanDrag || item.AllowDrop || item.ContextFlyout is not MenuFlyout ||
                        item.Content is not TextBlock label || !label.IsHitTestVisible)
                        throw new InvalidOperationException("Reorder input is not attached to the row.");
                }
            });
            AddCheck("CheckReorderMenuOpen", () =>
            {
                var item = DevicesNavigationItem.MenuItems.OfType<NavigationViewItem>().FirstOrDefault()
                    ?? throw new InvalidOperationException("Expected a device item.");
                if (item.ContextFlyout is not MenuFlyout flyout || flyout.Items.Count != 2)
                    throw new InvalidOperationException("Device context menu is missing.");
                flyout.ShowAt(item);
                if (!flyout.IsOpen) throw new InvalidOperationException("Device context menu did not open.");
                flyout.Hide();
            });
            AddCheck("CheckReorderDrag", () =>
            {
                var items = DevicesNavigationItem.MenuItems.OfType<NavigationViewItem>().ToList();
                if (items.Count != 2) throw new InvalidOperationException("Need two connected devices.");
                var first = (ConnectedDeviceRowViewModel)items[0].Tag;
                var second = (ConnectedDeviceRowViewModel)items[1].Tag;
                ReorderDeviceNavigation(first.Source, second.Source, after: true);
                var reordered = DevicesNavigationItem.MenuItems.OfType<NavigationViewItem>().ToList();
                if (!ReferenceEquals(reordered[0].Tag, second) || !ReferenceEquals(reordered[1].Tag, first))
                    throw new InvalidOperationException("Drag reorder did not move the first device after the second.");
                var keys = reordered.Select(item => DeviceOrderKey((ConnectedDeviceRowViewModel)item.Tag)).ToList();
                if (!_behaviorSettings.DeviceNavigationOrder.Take(2).SequenceEqual(keys))
                    throw new InvalidOperationException("Drag reorder was not persisted.");
            });
            AddCheck("CheckReorderMenu", () =>
            {
                var items = DevicesNavigationItem.MenuItems.OfType<NavigationViewItem>().ToList();
                if (items.Count != 2) throw new InvalidOperationException("Need two connected devices.");
                var top = (ConnectedDeviceRowViewModel)items[0].Tag;
                MoveDeviceNavigationStep(top.Source, 1);
                var reordered = DevicesNavigationItem.MenuItems.OfType<NavigationViewItem>().ToList();
                if (!ReferenceEquals(reordered[1].Tag, top))
                    throw new InvalidOperationException("Move down did not reorder the menu item.");
                var keys = reordered.Select(item => DeviceOrderKey((ConnectedDeviceRowViewModel)item.Tag)).ToList();
                if (!_behaviorSettings.DeviceNavigationOrder.Take(2).SequenceEqual(keys))
                    throw new InvalidOperationException("Move down was not persisted.");
            });
            RootLayout.Loaded += (_, _) => AppWindow.Resize(new global::Windows.Graphics.SizeInt32(1280, 850));
            async Task StopQaAsync()
            {
                if (_lifetime.IsCancellationRequested) return;
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
                _viewModel.RazerHid.PropertyChanged -= OnViewModelPropertyChanged;
                _lifetime.Cancel();
                _devicesPage?.Shutdown();
                await _viewModel.DisposeAsync();
            }
            Closed += async (_, _) =>
            {
                await StopQaAsync();
                _lifetime.Dispose();
            };
            return;
        }
        if (mode == "preexpanded") DevicesNavigationItem.IsExpanded = true;
        void PopulateDevices()
        {
            var items = new List<NavigationViewItem>();
            foreach (var name in new[] { "Blade 16 2025", "Viper V3 HyperSpeed", "Basilisk V3 Pro 35K Phantom Green Edition", "USB Sound Card" })
                items.Add(new NavigationViewItem
                {
                    Content = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 },
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Icon = new SymbolIcon(Symbol.AllApps),
                });
            SetDeviceNavigationItems(items);
        }
        if (!startup)
        {
            PopulateDevices();
            DevicesNavigationItem.IsExpanded = true;
            RootNavigationView.SelectedItem = DevicesNavigationItem.MenuItems[1];
        }
        var panel = new StackPanel { Padding = new Thickness(24), Spacing = 16 };
        var selectedLabel = new TextBlock { Text = "Viper V3 HyperSpeed", FontSize = 28 };
        panel.Children.Add(selectedLabel);
        var groupState = new TextBlock();
        AutomationProperties.SetAutomationId(groupState, "NavigationQaGroupState");
        panel.Children.Add(groupState);
        void UpdateSelection()
        {
            selectedLabel.Text = (RootNavigationView.SelectedItem as NavigationViewItem)?.Content is TextBlock label
                ? label.Text : (RootNavigationView.SelectedItem as NavigationViewItem)?.Tag as string ?? "none";
            groupState.Text = $"Expanded={DevicesNavigationItem.IsExpanded}; " +
                $"FirstSelected={ReferenceEquals(RootNavigationView.SelectedItem, DevicesNavigationItem.MenuItems.FirstOrDefault())}";
        }
        RootNavigationView.SelectionChanged += (_, _) => UpdateSelection();
        DevicesNavigationItem.RegisterPropertyChangedCallback(NavigationViewItem.IsExpandedProperty, (_, _) => UpdateSelection());
        UpdateSelection();
        var status = new TextBlock { Text = "READY" };
        AutomationProperties.SetAutomationId(status, "NavigationQaStatus");
        panel.Children.Add(status);
        void Resize(double width) => AppWindow.Resize(new global::Windows.Graphics.SizeInt32(
            (int)(width * RootLayout.XamlRoot.RasterizationScale), (int)(750 * RootLayout.XamlRoot.RasterizationScale)));
        void Add(string id, Action change, Func<bool> check)
        {
            var button = new Button { Content = id, Style = (Style)Application.Current.Resources["SecondaryButtonStyle"] };
            AutomationProperties.SetAutomationId(button, id);
            button.Click += async (_, _) =>
            {
                change();
                for (var attempt = 0; attempt < 30; attempt++)
                {
                    await Task.Delay(100);
                    if (check()) break;
                }
                status.Text = (check() ? "PASS " : "FAIL ") + id;
            };
            panel.Children.Add(button);
        }
        bool LabelsFit() => DevicesNavigationItem.MenuItems.OfType<NavigationViewItem>()
            .Select(item => (TextBlock)item.Content).All(label => label.ActualWidth > 0 && !label.IsTextTrimmed);
        if (startup)
        {
            Add("DisconnectDevices", () => SetDeviceNavigationItems([]), () => DevicesNavigationItem.MenuItems.Count == 0);
            Add("ReconnectDevices", PopulateDevices, () => DevicesNavigationItem.MenuItems.Count == 4);
        }
        Add("AutoFit", UpdateNavigationPaneWidth, () => !settings.NavigationPaneWidthCustomized && LabelsFit() &&
            ToolTipService.GetToolTip(NavigationPaneResizer) is null);
        Add("LongerName", () =>
        {
            ((TextBlock)((NavigationViewItem)DevicesNavigationItem.MenuItems[2]).Content).Text =
                "Basilisk V3 Pro 35K - Xbox 25 Anniversary Edition";
            UpdateNavigationPaneWidth();
        }, () => LabelsFit() && !settings.NavigationPaneWidthCustomized);
        Add("Compact", () => Resize(850),
            () => RootNavigationView.DisplayMode == NavigationViewDisplayMode.Compact);
        Add("OpenCompact", () => RootNavigationView.IsPaneOpen = true,
            () => RootNavigationView.IsPaneOpen && !_navigationPaneTransitioning && LabelsFit());
        Add("Expanded", () => Resize(1280),
            () => RootNavigationView.DisplayMode == NavigationViewDisplayMode.Expanded);
        Add("Narrow", () => Resize(1040), () => RootNavigationView.OpenPaneLength < 360 && settings.NavigationPaneWidth == 360);
        Add("Wide", () => Resize(1280), () => RootNavigationView.OpenPaneLength == 360);
        Add("Collapse", () => RootNavigationView.IsPaneOpen = false, () => NavigationPaneResizer.Visibility == Visibility.Collapsed);
        Add("Expand", () => RootNavigationView.IsPaneOpen = true,
            () => NavigationPaneResizer.Visibility == Visibility.Visible && (settings.NavigationPaneWidthCustomized || LabelsFit()));
        Add("Reload", () =>
        {
            var saved = AppBehaviorSettings.Load();
            settings.NavigationPaneWidth = saved.NavigationPaneWidth;
            settings.NavigationPaneWidthCustomized = saved.NavigationPaneWidthCustomized;
            UpdateNavigationPaneWidth();
        }, () => RootNavigationView.OpenPaneLength == 360 && settings.NavigationPaneWidth == 360 && settings.NavigationPaneWidthCustomized);
        PageHost.Children.Add(panel);
        Localized.RefreshTree(RootLayout);
        RootLayout.Loaded += async (_, _) =>
        {
            Resize(1280);
            if (!startup) return;
            // Discovery fills the initially empty group after the shell has been laid out.
            await Task.Delay(500);
            PopulateDevices();
            UpdateNavigationPaneWidth();
            UpdateSelection();
            status.Text = "DEVICES READY";
        };
        Closed += (_, _) => _lifetime.Dispose();
    }
}
#endif
