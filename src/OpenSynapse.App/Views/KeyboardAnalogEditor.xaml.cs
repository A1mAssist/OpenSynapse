using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views;

public sealed partial class KeyboardAnalogEditor : UserControl
{
    private CancellationTokenSource? _lifetime;
    internal FrameworkElement Diagram => KeyDiagram;

    public KeyboardAnalogEditor()
    {
        InitializeComponent();
        Loaded += (_, _) => _lifetime ??= new CancellationTokenSource();
        Unloaded += (_, _) =>
        {
            _lifetime?.Cancel();
            _lifetime?.Dispose();
            _lifetime = null;
        };
    }

    private KeyboardAnalogViewModel? ViewModel => DataContext as KeyboardAnalogViewModel;
    private CancellationToken Token => _lifetime?.Token ?? default;

    private void AnalogKeyClick(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { DataContext: AnalogKeyKeyViewModel key } toggle)
        {
            key.IsSelected = toggle.IsChecked == true;
            ViewModel?.SynchronizeSelection();
        }
    }
    private void SelectAllClick(object sender, RoutedEventArgs e) => ViewModel?.SelectAll();
    private void ClearSelectionClick(object sender, RoutedEventArgs e) => ViewModel?.ClearSelection();
    private void AddSnapTapPairClick(object sender, RoutedEventArgs e) => ViewModel?.AddSnapTapPair();

    private void RemoveSnapTapPairClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AnalogSnapTapPairViewModel pair })
            ViewModel?.RemoveSnapTapPair(pair);
    }

    private async void ApplySelectionClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel) await viewModel.ApplySelectionAsync(Token);
    }

    private async void ApplyGlobalClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel) await viewModel.ApplyGlobalAsync(Token);
    }

    private async void ApplySnapTapClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel) await viewModel.ApplySnapTapAsync(Token);
    }

    private async void RefreshClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel) await viewModel.LoadAsync(Token);
    }
}
