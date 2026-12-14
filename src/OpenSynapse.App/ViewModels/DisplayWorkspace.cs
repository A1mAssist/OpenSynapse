using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Displays;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// Internal display brightness and refresh rate, including power-source profiles.
/// </summary>
public sealed partial class DisplayWorkspace : INotifyPropertyChanged
{
    private readonly IInternalDisplayController? _internalDisplayController;
    private readonly Func<bool> _isSelectedRefreshRatePowerActive;
    private readonly Func<BladeProfileSettings> _editableRefreshRateBladeProfile;
    private readonly Func<CancellationToken, Task<bool>> _saveProfileAsync;
    private readonly Func<string, Func<Task>, CancellationToken, Action?, Task> _runDeviceOperation;
    private readonly Action<string> _setDisplayError;
    private readonly Func<ProfileDocument> _getProfile;
    private readonly Func<IReadOnlyList<DeviceDescriptor>> _deviceDescriptors;
    private readonly LocalDiagnosticLog _diagnosticLog;
    private readonly Func<bool> _isDisposed;
    private string _internalDisplayResolutionText = "--";
    private string _internalDisplayRefreshRateText = "--";
    private IReadOnlyList<int> _internalDisplayRefreshRates = Array.Empty<int>();
    private int _internalDisplayRefreshRateHertz;
    private int _confirmedInternalDisplayRefreshRateHertz;
    private bool _canSetInternalDisplayRefreshRate;
    private (string Profile, PowerSourceKind Power, int Hertz)? _deferredRefreshRate;
    private (int Width, int Height) _displaySize;
    private readonly object _internalDisplayBrightnessGate = new();
    private Task _internalDisplayBrightnessWriter = Task.CompletedTask;
    private double? _desiredInternalDisplayBrightness;
    private double? _internalDisplayBrightnessInFlight;
    private bool _internalDisplayBrightnessWriterActive;
    private double _internalDisplayBrightnessPercent;
    private double _confirmedInternalDisplayBrightnessPercent;
    private bool _canSetInternalDisplayBrightness;

