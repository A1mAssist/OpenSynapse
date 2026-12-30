using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// Product 710 policy calls recovered from the locally loaded Synapse modules.
/// Production callers must provide their own readback and recovery gate.
/// </summary>
public static class BladeSynapsePolicyProtocol
{
    public const byte SynapseTransactionId = 0x00;
    public static readonly byte GameModeCommandClass = BladeWire.Command(CapabilityIds.GamingModeSet).Class;
    public static readonly byte GameModeGetCommandId = BladeWire.Command(CapabilityIds.GamingModeGet).Id;
    public static readonly byte GameModeSetCommandId = BladeWire.Command(CapabilityIds.GamingModeSet).Id;
    public static readonly byte FnCommandClass = BladeWire.Command(CapabilityIds.FnKeySet).Class;
    public static readonly byte FnSetCommandId = BladeWire.Command(CapabilityIds.FnKeySet).Id;
    public static readonly byte FnGetCommandId = BladeWire.Command(CapabilityIds.FnKeyGet).Id;
    // 0x00 is the live EC profile. 0x01 is Synapse's optional
    // persistentInHardware.functionKeyState slot; no admitted Blade enables it.
    public const byte FnKeyProfileId = 0x00;
    public const byte FnKeyPersistentProfileId = 0x01;
    public static readonly byte FnSwapCommandClass = BladeWire.Chroma(CapabilityIds.FnKeySwapSet).Class;
    public static readonly byte FnSwapSetCommandId = BladeWire.Chroma(CapabilityIds.FnKeySwapSet).Id;
    public static readonly byte FnSwapGetCommandId = BladeWire.Chroma(CapabilityIds.FnKeySwapGet).Id;
    public static readonly byte LedCommandClass = BladeWire.Command(CapabilityIds.LogoEffectSet).Class;
    public static readonly byte LedEffectSetCommandId = BladeWire.Command(CapabilityIds.LogoEffectSet).Id;
    public static readonly byte LedStateSetCommandId = BladeWire.Command(CapabilityIds.LogoStateSet).Id;
    public static readonly byte LogoLedId = BladeWire.Selectors["logo"].Byte();
    public static readonly byte StartupAnimationCommandClass = BladeWire.Command(CapabilityIds.StartupAnimationSet).Class;
    public static readonly byte StartupAnimationGetCommandId = BladeWire.Command(CapabilityIds.StartupAnimationGet).Id;
    public static readonly byte StartupAnimationSetCommandId = BladeWire.Command(CapabilityIds.StartupAnimationSet).Id;
    public static readonly byte AudioMuteCommandClass = BladeWire.AudioMute.Class;
    public static readonly byte AudioMuteSetCommandId = BladeWire.AudioMute.Id;
    public static readonly byte TouchpadStatusSetCommandId = BladeWire.Command(CapabilityIds.TouchpadStatusSet).Id;
    public static readonly byte TouchpadStatusGetCommandId = BladeWire.Command(CapabilityIds.TouchpadStatusGet).Id;
    public static readonly byte TouchpadFunctionType = BladeWire.Selectors["touchpad"].Byte();

    public static byte[] CreateSetFnKeyStateRequest(
        bool multiFunctionPrimary,
        byte profileId = FnKeyProfileId) =>
        RazerFeatureReport.CreateRequest(BladeWire.Policy, BladeWire.Command(CapabilityIds.FnKeySet),
            new[] { profileId, multiFunctionPrimary ? (byte)0x01 : (byte)0x00 });

    public static byte[] CreateGetFnKeyStateRequest(byte profileId = FnKeyProfileId) =>
        RazerFeatureReport.CreateRequest(BladeWire.Policy, BladeWire.Command(CapabilityIds.FnKeyGet),
            new byte[] { profileId, 0x00 });

    public static byte[] CreateGetFnKeySwapRequest() =>
        RazerFeatureReport.CreateRequest(BladeWire.Policy, BladeWire.Chroma(CapabilityIds.FnKeySwapGet));

    // The legacy EC swap flag: 0 puts F1-F12 on the first layer, 1 swaps in
    // the multimedia row. The middleware stores this as functionKeyPrimary
    // "func" / "multi".
    public static byte[] CreateSetFnKeySwapRequest(bool multiFunctionPrimary) =>
        RazerFeatureReport.CreateRequest(BladeWire.Policy, BladeWire.Chroma(CapabilityIds.FnKeySwapSet),
            new[] { multiFunctionPrimary ? (byte)0x01 : (byte)0x00 });

