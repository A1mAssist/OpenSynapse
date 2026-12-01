using OpenSynapse.Core.Macros;

namespace OpenSynapse.App.ViewModels;

public sealed partial class MacroWorkspace
{
    public IReadOnlyList<MacroPreviewItemViewModel> PreviewSteps { get; private set; } = [];
    private MacroPreviewItemViewModel? _selectedPreviewStep;
    private bool _refreshingPreview;

    public MacroPreviewItemViewModel? SelectedPreviewStep
    {
        get => _selectedPreviewStep;
        set
        {
            // Replacing ItemsSource briefly clears the view's selection, not the inspector's.
            if (_refreshingPreview || value is null || !PreviewSteps.Contains(value) ||
                ReferenceEquals(value, _selectedPreviewStep)) return;
            _selectedPreviewStep?.Select(false);
            _selectedPreviewStep = value;
            value.Select(true);
            SelectedStep = value.Row;
            OnPropertyChanged();
        }
    }

    internal void RefreshMacroPreview(MacroStep? changedStep = null)
    {
        if (changedStep is not null && Steps.FirstOrDefault(row => ReferenceEquals(row.Step, changedStep)) is { } changedRow)
        {
            var affected = PreviewSteps.Where(item => ReferenceEquals(item.Row, changedRow)).ToArray();
            if (MacroPreviewItemViewModel.Build([changedRow]).Select(item => item.Part)
                .SequenceEqual(affected.Select(item => item.Part)))
            {
                foreach (var item in affected) item.Refresh();
                return;
            }
        }
        var next = MacroPreviewItemViewModel.Build(Steps);
        if (next.Count == PreviewSteps.Count && next.Zip(PreviewSteps)
            .All(pair => ReferenceEquals(pair.First.Row, pair.Second.Row) && pair.First.Part == pair.Second.Part))
        {
            foreach (var item in PreviewSteps) item.Refresh();
            return;
        }
        _refreshingPreview = true;
        try
        {
            PreviewSteps = next;
            OnPropertyChanged(nameof(PreviewSteps));
            SyncPreviewSelection();
        }
        finally { _refreshingPreview = false; }
    }

    private void SyncPreviewSelection()
    {
        var part = _selectedPreviewStep?.Part ?? MacroPreviewPart.Action;
        _selectedPreviewStep?.Select(false);
        _selectedPreviewStep = PreviewSteps.FirstOrDefault(item => ReferenceEquals(item.Row.Step, SelectedStep?.Step) && item.Part == part)
            ?? PreviewSteps.FirstOrDefault(item => ReferenceEquals(item.Row.Step, SelectedStep?.Step) && item.Part == MacroPreviewPart.Action)
            ?? PreviewSteps.FirstOrDefault(item => ReferenceEquals(item.Row.Step, SelectedStep?.Step));
        _selectedPreviewStep?.Select(true);
        OnPropertyChanged(nameof(SelectedPreviewStep));
    }
}
