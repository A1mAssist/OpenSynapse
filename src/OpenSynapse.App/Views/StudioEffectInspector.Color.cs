using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.Core.Lighting;

namespace OpenSynapse.App.Views;

public sealed partial class StudioEffectInspector
{
    private Flyout? _openColorEditor;

    private void CloseColorEditor()
    {
        if (_openColorEditor is not { } flyout) return;
        _openColorEditor = null;
        if (flyout.IsOpen) flyout.Hide();
        flyout.Content = null;
    }

    private void BindColorEditor(Button button, FlyoutPlacementMode placement,
        Func<StudioRgb> read, Action<StudioRgb> apply, SolidColorBrush? brush = null)
    {
        var version = _rowVersion;
        var color = read();
        var flyout = new Flyout { Placement = placement };
        button.Flyout = flyout;

        void RefreshColor()
        {
            var next = read();
            if (next == color) return;
            color = next;
            if (brush is not null) brush.Color = ToColor(color);
            if (_openColorEditor == flyout) CloseColorEditor();
            else flyout.Content = null;
        }

        _updateRows.Add(RefreshColor);
        flyout.Closed += (_, _) => { if (_openColorEditor == flyout) _openColorEditor = null; };
        flyout.Opening += (_, _) =>
        {
            if (!CanEdit(version)) return;
            RefreshColor();
            _openColorEditor = flyout;
            if (flyout.Content is not null) return;
            var picker = BuildColorEditor(color);
            picker.ColorChanged += (sender, args) =>
            {
                if (!CanEdit(version) || _openColorEditor != flyout || flyout.Content != sender ||
                    !button.IsLoaded || read() != color) return;
                color = new StudioRgb(args.NewColor.R, args.NewColor.G, args.NewColor.B);
                if (brush is not null) brush.Color = ToColor(color);
                apply(color);
            };
            flyout.Content = picker;
        };
    }

    private static ColorPicker BuildColorEditor(StudioRgb initial)
    {
        var picker = new ColorPicker
        {
            Color = ToColor(initial),
            Width = 320,
            IsAlphaEnabled = false,
            IsColorSpectrumVisible = true,
            IsColorChannelTextInputVisible = true,
            IsHexInputVisible = true,
            IsMoreButtonVisible = false,
        };
        AutomationProperties.SetAutomationId(picker, "StudioColorPicker");
        return picker;
    }
}
