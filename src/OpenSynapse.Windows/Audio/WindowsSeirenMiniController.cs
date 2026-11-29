using OpenSynapse.Core.Audio;

namespace OpenSynapse.Windows.Audio;

public sealed class WindowsSeirenMiniController(string? containerId, Action<string>? diagnostic = null)
    : ISeirenMiniAudioController
{
    private ThxHelperProcess _helper = new();

    public Task<SeirenMiniAudioStatus> ReadAsync(CancellationToken cancellationToken = default) =>
        SendAsync(null, cancellationToken);

    public Task<SeirenMiniAudioStatus> ApplyAsync(SeirenMiniAudioChange change, CancellationToken cancellationToken = default)
    {
        change.Validate();
        return SendAsync(change, cancellationToken);
    }

    private async Task<SeirenMiniAudioStatus> SendAsync(SeirenMiniAudioChange? change, CancellationToken token)
    {
        if (!Guid.TryParse(containerId, out var container) || container == Guid.Empty)
            return new(null, "SeirenMiniContainerMissing");
        SeirenMiniAudioStatus result;
        try
        {
            // File validation and registry reads must stay off the UI thread.
            if (await Task.Run(SeirenMiniComponents.Check, token).ConfigureAwait(false) is { } error)
                return new(null, error);
            result = await _helper.SendMicrophoneAsync(new(
                ThxAudioHelperProtocol.Version, change is null ? "read" : "apply", "microphone",
                NativeVersion: "seiren-mini", ProductId: "056A", ContainerId: container.ToString("B"),
                MicrophoneChange: change), token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            InvalidOperationException or System.ComponentModel.Win32Exception or System.Security.SecurityException)
        {
            diagnostic?.Invoke($"seiren-mini helper: {exception.Message}");
            result = new(null, "SeirenMiniUnavailable");
        }
        diagnostic?.Invoke($"seiren-mini {(change is null ? "read" : "write")} success={result.Success} error={result.Error ?? "-"}");
        return result;
    }

    public async Task<SeirenMiniAudioStatus> InstallAsync(
        IProgress<SeirenMiniInstallProgress>? progress, CancellationToken cancellationToken = default)
    {
        try
        {
            // Release loaded DLLs before replacing the component files.
            await _helper.DisposeAsync().ConfigureAwait(false);
            _helper = new();
            if (await SeirenMiniComponents.InstallAsync(progress, cancellationToken).ConfigureAwait(false) is { } error)
                return new(null, error);
            return await ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception) when (exception is IOException or HttpRequestException or UnauthorizedAccessException or OperationCanceledException)
        {
            diagnostic?.Invoke($"seiren-mini component install: {exception.Message}");
            return new(null, "SeirenMiniInstallFailed");
        }
    }

    public ValueTask DisposeAsync() => _helper.DisposeAsync();
}
