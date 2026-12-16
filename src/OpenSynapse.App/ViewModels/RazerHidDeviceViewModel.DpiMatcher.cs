using System.Collections.ObjectModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed class DpiMatcherMouseOptionViewModel(string instanceId, string displayName)
{
    public string InstanceId { get; } = instanceId;
    public string DisplayName { get; } = displayName;
    public string Detail => InstanceId.Length <= 12 ? InstanceId : InstanceId[^12..];
}

public sealed partial class RazerHidDeviceViewModel
{
    private MouseDpiMatcherRuntime? _dpiMatcherRuntime;
    private DispatcherQueue? _dpiMatcherDispatcher;
    private int _selectedDpiMatcherSourceIndex = -1;
    private bool _isDpiMatcherSampling;
    private bool _isDpiMatcherApplying;
    private string _dpiMatcherStatus = string.Empty;
    private string _dpiMatcherProgressText = string.Empty;
    private string _dpiMatcherSuggestionText = string.Empty;
    private int? _dpiMatcherSuggestedDpi;
    private ProfileDefinition? _dpiMatcherProfile;

    internal Func<IReadOnlyList<(string InstanceId, string DisplayName)>>? DpiMatcherMouseProvider { get; set; }

    public ObservableCollection<DpiMatcherMouseOptionViewModel> DpiMatcherSourceOptions { get; } = [];
    public Visibility DpiMatcherVisibility => VisibleWhen(
        RazerHidDeviceService.SupportsDpiMatcher(Connection.Definition.ProductId) &&
        HasAny(RazerHidBackendCapability.DpiWrite, RazerHidBackendCapability.DpiStagesWrite));
    public string DpiMatcherTargetText => Connection.DisplayName;
    private bool UsesDpiStagesForMatcher =>
        Connection.Capabilities.Contains(RazerHidBackendCapability.DpiStagesWrite);
    private bool CanWriteDpiMatcherTarget =>
        UsesDpiStagesForMatcher
            ? CanWriteDpiStages && DpiStages.Count is >= 1 and <= 5 &&
                ActiveDpiStage >= 1 && ActiveDpiStage <= DpiStages.Count
            : CanWriteDpi;
    public int SelectedDpiMatcherSourceIndex
    {
        get => _selectedDpiMatcherSourceIndex;
        set
        {
            if (SetField(ref _selectedDpiMatcherSourceIndex, value))
            {
                OnPropertyChanged(nameof(CanStartDpiMatcher));
            }
        }
    }
    public bool IsDpiMatcherSampling
    {
        get => _isDpiMatcherSampling;
        private set
        {
            if (SetField(ref _isDpiMatcherSampling, value))
            {
                OnPropertyChanged(nameof(CanStartDpiMatcher));
                OnPropertyChanged(nameof(CanConfirmDpiMatcher));
                OnPropertyChanged(nameof(CanSelectDpiMatcherSource));
            }
        }
    }
    public bool IsDpiMatcherApplying
    {
        get => _isDpiMatcherApplying;
        private set
        {
            if (SetField(ref _isDpiMatcherApplying, value))
            {
                OnPropertyChanged(nameof(CanConfirmDpiMatcher));
                OnPropertyChanged(nameof(CanStartDpiMatcher));
                OnPropertyChanged(nameof(CanSelectDpiMatcherSource));
            }
        }
    }
    public string DpiMatcherStatus
    {
        get => _dpiMatcherStatus;
        private set => SetField(ref _dpiMatcherStatus, value);
    }
    public string DpiMatcherProgressText
    {
        get => _dpiMatcherProgressText;
        private set => SetField(ref _dpiMatcherProgressText, value);
    }
    public string DpiMatcherSuggestionText
    {
        get => _dpiMatcherSuggestionText;
        private set => SetField(ref _dpiMatcherSuggestionText, value);
    }
    public bool CanStartDpiMatcher =>
        DpiMatcherVisibility == Visibility.Visible && !IsDpiMatcherSampling && !IsDpiMatcherApplying &&
        !IsDpiBusy && SelectedDpiMatcherSourceIndex >= 0 &&
        SelectedDpiMatcherSourceIndex < DpiMatcherSourceOptions.Count &&
        CanWriteDpiMatcherTarget;
    public bool CanSelectDpiMatcherSource => !IsDpiMatcherSampling && !IsDpiMatcherApplying;
    public bool CanConfirmDpiMatcher =>
        DpiMatcherVisibility == Visibility.Visible && !IsDpiMatcherSampling && !IsDpiMatcherApplying &&
        _dpiMatcherSuggestedDpi is not null && CanWriteDpiMatcherTarget && !IsDpiStagesBusy;

