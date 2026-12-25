#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    internal (StackPanel Panel, RazerMappingView Mapping) DetachKeyEditorPreview(bool keyboard)
    {
        var panel = keyboard ? KeyboardPanel : RazerHidDevicePanel;
        var mapping = keyboard ? KeyboardMapping : HidMapping;
        ((StackPanel)PageScrollViewer.Content).Children.Remove(panel);
        foreach (var child in panel.Children.ToArray())
            if (child is not Border { Child: StackPanel content } || !content.Children.Contains(mapping))
                panel.Children.Remove(child);
        panel.Visibility = Visibility.Visible;
        return (panel, mapping);
    }

    internal static async Task<FrameworkElement> CreateMappingPagePreviewAsync()
    {
        var transport = new MappingPageQaTransport();
        var service = new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn, transport);
        async Task<RazerHidDeviceViewModel> Mouse(ushort productId, string instance) => new(service,
            await service.TryCreateHyperPollingConnectionAsync(productId,
                $"HID#VID_1532&PID_00B3#{instance}", instance, default)
                ?? throw new InvalidOperationException("QA mouse did not connect."));
        var first = await Mouse(0x00C5, "mapping-page-first");
        var second = await Mouse(0x00B7, "mapping-page-second");
        transport.SupportsMapping = false;
        var unsupported = await Mouse(0x00C5, "mapping-page-unsupported");
        transport.SupportsMapping = true;

        var page = new DevicesPage();
        page.Shutdown();
        page.InitializeDeviceSections();
        var panel = page.RazerHidDevicePanel;
        ((StackPanel)page.PageScrollViewer.Content).Children.Remove(panel);
        panel.DataContext = null;
        panel.Visibility = Visibility.Visible;
        var sections = page._deviceSections[panel];
        var mappingView = page.HidMapping;
        var tabs = (StackPanel)panel.Children.OfType<ScrollViewer>().Single().Content;
        var keysTab = tabs.Children.OfType<ToggleButton>().Single(button =>
            AutomationProperties.GetAutomationId(button) == "DeviceGroupKeys");
        var status = new TextBlock { Text = "Running mapping page checks…", TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(status, "MappingPageQaStatus");
        var root = new StackPanel { Spacing = 16, Padding = new Thickness(24) };
        root.Children.Add(new TextBlock { Text = "DeathAdder V3 HyperSpeed · HyperPolling mapping QA", FontSize = 24 });
        root.Children.Add(status);
        root.Children.Add(panel);
        var started = false;
        root.Loaded += async (_, _) =>
        {
            if (started) return;
            started = true;
            try
            {
                transport.AssignmentGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
                await OpenKeysFromDpi(first);
                await WaitFor(() => first.Mapping.IsBusy);
                RequireMappingVisible(first);
                transport.AssignmentGate.SetResult();
                transport.AssignmentGate = null;
                await WaitFor(() => first.Mapping.IsLoaded && !first.Mapping.IsBusy);
                Require(first.Mapping.Rows.Count == 8, "Late mapping read lost button rows.");

                sections.Select("DeviceGroupDpi");
                Require(((FrameworkElement)page.RazerHidMappingCard.Parent).Visibility == Visibility.Collapsed,
                    "DPI selection left the mapping section visible.");
                sections.Select("DeviceGroupKeys");
                RequireMappingVisible(first);

                await OpenKeysFromDpi(second);
                await WaitFor(() => second.Mapping.IsLoaded && !second.Mapping.IsBusy);
                RequireMappingVisible(second);

                sections.SetContext(unsupported.InstanceId);
                panel.DataContext = unsupported;
                await WaitFor(() => keysTab.Visibility == Visibility.Collapsed);
                Require(sections.Selected != "DeviceGroupKeys", "An empty nested control kept the keys tab selected.");

                sections.SetContext(first.InstanceId);
                panel.DataContext = first;
                await WaitFor(() => ReferenceEquals(mappingView.DataContext, first.Mapping) &&
                    sections.Selected == "DeviceGroupKeys");
                RequireMappingVisible(first);
                root.Children.Remove(panel);
                await Task.Delay(50);
                root.Children.Add(panel);
                await WaitFor(() => mappingView.IsLoaded);
                RequireMappingVisible(first);

                transport.FailAssignments = true;
                await first.Mapping.ReadAsync();
                Require(first.Mapping.HasError, "Read failure was not reported.");
                RequireMappingVisible(first);
                transport.FailAssignments = false;
                await first.Mapping.ReadAsync();
                Require(!first.Mapping.HasError && first.Mapping.IsLoaded && first.Mapping.Rows.Count == 8,
                    "Mapping did not recover after retry.");
                RequireMappingVisible(first);
                status.Text = "PASS: 00C5/00B7 linked capabilities, late DataContext/read, DPI/keys tabs, " +
                    "device rebinding, empty nested panel, remembered tab, unload/reload and error/retry; 8 rows.";
            }
            catch (Exception exception)
            {
                status.Text = "FAIL: " + exception;
            }
            finally
            {
                transport.AssignmentGate?.TrySetResult();
                transport.AssignmentGate = null;
                transport.FailAssignments = false;
            }
            if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_MAPPING_PAGE_QA_RESULT") is { Length: > 0 } output)
                await File.WriteAllTextAsync(output, status.Text);
        };
        return new ScrollViewer { Content = root, HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

        async Task OpenKeysFromDpi(RazerHidDeviceViewModel mouse)
        {
            sections.SetContext(mouse.InstanceId);
            panel.DataContext = mouse;
            await WaitFor(() => ReferenceEquals(mappingView.DataContext, mouse.Mapping) && keysTab.Visibility == Visibility.Visible);
            Require(sections.Selected == "DeviceGroupDpi", "New device did not start on the DPI tab.");
            Require(!mouse.Mapping.IsLoaded && !mouse.Mapping.IsBusy, "Hidden mapping card probed the device.");
            sections.Select("DeviceGroupKeys");
        }

        void RequireMappingVisible(RazerHidDeviceViewModel mouse)
        {
            root.UpdateLayout();
            Require(sections.Selected == "DeviceGroupKeys" && keysTab.Visibility == Visibility.Visible &&
                page.RazerHidMappingCard.Visibility == Visibility.Visible &&
                ((FrameworkElement)page.RazerHidMappingCard.Parent).Visibility == Visibility.Visible &&
                ReferenceEquals(mappingView.DataContext, mouse.Mapping) &&
                mappingView.ActualHeight > 0 && mappingView.ActualWidth > 0,
                "Mapping card is empty, hidden or bound to the wrong device.");
        }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        static async Task WaitFor(Func<bool> condition)
        {
            for (var attempt = 0; attempt < 150; attempt++)
            {
                await Task.Delay(20);
                if (condition()) return;
            }
            throw new InvalidOperationException("Mapping page did not reach its expected state.");
        }
    }

    private sealed class MappingPageQaTransport : IRazerFeatureTransport
    {
        internal bool SupportsMapping = true;
        internal bool FailAssignments;
        internal TaskCompletionSource? AssignmentGate;

        public Task<byte[]> QueryAsync(string devicePath, byte transactionId, byte dataSize,
            byte commandClass, byte commandId, ReadOnlyMemory<byte> arguments,
            TimeSpan deviceWait, CancellationToken cancellationToken,
            bool allowRemainingPacketsMismatch = false) => throw new InvalidOperationException("QA must not access hardware.");

        public async Task<byte[]> QueryPreparedAsync(string devicePath, ReadOnlyMemory<byte> request,
            TimeSpan deviceWait, CancellationToken cancellationToken, bool allowRemainingPacketsMismatch = false)
        {
            var response = request.ToArray();
            byte[] payload;
            switch (response[7], response[8])
            {
                case (0x07, 0x80): payload = [0, 128]; break;
                case (0x02, 0x84) when SupportsMapping: payload = [8, 1, 2, 3, 4, 5, 0x60, 9, 10]; break;
                case (0x02, 0x8C) when SupportsMapping:
                    if (AssignmentGate is { } gate) await gate.Task.WaitAsync(cancellationToken);
                    if (FailAssignments) throw new IOException("QA mapping read failed.");
                    payload = [response[9], response[10], response[11], RazerHidMappingFunctions.ButtonCode, 1, response[10]];
                    break;
                default: throw new NotSupportedException("QA command unavailable.");
            }
            response[1] = 0x02;
            payload.CopyTo(response, RazerFeatureReport.ArgumentsOffset);
            response[89] = RazerFeatureReport.CalculateCrc(response);
            return response;
        }
    }
}
#endif
