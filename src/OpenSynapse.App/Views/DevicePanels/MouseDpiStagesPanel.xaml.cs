using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views.DevicePanels;

public sealed partial class MouseDpiStagesPanel : UserControl
{
    // Hidden device panels share a XAML root, but their selections must be independent.
    private readonly string _radioGroup = Guid.NewGuid().ToString("N");
    internal event Action? Edited;

    public MouseDpiStagesPanel()
    {
        InitializeComponent();
        DataContextChanged += (_, args) => StageToggle.Visibility = AddButton.Visibility =
            args.NewValue is IMouseDpiStageEditor { FixedStageCount: true } ? Visibility.Collapsed : Visibility.Visible;
    }

    private void StageLoaded(object sender, RoutedEventArgs e) => ((RadioButton)sender).GroupName = _radioGroup;

    private void AxisSizeChanged(object sender, SizeChangedEventArgs e) =>
        ((NumberBox)sender).SpinButtonPlacementMode = e.NewSize.Width < 160 ?
            NumberBoxSpinButtonPlacementMode.Compact : NumberBoxSpinButtonPlacementMode.Inline;

    private void AddStage(object sender, RoutedEventArgs e)
    {
        if (DataContext is IMouseDpiStageEditor editor && editor.AddDpiStage()) Edited?.Invoke();
    }

    private void RemoveStage(object sender, RoutedEventArgs e)
    {
        if (DataContext is IMouseDpiStageEditor editor && sender is Button { DataContext: MouseDpiStageRowViewModel row } &&
            editor.RemoveDpiStage(row)) Edited?.Invoke();
    }

    private void SelectStage(object sender, RoutedEventArgs e)
    {
        if (DataContext is IMouseDpiStageEditor editor && sender is RadioButton { DataContext: MouseDpiStageRowViewModel row } &&
            editor.SelectDpiStage(row)) Edited?.Invoke();
    }
}
