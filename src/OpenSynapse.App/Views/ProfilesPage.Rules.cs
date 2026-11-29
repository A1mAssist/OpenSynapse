using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using Windows.Storage.Pickers;

namespace OpenSynapse.App.Views;

public sealed partial class ProfilesPage
{
    private void RulesHelpClick(object sender, RoutedEventArgs e) => Host?.OpenHelpTopic("profiles.device-rules");
    private async void RulesEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (_refreshing || _rules is null) return;
        await RunTransferAsync(() => ViewModel.DeviceRules.SetEnabledAsync(RulesEnabled.IsOn, Lifetime));
        RefreshRules();
    }
    private async void AddRuleClick(object sender, RoutedEventArgs e) => await ShowRuleDialogAsync(null);
    private async void EditRuleClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DeviceApplicationRuleRowViewModel row }) await ShowRuleDialogAsync(row);
    }
    private async Task ShowRuleDialogAsync(DeviceApplicationRuleRowViewModel? row)
    {
        var rules = ViewModel.DeviceRules;
        rules.RefreshView();
        rules.RefreshRunningApplications();
        var device = new ComboBox { Header = AppStrings.Text("ProfileRuleDevice"), ItemsSource = rules.BindableDevices,
            DisplayMemberPath = nameof(DeviceRuleDeviceOption.DisplayName), HorizontalAlignment = HorizontalAlignment.Stretch };
        device.SelectedItem = rules.BindableDevices.FirstOrDefault(option => option.Device.Equals(row?.Device)) ??
            rules.BindableDevices.FirstOrDefault();
        var profile = new ComboBox { Header = AppStrings.Text("ProfileRuleProfile"), ItemsSource = rules.ProfileNames,
            SelectedItem = row?.Rule.ProfileName ?? ViewModel.Profiles.BrowsedProfileName,
            HorizontalAlignment = HorizontalAlignment.Stretch };
        var app = new ComboBox { Header = AppStrings.Text("ProfileRuleApplication"), IsEditable = true,
            ItemsSource = rules.RunningApplications, Text = row?.ExecutablePath ?? "",
            HorizontalAlignment = HorizontalAlignment.Stretch };
        var browse = new Button { Content = AppStrings.Text("ProfileBrowseApplication/Content") };
        browse.Click += async (_, _) =>
        {
            if (Host is null) return;
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
            picker.FileTypeFilter.Add(".exe");
            Host.InitializePicker(picker);
            if (await picker.PickSingleFileAsync() is { } file) app.Text = file.Path;
        };
        // Keep an offline device editable without redirecting its rule to another device.
        if (row is not null && !rules.BindableDevices.Any(option => option.Device.Equals(row.Device)))
        {
            device.ItemsSource = rules.BindableDevices.Concat([new DeviceRuleDeviceOption(row.Device, row.DeviceName)]).ToArray();
            device.SelectedItem = ((DeviceRuleDeviceOption[])device.ItemsSource).Last();
        }
        var lighting = new CheckBox
        {
            Content = AppStrings.Text("ProfileRuleApplyLighting"),
            IsChecked = row?.Rule.ApplyLighting ?? true,
        };
        var enabled = new CheckBox { Content = AppStrings.Text("ProfileRuleEnabled"), IsChecked = row?.Enabled ?? true };
        var error = new TextBlock { Foreground = (Brush)Application.Current.Resources["DangerBrush"], TextWrapping = TextWrapping.Wrap };
        var content = new StackPanel { Spacing = 14, MinWidth = 340 };
        foreach (var item in new UIElement[] { app, browse, device, profile, lighting, enabled, error }) content.Children.Add(item);
        var dialog = new ContentDialog { Title = AppStrings.Text(row is null ? "ProfileAddRule/Content" : "ProfileEditRule/Content"),
            Content = content, PrimaryButtonText = AppStrings.Text("ProfileConfirm"),
            CloseButtonText = AppStrings.Text("Text_949856B3"), XamlRoot = XamlRoot };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                if (device.SelectedItem is not DeviceRuleDeviceOption option || profile.SelectedItem is not string name ||
                    string.IsNullOrWhiteSpace(app.Text))
                    throw new ArgumentException(AppStrings.Text("ProfileRuleIncomplete"));
                await rules.EditAsync(row?.Id, option.Device, app.Text.Trim(), name,
                    enabled.IsChecked == true, lighting.IsChecked == true, Lifetime);
            }
            catch (OperationCanceledException) when (Lifetime.IsCancellationRequested) { args.Cancel = true; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
            { args.Cancel = true; error.Text = ex.Message; }
            finally { deferral.Complete(); }
        };
        await dialog.ShowAsync();
    }
    private async void UnbindApplicationClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id })
            await RunTransferAsync(() => ViewModel.DeviceRules.RemoveAsync(id, Lifetime));
    }
}
