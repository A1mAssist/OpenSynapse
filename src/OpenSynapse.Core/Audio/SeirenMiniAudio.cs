namespace OpenSynapse.Core.Audio;

public sealed record SeirenMiniAudioState(int VolumePercent, bool Muted, int SampleRate);

public sealed record SeirenMiniAudioChange(int? VolumePercent = null, bool? Muted = null, int? SampleRate = null)
{
    public void Validate()
    {
        if (VolumePercent is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(VolumePercent));
        if (SampleRate is { } rate && !IsSupportedSampleRate(rate))
            throw new ArgumentOutOfRangeException(nameof(SampleRate));
    }

    public static bool IsSupportedSampleRate(int rate) => rate is 44100 or 48000 or 96000;
}

public sealed record SeirenMiniAudioStatus(SeirenMiniAudioState? State, string? Error = null)
{
    public bool Success => State is not null && Error is null;
}

public sealed record SeirenMiniInstallProgress(long BytesReceived, long TotalBytes, double BytesPerSecond, bool Installing = false);

public interface ISeirenMiniAudioController : IAsyncDisposable
{
    Task<SeirenMiniAudioStatus> ReadAsync(CancellationToken cancellationToken = default);
    Task<SeirenMiniAudioStatus> ApplyAsync(SeirenMiniAudioChange change, CancellationToken cancellationToken = default);
    Task<SeirenMiniAudioStatus> InstallAsync(IProgress<SeirenMiniInstallProgress>? progress, CancellationToken cancellationToken = default);
}
