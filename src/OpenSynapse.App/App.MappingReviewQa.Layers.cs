#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views;
using OpenSynapse.Core.Storage;
using Windows.System;

namespace OpenSynapse.App;

public partial class App
{
    private async Task PreviewMappingLayersAsync(string preview, RazerMappingView view,
        RazerHidMappingViewModel model, ScrollViewer scroll)
    {
        var window = _mappingReviewQaWindow = new Window { Title = "OpenSynapse · Mapping preview", Content = scroll };
        window.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(1140, 840));
        if (preview is "light" or "dark")
        {
            SetTheme(preview == "light");
            window.Activate();
            view.ExpandEditor();
            await model.EnsureLoadedAsync();
            return;
        }
        window.AppWindow.IsShownInSwitchers = false;
        window.AppWindow.Move(new global::Windows.Graphics.PointInt32(-20000, -20000));
        window.AppWindow.Show(false);
        var result = Path.Combine(preview, "layers.status");
        try
        {
            foreach (var limit in new[] { double.NaN, 0d, double.PositiveInfinity })
                Check(SegmentPanel.MeasureTrack(4, 80, 32, limit).Size.Width == 320, "unbounded width");
            Check(SegmentPanel.MeasureTrack(0, 80, 32, 160).Size.Height == 0 &&
                SegmentPanel.MeasureTrack(4, 80, 32, 160).Size.Height == 72 &&
                SegmentPanel.MeasureTrack(4, 80, 32, 250).Columns == 2, "row packing");
            SetTheme(false);
            view.ExpandEditor();
            await model.EnsureLoadedAsync();
            await Task.Delay(450);
            var capsule = (SegmentedControl)view.FindName("LayerSelector");
            var panel = (SegmentPanel)capsule.FindName("Segments");
            var fill = (Border)capsule.FindName("Indicator");
            var offset = (TranslateTransform)fill.RenderTransform;
            var first = (RadioButton)panel.Children[0];
            var second = (RadioButton)panel.Children[1];
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(second);
            var item = (ISelectionItemProvider)peer.GetPattern(PatternInterface.SelectionItem);
            Check(first.IsChecked == true && !item.IsSelected && first.ActualWidth > 0 &&
                Math.Abs(first.ActualWidth - second.ActualWidth) <= 1 && fill.ActualHeight >= 32, "initial layout");
            await Shot("mapping-dark");
            var top = capsule.TransformToVisual(view).TransformPoint(default).Y;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            item.Select();
            var samples = new List<double>();
            var times = new List<long>();
            while (timer.ElapsedMilliseconds < 2000 && Math.Abs(offset.X - first.ActualWidth) >= 1)
            {
                await Task.Delay(16);
                samples.Add(offset.X);
                times.Add(timer.ElapsedMilliseconds);
            }
            Check(item.IsSelected && model.LayerIndex == 1 && Math.Abs(offset.X - first.ActualWidth) < 1, "UIA select");
            if (new global::Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
                Check(samples.Where(x => x > 0 && x < offset.X).Distinct().Count() >= 2, "slide: " + string.Join(",", samples.Zip(times)));
            Check(Math.Abs(capsule.TransformToVisual(view).TransformPoint(default).Y - top) <= 1, "stable toolbar");
            SetTheme(true);
            await Shot("mapping-light");
            capsule.IsEnabled = false;
            Check(!capsule.NavigateTo(VirtualKey.Home) && model.LayerIndex == 1, "disabled");
            capsule.ClearValue(Control.IsEnabledProperty);
            Check(capsule.NavigateTo(VirtualKey.Left) && model.LayerIndex == 0, "arrow");
            await Task.Delay(70);
            Check(capsule.NavigateTo(VirtualKey.End) && model.LayerIndex == 1, "reverse");
            capsule.MaxWidth = first.ActualWidth + 10;
            await Shot("mapping-narrow");
            Check(offset.Y >= first.ActualHeight && offset.X == 0, "wrapped alignment");
            model.LayerIndex = 0;
            timer.Restart();
            while (timer.ElapsedMilliseconds < 2000 && offset.Y != 0) await Task.Delay(16);
            Check(model.LayerIndex == 0 && first.IsChecked == true && !item.IsSelected && offset.Y == 0,
                $"model selection: index={model.LayerIndex}, first={first.IsChecked}, second={item.IsSelected}, y={offset.Y}");
            var single = new RazerHidMappingViewModel(new MappingReviewQaTransport([4], false), canWrite: true);
            view.DataContext = single;
            await Task.Delay(100);
            Check(panel.Children.Count == 1 && fill.ActualWidth > 0 && offset.X == 0, "single layer");
            await VerifySegmentedSelectorsAsync(scroll, preview);
            await File.WriteAllTextAsync(result, "PASS");
            Environment.Exit(0);
        }
        catch (Exception exception)
        {
            await File.WriteAllTextAsync(result, "FAIL " + exception);
            Environment.Exit(1);
        }

        void SetTheme(bool light)
        {
            AppThemeService.SetTheme(light ? AppThemeMode.Light : AppThemeMode.Dark);
            scroll.RequestedTheme = light ? ElementTheme.Light : ElementTheme.Dark;
        }
        async Task Shot(string name)
        {
            await Task.Delay(200);
            await CaptureElementAsync(scroll, Path.Combine(preview, name + ".png"),
                (int)scroll.ActualWidth, (int)scroll.ActualHeight);
        }
        static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }
    }
}
#endif
