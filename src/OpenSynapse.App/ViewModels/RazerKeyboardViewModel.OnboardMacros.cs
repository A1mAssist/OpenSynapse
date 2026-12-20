using OpenSynapse.Core.Macros;
using OpenSynapse.Windows.Macros;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerKeyboardViewModel
{
    private OnboardMacroListViewModel? _onboard;
    private MacroRuntime? _onboardRecorder;
    private static RazerKeyboardViewModel? _activeOnboardRecorder;
    private bool _isOnboardRecording;
    private byte _onboardRecordingMacroId;
    private string _onboardRecordStatusText = string.Empty;

    public OnboardMacroListViewModel Onboard =>
        _onboard ??= new OnboardMacroListViewModel(
            RazerOnboardMacroDevices.Keyboards.Contains(_connection.ProductId),
            canWrite: RazerOnboardMacroDevices.Keyboards.Contains(_connection.ProductId));

    public Task LoadOnboardMacrosAsync(CancellationToken cancellationToken = default) =>
        Onboard.LoadAsync(CreateService, cancellationToken);

    public Task WriteOnboardMacroAsync(CancellationToken cancellationToken = default) =>
        Onboard.WriteSelectedAsync(CreateService, cancellationToken);

    public bool IsOnboardRecording
    {
        get => _isOnboardRecording;
        private set
        {
            if (!SetField(ref _isOnboardRecording, value)) return;
            OnPropertyChanged(nameof(CanRecordOnboardMacro));
            OnPropertyChanged(nameof(OnboardRecordStartVisibility));
            OnPropertyChanged(nameof(OnboardRecordStopVisibility));
        }
    }

    public bool CanRecordOnboardMacro =>
        RazerOnboardMacroDevices.Keyboards.Contains(_connection.ProductId) && !IsBusy && !IsOnboardRecording;
    public Microsoft.UI.Xaml.Visibility OnboardRecordStartVisibility =>
        RazerOnboardMacroDevices.Keyboards.Contains(_connection.ProductId) && !IsOnboardRecording
            ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility OnboardRecordStopVisibility =>
        IsOnboardRecording ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public string OnboardRecordStatusText
    {
        get => _onboardRecordStatusText;
        private set => SetField(ref _onboardRecordStatusText, value);
    }

    public async Task ToggleOnboardMacroRecordingAsync(CancellationToken cancellationToken = default)
    {
        if (IsOnboardRecording)
        {
            await StopOnboardMacroRecordingAsync(cancellationToken);
            return;
        }
        if (!CanRecordOnboardMacro) return;
        if (_activeOnboardRecorder is { } active && !ReferenceEquals(active, this))
            active.CancelOnboardMacroRecording();
        var runtime = new MacroRuntime(log: _diagnostic);
        try
        {
            runtime.StartRecording(new MacroRecordingOptions
            {
                RecordDelays = true,
                RecordOwnWindow = false,
                DelayMode = MacroDelayMode.Recorded,
                MouseTrackingMode = MacroMouseTrackingMode.None,
                StopShortcut = null,
            });
            _onboardRecorder = runtime;
            _activeOnboardRecorder = this;
            _onboardRecordingMacroId = (byte)Math.Clamp(Math.Round(Onboard.TargetMacroId), 1, 255);
            IsOnboardRecording = true;
            OnboardRecordStatusText = AppStrings.Text("MacroRecording");
        }
        catch (Exception exception)
        {
            runtime.Dispose();
            OnboardRecordStatusText = exception.Message;
        }
    }

    internal void CancelOnboardMacroRecording()
    {
        if (!IsOnboardRecording) return;
        var runtime = _onboardRecorder;
        _onboardRecorder = null;
        if (ReferenceEquals(_activeOnboardRecorder, this)) _activeOnboardRecorder = null;
        try { runtime?.StopRecording(); } catch { }
        runtime?.Dispose();
        IsOnboardRecording = false;
        OnboardRecordStatusText = string.Empty;
    }

    private async Task StopOnboardMacroRecordingAsync(CancellationToken cancellationToken)
    {
        var runtime = _onboardRecorder;
        _onboardRecorder = null;
        if (ReferenceEquals(_activeOnboardRecorder, this)) _activeOnboardRecorder = null;
        IReadOnlyList<OpenSynapse.Core.Macros.MacroStep> steps;
        try
        {
            steps = runtime?.StopRecording() ?? [];
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"onboard macro recording stop failed: {exception.Message}");
            OnboardRecordStatusText = exception.Message;
            return;
        }
        finally
        {
            runtime?.Dispose();
            IsOnboardRecording = false;
        }
        if (steps.Count == 0)
        {
            OnboardRecordStatusText = AppStrings.Text("MacroRecordingEmptyTake");
            return;
        }

        try
        {
            var items = OnboardMacroTranslation.FromSteps(steps);
            await CreateService().WriteAsync(_onboardRecordingMacroId, items, cancellationToken)
                .ConfigureAwait(true);
            await Onboard.LoadAsync(CreateService, cancellationToken).ConfigureAwait(true);
            OnboardRecordStatusText = AppStrings.FormatText(
                "RazerKeyboardOnboardMacroRecorded", items.Count, _onboardRecordingMacroId);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (OnboardMacroUnsupportedException exception)
        {
            OnboardRecordStatusText = AppStrings.FormatText(
                "RazerOnboardMacroWriteStepFailed", exception.StepIndex, exception.Reason);
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            OnboardRecordStatusText = exception.Message;
        }
    }

    private RazerOnboardMacroService CreateService() =>
        new(
            new RazerFeatureTransport(),
            _connection.DevicePath,
            TimeSpan.FromMilliseconds(20),
            _diagnostic,
            productId: _connection.DisplayProductId);
}
