using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Lifecycle;
using Windows.UI;

namespace OpenSynapse.App.Views;

public sealed partial class SettingsPage
{
    private bool _taskbarAppearanceUiReady;
    private bool _taskbarFontsLoaded;
    private DispatcherQueueTimer? _taskbarAppearanceSaveTimer;
    private TaskbarStatusAppearance _savedTaskbarAppearance = new();

    private void TaskbarAppearanceExpanding(Expander sender, ExpanderExpandingEventArgs args)
    {
        if (TaskbarAppearanceContent is not null) return;
        LoadSettingsContent(nameof(TaskbarAppearanceContent));
        if (Host is null) return;
        _savedTaskbarAppearance = Host.BehaviorSettings.TaskbarAppearance;
        _taskbarAppearanceSaveTimer = DispatcherQueue.CreateTimer();
        _taskbarAppearanceSaveTimer.Interval = TimeSpan.FromMilliseconds(300);
        _taskbarAppearanceSaveTimer.IsRepeating = false;
        _taskbarAppearanceSaveTimer.Tick += SaveTaskbarAppearanceTick;
        Unloaded += TaskbarAppearanceUnloaded;
        AppFontService.ExcludeFromFontUpdates(TaskbarPreviewPercent);
        RefreshTaskbarAppearanceUi();
    }

    private void RefreshTaskbarAppearanceUi()
    {
        _taskbarAppearanceUiReady = false;
        var appearance = Host.BehaviorSettings.TaskbarAppearance;
        if (!_taskbarFontsLoaded)
            TaskbarFontPicker.ItemsSource = new[] { appearance.FontFamily };
        TaskbarFontPicker.SelectedItem = appearance.FontFamily;
        TaskbarFontSize.Value = appearance.FontSize;
        var dark = TaskbarStatusWindow.ReadThemeDark();
        TaskbarTextColorPicker.Color = ColorFromRgb(appearance.ResolveTextColor(dark));
        TaskbarAccentColorPicker.Color = ColorFromRgb(appearance.ResolveAccentColor(dark));
        UpdateTaskbarAppearancePreview();
        _taskbarAppearanceUiReady = true;
    }

    private void TaskbarFontPickerOpened(object sender, object args)
    {
        _taskbarAppearanceUiReady = false;
        var selected = Host.BehaviorSettings.TaskbarAppearance.FontFamily;
        TaskbarFontPicker.ItemsSource = TaskbarStatusWindow.GetFontFamilies().Append(selected)
            .Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        TaskbarFontPicker.SelectedItem = selected;
        _taskbarFontsLoaded = true;
        _taskbarAppearanceUiReady = true;
    }

