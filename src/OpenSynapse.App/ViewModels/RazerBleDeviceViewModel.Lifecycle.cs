using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerBleDeviceViewModel
{
    private readonly RazerBleLifetime _lifetime = new();
    internal bool IsDisposed => !IsLayla && _lifetime.IsStopped;

    internal async Task<int?> ReadBatteryForOverlayAsync(CancellationToken cancellationToken)
    {
        int? percent = null;
        await _lifetime.RunAsync(async token =>
        {
            if (_service is null || !BeginOperation()) return;
            try { percent = await _service.TryReadBatteryPercentAsync(token); }
            finally { EndOperation(); }
        }, cancellationToken);
        return percent;
    }

    public Task LoadAsync(CancellationToken cancellationToken = default) =>
        IsLayla ? LoadLaylaAsync(cancellationToken) : _lifetime.RunAsync(LoadCoreAsync, cancellationToken);

    private async Task LoadCoreAsync(CancellationToken cancellationToken)
    {
        if (!BeginOperation()) return;
        try
        {
            if (_service is null)
            {
                var service = await RazerBleDeviceService.OpenAsync(_device, _diagnostic, cancellationToken, DiscoveredEditionId);
                if (cancellationToken.IsCancellationRequested)
                {
                    await Task.Run(service.Dispose);
                    cancellationToken.ThrowIfCancellationRequested();
                }
                _service = service;
            }
            Apply(await _service.ReadStateAsync(cancellationToken));
            OnPropertyChanged(nameof(Name));
            OperationStatusText = string.Empty;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            ErrorText = exception.Message;
        }
        finally
        {
            EndOperation();
        }

        await LoadLightingAsync(cancellationToken);
        await LoadProfilesAsync(cancellationToken);
        await LoadMappingAsync(cancellationToken);
        await LoadDpiStagesAsync(cancellationToken);
        await LoadScrollAsync(cancellationToken);
        await LoadPowerAsync(cancellationToken);
        await LoadExtrasAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        _firmwareInfo?.Dispose();
        if (IsLayla)
        {
            StopLaylaOperations();
            if (Layla is not null) { await Layla.DisposeAsync(); Layla = null; }
            if (_service is null) return;
            await Task.Run(_service.Dispose).ConfigureAwait(false);
            _service = null;
            return;
        }
        await _lifetime.StopAsync(() =>
        {
            var service = _service;
            _service = null;
            service?.Dispose();
        }).ConfigureAwait(false);
    }
}
