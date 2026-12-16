#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Storage;
using Windows.Graphics;

namespace OpenSynapse.App;

public partial class App
{
    private FrameworkElement CreatePerformanceOverlayPreview(MainViewModel model)
    {
        var settings = new AppBehaviorSettings
        {
            PerformanceOverlayEnabled = true, PerformanceOverlayAlwaysOnTop = false,
            PerformanceOverlay = PerformanceOverlaySettings.Preset(true),
        };
        settings.Save();
        var overlay = new PerformanceOverlayWindow(model, settings);
        var editor = new PerformanceOverlayEditor(model, settings.GetPerformanceOverlay());
        editor.OptionsChanged += options => overlay.RefreshLayout(options, editing: true);
        var status = new TextBlock { Text = "READY", TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(status, "OverlayQaResult");
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        void Add(string id, string text, Action action)
        {
            var button = new Button { Content = text };
            AutomationProperties.SetAutomationId(button, id);
            button.Click += (_, _) =>
            {
                try { action(); }
                catch (Exception error) { status.Text = "FAIL " + error; }
            };
            actions.Children.Add(button);
        }
        Add("OverlayQaSave", "Save", () =>
        {
            settings.PerformanceOverlay = editor.Options.Normalize();
            settings.Save();
            overlay.RefreshLayout();
            var loaded = AppBehaviorSettings.Load().GetPerformanceOverlay();
            if (loaded.Layout != editor.Options.Layout ||
                loaded.ScalePercent != editor.Options.ScalePercent ||
                loaded.BackgroundTransparencyPercent != editor.Options.BackgroundTransparencyPercent ||
                loaded.TextColor != editor.Options.TextColor)
                throw new InvalidOperationException("Appearance did not survive reload.");
            overlay.VerifyBackgroundTransparency(loaded.BackgroundTransparencyPercent);
            overlay.VerifyTextColor(loaded.TextColor);
            status.Text = $"SAVED {loaded.ScalePercent}% / {loaded.BackgroundTransparencyPercent}%";
        });
        Add("OverlayQaCancel", "Cancel preview", () =>
        {
            overlay.RefreshLayout();
            overlay.VerifyBackgroundTransparency(settings.GetPerformanceOverlay().BackgroundTransparencyPercent);
            status.Text = "PASS preview canceled";
        });
        Add("OverlayQaVerify", "Verify resize", () =>
        {
            overlay.RefreshLayout();
            overlay.VerifyOverlayResize();
            status.Text = "PASS resize, bounds, cancellation and reload";
        });
        Add("OverlayQaFinish", "Finish", () => status.Text = "FINISHED");
        Add("OverlayQaShow", "Show overlay", () =>
        {
            settings.PerformanceOverlayAlwaysOnTop = true;
            overlay.RefreshAlwaysOnTop();
        });
        var left = new StackPanel { Spacing = 12, Padding = new Thickness(24),
            Children = { actions, status, editor } };
        var background = new Grid();
        background.RowDefinitions.Add(new RowDefinition());
        background.RowDefinitions.Add(new RowDefinition());
        background.Children.Add(new Border { Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(255, 226, 185, 130)) });
        var lower = new Border { Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(255, 104, 155, 164)) };
        Grid.SetRow(lower, 1);
        background.Children.Add(lower);
        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(610) });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.Children.Add(left);
        Grid.SetColumn(background, 1);
        root.Children.Add(background);
        root.Loaded += (_, _) =>
        {
            overlay.AppWindow.Show(false);
            var parent = _profileUiPreview!.AppWindow;
            overlay.AppWindow.Move(new PointInt32(parent.Position.X + parent.Size.Width - overlay.AppWindow.Size.Width - 30,
                parent.Position.Y + 150));
        };
        _profileUiPreview!.Closed += (_, _) => overlay.Close();
        return root;
    }
}

public sealed partial class PerformanceOverlayWindow
{
    internal void VerifyBackgroundTransparency(int transparency)
    {
        if (Math.Abs(((Brush)OverlayCard.FindName("CardBackground")).Opacity - (1 - transparency / 100d)) > .001 ||
            OverlayCard.Opacity != 1)
            throw new InvalidOperationException("Background transparency faded the readings or did not apply.");
    }

    internal void VerifyTextColor(string? color)
    {
        var expected = PerformanceOverlayCard.TryGetTextColorBrush(color) is SolidColorBrush expectedBrush
            ? expectedBrush.Color : global::Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF);
        if (OverlayCard.TextBrush is not SolidColorBrush brush || brush.Color != expected)
            throw new InvalidOperationException("Overlay text color did not apply.");
    }

    internal void VerifyOverlayResize()
    {
        var original = Options;
        try
        {
            SetScale(100);
            var width = AppWindow.Size.Width;
            BeginResize();
            ResizeFromDelta(_resizeStartWidth / 4, 0);
            FinishResize(canceled: false);
            if (Options.ScalePercent != 125 || AppWindow.Size.Width <= width ||
                AppBehaviorSettings.Load().GetPerformanceOverlay().ScalePercent != 125)
                throw new InvalidOperationException("Horizontal resizing was not applied and saved.");
            BeginResize();
            ResizeFromDelta(0, -_resizeStartHeight / 5);
            if (Options.ScalePercent != 100) throw new InvalidOperationException("Vertical resizing was not applied.");
            FinishResize(canceled: true);
            if (Options.ScalePercent != 125 || AppBehaviorSettings.Load().GetPerformanceOverlay().ScalePercent != 125)
                throw new InvalidOperationException("Canceled resizing changed saved dimensions.");
            BeginResize();
            ResizeFromDelta(10000, 10000);
            if (Options.ScalePercent != PerformanceOverlaySettings.MaximumScale) throw new InvalidOperationException("Upper size bound failed.");
            FinishResize(canceled: false);
            BeginResize();
            ResizeFromDelta(-10000, -10000);
            if (Options.ScalePercent != PerformanceOverlaySettings.MinimumScale) throw new InvalidOperationException("Lower size bound failed.");
            FinishResize(canceled: false);
            if (Options.BackgroundTransparencyPercent != original.BackgroundTransparencyPercent)
                throw new InvalidOperationException("Resizing changed background transparency.");
        }
        finally
        {
            _settings.PerformanceOverlay = original;
            _settings.Save();
            ApplyLayout();
        }
    }
}
#endif