    private void TaskbarFontChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_taskbarAppearanceUiReady && TaskbarFontPicker.SelectedItem is string family)
            ApplyTaskbarAppearance(Host.BehaviorSettings.TaskbarAppearance with { FontFamily = family });
    }

    private void TaskbarFontSizeChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs args)
    {
        if (_taskbarAppearanceUiReady && double.IsFinite(args.NewValue))
            ApplyTaskbarAppearance(Host.BehaviorSettings.TaskbarAppearance with { FontSize = args.NewValue });
    }

    private void TaskbarColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (!_taskbarAppearanceUiReady) return;
        var color = $"#{args.NewColor.R:X2}{args.NewColor.G:X2}{args.NewColor.B:X2}";
        var appearance = Host.BehaviorSettings.TaskbarAppearance;
        ApplyTaskbarAppearance(sender == TaskbarTextColorPicker
            ? appearance with { TextColor = color } : appearance with { AccentColor = color });
    }

    private void TaskbarUseAutomaticColor(object sender, RoutedEventArgs args)
    {
        var appearance = Host.BehaviorSettings.TaskbarAppearance;
        ApplyTaskbarAppearance((sender as FrameworkElement)?.Tag as string == "text"
            ? appearance with { TextColor = null } : appearance with { AccentColor = null });
        RefreshTaskbarAppearanceUi();
    }

    private void TaskbarResetAppearance(object sender, RoutedEventArgs args)
    {
        ApplyTaskbarAppearance(new());
        RefreshTaskbarAppearanceUi();
    }

    private void ApplyTaskbarAppearance(TaskbarStatusAppearance appearance)
    {
        appearance = appearance.Normalize();
        if (Host.BehaviorSettings.TaskbarAppearance == appearance) return;
        Host.BehaviorSettings.TaskbarAppearance = appearance;
        TaskbarAppearanceError.Visibility = Visibility.Collapsed;
        UpdateTaskbarAppearancePreview();
        Host.RefreshTaskbarStatus(readBatteries: false);
        _taskbarAppearanceSaveTimer?.Stop();
        _taskbarAppearanceSaveTimer?.Start();
    }

    private void UpdateTaskbarAppearancePreview()
    {
        var appearance = Host.BehaviorSettings.TaskbarAppearance;
        var dark = TaskbarStatusWindow.ReadThemeDark();
        var scale = appearance.FontSize / 14;
        TaskbarFontSizeLabel.Text = appearance.FontSize.ToString("0");
        TaskbarTextColorLabel.Text = appearance.TextColor ?? AppStrings.Text("TaskbarAppearanceAutomatic");
        TaskbarAccentColorLabel.Text = appearance.AccentColor ?? AppStrings.Text("TaskbarAppearanceAutomatic");
        TaskbarTextSwatch.Background = Brush(appearance.ResolveTextColor(dark));
        TaskbarAccentSwatch.Background = Brush(appearance.ResolveAccentColor(dark));
        TaskbarAppearancePreview.Background = Brush(dark ? 0x202020u : 0xF3F3F3u);
        TaskbarPreviewPercent.FontFamily = appearance.FontFamily == TaskbarStatusAppearance.DefaultFontFamily
            ? AppFontService.GetBuiltInFontFamily(semiBold: true)
            : new FontFamily(appearance.FontFamily);
        TaskbarPreviewPercent.FontSize = appearance.FontSize;
        TaskbarPreviewPercent.Foreground = Brush(appearance.ResolveTextColor(dark));
        TaskbarPreviewPercent.Margin = new Thickness(5 * scale, 0, 0, 0);
        TaskbarPreviewBadge.Width = TaskbarPreviewBadge.Height = 18 * scale;
        TaskbarPreviewBadge.CornerRadius = new CornerRadius(5 * scale);
        TaskbarPreviewBadge.Background = Brush(appearance.ResolveAccentBackground(dark));
        TaskbarPreviewIcon.FontSize = 13 * scale;
        TaskbarPreviewIcon.Foreground = Brush(appearance.ResolveAccentColor(dark));
        TaskbarPreviewBolt.Width = 7 * scale;
        TaskbarPreviewBolt.Height = 12 * scale;
        TaskbarPreviewBolt.Margin = new Thickness(3 * scale, 0, 0, 0);
        TaskbarPreviewBoltShape.Fill = Brush(appearance.ResolveChargingColor(dark));
    }

    private static Color ColorFromRgb(uint rgb) =>
        Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    private static SolidColorBrush Brush(uint rgb) => new(ColorFromRgb(rgb));

    private void SaveTaskbarAppearanceTick(DispatcherQueueTimer sender, object args) => SaveTaskbarAppearance();
    private void TaskbarAppearanceUnloaded(object sender, RoutedEventArgs args) => SaveTaskbarAppearance();

    private void SaveTaskbarAppearance()
    {
        if (_taskbarAppearanceSaveTimer is null) return;
        _taskbarAppearanceSaveTimer.Stop();
        var settings = Host.BehaviorSettings;
        if (settings.TaskbarAppearance == _savedTaskbarAppearance) return;
        try
        {
            settings.Save();
            _savedTaskbarAppearance = settings.TaskbarAppearance;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            InvalidOperationException or System.Security.SecurityException)
        {
            settings.TaskbarAppearance = _savedTaskbarAppearance;
            RefreshTaskbarAppearanceUi();
            Host.RefreshTaskbarStatus(readBatteries: false);
            TaskbarAppearanceError.Text = AppStrings.FormatText("BehaviorSettingError", exception.Message);
            TaskbarAppearanceError.Visibility = Visibility.Visible;
        }
    }

    private void ShutdownTaskbarAppearanceUi()
    {
        SaveTaskbarAppearance();
        if (_taskbarAppearanceSaveTimer is not null)
            _taskbarAppearanceSaveTimer.Tick -= SaveTaskbarAppearanceTick;
        _taskbarAppearanceSaveTimer = null;
        Unloaded -= TaskbarAppearanceUnloaded;
    }
}
