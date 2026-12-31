#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Storage;
using Windows.System;

namespace OpenSynapse.App.Views;

public sealed partial class SettingsPage
{
    internal void VerifyDeviceSupportSection()
    {
        EnsureVisibleSection();
        if (SettingsGroupGeneral is null || DeviceSupport is not null)
            throw new InvalidOperationException("Device support loaded before selection.");
        Sections.Select(nameof(SettingsGroupDeviceSupport));
        if (DeviceSupport is not { Visibility: Visibility.Visible } || SettingsGroupDisplay is not null)
            throw new InvalidOperationException("Device support section did not load independently.");
        DeviceSupport.Refresh();
    }

    internal bool ReadmeKeyboardGamepadReady => _keyboardGamepadUiReady;

    internal async Task VerifyUiFontPickerAsync(Func<FrameworkElement, string, Task> capture)
    {
        var panel = (ItemsWrapGrid)UiFontOptions.ItemsPanelRoot;
        async Task Shot(string name, int width, bool light = false)
        {
            AppThemeService.SetTheme(light ? AppThemeMode.Light : AppThemeMode.Dark);
            LanguageAndFontCard.RequestedTheme = light ? ElementTheme.Light : ElementTheme.Dark;
            LanguageAndFontCard.Width = width;
            LanguageAndFontCard.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
            await Task.Delay(200);
            UpdateLayout();
            await capture(LanguageAndFontCard, name);
        }

        await Shot("fonts-dark", 858);
        if (UiFontOptions.SelectedIndex != 0 || panel.ItemWidth > UiFontOptions.ActualWidth / 2)
            throw new InvalidOperationException("Expected a two-column picker with the bundled font selected.");
        var family = _uiFontFamilies.First();
        UiFontSearch.Text = $" {family.ToUpperInvariant()} ";
        await Task.Delay(100);
        UpdateLayout();
        if (UiFontOptions.SelectedItem is not null || UiFontOptions.Items[0] is not UiFontOption option || option.Family != family)
            throw new InvalidOperationException("Filter selected a font or lost the match.");
        UiFontOptions.SelectedIndex = 0;
        UiFontSearch.Text = string.Empty;
        await Shot("fonts-light", 858, light: true);
        if (AppUiFontSettings.Load() != family || UiFontOptions.SelectedIndex != 1 || !UiFontCurrent.Text.Contains(family))
            throw new InvalidOperationException("Clearing the filter lost the saved font.");
        UiFontSearch.Text = "segoe";
        await Shot("fonts-filtered", 858);
        UiFontSearch.Text = "__no_such_font__";
        await Shot("fonts-empty", 590);
        if (UiFontNoResults.Visibility != Visibility.Visible || UiFontOptions.Items.Count != 0 || AppUiFontSettings.Load() != family)
            throw new InvalidOperationException("Empty search changed the font.");
        var reset = FrameworkElementAutomationPeer.CreatePeerForElement(UiFontResetButton);
        ((IInvokeProvider)reset.GetPattern(PatternInterface.Invoke)).Invoke();
        await Shot("fonts-narrow", 590);
        if (UiFontSearch.Text.Length != 0 || UiFontOptions.SelectedIndex != 0 || AppUiFontSettings.Load().Length != 0 ||
            panel.ItemWidth < UiFontOptions.ActualWidth / 2 || UiFontNoResults.Visibility == Visibility.Visible)
            throw new InvalidOperationException("Reset did not restore the bundled font and single-column layout.");
        RestoreUiFontSelection([new("", "Default"), new("__no_such_font__", "Missing")]);
        UiFontOptions.SelectedIndex = 1;
        if (UiFontOptions.SelectedIndex != 0 || UiFontStatusText.Visibility != Visibility.Visible || AppUiFontSettings.Load().Length != 0)
            throw new InvalidOperationException("An unavailable font did not revert to the previous selection.");
    }

