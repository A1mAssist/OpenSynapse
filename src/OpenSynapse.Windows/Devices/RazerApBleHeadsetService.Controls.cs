using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public enum RazerApBleControl
{
    Volume, Sidetone, SpeakerMute, MicrophoneVolume, MicrophoneMute,
    GameMode, Thx, Multipoint, Dnd, MicNoiseReduction, VoicePrompt, Gesture,
    AudioSource, AutoPowerOff, ChromaBrightness,
}

public sealed partial class RazerApBleHeadsetService
{
    private readonly SemaphoreSlim _controlGate = new(1, 1);

    public async Task<int> ReadControlAsync(RazerApBleControl control, CancellationToken cancellationToken = default)
    {
        var (get, _, selector) = ControlCommand(control);
        var payload = await ReadAsync(get, selector, control.ToString(), cancellationToken, _timeout)
            .ConfigureAwait(false);
        return DecodeControl(control, payload);
    }

    public async Task<int> SetControlAsync(RazerApBleControl control, int value, CancellationToken cancellationToken = default)
    {
        ValidateControl(control, value);
        await _controlGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var previous = await ReadControlAsync(control, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            try { await WriteAndVerifyControlAsync(control, value, cancellationToken).ConfigureAwait(false); }
            catch (Exception failure)
            {
                try { await WriteAndVerifyControlAsync(control, previous, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception rollback)
                {
                    throw new IOException($"AP-BLE {control} failed and its previous state could not be restored.",
                        new AggregateException(failure, rollback));
                }
                throw;
            }
            return previous;
        }
        finally { _controlGate.Release(); }
    }

    private async Task WriteAndVerifyControlAsync(RazerApBleControl control, int value, CancellationToken token)
    {
        var (_, set, selector) = ControlCommand(control);
        byte[] payload = control switch
        {
            RazerApBleControl.AutoPowerOff => RazerApBleProtocol.CreateAutoPowerOffValuePayload(value),
            RazerApBleControl.ChromaBrightness => RazerApBleProtocol.CreateChromaBrightnessPayload(_profile, value),
            RazerApBleControl.Thx => RazerApBleProtocol.CreateThxPayload(_profile, value == 1),
            _ => [.. selector, checked((byte)value)],
        };
        await WriteAsync(set, payload, control.ToString(), token).ConfigureAwait(false);
        if (await ReadControlAsync(control, token).ConfigureAwait(false) != value)
            throw new IOException($"AP-BLE {control} readback did not match the requested value.");
    }

    private (ushort Get, ushort Set, byte[] Selector) ControlCommand(RazerApBleControl control) => control switch
    {
        RazerApBleControl.Volume => (0x1883, 0x1803, [_profile, 1]),
        RazerApBleControl.Sidetone => (0x1883, 0x1803, [_profile, 3]),
        RazerApBleControl.MicrophoneVolume => (0x1883, 0x1803, [_profile, 2]),
        RazerApBleControl.SpeakerMute => (0x1884, 0x1804, [_profile, 1]),
        RazerApBleControl.MicrophoneMute => (0x1884, 0x1804, [_profile, 2]),
        RazerApBleControl.GameMode => (0x1889, 0x1809, [_profile]),
        RazerApBleControl.Thx => (0x1882, 0x1802, [_profile, 1]),
        RazerApBleControl.Multipoint => (0x18A6, 0x1826, [_profile]),
        RazerApBleControl.Dnd => (0x1885, 0x1805, [_profile]),
        RazerApBleControl.MicNoiseReduction => (0x188F, 0x180F, [_profile]),
        RazerApBleControl.VoicePrompt => (0x1890, 0x1810, [_profile]),
        RazerApBleControl.Gesture => (0x18A2, 0x1822, [_profile]),
        RazerApBleControl.AudioSource => (0x189D, 0x181D, [_profile]),
        RazerApBleControl.AutoPowerOff => (0x0783, 0x0703, [_profile]),
        RazerApBleControl.ChromaBrightness => (0x0F84, 0x0F04, []),
        _ => throw new ArgumentOutOfRangeException(nameof(control)),
    };

    internal static int DecodeControl(RazerApBleControl control, ReadOnlySpan<byte> payload) => control switch
    {
        RazerApBleControl.Volume or RazerApBleControl.Sidetone or RazerApBleControl.MicrophoneVolume =>
            RazerApBleProtocol.ReadVolume(payload),
        RazerApBleControl.SpeakerMute or RazerApBleControl.MicrophoneMute =>
            RazerApBleProtocol.ReadMute(payload) ? 1 : 0,
        RazerApBleControl.Thx when payload.Length >= 3 && payload[2] is 1 or 2 => payload[2] == 1 ? 1 : 0,
        RazerApBleControl.VoicePrompt => RazerApBleProtocol.ReadVoicePrompt(payload) ? 1 : 0,
        RazerApBleControl.AudioSource when payload.Length >= 1 && payload[0] <= 3 => payload[0],
        RazerApBleControl.AutoPowerOff when payload.Length >= 2 => (payload[0] << 8) | payload[1],
        RazerApBleControl.ChromaBrightness => RazerApBleProtocol.ReadChromaBrightness(payload),
        RazerApBleControl.GameMode or RazerApBleControl.Multipoint or RazerApBleControl.Dnd or
            RazerApBleControl.MicNoiseReduction or RazerApBleControl.Gesture when payload.Length >= 2 && payload[1] <= 1 => payload[1],
        _ => throw new InvalidDataException($"AP-BLE {control} reply has no known state."),
    };

    private static void ValidateControl(RazerApBleControl control, int value)
    {
        var valid = control switch
        {
            RazerApBleControl.Volume or RazerApBleControl.Sidetone or RazerApBleControl.MicrophoneVolume or
                RazerApBleControl.ChromaBrightness => value is >= 0 and <= 100,
            RazerApBleControl.AudioSource => value is >= 0 and <= 3,
            RazerApBleControl.AutoPowerOff => value is 0 or 300 or 900 or 1800 or 2700 or 3600,
            _ => value is 0 or 1,
        };
        if (!valid) throw new ArgumentOutOfRangeException(nameof(value));
    }
}