    // Synapse mirrors the Windows precision-touchpad state onto the EC so the
    // dedicated touchpad key's indicator follows software toggles.
    public static byte[] CreateSetTouchpadStatusRequest(bool enabled) =>
        RazerFeatureReport.CreateRequest(BladeWire.Policy, BladeWire.Command(CapabilityIds.TouchpadStatusSet),
            new byte[] { 0x00, TouchpadFunctionType, enabled ? (byte)0x01 : (byte)0x00 });

    public static byte[] CreateGetTouchpadStatusRequest() =>
        RazerFeatureReport.CreateRequest(BladeWire.Policy, BladeWire.Command(CapabilityIds.TouchpadStatusGet),
            new byte[] { 0x00, TouchpadFunctionType, 0x00 });

    public static BladeFnKeyState ParseFnKeySwap(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request)
    {
        if (!RazerFeatureReport.IsSuccessfulResponse(
                request, response, minimumArguments: 1, allowRemainingPacketsMismatch: true))
        {
            throw new InvalidOperationException("Blade Fn swap returned an invalid or out-of-order feature report.");
        }

        var swap = response[RazerFeatureReport.ArgumentsOffset];
        return swap switch
        {
            0x00 => new BladeFnKeyState(0, false),
            0x01 => new BladeFnKeyState(0, true),
            _ => throw new InvalidOperationException(
                $"Blade Fn swap returned an unknown state: 0x{swap:X2}."),
        };
    }

    public static BladeFnKeyState ParseFnKeyState(ReadOnlySpan<byte> response) =>
        ParseFnKeyState(response, CreateSetFnKeyStateRequest(multiFunctionPrimary: false));

    internal static BladeFnKeyState ParseFnKeyState(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request)
    {
        if (!RazerFeatureReport.IsSuccessfulResponse(
                request, response, minimumArguments: 2, allowRemainingPacketsMismatch: true))
        {
            throw new InvalidOperationException("Blade Fn primary function returned an invalid or out-of-order feature report.");
        }

        var offset = RazerFeatureReport.ArgumentsOffset;
        if (response[offset] != request[offset])
        {
            throw new InvalidOperationException("Blade Fn primary function returned an incorrect class ID.");
        }

        var state = response[offset + 1];
        return state switch
        {
            0x00 => new BladeFnKeyState(response[offset], false),
            0x01 => new BladeFnKeyState(response[offset], true),
            _ => throw new InvalidOperationException(
                $"Blade Fn primary function returned an unknown alternate state: 0x{state:X2}."),
        };
    }

    /// <summary>
    /// Synapse's Product 710 Logo path uses effect 0 for Off/Static and effect
    /// 2 for Breathing. Power is a separate state SET and must follow it.
    /// </summary>
    public static byte[] CreateSetLogoEffectRequest(BladeLogoMode mode, byte profileId)
    {
        if (profileId > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(profileId));
        }

