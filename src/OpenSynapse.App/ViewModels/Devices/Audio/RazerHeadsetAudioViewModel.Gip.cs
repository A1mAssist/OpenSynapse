using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed class GipControlRow : INotifyPropertyChanged
{
    private int _rawValue;
    public GipControlRow(RazerGipControl control, int value) { Control = control; _rawValue = Confirmed = value; }
    public event PropertyChangedEventHandler? PropertyChanged;
    public RazerGipControl Control { get; }
    internal int Confirmed { get; set; }
    public string Label => AppStrings.Text("Xbox" + Control.Setting);
    public Visibility ToggleVisibility => Control.IsToggle ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SliderVisibility => Control.IsToggle ? Visibility.Collapsed : Visibility.Visible;
    public double Minimum => Control.Setting == RazerGipSetting.TapSpeed ? 1 : 0;
    public double Maximum => Control.Maximum / Control.DisplayDivisor;
    public double Value { get => _rawValue / Control.DisplayDivisor; set => RawValue = (int)Math.Round(Math.Clamp(value, Minimum, Maximum) * Control.DisplayDivisor); }
    public bool Enabled { get => Control.Setting == RazerGipSetting.MicrophoneMuted ? _rawValue == 0 : _rawValue != 0;
        set => RawValue = Control.Setting == RazerGipSetting.MicrophoneMuted ? value ? 0 : 1 : value ? 1 : 0; }
    public int RawValue { get => _rawValue; set { if (_rawValue == value) return; _rawValue = value;
        foreach (var name in new[] { nameof(Value), nameof(Enabled), nameof(ValueText) }) PropertyChanged?.Invoke(this, new(name)); } }
    public string ValueText => Control.Setting switch
    {
        RazerGipSetting.TapSpeed => AppStrings.Text("XboxTapSpeed" + Math.Clamp(_rawValue / 30, 1, 4)),
        RazerGipSetting.IncomingCallAction => AppStrings.Text("XboxIncomingCall" + _rawValue),
        _ => $"{Value:0}",
    };
}

public sealed partial class RazerHeadsetAudioViewModel
{
    public ObservableCollection<GipControlRow> GipAudioControls { get; } = [];
    public ObservableCollection<GipControlRow> GipMicControls { get; } = [];
    public ObservableCollection<GipControlRow> GipPowerControls { get; } = [];
    public ObservableCollection<GipControlRow> GipLightingControls { get; } = [];
    public ObservableCollection<GipControlRow> GipOtherControls { get; } = [];
    public Visibility GipAudioVisibility => GipAudioControls.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility GipMicVisibility => GipMicControls.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility GipPowerVisibility => GipPowerControls.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility GipLightingVisibility => GipLightingControls.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility GipOtherVisibility => GipOtherControls.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    private RazerGipHeadsetService OpenGipService() => new(_connection, _diagnostic);

    private void ApplyGipControls(RazerHeadsetAudioState state)
    {
        if (!IsGip || state.GipControls is null) return;
        foreach (var group in new[] { GipAudioControls, GipMicControls, GipPowerControls, GipLightingControls, GipOtherControls }) group.Clear();
        foreach (var control in RazerGipHeadsetProtocol.Controls(_connection.ProductId, state.Firmware))
        {
            if (!state.GipControls.TryGetValue(control.Setting, out var value)) continue;
            var group = control.Group switch { "Audio" => GipAudioControls, "Microphone" => GipMicControls,
                "Power" => GipPowerControls, "Lighting" => GipLightingControls, _ => GipOtherControls };
            group.Add(new(control, value));
        }
        foreach (var name in new[] { nameof(GipAudioVisibility), nameof(GipMicVisibility), nameof(GipPowerVisibility), nameof(GipLightingVisibility), nameof(GipOtherVisibility) }) OnPropertyChanged(name);
    }

