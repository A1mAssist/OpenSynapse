using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private async void RetryChromaOutputClick(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: RazerHidDeviceViewModel device })
            await device.RetryChromaOutputAsync(Host?.LifetimeToken ?? default);
    }

#if DEBUG
    internal static FrameworkElement CreateChromaOutputPreview()
    {
        var definition = RazerHidDeviceCatalog.BuiltIn.Find(0x1532, 0x02A7)!;
        var service = new OpenSynapse.Windows.Devices.RazerHidDeviceService(
            OpenSynapse.Windows.Devices.RazerHidDeviceCatalog.BuiltIn, new NoCaptureDeviceTransport());
        var connection = new OpenSynapse.Windows.Devices.RazerHidDeviceConnection(definition, "qa-only", "chroma-02a7-qa",
            OpenSynapse.Windows.Devices.RazerHidEndpointState.Resolved,
            OpenSynapse.Windows.Devices.RazerHidDeviceService.GetCapabilities(definition),
            OpenSynapse.Windows.Devices.RazerHidDeviceService.GetLightingZoneCapabilities(definition), null);
        var settings = new OpenSynapse.Core.Profiles.MachineSettings();
        var store = new OpenSynapse.Core.Profiles.MachineSettingsStore(
            OpenSynapse.Core.Storage.AppDataPaths.Combine("chroma-output-qa.json"));
        var failSave = false;
        async Task<bool> Save(CancellationToken token)
        {
            if (failSave) return false;
            await store.SaveAsync(settings, token);
            return true;
        }
        var vm = new RazerHidDeviceViewModel(service, connection, getMachineSettings: () => settings,
            lightingSettingsSaver: (_, _, _) => Task.FromResult(true), saveMachineSettingsAsync: Save);
        var lights = new CapsLockLightSettings(service.CapsLockOverlay, () => settings, Save);
        var picker = new DevicePanels.CapsLockLightPicker { DataContext = vm };
        picker.Attach(new SettingApplyQueue(), () => lights, () => default);
        vm.ChromaOutputRetry = _ => { vm.SetChromaOutputError(null); return Task.CompletedTask; };
        var page = new DevicesPage();
        var card = new Microsoft.UI.Xaml.Controls.StackPanel { Spacing = 14, DataContext = vm };
        card.Children.Add(new Microsoft.UI.Xaml.Controls.TextBlock { Text = definition.DisplayName, FontSize = 20 });
        foreach (var group in new Panel[] { page.HidLightingControlRow, page.ChromaOutputErrorGroup })
        {
            page.RazerHidLightingSettingsGroup.Children.Remove(group);
            card.Children.Add(group);
        }
        var status = new Microsoft.UI.Xaml.Controls.TextBlock { Text = "READY", TextWrapping = TextWrapping.Wrap };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(status, "QaChromaOutputResult");
        var verify = new Microsoft.UI.Xaml.Controls.Button { Content = "Verify save and recovery", Style =
            (Style)Application.Current.Resources["SecondaryButtonStyle"] };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(verify, "QaChromaOutputVerify");
        verify.Click += async (_, _) =>
        {
            try
            {
                vm.ChromaFrameRateLimit = 20;
                if (await vm.PrepareChromaFrameRateAutoApply(default)!() is not null)
                    throw new InvalidOperationException("Save failed.");
                if ((await store.LoadAsync()).RazerHidChromaFrameRateLimits[vm.InstanceId] != 20)
                    throw new InvalidOperationException("Saved limit was lost.");
                failSave = true;
                vm.ChromaFrameRateLimit = 40;
                if (await vm.PrepareChromaFrameRateAutoApply(default)!() is null || vm.ChromaFrameRateLimit != 20 ||
                    settings.RazerHidChromaFrameRateLimits[vm.InstanceId] != 20)
                    throw new InvalidOperationException("Failed save was not rolled back.");
                failSave = false;
                await CapsLockLightQa.VerifyAsync(connection, new MachineSettingsStore(store.FilePath + ".caps"));
                vm.SetChromaOutputError("timed out");
                status.Text = "PASS saved 20 FPS / failed save restored / Caps Lock / output retry available";
            }
            catch (Exception error) { status.Text = "FAIL " + error; }
        };
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.ChromaOutputErrorVisibility) &&
                vm.ChromaOutputErrorVisibility == Visibility.Collapsed)
                status.Text = "PASS retry cleared output error";
        };
        var root = new Microsoft.UI.Xaml.Controls.StackPanel { Padding = new Thickness(24), Spacing = 16 };
        root.Children.Add(verify);
        root.Children.Add(status);
        root.Children.Add(picker);
        root.Children.Add(new Microsoft.UI.Xaml.Controls.Border { Child = card, Padding = new Thickness(18),
            Style = (Style)Application.Current.Resources["CardStyle"] });
        Localized.RefreshTree(root);
        return root;
    }
#endif
}
