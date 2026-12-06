using OpenSynapse.Windows.Input;

namespace OpenSynapse.App.ViewModels;

public sealed partial class MacroWorkspace
{
    private ElevatedMacroInputSink? _elevatedInputSink;
    private bool? _elevatedInputAvailable;
    private bool _repairingElevatedInput;
    private bool _elevatedHost;

    public string ElevatedInputStatus => AppStrings.Text((_elevatedHost ? true : _elevatedInputAvailable) switch
    {
        true => "MacroElevatedInputReady",
        false => "MacroElevatedInputUnavailable",
        null => "MacroElevatedInputChecking",
    });

    public bool CanRepairElevatedInput => _elevatedInputSink is not null && !_repairingElevatedInput;

    internal void SetElevatedInputSink(ElevatedMacroInputSink sink)
    {
        if (_elevatedInputSink is not null)
            _elevatedInputSink.AvailabilityChanged -= OnElevatedInputAvailabilityChanged;
        _elevatedInputSink = sink;
        _elevatedHost = ProcessIntegrityLevel.IsElevated(ProcessIntegrityLevel.Current());
        sink.AvailabilityChanged += OnElevatedInputAvailabilityChanged;
        OnPropertyChanged(nameof(CanRepairElevatedInput));
        OnPropertyChanged(nameof(ElevatedInputStatus));
    }

    private void OnElevatedInputAvailabilityChanged(bool available)
    {
        void Update()
        {
            _elevatedInputAvailable = available;
            OnPropertyChanged(nameof(ElevatedInputStatus));
        }

        if (_macroDispatcherQueue is { HasThreadAccess: false } dispatcher)
            dispatcher.TryEnqueue(Update);
        else
            Update();
    }

    public async Task RepairElevatedInputAsync(CancellationToken cancellationToken = default)
    {
        if (!CanRepairElevatedInput) return;
        _repairingElevatedInput = true;
        _elevatedInputAvailable = null;
        OnPropertyChanged(nameof(CanRepairElevatedInput));
        OnPropertyChanged(nameof(ElevatedInputStatus));
        try
        {
            await _elevatedInputSink!.TryEnableAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        finally
        {
            _elevatedInputAvailable = _elevatedInputSink!.IsElevated;
            _repairingElevatedInput = false;
            OnPropertyChanged(nameof(CanRepairElevatedInput));
            OnPropertyChanged(nameof(ElevatedInputStatus));
        }
    }
}
