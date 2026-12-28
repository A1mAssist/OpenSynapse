using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace OpenSynapse.App.Views;

public sealed partial class SettingsPage
{
    private void NotificationOsdExpanding(Expander sender, ExpanderExpandingEventArgs args)
    {
        if (NotificationOsdContent is not null) return;
        var ready = _behaviorUiReady;
        _behaviorUiReady = false;
        try
        {
            LoadSettingsContent(nameof(NotificationOsdContent));
            if (Host is not null) InitializeNotificationOsdUi();
        }
        finally { _behaviorUiReady = ready; }
    }

    private void InitializeNotificationOsdUi()
    {
        var settings = Host.BehaviorSettings;
        NotificationOsdCompactToggle.IsOn = settings.NotificationOsdCompact;
        NotificationOsdDurationPicker.Items.Clear();
        NotificationOsdDurationPicker.Items.Add(AppStrings.Text("NotificationOsdDurationAutomatic"));
        for (var seconds = 1; seconds <= 10; seconds++)
            NotificationOsdDurationPicker.Items.Add(AppStrings.FormatText("NotificationOsdDurationSeconds", seconds));
        NotificationOsdDurationPicker.SelectedIndex = settings.NotificationOsdDurationSeconds;
    }

    private void NotificationOsdSettingChanged(object sender, RoutedEventArgs e)
    {
        if (!_behaviorUiReady || NotificationOsdDurationPicker.SelectedIndex < 0) return;
        var settings = Host.BehaviorSettings;
        var previousCompact = settings.NotificationOsdCompact;
        var previousDuration = settings.NotificationOsdDurationSeconds;
        try
        {
            settings.NotificationOsdCompact = NotificationOsdCompactToggle.IsOn;
            settings.NotificationOsdDurationSeconds = NotificationOsdDurationPicker.SelectedIndex;
            settings.Save();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            InvalidOperationException or System.Security.SecurityException)
        {
            settings.NotificationOsdCompact = previousCompact;
            settings.NotificationOsdDurationSeconds = previousDuration;
            _behaviorUiReady = false;
            InitializeNotificationOsdUi();
            _behaviorUiReady = true;
            ViewModel.ReportApplicationError(AppStrings.FormatText("BehaviorSettingError", exception.Message));
            return;
        }
        ((App)Application.Current).RefreshNotificationOsdSettings();
    }

    private void NotificationOsdPreviewClick(object sender, RoutedEventArgs e) =>
        ((App)Application.Current).PreviewNotificationOsd();
}
