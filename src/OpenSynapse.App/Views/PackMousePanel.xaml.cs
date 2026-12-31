using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Windows.DevicePacks;

namespace OpenSynapse.App.Views;

public sealed partial class PackMousePanel : UserControl
{
    private readonly SettingApplyQueue _queue = new();
    private long? _lightEdit;
    private PackLightPort? _port;
    private PackMouseViewModel? Mouse => DataContext as PackMouseViewModel;
    internal bool CanRefresh => Mouse is { IsEditing: false } && !Polling.Input.IsDropDownOpen &&
        SettingAutoApply.CanRefreshValues(this);

    public PackMousePanel()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => BindLight(IsLoaded);
        Loaded += (_, _) => BindLight(true);
        Unloaded += (_, _) => BindLight(false);
        Axes.GotFocus += (_, _) => Mouse?.BeginAxisEdit();
        Axes.LostFocus += (_, _) =>
        {
            if (Mouse is not { } mouse) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (mouse == Mouse && !ContainsFocus(Axes))
                    mouse.EndAxisEdit(AxisX.Value, AxisY.Value, RestoreDpi.IsChecked == true);
            });
        };
        Axes.PreviewKeyDown += (_, _) => Mouse?.BeginAxisEdit();
        var stages = SettingAutoApply.Attach(PackStages, _queue, () => Mouse, () => Mouse?.PrepareTable());
        Stages.Edited += stages.CommitEdit;
        var polling = SettingAutoApply.Attach(PackPolling, _queue, () => Mouse, () => Mouse?.PrepareRate());
        stages.FailureHandledByPanel = polling.FailureHandledByPanel = () => Mouse?.Editor.StatusText.Length > 0;
        Polling.Input.DropDownOpened += (_, _) => Mouse?.BeginRateEdit();
        Polling.Input.DropDownClosed += (_, _) => Mouse?.EndUnchangedEdits();
        PackStages.GotFocus += (_, args) => { if (IsNumberInput(args.OriginalSource)) Mouse?.BeginTableEdit(); };
        PackStages.PreviewKeyDown += (_, args) => { if (IsNumberInput(args.OriginalSource)) Mouse?.BeginTableEdit(); };
        PackStages.LostFocus += (_, _) =>
        {
            // Moving to a non-input inside the same group does not commit the group.
            // Let NumberBox publish its value before dropping a focus-only edit.
            if (Mouse is { IsEditing: true } mouse)
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (XamlRoot is null || !IsNumberInput(FocusManager.GetFocusedElement(XamlRoot))) mouse.EndUnchangedEdits();
                });
        };
    }

    private static bool ContainsFocus(FrameworkElement group)
    {
        if (group.XamlRoot is null) return false;
        for (var item = FocusManager.GetFocusedElement(group.XamlRoot) as DependencyObject;
             item is not null; item = VisualTreeHelper.GetParent(item))
            if (item == group) return true;
        return false;
    }

    private bool IsNumberInput(object? source)
    {
        for (var input = source as DependencyObject; input is not null && input != PackStages; input = VisualTreeHelper.GetParent(input))
            if (input is NumberBox) return true;
        return false;
    }

    private async void RefreshClick(object sender, RoutedEventArgs e)
    {
        if (Mouse is { IsEditing: false } mouse) await mouse.Editor.RefreshAsync();
    }

    private void RestoreDpiClick(object sender, RoutedEventArgs e) => Mouse?.BeginAxisEdit();
    private void LightFocused(object sender, RoutedEventArgs e) => _lightEdit ??= Mouse?.Editor.BeginEdit();

    private void BindLight(bool active)
    {
        if (_port is not null) _port.Changed -= LightChanged;
        _port = null;
        _lightEdit = null;
        if (LightCard is not null) LightCard.Visibility = Visibility.Collapsed;
        if (!active || Mouse?.Editor is not PackMouseEditor { Session.Light: { Definition.Static: true } port }) return;
        ((Border)FindName("LightCard")).Visibility = Visibility.Visible;
        _port = port;
        port.Changed += LightChanged;
        LightChanged();
    }

    private void LightChanged()
    {
        if (!DispatcherQueue.HasThreadAccess) { DispatcherQueue.TryEnqueue(LightChanged); return; }
        if (_port is not { } port) return;
        _lightEdit = null;
        var owned = port.Owned;
        StudioOwned.Visibility = owned ? Visibility.Visible : Visibility.Collapsed;
        LightColor.IsEnabled = Intensity.IsEnabled = LightApply.IsEnabled = !owned;
        SetLight(port.Preset);
    }

    private void SetLight(Core.DevicePacks.PackStaticColor color)
    {
        Intensity.Value = color.Brightness;
        LightColor.Color = global::Windows.UI.Color.FromArgb(255, color.R, color.G, color.B);
    }

    private async void ApplyLightClick(object sender, RoutedEventArgs e)
    {
        if (Mouse?.Editor is not PackMouseEditor editor || editor.Session.Light is not { } port) return;
        var color = LightColor.Color;
        var edit = _lightEdit ?? editor.BeginEdit();
        _lightEdit = null;
        if (!await editor.SetStaticAsync(edit, new(color.R, color.G, color.B, (byte)Intensity.Value)) && Mouse?.Editor == editor)
            SetLight(port.Preset);
    }

    private async void ApplyAxesClick(object sender, RoutedEventArgs e)
    {
        if (Mouse is { } mouse) await mouse.ApplyAxesAsync(AxisX.Value, AxisY.Value, RestoreDpi.IsChecked == true);
    }

    private async void RetrySaveClick(object sender, RoutedEventArgs e)
    {
        if (Mouse is { Editor.CanRetrySave: true } mouse) await mouse.Editor.RetrySaveAsync();
    }
}
