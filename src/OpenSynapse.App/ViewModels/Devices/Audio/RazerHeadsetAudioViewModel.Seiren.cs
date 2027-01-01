using Microsoft.UI.Xaml;
using OpenSynapse.Core.Audio;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHeadsetAudioViewModel
{
    private bool IsSeirenEmote => _connection.ProductId == 0x0F1B;
    private bool IsSeirenMini => _connection.ProductId == 0x056A;
    private readonly ISeirenMiniAudioController? _seirenMini;
    private SeirenMiniAudioState? _seirenMiniState;
    private bool _seirenMiniNeedsComponents;
    private bool _seirenMiniHidMute;
    private int _selectedSeirenSampleRateIndex = -1;
    private static readonly int[] SeirenSampleRates = [44100, 48000, 96000];

    public IReadOnlyList<string> SeirenSampleRateOptions { get; } = ["44.1 kHz", "48 kHz", "96 kHz"];
    public int SelectedSeirenSampleRateIndex
    {
        get => _selectedSeirenSampleRateIndex;
        set
        {
            if (value >= 0 && value < SeirenSampleRates.Length)
                SetField(ref _selectedSeirenSampleRateIndex, value);
        }
    }
    public Visibility SeirenSampleRateVisibility => _seirenMiniState is not null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SeirenMiniSetupVisibility => IsSeirenMini && _seirenMiniNeedsComponents ? Visibility.Visible : Visibility.Collapsed;
    public bool CanInstallSeirenMini => IsSeirenMini && _seirenMiniNeedsComponents && !IsBusy;
    public DownloadProgressState SeirenMiniProgress { get; } = new();

    private async Task LoadSeirenMiniAsync(CancellationToken token)
    {
        if (_seirenMini is null || !BeginOperation()) return;
        SetProbeState(RazerHeadsetProbeState.Probing);
        _seirenMiniHidMute = false;
        try
        {
            var status = await _seirenMini.ReadAsync(token);
            if (status.State is null && _connection.HasControlInterface)
            {
                // The HID mute remains useful when the optional native components are absent.
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                try
                {
                    var hid = await OpenService().ReadStateAsync(timeout.Token);
                    if (hid.MicMuted is { } muted) { _seirenMiniHidMute = true; MicMuted = muted; }
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
                catch (Exception exception) when (IsExpectedException(exception))
                { _diagnostic?.Invoke($"seiren-mini HID mute read: {exception.Message}"); }
            }
            ApplySeirenMiniStatus(status);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            ApplySeirenMiniStatus(new(null, "SettingAutoApplyCancelled"));
            throw;
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            _diagnostic?.Invoke($"seiren-mini read: {exception.Message}");
            ApplySeirenMiniStatus(new(null, "SeirenMiniUnavailable"));
        }
        finally { IsBusy = false; }
    }

    private void ApplySeirenMiniStatus(SeirenMiniAudioStatus status)
    {
        _seirenMiniState = status.State;
        _seirenMiniNeedsComponents = status.Error is "SeirenMiniDriverMissing" or "SeirenMiniNativeMissing" or "SeirenMiniComponentInvalid";
        _hasMicVolume = status.State is not null;
        _hasMicMuted = status.State is not null || _seirenMiniHidMute;
        if (status.State is { } state)
        {
            MicVolume = state.VolumePercent;
            MicMuted = state.Muted;
            _selectedSeirenSampleRateIndex = Array.IndexOf(SeirenSampleRates, state.SampleRate);
            ConfirmAudioSetting(HeadsetAudioSetting.MicrophoneSampleRate, _selectedSeirenSampleRateIndex);
        }
        else
        {
            _selectedSeirenSampleRateIndex = -1;
            _confirmedAudioSettings.Remove(HeadsetAudioSetting.MicrophoneSampleRate);
        }
        if (_hasMicMuted) ConfirmAudioSetting(HeadsetAudioSetting.Microphone, (MicMuted, MicVolume));
        else _confirmedAudioSettings.Remove(HeadsetAudioSetting.Microphone);
        ErrorText = _seirenMiniNeedsComponents ? string.Empty : SeirenMiniErrorText(status.Error);
        SetProbeState(status.State is not null ? RazerHeadsetProbeState.Ready :
            _hasMicMuted ? RazerHeadsetProbeState.Partial :
            _seirenMiniNeedsComponents ? RazerHeadsetProbeState.NotAvailable : RazerHeadsetProbeState.Failed);
        foreach (var property in new[] { nameof(SelectedSeirenSampleRateIndex), nameof(SeirenSampleRateVisibility),
                     nameof(SeirenMiniSetupVisibility), nameof(CanInstallSeirenMini), nameof(MicCardVisibility), nameof(MicVolumeVisibility), nameof(MicMuteVisibility) })
            OnPropertyChanged(property);
    }

    private static string SeirenMiniErrorText(string? error) => error switch
    {
        null => string.Empty,
        "SeirenMiniAmbiguousDevice" => AppStrings.Text("SeirenMiniAmbiguousDevice"),
        "SeirenMiniRollbackFailed" => AppStrings.Text("SeirenMiniRollbackFailed"),
        "SeirenMiniWriteRejected" or "SeirenMiniReadbackMismatch" => AppStrings.Text("SeirenMiniWriteFailed"),
        "SeirenMiniReconnectRequired" => AppStrings.Text("SeirenMiniReconnectRequired"),
        "ThxInstallerCancelled" or "SettingAutoApplyCancelled" => AppStrings.Text("SettingAutoApplyCancelled"),
        "RazerHidSettingProfileSaveFailed" => AppStrings.Text("RazerHidSettingProfileSaveFailed"),
        "SeirenMiniInstallFailed" => AppStrings.Text("SeirenMiniInstallFailed"),
        _ when error.StartsWith("ThxInstaller", StringComparison.Ordinal) => AppStrings.Text("SeirenMiniInstallFailed"),
        _ => AppStrings.Text("SeirenMiniUnavailable"),
    };

    private Task ApplySeirenSampleRateAsync(CancellationToken token) =>
        SelectedSeirenSampleRateIndex >= 0 && SelectedSeirenSampleRateIndex < SeirenSampleRates.Length
            ? ApplySeirenMiniAsync(new(SampleRate: SeirenSampleRates[SelectedSeirenSampleRateIndex]), token)
            : Task.CompletedTask;

    private async Task ApplySeirenMiniAsync(SeirenMiniAudioChange change, CancellationToken token)
    {
        if (_seirenMini is null || _seirenMiniState is null || !BeginOperation()) return;
        var document = _getActiveProfile?.Invoke();
        try
        {
            var result = await SeirenMiniProfileEdit.ApplyAsync(_seirenMini, change, document, _saveProfileAsync,
                HeadsetProfileKey, () => ReferenceEquals(document, _getActiveProfile?.Invoke()) &&
                    _audioAutoApplyContextCurrent?.Invoke() != false, token);
            ApplySeirenMiniStatus(result);
            if (result.Success) OperationStatusText = AppStrings.Text("BlackSharkSaved");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        { ApplySeirenMiniStatus(new(null, "SettingAutoApplyCancelled")); }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            _diagnostic?.Invoke($"seiren-mini apply: {exception.Message}");
            ApplySeirenMiniStatus(new(null, "SeirenMiniUnavailable"));
        }
        finally { IsBusy = false; }
    }

    private async Task ApplySeirenMiniProfileAsync(HeadsetProfileSettings settings, CancellationToken token)
    {
        if (_seirenMini is null || !BeginOperation()) return;
        try
        {
            if (settings.MicrophoneVolumePercent is null && settings.MicrophoneMute is null && settings.MicrophoneSampleRate is null)
                return;
            var status = await _seirenMini.ApplyAsync(new(settings.MicrophoneVolumePercent,
                settings.MicrophoneMute, settings.MicrophoneSampleRate), token);
            ApplySeirenMiniStatus(status);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        { ApplySeirenMiniStatus(new(null, "SettingAutoApplyCancelled")); throw; }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            _diagnostic?.Invoke($"seiren-mini profile: {exception.Message}");
            ApplySeirenMiniStatus(new(null, "SeirenMiniUnavailable"));
        }
        finally { IsBusy = false; }
    }

    public async Task InstallSeirenMiniAsync(CancellationToken token = default)
    {
        if (!CanInstallSeirenMini || _seirenMini is null || !BeginOperation()) return;
        var finished = false;
        var progress = new Progress<SeirenMiniInstallProgress>(value =>
        {
            if (finished) return;
            if (value.Installing) SeirenMiniProgress.ShowInstalling();
            else SeirenMiniProgress.Report(value.BytesReceived, value.TotalBytes, value.BytesPerSecond);
        });
        var succeeded = false;
        try
        {
            SeirenMiniProgress.Report(0, 0, 0);
            var status = await _seirenMini.InstallAsync(progress, token);
            succeeded = status.Success;
            if (succeeded) ApplySeirenMiniStatus(status);
            else ErrorText = SeirenMiniErrorText(status.Error);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        { ErrorText = AppStrings.Text("SettingAutoApplyCancelled"); }
        finally
        {
            finished = true;
            SeirenMiniProgress.Reset();
            IsBusy = false;
        }
        if (succeeded) await ApplyPersistedProfileAsync(PowerSourceKind.Unknown, token);
    }

    /// <summary>
    /// The 0F1B bundle declares <c>isChromaDevice:false</c> and exposes no matrix
    /// frame command, so the shared Chroma card stays hidden on this microphone.
    /// </summary>
    public Visibility MatrixLightingVisibility =>
        _hasLighting && !IsSeirenEmote ? Visibility.Visible : Visibility.Collapsed;
}
