using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerMxicHeadsetService
{
    private async Task<RazerHeadsetAudioState> ReadProtocol40StateAsync(
        CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        var supportsEq = RazerProtocol40HeadsetProtocol.SupportsEq(_productId);
        await _transport.SendAsync(
            RazerProtocol40HeadsetProtocol.CreateConnect(), cancellationToken).ConfigureAwait(false);
        var battery = await ProbeAsync(
            "battery",
            RazerProtocol40HeadsetProtocol.CreateGetBattery(),
            [],
            RazerProtocol40HeadsetProtocol.ReadBatteryPercent,
            errors,
            cancellationToken).ConfigureAwait(false);
        var charging = await ProbeAsync(
            "charging",
            RazerProtocol40HeadsetProtocol.CreateGetCharging(),
            [],
            RazerProtocol40HeadsetProtocol.ReadChargingStatus,
            errors,
            cancellationToken).ConfigureAwait(false);
        var preset = (Ok: false, Value: (byte)0);
        var bands = (Ok: false, Value: (byte[])null!);
        if (supportsEq)
        {
            preset = await ProbeAsync(
                "EQ preset",
                RazerProtocol40HeadsetProtocol.CreateGetEqPreset(),
                [],
                RazerProtocol40HeadsetProtocol.ReadEqPreset,
                errors,
                cancellationToken).ConfigureAwait(false);
            bands = await ProbeAsync(
                "EQ bands",
                RazerProtocol40HeadsetProtocol.CreateGetEqBands(),
                [],
                RazerProtocol40HeadsetProtocol.ReadEqBands,
                errors,
                cancellationToken).ConfigureAwait(false);
        }
        var micMute = (Ok: false, Value: false);
        if (RazerProtocol40HeadsetProtocol.SupportsMic(_productId))
        {
            micMute = await ProbeAsync(
                "microphone mute",
                RazerProtocol40HeadsetProtocol.CreateGetMicMute(),
                [],
                RazerProtocol40HeadsetProtocol.ReadMicMute,
                errors,
                cancellationToken).ConfigureAwait(false);
        }
        var sidetone = (Ok: false, Value: false);
        if (RazerProtocol40HeadsetProtocol.SupportsSidetone(_productId))
        {
            sidetone = await ProbeAsync(
                "sidetone",
                RazerProtocol40HeadsetProtocol.CreateGetSidetone(),
                [],
                RazerProtocol40HeadsetProtocol.ReadSidetone,
                errors,
                cancellationToken).ConfigureAwait(false);
        }
        var dnd = (bool?)null;
        if (RazerProtocol40HeadsetProtocol.SupportsDnd(_productId))
        {
            dnd = await ReadAudioDndAsync(errors, cancellationToken).ConfigureAwait(false);
        }
        var gesture = (Ok: false, Value: false);
        var tapSpeed = (Ok: false, Value: (ushort)0);
        if (RazerProtocol40HeadsetProtocol.SupportsTouchControls(_productId))
        {
            gesture = await ProbeAsync(
                "audio gesture control",
                RazerProtocol40HeadsetProtocol.CreateGetAudioGestureControl(),
                [],
                RazerProtocol40HeadsetProtocol.ReadAudioGestureControl,
                errors,
                cancellationToken).ConfigureAwait(false);
            tapSpeed = await ProbeAsync(
                "tap speed",
                RazerProtocol40HeadsetProtocol.CreateGetTapSpeed(),
                [],
                RazerProtocol40HeadsetProtocol.ReadTapSpeed,
                errors,
                cancellationToken).ConfigureAwait(false);
        }

        return new RazerHeadsetAudioState(
            Firmware: null,
            BatteryPercent: battery.Ok ? battery.Value : null,
            Charging: charging.Ok ? charging.Value : null,
            EqPreset: preset.Ok ? preset.Value : null,
            EqBands: bands.Ok ? bands.Value : null,
            Bass: null,
            MicMuted: micMute.Ok ? micMute.Value : null,
            MicVolume: null,
            AudioSource: null,
            NoiseSuppression: null,
            AncState: null,
            AncLevel: null,
            Errors: errors)
        {
            Dnd = dnd,
            GestureControl = gesture.Ok ? gesture.Value : null,
            TapSpeed = tapSpeed.Ok ? tapSpeed.Value : null,
            SidetonePercent = sidetone.Ok ? (sidetone.Value ? (byte)100 : (byte)0) : null,
            MicReturnSwitch = sidetone.Ok ? sidetone.Value : null,
        };
    }

    public Task SetAudioGestureControlAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        if (!RazerProtocol40HeadsetProtocol.SupportsTouchControls(_productId))
        {
            throw new NotSupportedException(
                "Audio gesture control is only available on the Hammerhead V3 HyperSpeed.");
        }

        return WriteAsync(
            RazerProtocol40HeadsetProtocol.CreateGetAudioGestureControl(),
            [],
            RazerProtocol40HeadsetProtocol.ReadAudioGestureControl,
            enabled,
            RazerProtocol40HeadsetProtocol.CreateSetAudioGestureControl,
            [],
            value => value == enabled,
            "audio gesture control",
            cancellationToken);
    }

    public Task SetTapSpeedAsync(ushort milliseconds, CancellationToken cancellationToken = default)
    {
        if (!RazerProtocol40HeadsetProtocol.SupportsTouchControls(_productId))
        {
            throw new NotSupportedException(
                "Tap speed is only available on the Hammerhead V3 HyperSpeed.");
        }
        if (!RazerProtocol40HeadsetProtocol.IsValidTapSpeed(milliseconds))
        {
            throw new ArgumentOutOfRangeException(nameof(milliseconds),
                "Tap speed must be 30, 60, 90 or 120 ms.");
        }

        return WriteAsync(
            RazerProtocol40HeadsetProtocol.CreateGetTapSpeed(),
            [],
            RazerProtocol40HeadsetProtocol.ReadTapSpeed,
            milliseconds,
            value => RazerProtocol40HeadsetProtocol.CreateSetTapSpeed(value),
            [],
            value => value == milliseconds,
            "tap speed",
            cancellationToken);
    }
}