    internal ToggleSwitch ShowTrayPerformanceToggle()
    {
        if (Sections.Selected != nameof(SettingsGroupGeneral) || SettingsGroupGeneral is null ||
            SettingsGroupDisplay is not null || SettingsGroupAdvanced is not null || SettingsGroupLighting is not null ||
            SettingsGroupAbout is not null || _taskbarBatterySourcesHooked || _chromaRestStatusTimer is not null)
            throw new InvalidOperationException("Initial settings navigation must load only General.");
        VerifyColdAbout();
        VerifyDeferredLocalization();
        Sections.Select(nameof(SettingsGroupDisplay));
        UpdateLayout();
        if (!_taskbarBatterySourcesHooked || _taskbarBatteryRows.Count == 0 ||
            TaskbarAppearanceContent is not null || _taskbarAppearanceSaveTimer is not null || NotificationOsdContent is not null)
            throw new InvalidOperationException("Display must observe batteries without constructing collapsed editors.");

        TaskbarAppearanceExpander.IsExpanded = NotificationOsdExpander.IsExpanded = true;
        UpdateLayout();
        var settings = Host.BehaviorSettings;
        var size = settings.TaskbarAppearance.FontSize;
        var slider = TaskbarFontSize;
        if (!_taskbarAppearanceUiReady || slider.Value != size || _taskbarFontsLoaded ||
            NotificationOsdDurationPicker?.SelectedIndex != settings.NotificationOsdDurationSeconds)
            throw new InvalidOperationException("Expanding settings did not restore the saved controls.");
        slider.Value = size == 16 ? 15 : 16;
        Sections.Select(nameof(SettingsGroupLighting));
        RefreshTaskbarBatteryChoices();
        if (_taskbarBatterySourcesHooked || _taskbarBatteryRows.Count != 0 ||
            (_chromaRestStatusTimer?.IsRunning == true) != (settings.ExperimentalChromaRestEnabled && !settings.LightingHardwareControlDisabled))
            throw new InvalidOperationException("Hidden battery choices or lighting session polling have the wrong lifetime.");
        Sections.Select(nameof(SettingsGroupAdvanced));
        if (_chromaRestStatusTimer?.IsRunning == true || AdvancedFeaturesToggle.IsOn != settings.AdvancedFeaturesEnabled)
            throw new InvalidOperationException("Advanced options did not initialize independently of lighting.");
        Sections.Select(nameof(SettingsGroupDisplay));
        if (!ReferenceEquals(slider, TaskbarFontSize) || !TaskbarAppearanceExpander.IsExpanded ||
            slider.Value == size || slider.Value != settings.TaskbarAppearance.FontSize)
            throw new InvalidOperationException("Switching tabs discarded a pending appearance edit.");
        slider.Value = size;
        TaskbarAppearanceExpander.IsExpanded = NotificationOsdExpander.IsExpanded = false;

        UpdateChromaRestStatusTimer(false);
        if (_taskbarBatterySourcesHooked || _taskbarBatteryRows.Count != 0)
            throw new InvalidOperationException("The hidden window kept its battery subscriptions.");
        var saved = settings.TaskbarBatteryDisplay;
        try
        {
            settings.TaskbarBatteryDisplay = [new() { Key = "offline:1" }, new() { Key = "offline:2" }];
            UpdateChromaRestStatusTimer(true);
            if (TaskbarBatterySelectionPanel?.Visibility != Visibility.Visible ||
                TaskbarBatteryChoices.ItemsSource is not IEnumerable<TaskbarBatteryChoiceViewModel> choices ||
                choices.Count(choice => choice.IsSelected) != 2)
                throw new InvalidOperationException("Restoring Display missed saved disconnected batteries.");
        }
        finally
        {
            settings.TaskbarBatteryDisplay = saved;
            RefreshTaskbarBatteryChoices();
        }
        return TrayPerformanceToggle;
    }

    private void VerifyDeferredLocalization()
    {
        var language = AppLanguageSettings.Current;
        var theme = Host.BehaviorSettings.GetThemeMode();
        var next = AppLanguageSettings.Effective == AppLanguageSettings.English
            ? AppLanguageSettings.Chinese : AppLanguageSettings.English;
        var nextTheme = theme == AppThemeMode.Light ? AppThemeMode.Dark : AppThemeMode.Light;
        try
        {
            SelectLanguage(next);
            ThemeModePicker.NavigateTo(nextTheme > theme ? VirtualKey.Right : VirtualKey.Left);
            if (AppLanguageSettings.Current != next || AppThemeService.Mode != nextTheme ||
                SettingsGroupDisplay is not null || SettingsGroupAbout is not null)
                throw new InvalidOperationException("Changing language or theme initialized an unseen settings section.");
            Sections.Select(nameof(SettingsGroupDisplay));
            if (!Equals(TaskbarAppearanceExpander.Header, AppStrings.Text("TaskbarAppearanceTitle/Header")))
                throw new InvalidOperationException("A deferred section used the previous language.");
        }
        finally
        {
            Sections.Select(nameof(SettingsGroupGeneral));
            if (ThemeModePicker.SelectedIndex != (int)theme)
                ThemeModePicker.NavigateTo(nextTheme > theme ? VirtualKey.Left : VirtualKey.Right);
            SelectLanguage(language);
        }
    }

    private void VerifyColdAbout()
    {
        var page = new SettingsPage { Host = Host, DataContext = DataContext, Visibility = Visibility.Collapsed };
        page.SetLiteMode(true);
        page.Initialize();
        page.InitializeBehaviorSettingsUi();
        page.InitializeUpdateUi();
        page.RefreshAboutLocalization();
        page.UpdateChromaRestStatusTimer(true);
        if (page._sections is not null || page.AutomaticUpdatesEnabled != AppUpdateSettings.AutomaticUpdatesEnabled)
            throw new InvalidOperationException("Startup update checks must not require a visible settings page.");
        page.SetUpdateBusy(true, "QA");
        page.SetUpdateProgress(42);
        page.Visibility = Visibility.Visible;
        page.ShowAbout();
        page.Sections.Select(nameof(SettingsGroupAdvanced));
        if (page.Sections.Selected != nameof(SettingsGroupAbout) || page.SettingsGroupGeneral is not null ||
            page.SettingsGroupAdvanced is not null || page.UpdateStatusText.Text != "QA" || page.UpdateProgressBar.Value != 42)
            throw new InvalidOperationException("Direct About navigation lost update state or exposed Lite-only exclusions.");
        page.SetUpdateBusy(false);
        page.Shutdown();
    }

    internal string ReadmeScreenshotLiteState =>
        $"liteToggle={LiteModeToggle?.IsOn},liteSetting={Host.BehaviorSettings.LiteModeEnabled}";

    internal async Task RefreshReadmeKeyboardGamepadAsync()
    {
        while (_keyboardGamepadBusy)
        {
            await Task.Delay(50);
        }
        _keyboardGamepadUiReady = false;
        await RefreshKeyboardGamepadUiAsync();
        for (var attempt = 0; attempt < 400 && !_keyboardGamepadUiReady; attempt++)
        {
            await Task.Delay(50);
        }
    }
}
#endif