    public void RefreshDpiMatcherSources()
    {
        if (DpiMatcherVisibility != Visibility.Visible)
        {
            return;
        }
        var previous = SelectedDpiMatcherSourceIndex >= 0 &&
            SelectedDpiMatcherSourceIndex < DpiMatcherSourceOptions.Count
                ? DpiMatcherSourceOptions[SelectedDpiMatcherSourceIndex].InstanceId : null;
        var options = (DpiMatcherMouseProvider?.Invoke() ?? [])
            .Where(item => !StringComparer.OrdinalIgnoreCase.Equals(item.InstanceId, Connection.InstanceId))
            .GroupBy(item => item.InstanceId, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var item = group.First();
                var suffix = item.InstanceId.Length <= 10 ? item.InstanceId : item.InstanceId[^10..];
                return new DpiMatcherMouseOptionViewModel(
                    item.InstanceId, $"{item.DisplayName} · {suffix}");
            })
            .ToArray();
        DpiMatcherSourceOptions.Clear();
        foreach (var option in options) DpiMatcherSourceOptions.Add(option);
        SelectedDpiMatcherSourceIndex = options.Length == 0 ? -1
            : previous is null ? 0
            : Math.Max(0, Array.FindIndex(options, option =>
                StringComparer.OrdinalIgnoreCase.Equals(option.InstanceId, previous)));
        if (options.Length == 0 && !IsDpiMatcherSampling)
        {
            DpiMatcherStatus = AppStrings.Text("RazerHidDpiMatcherNoSecond");
        }
        else if (options.Length > 0 &&
            DpiMatcherStatus == AppStrings.Text("RazerHidDpiMatcherNoSecond"))
        {
            DpiMatcherStatus = string.Empty;
        }
        OnPropertyChanged(nameof(CanStartDpiMatcher));
    }

    public async Task StartDpiMatcherAsync(CancellationToken cancellationToken = default)
    {
        if (!CanStartDpiMatcher)
        {
            return;
        }
        var source = DpiMatcherSourceOptions[SelectedDpiMatcherSourceIndex];
        var connection = Connection;
        IsDpiMatcherApplying = true;
        try
        {
            var currentDpi = await ReadDpiMatcherCurrentDpiAsync(connection, cancellationToken);

            if (_disposed != 0 || !ReferenceEquals(connection, Connection))
            {
                return;
            }
            CancelDpiMatcherRuntimeOnly();
            _dpiMatcherProfile = _getActiveProfile?.Invoke();
            _dpiMatcherSuggestedDpi = null;
            DpiMatcherSuggestionText = string.Empty;
            DpiMatcherProgressText = AppStrings.FormatText(
                "RazerHidDpiMatcherProgressFormat", 0, 0L, 5L * currentDpi);
            DpiMatcherStatus = AppStrings.Text("RazerHidDpiMatcherHint");
            _dpiMatcherDispatcher = DispatcherQueue.GetForCurrentThread();
            MouseDpiMatcherRuntime? runtime = null;
            runtime = new MouseDpiMatcherRuntime(
                connection.InstanceId,
                source.InstanceId,
                currentDpi,
                minimumDpi: 100,
                maximumDpi: Math.Max(currentDpi, connection.Definition.MaximumDpi ?? 35_000),
                changed: snapshot => OnDpiMatcherChanged(runtime, snapshot));
            _dpiMatcherRuntime = runtime;
            IsDpiMatcherSampling = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            DpiMatcherStatus = exception.Message;
        }
        finally
        {
            IsDpiMatcherApplying = false;
        }
    }

    public void StopDpiMatcher()
    {
        var runtime = _dpiMatcherRuntime;
        _dpiMatcherRuntime = null;
        if (runtime is not null)
        {
            var snapshot = runtime.Stop();
            runtime.Dispose();
            ApplyDpiMatcherSnapshot(snapshot);
        }
        IsDpiMatcherSampling = false;
    }

    public void CancelDpiMatcher()
    {
        if (IsDpiMatcherSampling)
        {
            StopDpiMatcher();
        }
        CancelDpiMatcherRuntimeOnly();
        _dpiMatcherSuggestedDpi = null;
        DpiMatcherSuggestionText = string.Empty;
        DpiMatcherProgressText = string.Empty;
        DpiMatcherStatus = string.Empty;
        IsDpiMatcherSampling = false;
        OnPropertyChanged(nameof(CanConfirmDpiMatcher));
    }

    public async Task ConfirmDpiMatcherAsync(CancellationToken cancellationToken = default)
    {
        if (!CanConfirmDpiMatcher || _dpiMatcherSuggestedDpi is not { } suggested)
        {
            return;
        }
        if (!ReferenceEquals(_dpiMatcherProfile, _getActiveProfile?.Invoke()))
        {
            DpiMatcherStatus = AppStrings.Text("SettingAutoApplyCancelled");
            return;
        }

        IsDpiMatcherApplying = true;
        var previousX = DpiX;
        var previousY = DpiY;
        try
        {
            if (UsesDpiStagesForMatcher)
            {
                var row = DpiStages.FirstOrDefault(stage => stage.Number == ActiveDpiStage);
                if (!CanWriteDpiStages || row is null || ActiveDpiStage < 1 || ActiveDpiStage > DpiStages.Count)
                {
                    DpiMatcherStatus = AppStrings.Text("RazerHidDpiMatcherInsufficient");
                    return;
                }

                var previousRowX = row.X;
                var previousRowY = row.Y;
                // 00C0/6120 CONFIRM replaces the active DPI stage with the suggested
                // X/Y value and writes the stage table; it is not a live-only change.
                row.X = suggested;
                row.Y = suggested;
                await ApplyDpiStagesAsync(cancellationToken);
                if (_operationSucceeded && string.IsNullOrEmpty(ErrorText) &&
                    DpiX == suggested && DpiY == suggested)
                {
                    FinishDpiMatcherConfirm(suggested);
                }
                else
                {
                    row.X = previousRowX;
                    row.Y = previousRowY;
                    DpiMatcherStatus = !string.IsNullOrWhiteSpace(ErrorText)
                        ? ErrorText
                        : AppStrings.Text("SettingAutoApplyCancelled");
                }
            }
            else
            {
                DpiX = suggested;
                DpiY = suggested;
                await ApplyDpiAsync(cancellationToken);
                if (_operationSucceeded && string.IsNullOrEmpty(ErrorText) &&
                    DpiX == suggested && DpiY == suggested)
                {
                    FinishDpiMatcherConfirm(suggested);
                }
                else
                {
                    DpiX = previousX;
                    DpiY = previousY;
                    DpiMatcherStatus = !string.IsNullOrWhiteSpace(ErrorText)
                        ? ErrorText
                        : AppStrings.Text("SettingAutoApplyCancelled");
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            DpiX = previousX;
            DpiY = previousY;
        }
        finally
        {
            IsDpiMatcherApplying = false;
            OnPropertyChanged(nameof(CanConfirmDpiMatcher));
        }
    }

    private async Task<int> ReadDpiMatcherCurrentDpiAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken)
    {
        if (connection.Capabilities.Contains(RazerHidBackendCapability.DpiStagesRead))
        {
            try
            {
                var stages = await _service.GetDpiStagesAsync(
                    connection, cancellationToken, log: false);
                if (stages.ActiveStage >= 1 && stages.ActiveStage <= stages.Stages.Count)
                {
                    var x = stages.Stages[stages.ActiveStage - 1].X;
                    return x > 0 ? x : 100;
                }
                return 100;
            }
            catch (Exception exception) when (
                exception is not OperationCanceledException &&
                exception is IOException or InvalidOperationException or NotSupportedException or
                    RazerDeviceTimeoutException or RazerCommandRejectedException or
                    RazerReportMismatchException or InvalidDataException)
            {
                // Fall through to the live read; a missing stage table defaults to 100.
            }
        }

        try
        {
            var dpi = await _service.GetDpiAsync(connection, cancellationToken);
            return dpi.X > 0 ? dpi.X : 100;
        }
        catch (Exception exception) when (
            exception is not OperationCanceledException &&
            exception is IOException or InvalidOperationException or NotSupportedException or
                RazerDeviceTimeoutException or RazerCommandRejectedException or
                RazerReportMismatchException or InvalidDataException)
        {
            return 100;
        }
    }

    private void FinishDpiMatcherConfirm(int suggested)
    {
        _dpiMatcherSuggestedDpi = null;
        DpiMatcherSuggestionText = string.Empty;
        DpiMatcherProgressText = string.Empty;
        DpiMatcherStatus = AppStrings.FormatText("RazerHidDpiMatcherConfirmedFormat", suggested);
    }

    private void OnDpiMatcherChanged(MouseDpiMatcherRuntime? runtime, MouseDpiMatcherSnapshot snapshot)
    {
        if (runtime is null || !ReferenceEquals(runtime, _dpiMatcherRuntime) || _disposed != 0)
        {
            return;
        }
        if (_dpiMatcherDispatcher is { } dispatcher && !dispatcher.HasThreadAccess)
        {
            dispatcher.TryEnqueue(() =>
            {
                if (ReferenceEquals(runtime, _dpiMatcherRuntime))
                {
                    ApplyDpiMatcherSnapshot(snapshot);
                }
            });
        }
        else
        {
            ApplyDpiMatcherSnapshot(snapshot);
        }
    }

    private void ApplyDpiMatcherSnapshot(MouseDpiMatcherSnapshot snapshot)
    {
        DpiMatcherProgressText = AppStrings.FormatText(
            "RazerHidDpiMatcherProgressFormat",
            snapshot.ProgressPercent,
            snapshot.Traveled,
            snapshot.Required);
        switch (snapshot.State)
        {
            case MouseDpiMatcherState.Collecting:
                DpiMatcherStatus = AppStrings.Text("RazerHidDpiMatcherHint");
                return;
            case MouseDpiMatcherState.Completed when snapshot.SuggestedDpi is { } suggested:
                _dpiMatcherSuggestedDpi = suggested;
                DpiMatcherSuggestionText = AppStrings.FormatText(
                    "RazerHidDpiMatcherSuggestedFormat", suggested, snapshot.CurrentDpi);
                DpiMatcherStatus = DpiMatcherSuggestionText;
                break;
            case MouseDpiMatcherState.OutOfRange:
                _dpiMatcherSuggestedDpi = null;
                DpiMatcherSuggestionText = string.Empty;
                DpiMatcherStatus = AppStrings.Text("RazerHidDpiMatcherOutOfRange");
                break;
            case MouseDpiMatcherState.TimedOut:
                _dpiMatcherSuggestedDpi = null;
                DpiMatcherSuggestionText = string.Empty;
                DpiMatcherStatus = AppStrings.Text("RazerHidDpiMatcherTimeout");
                break;
            case MouseDpiMatcherState.Insufficient:
            case MouseDpiMatcherState.Stopped:
                _dpiMatcherSuggestedDpi = null;
                DpiMatcherSuggestionText = string.Empty;
                DpiMatcherStatus = AppStrings.Text("RazerHidDpiMatcherInsufficient");
                break;
            default:
                _dpiMatcherSuggestedDpi = null;
                break;
        }
        if (snapshot.State != MouseDpiMatcherState.Collecting)
        {
            var runtime = _dpiMatcherRuntime;
            _dpiMatcherRuntime = null;
            runtime?.Dispose();
            IsDpiMatcherSampling = false;
        }
        OnPropertyChanged(nameof(CanConfirmDpiMatcher));
    }

    private void CancelDpiMatcherRuntimeOnly()
    {
        var runtime = _dpiMatcherRuntime;
        _dpiMatcherRuntime = null;
        runtime?.Dispose();
    }
}
