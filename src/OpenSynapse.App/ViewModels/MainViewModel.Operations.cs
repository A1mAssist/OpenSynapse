using System.ComponentModel;
using System.Runtime.InteropServices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class MainViewModel
{
    private async Task RunDeviceOperationAsync(
        string label,
        Func<Task> operation,
        CancellationToken cancellationToken,
        Action? restoreSelection = null,
        string? successVerb = null,
        string? failureVerb = null)
    {
        if (!await TryEnterOperationAsync(cancellationToken))
        {
            restoreSelection?.Invoke();
            return;
        }
        IsBusy = true;
        SetDeviceOperationError(string.Empty);
        successVerb ??= AppStrings.Text("Text_242C3A0C");
        failureVerb ??= AppStrings.Text("Text_CC3895A3");
        try
        {
            await operation();
            if (!string.IsNullOrWhiteSpace(_deviceOperationErrorText))
            {
                return;
            }
            DeviceTelemetryTimeText = AppStrings.FormatText("DeviceOperationSucceeded",
                label,
                successVerb,
                DateTimeOffset.Now);
        }
        catch (OperationCanceledException exception)
        {
            restoreSelection?.Invoke();
            if (!cancellationToken.IsCancellationRequested)
            {
                _diagnosticLog.TryWrite(
                    "device-operation",
                    $"{label} failed: {RuntimeErrors.Format(exception)}");
                SetDeviceOperationError(AppStrings.FormatText("DeviceOperationFailed",
                    label,
                    failureVerb,
                    DeviceErrorPresenter.Format(exception)));
            }
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or InvalidDataException or InvalidOperationException or NotSupportedException or ArgumentOutOfRangeException or OverflowException or AggregateException or ObjectDisposedException or COMException)
        {
            restoreSelection?.Invoke();
            _diagnosticLog.TryWrite(
                "device-operation",
                $"{label} failed: {RuntimeErrors.Format(exception)}");
            SetDeviceOperationError(AppStrings.FormatText("DeviceOperationFailed",
                label,
                failureVerb,
                DeviceErrorPresenter.Format(exception)));
        }
        finally
        {
            IsBusy = false;
            _deviceOperationGate.Release();
        }
    }

    private Task RunDeviceOperation(
        string label,
        Func<Task> operation,
        CancellationToken cancellationToken,
        Action? restoreSelection) =>
        RunDeviceOperationAsync(label, operation, cancellationToken, restoreSelection);

    private DeviceOperationGate.TryAwaiter TryEnterOperationAsync(CancellationToken cancellationToken) =>
        _deviceOperationGate.TryEnterAsync(cancellationToken);


}

