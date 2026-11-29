using Microsoft.UI.Xaml;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    private int _chromaFrameRateLimit = 25;
    private int _savedChromaFrameRateLimit = 25;
    private string? _chromaOutputError;
    private bool _isChromaOutputRetrying;

    internal Func<CancellationToken, Task>? ChromaOutputRetry { get; set; }

    public Visibility ChromaFrameRateVisibility => VisibleWhen(
        RazerHidLightingProtocol.IsKeyboardMatrix(Connection.Definition));

    public int ChromaFrameRateLimit
    {
        get => _chromaFrameRateLimit;
        set => SetField(ref _chromaFrameRateLimit, value);
    }

    public Visibility ChromaOutputErrorVisibility => VisibleWhen(_chromaOutputError is not null);
    public string ChromaOutputErrorText => _chromaOutputError is null ? string.Empty :
        AppStrings.FormatText("ChromaOutputFailed", _chromaOutputError);
    public bool CanRetryChromaOutput => ChromaOutputRetry is not null && !_isChromaOutputRetrying &&
        _chromaOutputError is not null && LightingEnabled && ChromaOverrideEnabled;

    internal void SetChromaOutputError(string? error)
    {
        if (_disposed != 0 || !SetField(ref _chromaOutputError, error)) return;
        OnPropertyChanged(nameof(ChromaOutputErrorText));
        OnPropertyChanged(nameof(ChromaOutputErrorVisibility));
        OnPropertyChanged(nameof(CanRetryChromaOutput));
    }

    internal Func<Task<string?>>? PrepareChromaFrameRateAutoApply(CancellationToken token)
    {
        var draft = ChromaFrameRateLimit;
        return draft is < 10 or > 60 || draft == _savedChromaFrameRateLimit ||
            _getMachineSettings is null || _saveMachineSettingsAsync is null
            ? null : () => SaveChromaFrameRateAsync(draft, token);
    }

    private async Task<string?> SaveChromaFrameRateAsync(int draft, CancellationToken token)
    {
        if (_disposed != 0) return AppStrings.Text("SettingAutoApplyCancelled");
        var settings = _getMachineSettings!();
        var previous = settings.RazerHidChromaFrameRateLimits;
        // Readers run on the lighting thread; publish a new dictionary instead of mutating it.
        settings.RazerHidChromaFrameRateLimits = new(previous, StringComparer.OrdinalIgnoreCase)
        {
            [InstanceId] = draft,
        };
        var saved = false;
        try
        {
            saved = await _saveMachineSettingsAsync!(token);
            if (!saved) return AppStrings.Text("ChromaFrameRateSaveFailed");
            if (ChromaFrameRateLimit == _savedChromaFrameRateLimit) ChromaFrameRateLimit = draft;
            _savedChromaFrameRateLimit = draft;
            return null;
        }
        finally
        {
            if (!saved)
            {
                var current = settings.RazerHidChromaFrameRateLimits;
                if (current.TryGetValue(InstanceId, out var limit) && limit == draft)
                {
                    var restored = new Dictionary<string, int>(current, StringComparer.OrdinalIgnoreCase);
                    if (previous.TryGetValue(InstanceId, out var oldLimit)) restored[InstanceId] = oldLimit;
                    else restored.Remove(InstanceId);
                    settings.RazerHidChromaFrameRateLimits = restored;
                }
                if (ChromaFrameRateLimit == draft) ChromaFrameRateLimit = _savedChromaFrameRateLimit;
            }
        }
    }

    internal async Task RetryChromaOutputAsync(CancellationToken token)
    {
        if (!CanRetryChromaOutput || _disposed != 0) return;
        _isChromaOutputRetrying = true;
        OnPropertyChanged(nameof(CanRetryChromaOutput));
        try { await ChromaOutputRetry!(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception) { SetChromaOutputError(exception.Message); }
        finally
        {
            _isChromaOutputRetrying = false;
            OnPropertyChanged(nameof(CanRetryChromaOutput));
        }
    }
}
