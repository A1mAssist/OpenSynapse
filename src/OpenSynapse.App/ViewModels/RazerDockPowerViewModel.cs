using System.ComponentModel;
using System.Runtime.CompilerServices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// Mouse Dock Pro (00A4) battery optimizer: charge limiter and auto-sleep. Values stay
/// visible after a transient read failure so the card does not disappear.
/// </summary>
public sealed class RazerDockPowerViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private readonly Action<string>? _diagnostic;
    private RazerDockPowerService? _service;
    private bool _isConnected;
    private bool _isBusy;
    private bool _hasChargeLimiter;
    private bool _hasAutoSleep;
    private bool _chargeLimiterEnabled;
    private int _chargeLimit = 80;
    private bool _autoSleepEnabled;
    private string _statusText = string.Empty;
    private string _errorText = string.Empty;

    internal RazerDockPowerViewModel(Action<string>? diagnostic = null)
    {
        _diagnostic = diagnostic;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public string Title => "Razer Mouse Dock Pro";
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetField(ref _isBusy, value)) return;
            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(CanEditChargeLimiter));
            OnPropertyChanged(nameof(CanEditAutoSleep));
        }
    }
    public bool HasChargeLimiter => _hasChargeLimiter;
    public bool HasAutoSleep => _hasAutoSleep;
    public bool CanEdit => _isConnected && !IsBusy;
    public bool CanEditChargeLimiter => CanEdit && _hasChargeLimiter;
    public bool CanEditAutoSleep => CanEdit && _hasAutoSleep;
    public bool ChargeLimiterEnabled
    {
        get => _chargeLimiterEnabled;
        set => SetField(ref _chargeLimiterEnabled, value);
    }
    public int ChargeLimit
    {
        get => _chargeLimit;
        set => SetField(ref _chargeLimit, Math.Clamp(value, 50, 100));
    }
    public bool AutoSleepEnabled
    {
        get => _autoSleepEnabled;
        set => SetField(ref _autoSleepEnabled, value);
    }
    public string StatusText { get => _statusText; private set => SetField(ref _statusText, value); }
    public string ErrorText
    {
        get => _errorText;
        private set
        {
            if (!SetField(ref _errorText, value)) return;
            OnPropertyChanged(nameof(HasError));
        }
    }
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);

    internal async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            _service ??= await RazerDockPowerService.ConnectAsync(
                _diagnostic, cancellationToken).ConfigureAwait(false);
            if (_service is null)
            {
                _isConnected = false;
                ErrorText = "No 91-byte Mouse Dock Pro channel found.";
                StatusText = string.Empty;
                return;
            }

            var state = await _service.ReadAsync(cancellationToken).ConfigureAwait(false);
            _hasChargeLimiter |= state.HasChargeLimiter;
            _hasAutoSleep |= state.HasAutoSleep;
            if (state.HasChargeLimiter)
            {
                _chargeLimiterEnabled = state.ChargeLimiterEnabled;
                _chargeLimit = Math.Clamp(state.ChargeLimit, 50, 100);
            }
            if (state.HasAutoSleep)
            {
                _autoSleepEnabled = state.AutoSleepEnabled;
            }
            _isConnected = _hasChargeLimiter || _hasAutoSleep;
            ErrorText = state.Error ?? string.Empty;
            StatusText = _isConnected ? AppStrings.Text("CoolingPadStatusConnected") : string.Empty;
            OnPropertyChanged(string.Empty);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            // Keep the last known values and capabilities; only the error line changes.
            ErrorText = exception.Message;
            StatusText = string.Empty;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [NotProfileScoped]
    internal async Task ApplyAsync(CancellationToken cancellationToken = default)
    {
        if (!CanEdit || _service is null) return;
        IsBusy = true;
        try
        {
            if (_hasChargeLimiter)
            {
                await _service.SetChargeLimiterAsync(
                    ChargeLimiterEnabled, ChargeLimit, cancellationToken).ConfigureAwait(false);
            }
            if (_hasAutoSleep)
            {
                await _service.SetAutoSleepAsync(
                    AutoSleepEnabled, cancellationToken).ConfigureAwait(false);
            }
            ErrorText = string.Empty;
            StatusText = AppStrings.Text("BlackSharkSaved");
            OnPropertyChanged(string.Empty);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            ErrorText = exception.Message;
            StatusText = string.Empty;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_service is not null)
        {
            await _service.DisposeAsync().ConfigureAwait(false);
            _service = null;
        }
    }

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or UnauthorizedAccessException or ArgumentException or
            TimeoutException or System.Runtime.InteropServices.COMException;

    private bool SetField<T>(
        ref T field,
        T value,
        [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }

    private void OnPropertyChanged(string? propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
