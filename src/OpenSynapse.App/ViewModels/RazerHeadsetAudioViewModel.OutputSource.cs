using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHeadsetAudioViewModel
{
    private byte? _audioOutputSource;
    private RazerAudioIoStatus? _audioIoStatus;
    private int _selectedAudioOutputSourceIndex;

    public Visibility AudioOutputSourceVisibility => IsProtocol25 && _connection.ProductId == 0x0548 &&
        _audioOutputSource is 0 or 1 && _audioIoStatus is not null
            ? Visibility.Visible
            : Visibility.Collapsed;

    public bool CanEditAudioOutputSource => CanEdit && _audioOutputSource is not null &&
        _audioIoStatus is not null && _connection.ProductId == 0x0548;

    public IReadOnlyList<string> AudioOutputSourceOptions =>
    [
        AppStrings.Text("AccessoryAudioOutputSpeaker"),
        AppStrings.Text("AccessoryAudioOutputHeadset"),
    ];

    public int SelectedAudioOutputSourceIndex
    {
        get => _selectedAudioOutputSourceIndex;
        set
        {
            if (value is >= 0 and <= 1) SetField(ref _selectedAudioOutputSourceIndex, value);
        }
    }

    private void ApplyAudioIoStatus(RazerAudioIoStatus status)
    {
        _audioIoStatus = status;
        OnPropertyChanged(nameof(AudioOutputSourceVisibility));
        OnPropertyChanged(nameof(CanEditAudioOutputSource));
    }

    private void ApplyAudioOutputSource(byte source)
    {
        if (source > 1) return;
        _audioOutputSource = source;
        SelectedAudioOutputSourceIndex = source;
        ConfirmAudioSetting(HeadsetAudioSetting.AudioOutputSource, (int)source);
        OnPropertyChanged(nameof(AudioOutputSourceVisibility));
        OnPropertyChanged(nameof(CanEditAudioOutputSource));
    }

    [ProfileSetting("headset.audio-output-source", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplyAudioOutputSourceAsync(CancellationToken cancellationToken = default)
    {
        if (_audioOutputSource is not byte previous || _connection.ProductId != 0x0548) return;
        var requested = (byte)SelectedAudioOutputSourceIndex;
        if (!await RunWriteAsync(
                (service, token) => service.SetAudioOutputSourceAsync(requested, token),
                cancellationToken))
        {
            SelectedAudioOutputSourceIndex = previous;
            return;
        }

        ApplyAudioOutputSource(requested);
        await SaveHeadsetSettingAsync(
            settings => settings.AudioOutputSource = requested,
            settings => settings.AudioOutputSource = previous,
            () => ApplyAudioOutputSource(previous),
            token => OpenService().SetAudioOutputSourceAsync(previous, token),
            cancellationToken);
    }
}
