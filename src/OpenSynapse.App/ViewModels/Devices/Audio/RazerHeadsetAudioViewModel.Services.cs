using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Windows.UI;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHeadsetAudioViewModel
{
    private RazerHeadsetAudioService OpenService() =>
        IsNxp ? throw new InvalidOperationException("NXP audio requires its serial service.") :
        new(new RazerFeatureTransport(), _connection.DevicePath,
            IsKrakenBase ? TimeSpan.FromMilliseconds(1000) : TimeSpan.FromMilliseconds(20),
            _diagnostic, _connection.Transport, _connection.ProductId,
            outputReportByteLength: _connection.OutputReportByteLength);

    private async Task WriteMicVolumeAsync(byte volume, CancellationToken token)
    {
        if (UsesSystemMicrophone)
        {
            await using var service = new RazerMxicHeadsetService(
                _connection.ProductId, _connection.DevicePath, _diagnostic, _connection.ContainerId);
            await service.SetMicVolumeAsync(volume, token);
        }
        else await OpenService().SetMicVolumeAsync(volume, token);
    }

    private RazerNxpHeadsetService OpenNxpService() => new(_connection.DevicePath, _diagnostic);

    private async Task<RazerHeadsetAudioState> ReadNxpStateAsync(CancellationToken cancellationToken)
    {
        await using var service = OpenNxpService();
        return await service.ReadStateAsync(cancellationToken);
    }

    private Task<bool> RunNxpWriteAsync(
        Func<RazerNxpHeadsetService, CancellationToken, Task> write,
        CancellationToken cancellationToken) => RunWriteCoreAsync(async token =>
        {
            await using var service = OpenNxpService();
            await write(service, token);
        }, cancellationToken);

    private IRazerHeadsetControlService OpenMxicService() =>
        IsGip
            ? new RazerGipHeadsetService(_connection, _diagnostic)
            : new RazerMxicHeadsetService(
                _connection.ProductId, _connection.DevicePath, _diagnostic, _connection.ContainerId);

    private RazerAvneraHeadsetService OpenAvneraService() =>
        new(_connection.DevicePath, _diagnostic, _connection.FeatureReportByteLength, _connection.ProductId);

    private async Task<RazerHeadsetAudioState> ReadAvneraStateAsync(CancellationToken cancellationToken)
    {
        await using var service = OpenAvneraService();
        return await service.ReadStateAsync(cancellationToken);
    }

    private Task<bool> RunAvneraWriteAsync(
        Func<RazerAvneraHeadsetService, CancellationToken, Task> write,
        CancellationToken cancellationToken) =>
        RunWriteCoreAsync(async token =>
        {
            await using var service = OpenAvneraService();
            await write(service, token);
        }, cancellationToken);

    private Task<RazerHeadsetAudioState> ReadMxicStateAsync(CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            // Cancel the read itself at the deadline; WaitAsync only abandoned the task and
            // disposed the transport while the native calls were still running.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(IsGip ? TimeSpan.FromSeconds(25) : MxicReadTimeout);
            var service = OpenMxicService();
            try
            {
                return await service.ReadStateAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // The transport cancels the native HID call on this token, so the service
                // is safe to dispose instead of leaving the card in its reading state.
                throw new IOException("Headset read timed out.");
            }
            finally
            {
                await service.DisposeAsync().ConfigureAwait(false);
            }
        }, cancellationToken);

    private RazerValkyrieHeadsetService OpenValkyrieService()
    {
#if OPENSYNAPSE_PRIVATE_QA
        if (_valkyrieQaTransport is { } transport) return new(transport, _connection.ProductId, _diagnostic);
#endif
        return new(_connection.ProductId, _connection.DevicePath, _diagnostic);
    }

    private async Task<RazerHeadsetAudioState> ReadValkyrieStateAsync(
        CancellationToken cancellationToken,
        bool forceRetry = false)
    {
        if (!forceRetry && RazerValkyrieHeadsetService.IsReadBackedOff(_connection.DevicePath))
            return RazerValkyrieHeadsetService.CreateUnavailableState();
        await using var service = OpenValkyrieService();
        var state = await service.ReadStateAsync(cancellationToken, forceRetry);
        // A local dongle response alone must never mark an offline headset as ready.
        if (!HasAnyValue(state)) return state;
        return state with { Edition = EditionId ?? await service.TryReadEditionAsync(cancellationToken) };
    }

    private IRazerHeadsetLightingService OpenChromaService() =>
        IsProductFeature91Audio
            ? throw new NotSupportedException("This audio collection does not expose Chroma.") :
        IsJolie
            ? new RazerMakoXChromaService(_connection.DevicePath, _diagnostic)
            : new RazerChromaStandardService(
                new RazerFeatureTransport(), _connection.DevicePath, TimeSpan.FromMilliseconds(20), _diagnostic);

    private async Task RunChromaWriteAsync(
        Func<IRazerHeadsetLightingService, CancellationToken, Task> write,
        CancellationToken cancellationToken)
    {
        if (!BeginOperation()) return;
        try
        {
            await write(OpenChromaService(), cancellationToken);
            ErrorText = string.Empty;
            OperationStatusText = AppStrings.Text("BlackSharkSaved");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            ErrorText = exception.Message;
            OperationStatusText = string.Empty;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyMatrixLighting(RazerChromaStandardState state)
    {
        if (state.BrightnessPercent is byte brightness)
        {
            Brightness = brightness;
            _hasLighting = true;
        }

        if (state.Effect is RazerChromaEffect effect && LightingEffects.Contains(effect))
        {
            SelectedLightingEffectIndex = Array.IndexOf(LightingEffects, effect);
            _hasLighting = true;
        }

        if (state.Colors.Count >= 3)
        {
            PrimaryColor = Color.FromArgb(255, state.Colors[0], state.Colors[1], state.Colors[2]);
        }

        if (state.Colors.Count >= 6)
        {
            SecondaryColor = Color.FromArgb(255, state.Colors[3], state.Colors[4], state.Colors[5]);
        }

        OnPropertyChanged(nameof(MatrixLightingVisibility));
    }
    private Task<bool> RunWriteAsync(
        Func<RazerHeadsetAudioService, CancellationToken, Task> write,
        CancellationToken cancellationToken) =>
        RunWriteCoreAsync(token => write(OpenService(), token), cancellationToken);

    private Task<bool> RunMxicWriteAsync(
        Func<IRazerHeadsetControlService, CancellationToken, Task> write,
        CancellationToken cancellationToken) =>
        RunWriteCoreAsync(async token =>
        {
            await using var service = OpenMxicService();
            await write(service, token);
        }, cancellationToken);

    private Task<bool> RunValkyrieWriteAsync(
        Func<RazerValkyrieHeadsetService, CancellationToken, Task> write,
        CancellationToken cancellationToken) =>
        RunWriteCoreAsync(async token =>
        {
            await using var service = OpenValkyrieService();
            await write(service, token);
        }, cancellationToken);

    private async Task<bool> RunWriteCoreAsync(
        Func<CancellationToken, Task> write,
        CancellationToken cancellationToken)
    {
        if (!BeginOperation()) return false;
        try
        {
            await write(cancellationToken);
            _confirmAudioWrite?.Invoke();
            ErrorText = string.Empty;
            OperationStatusText = AppStrings.Text("BlackSharkSaved");
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            ErrorText = exception.Message;
            OperationStatusText = string.Empty;
        }
        finally
        {
            IsBusy = false;
        }

        return false;
    }
}
