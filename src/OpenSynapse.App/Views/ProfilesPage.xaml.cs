using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.ComponentModel;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Profiles;

namespace OpenSynapse.App.Views;

public sealed partial class ProfilesPage : UserControl
{
    private bool _refreshing;
    private ProfilesWorkspace? _profiles;
    private DeviceApplicationRulesWorkspace? _rules;
    internal MainWindow Host { get; set; } = null!;
    private MainViewModel ViewModel => (MainViewModel)DataContext;
    private CancellationToken Lifetime => Host?.LifetimeToken ?? default;

    public ProfilesPage()
    {
        InitializeComponent();
        ProfileTabs.SetOptions(new("ProfileLibraryTab/Content", "LibraryTab"), new("ProfileRulesTab/Content", "RulesTab"));
        ProfileTabs.SelectionRequested += (_, index) => ShowRules(index == 1);
    }

    private void ProfilesPageLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel model) return;
        _profiles = model.Profiles;
        _rules = model.DeviceRules;
        _profiles.RuleSummary = name => string.Join(" · ", _rules.Document.Rules
            .Where(rule => StringComparer.OrdinalIgnoreCase.Equals(rule.ProfileName, name))
            .Select(rule => System.IO.Path.GetFileNameWithoutExtension(rule.ExecutablePath)).Distinct());
        _profiles.RefreshDeviceDetails();
        RefreshLibrary();
        RefreshStudioLighting();
        _profiles.PropertyChanged += ProfilesChanged;
        _rules.PropertyChanged += RulesChanged;
        CpuPowerEditor.Lifetime = Lifetime;
        DispatcherQueue.TryEnqueue(() => { if (IsLoaded) { _rules?.RefreshView(); RefreshRules(); } });
    }

    private void ProfilesPageUnloaded(object sender, RoutedEventArgs e)
    {
        if (_profiles is not null)
        {
            _profiles.PropertyChanged -= ProfilesChanged;
            _profiles.RuleSummary = _ => string.Empty;
        }
        if (_rules is not null) _rules.PropertyChanged -= RulesChanged;
        _profiles = null;
        _rules = null;
    }

    private void ProfilesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ProfilesWorkspace.Library) or nameof(ProfilesWorkspace.ActiveProfileName))
            RefreshLibrary();
        if (e.PropertyName == nameof(ProfilesWorkspace.BrowseStudioLightingEnabled))
            RefreshStudioLighting();
        if (e.PropertyName == nameof(ProfilesWorkspace.ApplicationSeverity))
            ApplicationStatus.Foreground = (Brush)Application.Current.Resources[
                ViewModel.Profiles.CanRetryApplication ? "DangerBrush" : "MutedBrush"];
    }

    private void RulesChanged(object? sender, PropertyChangedEventArgs e)
    {
        RefreshRules();
        ViewModel.Profiles.RefreshLibrary();
    }

    private void RefreshLibrary()
    {
        _refreshing = true;
        var rows = ViewModel.Profiles.Library;
        LibraryCard.Visibility = rows.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        SingleProfileSummary.Visibility = rows.Count == 1 ? Visibility.Visible : Visibility.Collapsed;
        SingleProfileSummary.Text = rows.Count == 1 ? string.Join(" · ", new[] { rows[0].Summary, rows[0].Rules }
            .Where(text => !string.IsNullOrEmpty(text))) : string.Empty;
        ProfileList.ItemsSource = rows;
        ProfileList.SelectedItem = rows.FirstOrDefault(
            row => StringComparer.OrdinalIgnoreCase.Equals(row.Name, ViewModel.Profiles.BrowsedProfileName));
        _refreshing = false;
    }

    private void RefreshRules()
    {
        _refreshing = true;
        RulesEnabled.IsOn = ViewModel.DeviceRules.Enabled;
        RulesEmpty.Visibility = ViewModel.DeviceRules.Rules.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _refreshing = false;
    }

    private void RefreshStudioLighting()
    {
        _refreshing = true;
        ProfileStudioLightingToggle.IsOn = ViewModel.Profiles.BrowseStudioLightingEnabled;
        _refreshing = false;
    }

    private async void ProfileStudioLightingToggled(object sender, RoutedEventArgs e)
    {
        if (!_refreshing && _profiles is not null) await _profiles.SetBrowseStudioLightingEnabledAsync(
            ProfileStudioLightingToggle.IsOn, Lifetime);
    }

    private async void SaveProfileStudioLightingClick(object sender, RoutedEventArgs e) =>
        await ViewModel.Profiles.SaveBrowseStudioLightingAsync(Lifetime);

    private async void ProfileDeviceIncludeClick(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { Tag: string deviceKey } box)
            await ViewModel.Profiles.SetBrowsedDeviceIncludedAsync(deviceKey, box.IsChecked == true, Lifetime);
    }

    private async void ProfileSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing && ProfileList.SelectedItem is ProfileLibraryRow row)
        {
            ViewModel.Profiles.Browse(row.Name);
            await ViewModel.Profiles.SelectProfileAsync(row.Name, Lifetime);
        }
    }

    private void PageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < 760;
        LibraryCard.Width = narrow ? double.NaN : 228;
        LibraryCard.Margin = narrow ? new Thickness(0, 0, 0, 12) : new Thickness(0, 0, 16, 0);
        Grid.SetColumn(LibraryCard, narrow ? 1 : 0);
        Grid.SetRow(DetailCard, narrow ? 1 : 0);
        ProfileList.MaxHeight = narrow ? 270 : 640;
    }

    internal void ShowRules(bool show)
    {
        ProfileTabs.SelectedIndex = show ? 1 : 0;
        LibraryLayout.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        RulesPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }
    private async void ActivateProfileClick(object sender, RoutedEventArgs e) =>
        await ViewModel.Profiles.SelectProfileAsync(ViewModel.Profiles.BrowsedProfileName, Lifetime);
    private void RetryApplicationClick(object sender, RoutedEventArgs e) => ViewModel.Profiles.RetryApplication();
    private void ProfileMoreClick(object sender, RoutedEventArgs e) =>
        Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase.ShowAttachedFlyout((FrameworkElement)sender);

    private async void EditDevicesClick(object sender, RoutedEventArgs e)
    {
        var name = ViewModel.Profiles.BrowsedProfileName;
        await ViewModel.Profiles.SelectProfileAsync(name, Lifetime);
        if (StringComparer.OrdinalIgnoreCase.Equals(name, ViewModel.Profiles.ActiveProfileName))
            Host?.RequestNavigation("devices");
    }

    private async void CreateProfileClick(object sender, RoutedEventArgs e) =>
        await CreateProfileAsync(ViewModel.Profiles, Lifetime);
    private async Task CreateProfileAsync(ProfilesWorkspace profiles, CancellationToken token)
    {
        var copy = new CheckBox { Content = AppStrings.Text("ProfileBasedOnCurrent"), IsChecked = true };
        if (await ShowProfileNameDialogAsync(AppStrings.Text("ProfileNew/Content"), "", profiles, copy) is { } name)
            await profiles.CreateLibraryProfileAsync(name, copy.IsChecked == true ? profiles.ActiveProfileName : null, token);
    }
    private async void CloneProfileClick(object sender, RoutedEventArgs e) =>
        await CloneProfileAsync(ViewModel.Profiles, Lifetime);
    private async Task CloneProfileAsync(ProfilesWorkspace profiles, CancellationToken token)
    {
        var source = profiles.BrowsedProfileName;
        if (await ShowProfileNameDialogAsync(AppStrings.Text("ProfileCopy/Text"),
            AppStrings.FormatText("ProfileCopyName", source), profiles) is { } name)
            await profiles.CreateLibraryProfileAsync(name, source, token);
    }
    private async void RenameProfileClick(object sender, RoutedEventArgs e) =>
        await RenameProfileAsync(ViewModel.Profiles, Lifetime);
    private async Task RenameProfileAsync(ProfilesWorkspace profiles, CancellationToken token)
    {
        var source = profiles.BrowsedProfileName;
        if (await ShowProfileNameDialogAsync(AppStrings.Text("ProfileRename/Text"), source, profiles, except: source) is { } name)
            await profiles.RenameProfileAsync(source, name, token);
    }

    private async Task<string?> ShowProfileNameDialogAsync(string title, string initial, ProfilesWorkspace profiles,
        FrameworkElement? extra = null, string? except = null)
    {
        var nameBox = new TextBox { Text = initial, MaxLength = 64, MinWidth = 280,
            Header = AppStrings.Text("ProfileName") };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(nameBox, "NewProfileNameBox");
        var error = new TextBlock { Foreground = (Brush)Application.Current.Resources["DangerBrush"], TextWrapping = TextWrapping.Wrap };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(nameBox);
        if (extra is not null) content.Children.Add(extra);
        content.Children.Add(error);
        var dialog = new ContentDialog { Title = title, Content = content, XamlRoot = XamlRoot,
            PrimaryButtonText = AppStrings.Text("ProfileConfirm"), CloseButtonText = AppStrings.Text("Text_949856B3"),
            DefaultButton = ContentDialogButton.Primary };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            try
            {
                var name = ProfileCatalog.ValidateName(nameBox.Text);
                if (!StringComparer.OrdinalIgnoreCase.Equals(name, except) &&
                    profiles.ProfileNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidOperationException(AppStrings.Text("ProfileNameExists"));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            { args.Cancel = true; error.Text = ex.Message; }
        };
        dialog.Opened += (_, _) => { nameBox.Focus(FocusState.Programmatic); nameBox.SelectAll(); };
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? nameBox.Text.Trim() : null;
    }

    private async void DeleteProfileClick(object sender, RoutedEventArgs e)
    {
        var name = ViewModel.Profiles.BrowsedProfileName;
        var dialog = new ContentDialog { Title = AppStrings.Text("ProfileDelete/Text"),
            Content = AppStrings.FormatText("DeleteProfileMessage", name) + Environment.NewLine +
                AppStrings.FormatText("ProfileDeleteDeviceBindings", ViewModel.DeviceRules.Document.Rules.Count(
                    rule => StringComparer.OrdinalIgnoreCase.Equals(rule.ProfileName, name))),
            PrimaryButtonText = AppStrings.Text("Text_EA8D5381"), CloseButtonText = AppStrings.Text("Text_949856B3"),
            DefaultButton = ContentDialogButton.Close, XamlRoot = XamlRoot };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await ViewModel.Profiles.DeleteProfileAsync(name, Lifetime);
    }
}
