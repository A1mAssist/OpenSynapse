using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.Controls;

namespace OpenSynapse.App.Views;

internal static class PresetLightingInput
{
    internal static PresetLightingEdit<T> Bind<T>(this PresetLightingEdit<T> edit, params UIElement[] inputs)
        where T : class
    {
        foreach (var input in inputs)
        {
            if (input is Panel panel) edit.Bind(panel.Children.ToArray());
            else if (input is SegmentedControl segments)
                segments.SelectionCommitted += (_, _) =>
                {
                    if (segments.DataContext is not T owner || !segments.IsEnabled) return;
                    var index = segments.SelectedIndex;
                    var current = edit.CaptureTarget(owner);
                    _ = edit.CommitAsync(() => current() && segments.IsLoaded && segments.IsEnabled &&
                        ReferenceEquals(owner, segments.DataContext) && index == segments.SelectedIndex && Visible(segments));
                };
            else if (input is ComboBox or ColorPicker or Slider or ToggleSwitch) Watch((Control)input, edit);
        }
        return edit;
    }

    private static void Watch<T>(Control input, PresetLightingEdit<T> edit) where T : class
    {
        object Value() => input switch
        {
            ComboBox combo => combo.SelectedIndex,
            ColorPicker picker => picker.Color,
            Slider slider => slider.Value,
            ToggleSwitch toggle => toggle.IsOn,
            _ => throw new InvalidOperationException(),
        };

        var baseline = Value();
        Func<bool>? target = null;
        void Begin()
        {
            if (input.DataContext is T device && input.IsEnabled) target ??= edit.CaptureTarget(device);
        }
        void End()
        {
            if (target is not { } current) return;
            // Let WinUI finish the selection/tap and its TwoWay binding first.
            input.DispatcherQueue.TryEnqueue(() =>
            {
                if (target != current || input is ComboBox { IsDropDownOpen: true }) return;
                target = null;
                var value = Value();
                var changed = !Equals(baseline, value);
                baseline = value;
                if (!changed || input is ComboBox { SelectedIndex: < 0 } || !current()) return;
                var owner = input.DataContext;
                _ = edit.CommitAsync(() => input.IsLoaded && input.IsEnabled && ReferenceEquals(owner, input.DataContext) &&
                    Equals(value, Value()) && Visible(input));
            });
        }

        // Tapping a slider track can change Value before the routed press reaches us.
        // A binding refresh by itself only updates the baseline, never starts a write.
        void Changed()
        {
            // Replacing the list can also close an open dropdown. The new
            // selection belongs to the refresh, not the preceding gesture.
            if (input is ComboBox { SelectedIndex: < 0 }) target = null;
            if (target is null) input.DispatcherQueue.TryEnqueue(() => { if (target is null) baseline = Value(); });
        }
        input.DataContextChanged += (_, _) => { target = null; Changed(); };
        input.Unloaded += (_, _) => target = null;
        input.IsEnabledChanged += (_, _) => { if (!input.IsEnabled) target = null; };
        input.LostFocus += (_, _) => { if (input is not ComboBox { IsDropDownOpen: true }) End(); };
        input.PreviewKeyDown += (_, _) => Begin();
        input.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler((_, _) => End()), true);
        input.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, _) =>
        {
            Begin();
            End();
        }), true);
        if (input is ComboBox combo)
        {
            combo.DropDownOpened += (_, _) => { baseline = Value(); Begin(); };
            combo.DropDownClosed += (_, _) => End();
            combo.SelectionChanged += (_, _) => Changed();
            return;
        }
        input.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => Begin()), true);
        input.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => End()), true);
        input.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => End()), true);
        if (input is Slider slider) slider.ValueChanged += (_, _) => Changed();
        if (input is ToggleSwitch toggle) toggle.Toggled += (_, _) => Changed();
        if (input is ColorPicker picker) picker.ColorChanged += (_, _) => Changed();
    }

    private static bool Visible(DependencyObject input)
    {
        for (DependencyObject? node = input; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is UIElement { Visibility: Visibility.Collapsed }) return false;
        return true;
    }
}