        return RazerFeatureReport.CreateRequest(BladeWire.Policy, BladeWire.Command(CapabilityIds.LogoEffectSet),
            new byte[]
            {
                profileId,
                LogoLedId,
                mode switch
                {
                    BladeLogoMode.Off or BladeLogoMode.Static => 0x00,
                    BladeLogoMode.Breathing => 0x02,
                    _ => throw new ArgumentOutOfRangeException(nameof(mode)),
                },
            });
    }

    public static byte[] CreateSetLogoStateRequest(BladeLogoMode mode, byte profileId)
    {
        if (profileId > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(profileId));
        }

        return RazerFeatureReport.CreateRequest(BladeWire.Policy, BladeWire.Command(CapabilityIds.LogoStateSet),
            new byte[]
            {
                profileId,
                LogoLedId,
                mode switch
                {
                    BladeLogoMode.Off => 0x00,
                    BladeLogoMode.Static or BladeLogoMode.Breathing => 0x01,
                    _ => throw new ArgumentOutOfRangeException(nameof(mode)),
                },
            });
    }

    public static byte[] CreateSetGameModeRequest(bool enabled) =>
        RazerFeatureReport.CreateRequest(BladeWire.Policy, BladeWire.Command(CapabilityIds.GamingModeSet),
            new[] { enabled ? (byte)0x01 : (byte)0x00 });

    public static byte[] CreateGetGameModeRequest() =>
        RazerFeatureReport.CreateRequest(BladeWire.Policy, BladeWire.Command(CapabilityIds.GamingModeGet));

    public static BladeGameModeTelemetry ParseGameMode(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request)
    {
        if (!RazerFeatureReport.IsSuccessfulResponse(
                request, response, minimumArguments: 3, allowRemainingPacketsMismatch: true))
        {
            throw new InvalidOperationException(
                "Blade gaming mode returned an invalid or out-of-order feature report.");
        }

        var offset = RazerFeatureReport.ArgumentsOffset;
        return new BladeGameModeTelemetry(
            response[offset],
            response[offset + 1],
            response[offset + 2]);
    }

    public static byte[] CreateGetStartupAnimationRequest() =>
        RazerFeatureReport.CreateRequest(BladeProduct710Protocol.TransactionId, BladeWire.Command(CapabilityIds.StartupAnimationGet),
            new byte[] { 0x00 });

    public static byte[] CreateSetStartupAnimationRequest(bool enabled) =>
        RazerFeatureReport.CreateRequest(BladeProduct710Protocol.TransactionId, BladeWire.Command(CapabilityIds.StartupAnimationSet),
            new byte[] { 0x00, enabled ? (byte)0x00 : (byte)0x01 });

    public static BladeStartupAnimationState ParseStartupAnimation(
        ReadOnlySpan<byte> response)
        => ParseStartupAnimation(response, CreateGetStartupAnimationRequest());

    internal static BladeStartupAnimationState ParseStartupAnimation(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request)
    {
        if (response.Length != RazerFeatureReport.Length ||
            response[1] != 0x02 ||
            response[6] < 0x01 ||
            !RazerFeatureReport.MatchesCommand(request, response, allowRemainingPacketsMismatch: true))
        {
            throw new InvalidOperationException(
                "Blade startup animation returned an invalid or out-of-order feature report.");
        }

        var offset = RazerFeatureReport.ArgumentsOffset;
        var hasProfileId = response[6] >= 0x02;
        var disabled = response[offset + (hasProfileId ? 1 : 0)];
        if (disabled is not (0x00 or 0x01))
        {
            throw new InvalidOperationException(
                $"Blade startup animation returned an unknown disable-animation value: 0x{disabled:X2}.");
        }

        return new BladeStartupAnimationState(
            hasProfileId ? response[offset] : null,
            disabled == 0x00);
    }

    public static byte[] CreateSetAudioMuteStatusRequest(
        BladeAudioMuteTarget target,
        bool muted,
        byte transactionId = SynapseTransactionId)
    {
        if (!Enum.IsDefined(target))
        {
            throw new ArgumentOutOfRangeException(nameof(target));
        }

        return RazerFeatureReport.CreateRequest(transactionId, BladeWire.AudioMute,
            new byte[] { 0x00, (byte)target, muted ? (byte)0x01 : (byte)0x00 });
    }

    public static BladeAudioMuteState ParseAudioMuteCommandResult(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request)
    {
        if (!RazerFeatureReport.IsSuccessfulResponse(
                request, response, minimumArguments: 3, allowRemainingPacketsMismatch: true))
        {
            throw new InvalidOperationException(
                "Blade audio mute indicator returned an invalid or out-of-order feature report.");
        }

        var offset = RazerFeatureReport.ArgumentsOffset;
        var target = (BladeAudioMuteTarget)response[offset + 1];
        var muted = response[offset + 2];
        if (response[offset] != request[offset] ||
            response[offset + 1] != request[offset + 1] ||
            response[offset + 2] != request[offset + 2] ||
            !Enum.IsDefined(target) ||
            muted is not (0x00 or 0x01))
        {
            throw new InvalidOperationException("Blade audio mute indicator returned an invalid state.");
        }

        return new BladeAudioMuteState(target, muted == 0x01);
    }
}

public readonly record struct BladeFnKeyState(
    byte ClassId,
    bool MultiFunctionPrimary);

public readonly record struct BladeStartupAnimationState(
    byte? ProfileId,
    bool Enabled);

public enum BladeAudioMuteTarget : byte
{
    Speaker = 0x01,
    Microphone = 0x02,
}

public readonly record struct BladeAudioMuteState(
    BladeAudioMuteTarget Target,
    bool Muted);
