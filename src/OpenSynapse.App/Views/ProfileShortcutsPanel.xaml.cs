using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
namespace OpenSynapse.App.Views;
public sealed partial class ProfileShortcutsPanel : UserControl
{
    private bool _behaviorUiReady;
    private int[] _refreshRateCycleOptions = [];
    internal MainWindow Host { get; set; } = null!;
    private MainViewModel ViewModel => (MainViewModel)DataContext;
    private CancellationToken Lifetime => Host?.LifetimeToken ?? default;
    public ProfileShortcutsPanel() => InitializeComponent();
    internal void InitializeBehaviorSettingsUi()
    {
        _behaviorUiReady = false;
        var performanceAvailable = ViewModel.Blade.IsPerformanceModeAvailable(BladePerformanceMode.Performance);
        PerformanceCyclePerformanceCheckBox.Visibility =
            performanceAvailable ? Visibility.Visible : Visibility.Collapsed;
        if (!performanceAvailable)
        {
            PerformanceCyclePerformanceCheckBox.IsChecked = false;
        }
        foreach (var checkBox in PerformanceCycleModesPanel.Children.OfType<CheckBox>())
        {
            checkBox.IsChecked = checkBox.Tag is string tag &&
                Enum.TryParse<BladePerformanceMode>(tag, out var mode) &&
                ViewModel.Blade.PerformanceCycleModes.Contains(mode);
        }
        PerformanceCycleKeepHyperboostToggle.IsOn = ViewModel.Blade.KeepHyperboostWhenCoolingPadUnavailableEnabled;
        RebuildRefreshRateCycleOptions();
        _behaviorUiReady = true;
    }

    internal void OnViewModelPropertyChanged(string? propertyName)
    {
        if (propertyName == nameof(DisplayWorkspace.InternalDisplayRefreshRates))
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                _behaviorUiReady = false;
                RebuildRefreshRateCycleOptions();
                _behaviorUiReady = true;
            });
        }
        if (propertyName == nameof(BladeWorkspace.PerformanceCycleModes))
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                _behaviorUiReady = false;
                InitializeBehaviorSettingsUi();
            });
        }
        if (propertyName == nameof(BladeWorkspace.KeepHyperboostWhenCoolingPadUnavailableEnabled))
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                _behaviorUiReady = false;
                InitializeBehaviorSettingsUi();
            });
        }
        if (propertyName == nameof(MainViewModel.InternalDisplayRefreshRateCycleHertz))
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                _behaviorUiReady = false;
                RebuildRefreshRateCycleOptions(force: true);
                _behaviorUiReady = true;
            });
        }
    }

    private void RebuildRefreshRateCycleOptions(bool force = false)
    {
        var rates = ViewModel.Display.InternalDisplayRefreshRates.Distinct().Order().ToArray();
        if (!force && _refreshRateCycleOptions.SequenceEqual(rates))
        {
            return;
        }
        _refreshRateCycleOptions = rates;
        var selected = ViewModel.InternalDisplayRefreshRateCycleHertz is { Count: > 0 } configured
            ? rates.Where(configured.Contains).ToHashSet()
            : rates.ToHashSet();
        if (selected.Count == 0)
        {
            selected = rates.ToHashSet();
        }

        RefreshRateCycleModesPanel.Children.Clear();
        RefreshRateCycleModesPanel.ColumnDefinitions.Clear();
        for (var index = 0; index < rates.Length; index++)
        {
            RefreshRateCycleModesPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var checkBox = new CheckBox
            {
                Tag = rates[index],
                Content = $"{rates[index]} Hz",
                IsChecked = selected.Contains(rates[index]),
            };
            checkBox.Checked += RefreshRateCycleModeChanged;
            checkBox.Unchecked += RefreshRateCycleModeChanged;
            Grid.SetColumn(checkBox, index);
            RefreshRateCycleModesPanel.Children.Add(checkBox);
        }

        RefreshRateCycleSection.Visibility = rates.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (selected.Count > 0)
        {
            ViewModel.SetInternalDisplayRefreshRateCycle(selected);
        }
    }

    private async void PerformanceCycleModeChanged(object sender, RoutedEventArgs e)
    {
        if (!_behaviorUiReady)
        {
            return;
        }

        var selected = PerformanceCycleModesPanel.Children
            .OfType<CheckBox>()
            .Where(checkBox => checkBox.IsChecked == true)
            .Select(checkBox => checkBox.Tag as string)
            .Select(tag => Enum.TryParse<BladePerformanceMode>(tag, out var mode) ? mode : (BladePerformanceMode?)null)
            .OfType<BladePerformanceMode>()
            .ToHashSet();
        if (selected.Count == 0 && sender is CheckBox lastCheckBox)
        {
            _behaviorUiReady = false;
            lastCheckBox.IsChecked = true;
            _behaviorUiReady = true;
            return;
        }

        if (!await ViewModel.Blade.SavePerformanceCycleModesAsync(selected, Lifetime))
        {
            _behaviorUiReady = false;
            InitializeBehaviorSettingsUi();
        }
    }

    private async void PerformanceCycleKeepHyperboostToggled(object sender, RoutedEventArgs e)
    {
        if (!_behaviorUiReady) return;
        if (!await ViewModel.Blade.SaveKeepHyperboostWhenCoolingPadUnavailableAsync(
                PerformanceCycleKeepHyperboostToggle.IsOn, Lifetime))
        {
            _behaviorUiReady = false;
            InitializeBehaviorSettingsUi();
        }
    }

    private async void RefreshRateCycleModeChanged(object sender, RoutedEventArgs e)
    {
        if (!_behaviorUiReady)
        {
            return;
        }

        var selected = RefreshRateCycleModesPanel.Children
            .OfType<CheckBox>()
            .Where(checkBox => checkBox.IsChecked == true && checkBox.Tag is int)
            .Select(checkBox => (int)checkBox.Tag)
            .ToHashSet();
        if (selected.Count == 0 && sender is CheckBox lastCheckBox)
        {
            _behaviorUiReady = false;
            lastCheckBox.IsChecked = true;
            _behaviorUiReady = true;
            return;
        }

        if (!await ViewModel.SaveRefreshRateCycleAsync(selected, Lifetime))
        {
            _behaviorUiReady = false;
            RebuildRefreshRateCycleOptions(force: true);
            _behaviorUiReady = true;
        }
    }
}
