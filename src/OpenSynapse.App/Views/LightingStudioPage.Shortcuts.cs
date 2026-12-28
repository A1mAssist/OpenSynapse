using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace OpenSynapse.App.Views;

/// <summary>Studio keyboard shortcuts; text editors keep their own key handling.</summary>
public sealed partial class LightingStudioPage
{
    private void UndoAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (_viewModel?.IsEditing != true || IsTextInputFocused()) return;
        _historyTimer.Stop();
        _viewModel?.CommitHistory();
        _viewModel?.Undo();
        args.Handled = true;
    }

    private void RedoAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (_viewModel?.IsEditing != true || IsTextInputFocused()) return;
        _historyTimer.Stop();
        _viewModel?.CommitHistory();
        _viewModel?.Redo();
        args.Handled = true;
    }

    private void RenameAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (_viewModel?.IsEditing != true || IsTextInputFocused()) return;
        LayerNameBox.Focus(FocusState.Programmatic);
        LayerNameBox.SelectAll();
        args.Handled = true;
    }

    private void DuplicateAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (_viewModel?.IsEditing != true || IsTextInputFocused()) return;
        _viewModel?.DuplicateLayer();
        args.Handled = true;
    }

    private void DeleteAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (_viewModel?.IsEditing != true || IsTextInputFocused()) return;
        _viewModel?.RemoveLayer();
        args.Handled = true;
    }

    private void PenAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (_viewModel?.IsEditing != true || IsTextInputFocused()) return;
        ToolPicker.SelectedIndex = 1;
        args.Handled = true;
    }

    private void BucketAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (_viewModel?.IsEditing != true || IsTextInputFocused()) return;
        ToolPicker.SelectedIndex = 2;
        args.Handled = true;
    }

    private void ToggleInspectorClick(object sender, RoutedEventArgs e)
    {
        SetInspectorVisible(InspectorPanel.Visibility != Visibility.Visible);
    }

    private void SetInspectorVisible(bool visible)
    {
        InspectorPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        InspectorRow.Height = visible ? GridLength.Auto : new GridLength(0);
        InspectorChevron.Glyph = visible ? "\uE70E" : "\uE70D";
        if (visible) RequestPreview(inspector: true);
        else Inspector.Parameters = null;
    }

    private bool IsTextInputFocused() =>
        XamlRoot is not null &&
        FocusManager.GetFocusedElement(XamlRoot) is TextBox or PasswordBox or RichEditBox;
}