    internal Func<CancellationToken, Task<string?>>? PrepareGipControlApply(GipControlRow row)
    {
        if (!IsGip || row.RawValue == row.Confirmed) return null;
        var desired = row.RawValue;
        var document = _getActiveProfile?.Invoke();
        var profileName = document?.ActiveProfileName;
        bool Current() => ReferenceEquals(document, _getActiveProfile?.Invoke()) && document?.ActiveProfileName == profileName;
        return async token =>
        {
            if (!Current()) return AppStrings.Text("SettingAutoApplyCancelled");
            if (!CanEdit) return AppStrings.Text("RazerHeadsetTransportUnavailable");
            var previous = row.Confirmed;
            row.RawValue = desired;
            var success = await RunWriteCoreAsync(async ct =>
            {
                await using var service = OpenGipService();
                await service.SetControlAsync(row.Control.Setting, desired, ct);
                try
                {
                    if (!Current()) throw new IOException(AppStrings.Text("SettingAutoApplyCancelled"));
                    if (!await HeadsetProfilePersistence.SaveAsync(document, _saveProfileAsync, HeadsetProfileKey,
                        settings => { settings.XboxControls ??= []; settings.XboxControls[row.Control.Setting.ToString()] = desired; }, ct))
                        throw new IOException(AppStrings.Text("RazerHidSettingProfileSaveFailed"));
                }
                catch (Exception failure)
                {
                    using var recovery = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                    try { await service.SetControlAsync(row.Control.Setting, previous, recovery.Token); }
                    catch (Exception rollback) { throw new IOException(failure.Message + " " + rollback.Message, new AggregateException(failure, rollback)); }
                    throw;
                }
            }, token);
            if (success) row.Confirmed = desired;
            else row.RawValue = previous;
            return success ? null : string.IsNullOrWhiteSpace(ErrorText) ? AppStrings.Text("RazerHeadsetTransportUnavailable") : ErrorText;
        };
    }

    private async Task ApplyPersistedGipProfileAsync(HeadsetProfileSettings profile, CancellationToken token)
    {
        await using var service = OpenGipService();
        if (await service.TryReadLinkStatusAsync(token).ConfigureAwait(false) == false)
        {
            return;
        }
        if ((profile.EqBandsTenths is { } tenths ? ReadBandLevels(tenths)?.Select(v => v / 10d).ToArray() : ReadBandLevels(profile.EqBands)) is { } levels)
        {
            if (levels.Length != RazerGipHeadsetProtocol.EqBandCount(_connection.ProductId)) throw new InvalidDataException("Incorrect saved Xbox EQ band count.");
            await service.SetCustomEqAsync(ActivePresets.FirstOrDefault(p => p.Key == "RazerHeadsetPresetCustom").Value,
                levels.Select(v => RazerGipHeadsetProtocol.EncodeEqBand(_connection.ProductId, v)).ToArray(), token);
        }
        if (RazerGipHeadsetProtocol.SupportsEqPreset(_connection.ProductId) && TryParseHexByte(profile.EqPreset) is { } preset)
            await service.SetEqPresetAsync(preset, token);
        if (RazerGipHeadsetProtocol.SupportsMicEq(_connection.ProductId))
        {
            var micLevels = profile.MicEqBandsTenths is { } micTenths
                ? ReadBandLevels(micTenths)?.Select(v => v / 10d).ToArray() : ReadBandLevels(profile.MicEqBands);
            if (micLevels is not null)
                await service.SetMicEqualizerAsync(null, micLevels.Select(v => RazerGipHeadsetProtocol.EncodeMicEqBand(_connection.ProductId, v)).ToArray(), token);
            if (TryParseHexByte(profile.MicEqPreset) is { } micPreset) await service.SetMicEqualizerAsync(micPreset, null, token);
        }
        if (profile.MicMonitoringEnabled is { } monitoring && RazerGipHeadsetProtocol.SupportsSidetone(_connection.ProductId))
            await service.SetSidetoneAsync(monitoring, token);
        if (profile.AncModeIndex is { } anc && RazerGipHeadsetProtocol.SupportsAnc(_connection.ProductId) && anc >= 0 && anc < DeviceAncStates.Length)
            await service.SetAncAsync(DeviceAncStates[anc], (byte)(profile.AncLevel ?? 0), token);
        if (profile.Dnd is { } dnd && RazerGipHeadsetProtocol.SupportsDnd(_connection.ProductId)) await service.SetAudioDndAsync(dnd, token);
        if (profile.XboxControls is { } controls)
        {
            foreach (var control in RazerGipHeadsetProtocol.Controls(_connection.ProductId))
                if (controls.TryGetValue(control.Setting.ToString(), out var value)) await service.SetControlAsync(control.Setting, value, token);
        }
        ApplyState(await service.ReadStateAsync(token));
    }
}