    public DisplayWorkspace(
        IInternalDisplayController? internalDisplayController,
        Func<bool> isSelectedRefreshRatePowerActive,
        Func<BladeProfileSettings> editableRefreshRateBladeProfile,
        Func<CancellationToken, Task<bool>> saveProfileAsync,
        Func<string, Func<Task>, CancellationToken, Action?, Task> runDeviceOperation,
        Action<string> setDisplayError,
        Func<ProfileDocument> getProfile,
        Func<IReadOnlyList<DeviceDescriptor>> deviceDescriptors,
        LocalDiagnosticLog diagnosticLog,
        Func<bool> isDisposed)
    {
        _internalDisplayController = internalDisplayController;
        _isSelectedRefreshRatePowerActive = isSelectedRefreshRatePowerActive;
        _editableRefreshRateBladeProfile = editableRefreshRateBladeProfile;
        _saveProfileAsync = saveProfileAsync;
        _runDeviceOperation = runDeviceOperation;
        _setDisplayError = setDisplayError;
        _getProfile = getProfile;
        _deviceDescriptors = deviceDescriptors;
        _diagnosticLog = diagnosticLog;
        _isDisposed = isDisposed;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string InternalDisplayResolutionText { get => _internalDisplayResolutionText; private set => SetField(ref _internalDisplayResolutionText, value); }
    public string InternalDisplayRefreshRateText { get => _internalDisplayRefreshRateText; private set => SetField(ref _internalDisplayRefreshRateText, value); }

    public IReadOnlyList<int> InternalDisplayRefreshRates
    {
        get => _internalDisplayRefreshRates;
        private set
        {
            if (SetField(ref _internalDisplayRefreshRates, value))
            {
                OnPropertyChanged(nameof(InternalDisplayRefreshRateOptions));
                OnPropertyChanged(nameof(InternalDisplayRefreshRateIndex));
            }
        }
    }

    public IReadOnlyList<string> InternalDisplayRefreshRateOptions => InternalDisplayRefreshRates
        .Select(rate => $"{rate} Hz")
        .ToArray();

    public int InternalDisplayRefreshRateHertz
    {
        get => _internalDisplayRefreshRateHertz;
        set
        {
            if (SetField(ref _internalDisplayRefreshRateHertz, value))
            {
                OnPropertyChanged(nameof(InternalDisplayRefreshRateIndex));
            }
        }
    }

    public int InternalDisplayRefreshRateIndex
    {
        get => Array.IndexOf(InternalDisplayRefreshRates.ToArray(), InternalDisplayRefreshRateHertz);
        set
        {
            if (value >= 0 && value < InternalDisplayRefreshRates.Count)
            {
                InternalDisplayRefreshRateHertz = InternalDisplayRefreshRates[value];
            }
        }
    }

    public bool CanSetInternalDisplayRefreshRate { get => _canSetInternalDisplayRefreshRate; private set => SetField(ref _canSetInternalDisplayRefreshRate, value); }

    public double InternalDisplayBrightnessPercent
    {
        get => _internalDisplayBrightnessPercent;
        private set
        {
            if (SetField(ref _internalDisplayBrightnessPercent, Math.Clamp(value, 0, 100)))
            {
                OnPropertyChanged(nameof(InternalDisplayBrightnessText));
            }
        }
    }

    public string InternalDisplayBrightnessText => $"{_internalDisplayBrightnessPercent:0}%";
    public bool CanSetInternalDisplayBrightness { get => _canSetInternalDisplayBrightness; private set => SetField(ref _canSetInternalDisplayBrightness, value); }

    internal IInternalDisplayController? Controller => _internalDisplayController;
    internal int ConfirmedRefreshRateHertz => _confirmedInternalDisplayRefreshRateHertz;

    internal void SelectProfileRefreshRate(int? configured)
    {
        var rate = configured is int hertz && InternalDisplayRefreshRates.Contains(hertz)
            ? hertz : _confirmedInternalDisplayRefreshRateHertz;
        if (rate == InternalDisplayRefreshRateHertz)
            OnPropertyChanged(nameof(InternalDisplayRefreshRateIndex));
        else
            InternalDisplayRefreshRateHertz = rate;
    }

    public async Task ApplyInternalDisplayRefreshRateAsync(CancellationToken cancellationToken = default)
    {
        if (!_canSetInternalDisplayRefreshRate || _internalDisplayController is null)
        {
            return;
        }
        var requested = InternalDisplayRefreshRateHertz;
        if (!InternalDisplayRefreshRates.Contains(requested))
        {
            SelectProfileRefreshRate(_editableRefreshRateBladeProfile().RefreshRateHertz);
            _setDisplayError(AppStrings.FormatText("DisplayRefreshRateError",
                AppStrings.FormatText("UnsupportedDisplayRefreshRate", requested, _displaySize.Width, _displaySize.Height)));
            return;
        }
        if (!_isSelectedRefreshRatePowerActive())
        {
            var profile = _editableRefreshRateBladeProfile();
            var previous = profile.RefreshRateHertz;
            var saved = false;
            try
            {
                profile.RefreshRateHertz = requested;
                saved = await _saveProfileAsync(cancellationToken);
            }
            finally
            {
                if (!saved)
                {
                    profile.RefreshRateHertz = previous;
                    SelectProfileRefreshRate(previous);
                }
            }
            return;
        }

        await _runDeviceOperation(AppStrings.Text("Text_8423206D"), async () =>
        {
            var snapshot = await Task.Run(
                () => _internalDisplayController.SetRefreshRate(requested), cancellationToken);
            _ecoDisplayPolicy.ClearRestore();
            ApplyInternalDisplaySnapshot(snapshot);
            var profile = _editableRefreshRateBladeProfile();
            var previous = profile.RefreshRateHertz;
            var saved = false;
            try
            {
                profile.RefreshRateHertz = snapshot.RefreshRateHertz;
                saved = await _saveProfileAsync(cancellationToken);
            }
            finally
            {
                if (!saved) profile.RefreshRateHertz = previous;
            }
        }, cancellationToken, () =>
            InternalDisplayRefreshRateHertz = _confirmedInternalDisplayRefreshRateHertz);
    }

    [NotProfileScoped]
    internal Task QueueInternalDisplayBrightnessAsync(
        double percent,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_canSetInternalDisplayBrightness || _internalDisplayController is null || !double.IsFinite(percent))
        {
            return Task.CompletedTask;
        }

        var value = Math.Clamp(percent, 0, 100);
        InternalDisplayBrightnessPercent = value;
        lock (_internalDisplayBrightnessGate)
        {
            var previous = _desiredInternalDisplayBrightness ?? _internalDisplayBrightnessInFlight ??
                _confirmedInternalDisplayBrightnessPercent / 100d;
            var requested = value / 100d;
            if (Math.Abs(requested - previous) < 0.005)
            {
                return Task.CompletedTask;
            }

            _desiredInternalDisplayBrightness = requested;
            if (!_internalDisplayBrightnessWriterActive)
            {
                _internalDisplayBrightnessWriterActive = true;
                _internalDisplayBrightnessWriter = WriteDesiredInternalDisplayBrightnessAsync();
            }
        }

        return Task.CompletedTask;
    }

