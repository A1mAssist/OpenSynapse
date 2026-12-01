using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.Core.Macros;

namespace OpenSynapse.App.ViewModels;

public enum MacroPreviewPart { Action, Delay, Hold, Release, LoopEnd }

public sealed class MacroPreviewItemViewModel(
    MacroStepRowViewModel row, MacroPreviewPart part, string loopContext, int comboNumber) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private bool _selected;
    public MacroStepRowViewModel Row { get; } = row;
    public MacroPreviewPart Part { get; } = part;
    public string AutomationId => $"MacroPreview_{Row.Index}_{Part}";
    public string StepNumber => $"{Row.Index + 1:00}";
    public string ContextText => string.Join(" · ", new[]
    {
        loopContext,
        comboNumber > 0 ? AppStrings.FormatText("MacroPreviewCombo", comboNumber) : string.Empty,
    }.Where(text => text.Length > 0));
    public Visibility ContextVisibility => ContextText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public bool IsTime => Part is MacroPreviewPart.Delay or MacroPreviewPart.Hold;
    private bool IsKey => Part == MacroPreviewPart.Release ||
        (Row.IsInput && Row.Step.Input is { Kind: not MacroInputKind.MouseWheel });
    private bool IsUp => Part == MacroPreviewPart.Release || !Row.Step.IsDown;
    public string Title => Part switch
    {
        MacroPreviewPart.Delay => AppStrings.FormatText("MacroStepDelayText", Row.Step.DelayMilliseconds),
        MacroPreviewPart.Hold => AppStrings.FormatText("MacroStepDelayText", Row.Step.HoldMilliseconds),
        MacroPreviewPart.LoopEnd => $"↻ {Row.Index + 1:00}",
        _ when Row.IsInput && Row.Step.Input is { } input => MacroRowViewModel.DescribeInput(input),
        _ when Row.IsLoop => $"×{Row.Step.LoopCount}",
        _ => Row.NameText,
    };
    public string Detail => Part switch
    {
        MacroPreviewPart.Delay => AppStrings.Text("MacroPreviewWait"),
        MacroPreviewPart.Hold => AppStrings.Text("MacroPreviewHold"),
        MacroPreviewPart.LoopEnd => AppStrings.Text("MacroPreviewLoopEnd"),
        _ when IsKey => AppStrings.Text(IsUp ? "MacroStepUp" : "MacroStepDown"),
        _ when Row.IsLoop => AppStrings.Text("MacroPreviewLoopStart"),
        _ => string.Empty,
    };
    public string Glyph => IsTime ? "\uE823" : IsKey ? IsUp ? "\uE74A" : "\uE74B" : Row.StepGlyph;
    public Brush Accent => (Brush)Application.Current.Resources[
        IsTime ? "ThermalBrush" : Row.IsLoop ? "InfoBrush" : "AccentBrush"];
    public Brush Outline => (Brush)Application.Current.Resources[_selected ? "AccentBrush" : "LineBrush"];
    public Thickness OutlineThickness => new(_selected ? 2 : 1);
    internal void Select(bool selected)
    {
        if (_selected == selected) return;
        _selected = selected;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Outline)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(OutlineThickness)));
    }
    public double TitleFontSize => IsTime ? 18 : IsKey && Title.Length <= 7 ? 22 : 15;
    public string AutomationName => string.Join(" · ", new[] { StepNumber, ContextText, Title, Detail }
        .Where(text => text.Length > 0));
    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

    // The preview projects a tap into down/hold/up without changing its stored step.
    internal static IReadOnlyList<MacroPreviewItemViewModel> Build(IEnumerable<MacroStepRowViewModel> rows)
    {
        var result = new List<MacroPreviewItemViewModel>();
        var loops = new Stack<MacroStepRowViewModel>();
        var combos = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            CloseLoops(row.Depth);
            var combo = 0;
            if (row.Step.GroupId is { Length: > 0 } group)
            {
                if (!combos.TryGetValue(group, out combo)) combos.Add(group, combo = combos.Count + 1);
            }
            var context = string.Join(" / ", loops.Reverse().Select(loop => $"↻ {loop.Index + 1:00}"));
            if (row.IsLoop)
            {
                result.Add(new(row, MacroPreviewPart.Action, context, combo));
                loops.Push(row);
                context = string.Join(" / ", loops.Reverse().Select(loop => $"↻ {loop.Index + 1:00}"));
            }
            // A loop's delay belongs inside the repeat boundary: it runs on every iteration.
            if (row.IsDelay || row.Step.DelayMilliseconds > 0)
                result.Add(new(row, MacroPreviewPart.Delay, context, combo));
            if (row.IsDelay || row.IsLoop) continue;
            result.Add(new(row, MacroPreviewPart.Action, context, combo));
            if (row.IsInput && row.Step.Input is { Kind: not MacroInputKind.MouseWheel } &&
                row.Step.IsDown && row.Step.AutoRelease)
            {
                result.Add(new(row, MacroPreviewPart.Hold, context, combo));
                result.Add(new(row, MacroPreviewPart.Release, context, combo));
            }
        }
        CloseLoops(0);
        return result;

        void CloseLoops(int depth)
        {
            while (loops.TryPeek(out var loop) && loop.Depth >= depth)
            {
                loops.Pop();
                result.Add(new(loop, MacroPreviewPart.LoopEnd,
                    string.Join(" / ", loops.Reverse().Select(parent => $"↻ {parent.Index + 1:00}")), 0));
            }
        }
    }
}