    internal async Task RefreshInternalDisplayAsync(
        PowerSourceKind powerState,
        bool applyProfile,
        CancellationToken cancellationToken)
    {
        if (_internalDisplayController is null)
        {
            return;
        }

        try
        {
            // Display-driver enumeration and WMI brightness queries can block for seconds.
            var snapshot = await Task.Run(_internalDisplayController.Read, cancellationToken);
            // A display-change notification normally only refreshes the list. Retry
            // a deferred rate once it becomes available, never a stale power slot.
            var pending = _deferredRefreshRate;
            if (applyProfile || pending is { } deferred && snapshot.SupportedRefreshRates.Contains(deferred.Hertz))
            {
                _deferredRefreshRate = null;
                var blade = _deviceDescriptors().FirstOrDefault(
                    device => DeviceProtocolFamilies.IsBlade(device.ProtocolFamily)) ?? new DeviceDescriptor(
                        "internal-display",
                        "Windows internal display",
                        0,
                        0,
                        DeviceAccessState.Available,
                        DeviceCapabilityState.Unsupported,
                        0,
                        0,
                        0,
                        DeviceProtocolFamilies.Blade);
                var document = _getProfile();
                var requested = ProfileResolver.Resolve(document, blade, powerState).Blade.RefreshRateHertz;
                if (!applyProfile && (pending?.Power != powerState || pending?.Hertz != requested ||
                    !StringComparer.OrdinalIgnoreCase.Equals(pending?.Profile, document.ActiveProfileName)))
                {
                    ApplyInternalDisplaySnapshot(snapshot);
                    _setDisplayError(string.Empty);
                    return;
                }
                _diagnosticLog.TryWrite(
                    "display",
                    $"refresh profile: power={powerState}, requested={requested?.ToString() ?? "unchanged"} Hz, current={snapshot.RefreshRateHertz} Hz");
                if (ResolveDisplayRate(snapshot, requested) is int hertz &&
                    hertz != snapshot.RefreshRateHertz)
                {
                    if (!snapshot.SupportedRefreshRates.Contains(hertz))
                    {
                        // A dual-mode panel advertises a different set of rates at
                        // each resolution. Keep both the actual mode and saved choice.
                        _deferredRefreshRate = (document.ActiveProfileName, powerState, hertz);
                        ApplyInternalDisplaySnapshot(snapshot);
                        _diagnosticLog.TryWrite(
                            "display",
                            $"refresh profile deferred: power={powerState}, requested={hertz} Hz, current={snapshot.Width}x{snapshot.Height} at {snapshot.RefreshRateHertz} Hz");
                        _setDisplayError(string.Empty);
                        return;
                    }

                    snapshot = await Task.Run(
                        () => _internalDisplayController.SetRefreshRate(hertz), cancellationToken);
                }
                _diagnosticLog.TryWrite(
                    "display",
                    $"refresh profile result: power={powerState}, requested={requested?.ToString() ?? "unchanged"} Hz, actual={snapshot.RefreshRateHertz} Hz");
                _ecoDisplayPolicy.ConfirmApplied(snapshot.RefreshRateHertz, requested);
            }

            ApplyInternalDisplaySnapshot(snapshot);
            _setDisplayError(string.Empty);
        }
        catch (NoActiveInternalDisplayException)
        {
            // External-display-only: nothing to drive, and nothing is wrong.
            SetInternalDisplayUnavailable();
            _setDisplayError(string.Empty);
        }
        catch (Exception exception) when (RuntimeErrors.IsExpected(exception) ||
            exception is ArgumentOutOfRangeException or COMException)
        {
            // Display-driver startup failures must not prevent keyboard lighting restoration.
            _diagnosticLog.TryWrite("display", $"refresh failed: {exception}");
            SetInternalDisplayUnavailable();
            _setDisplayError(AppStrings.FormatText("DisplayRefreshRateError",
                string.IsNullOrWhiteSpace(exception.Message) ? exception.GetType().Name : exception.Message));
        }
    }

    internal void ApplyInternalDisplaySnapshot(InternalDisplaySnapshot snapshot)
    {
        _displaySize = (snapshot.Width, snapshot.Height);
        InternalDisplayResolutionText = $"{snapshot.Width} x {snapshot.Height}";
        InternalDisplayRefreshRateText = $"{snapshot.RefreshRateHertz} Hz";
        InternalDisplayRefreshRates = snapshot.SupportedRefreshRates;
        InternalDisplayRefreshRateHertz = snapshot.RefreshRateHertz;
        _confirmedInternalDisplayRefreshRateHertz = snapshot.RefreshRateHertz;
        CanSetInternalDisplayRefreshRate = snapshot.CanSetRefreshRate;
        ApplyInternalDisplayBrightness(snapshot.BrightnessLevel);
    }

    private void SetInternalDisplayUnavailable()
    {
        CanSetInternalDisplayRefreshRate = false;
        CanSetInternalDisplayBrightness = false;
    }

    private void ApplyInternalDisplayBrightness(double? level)
    {
        if (level is not double value)
        {
            CanSetInternalDisplayBrightness = false;
            return;
        }

        lock (_internalDisplayBrightnessGate)
        {
            if (_desiredInternalDisplayBrightness is not null || _internalDisplayBrightnessWriterActive)
            {
                return;
            }

            _confirmedInternalDisplayBrightnessPercent = Math.Clamp(value * 100, 0, 100);
            InternalDisplayBrightnessPercent = _confirmedInternalDisplayBrightnessPercent;
        }
        CanSetInternalDisplayBrightness = true;
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
