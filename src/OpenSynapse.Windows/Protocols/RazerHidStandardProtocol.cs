using System.Text;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

internal sealed record RazerHidRequest(string BuilderName, byte[] Report);

internal static class RazerHidStandardProtocol
{
    private static readonly PackJson Definition = TrustedHidData.Load("razer-standard").Object("bindings", "commands");
    private static readonly PackJson Bindings = Definition["bindings"].Object(
        "firmware", "serial", "getMode", "setMode", "getGameMode", "setGameMode");
    internal static readonly string FirmwareBuilder = Bindings["firmware"].Text(), SerialBuilder = Bindings["serial"].Text(),
        GetModeBuilder = Bindings["getMode"].Text(), SetModeBuilder = Bindings["setMode"].Text(),
        GetGameModeBuilder = Bindings["getGameMode"].Text(), SetGameModeBuilder = Bindings["setGameMode"].Text();
    private static readonly HidCommandSet Commands = new(Definition["commands"], RazerFeatureReport.Frame);
    private static readonly HidFeatureCommand Firmware = Command("firmware"), ExtendedFirmware = Command("firmware-extended"),
        DockZeroFirmware = Command("firmware-dock-zero"), DockZeroFallback = Command("firmware-dock-zero-fallback"),
        DockZeroShort = Command("firmware-dock-zero-short"), ShortFallback = Command("firmware-short-fallback"),
        Serial = Command("serial"), DockZeroSerial = Command("serial-dock-zero"), Edition = Command("edition"),
        GetMode = Command("get-mode"), SetMode = Command("set-mode"),
        GetMode25 = Command("get-mode-25"), SetMode25 = Command("set-mode-25"),
        LedStateGet = Command("get-led-state"), LedStateSet = Command("set-led-state"),
        LedEffectGet = Command("get-led-effect"), LedEffectSet = Command("set-led-effect"),
        LedColorGet = Command("get-led-color"), LedColorSet = Command("set-led-color"),
        LedBlinking = Command("set-led-blinking"),
        LedBrightnessGet = Command("get-led-brightness"), LedBrightnessSet = Command("set-led-brightness");

    internal const byte NoStore = 0x00;
    internal const byte VariableStore = 0x01;
    internal const byte ZeroLed = 0x00;
    internal const byte ScrollWheelLed = 0x01;
    internal const byte LogoLed = 0x04;
    internal const byte BacklightLed = 0x05;
    internal const byte MacroLed = 0x07;
    internal const byte GameLed = 0x08;
    internal const byte RightSideLed = 0x10;
    internal const byte LeftSideLed = 0x11;
    internal const byte ChargingLed = 0x20;
    internal const byte FastChargingLed = 0x21;
    internal const byte FullyChargedLed = 0x22;

    internal static RazerHidRequest GetLedState(RazerHidDeviceDefinition device, byte storage, byte ledId) =>
        Create(device, RazerChromaWire.Lighting.Led("get-led-state"), LedStateGet, [storage, ledId]);

    // Synapse 2 Info firmware reads use 00/87 with a four-byte payload for
    // dockType 1, and 00/93 for dockType 0. Modern RazerHid devices keep the
    // existing 00/81 two-byte read. The three dockType-0 product ids are listed
    // in the trusted legacy probe table.
    internal static RazerHidRequest GetFirmware(RazerHidDeviceDefinition device) =>
        Create(device, FirmwareBuilder, FirmwareCommand(device, fallback: false), []);

    internal static RazerHidRequest GetExtendedFirmware(RazerHidDeviceDefinition device) =>
        Create(device, FirmwareBuilder, ExtendedFirmware, []);

    // Endpoint discovery still tries the short identity query first on modern devices.
    internal static RazerHidRequest GetFirmwareFallback(RazerHidDeviceDefinition device) =>
        RazerHidDeviceCatalog.UsesExtendedFirmwareVersion(device.ProductId)
            ? GetExtendedFirmware(device)
            : Create(device, FirmwareBuilder, FirmwareCommand(device, fallback: true), []);

    private static HidFeatureCommand FirmwareCommand(RazerHidDeviceDefinition device, bool fallback)
    {
        var dockZero = RazerHidDeviceCatalog.UsesLegacyDockTypeZero(device.ProductId);
        if (device.UsesLegacyInfo)
        {
            return (dockZero, fallback) switch
            {
                (true, false) => DockZeroFirmware,
                (true, true) => DockZeroFallback,
                (false, false) => ExtendedFirmware,
                _ => Firmware,
            };
        }

        return fallback ? (dockZero ? DockZeroShort : ShortFallback) : Firmware;
    }

    internal static RazerHidRequest GetSerial(RazerHidDeviceDefinition device) =>
        Create(device, SerialBuilder,
            RazerHidDeviceCatalog.UsesLegacyDockTypeZero(device.ProductId) ? DockZeroSerial : Serial, []);

    /// <summary>
    /// Razer's "Get Edition Information": Synapse keys every product render and lighting
    /// manifest by edition ("165_0" standard, "165_130" PUBG), and the device is the only
    /// thing that knows which edition it is. The reply is layout, edition, firmware id.
    /// </summary>
    internal static RazerHidRequest GetEditionInformation(RazerHidDeviceDefinition device) =>
        Create(device, GetModeBuilder, Edition, []);

    internal static (byte LayoutId, int EditionId, byte FirmwareId) ParseEdition(ReadOnlySpan<byte> response)
    {
        var arguments = Arguments(response, 3);
        return (arguments[0], arguments[1], arguments[2]);
    }

    internal const byte NormalDeviceMode = 0x00;
    internal const byte DriverDeviceMode = 0x03;

    // The rzDevice30 mice speak the protocol-25 mode pair: 01:82 reads
    // [mode, param] and 01:02 writes it. 00AA/00AB are rzDevice25 in their
    // bundle and keep the standard 00:84/00:04 pair; 00BE/00BF answer only
    // the class-01 pair.
    internal static bool UsesProtocol25DeviceMode(RazerHidDeviceDefinition device) =>
        RazerDeviceTraits.Protocol25Mode.Contains(device.ProductId);

    internal static RazerHidRequest GetDeviceMode(RazerHidDeviceDefinition device) =>
        GetDeviceMode(device, UsesProtocol25DeviceMode(device));

    internal static RazerHidRequest GetDeviceMode(
        RazerHidDeviceDefinition device,
        bool protocol25) =>
        Create(device, DeviceModeBuilder(device), protocol25 ? GetMode25 : GetMode, []);

    // Registry-only mice (for example 00B8) have no catalog definition but still
    // answer the rzDevice30 pair. Callers pass the transaction the bundle uses.
    internal static RazerHidRequest GetDeviceMode(byte transactionId, bool protocol25) =>
        Create(transactionId, GetModeBuilder, protocol25 ? GetMode25 : GetMode, []);

    /// <summary>
    /// Writes the driver or normal mode. A wireless mouse left in normal mode never
    /// joins the 2.4 GHz link, so the restore path also uses this.
    /// </summary>
    internal static RazerHidRequest SetDeviceMode(RazerHidDeviceDefinition device, byte mode) =>
        SetDeviceMode(device, mode, UsesProtocol25DeviceMode(device));

    internal static RazerHidRequest SetDeviceMode(
        RazerHidDeviceDefinition device,
        byte mode,
        byte parameter) =>
        SetDeviceMode(device, mode, UsesProtocol25DeviceMode(device), parameter);

    internal static RazerHidRequest SetDeviceMode(
        RazerHidDeviceDefinition device,
        byte mode,
        bool protocol25) =>
        SetDeviceMode(device, mode, protocol25, NoStore);

    internal static RazerHidRequest SetDeviceMode(
        RazerHidDeviceDefinition device,
        byte mode,
        bool protocol25,
        byte parameter) =>
        Create(device, DeviceModeBuilder(device), protocol25 ? SetMode25 : SetMode, [mode, parameter]);

    internal static RazerHidRequest SetDeviceMode(
        byte transactionId,
        byte mode,
        bool protocol25) =>
        Create(transactionId, SetModeBuilder, protocol25 ? SetMode25 : SetMode, [mode, NoStore]);

    private static string DeviceModeBuilder(RazerHidDeviceDefinition device) =>
        device.Transactions.ContainsKey(SetModeBuilder)
            ? SetModeBuilder
            : GetModeBuilder;

    internal static byte ParseDeviceMode(ReadOnlySpan<byte> response) => Arguments(response, 1)[0];

    // Synapse 2 P1 encodes DPI as (value - 100) / 25 in a single byte; the
    // modern byte encoding uses a 0..6750 scale. Same frame, different scale.
    // P1 answers 04/81 with the two encoded bytes at argument offsets 0/1. The
    // third argument byte is not decoded: the handoff leaves its meaning unconfirmed.
    internal static (int X, int Y) ParseP1Dpi(ReadOnlySpan<byte> response)
    {
        return RazerHidMouseProtocol.DpiLayout.ReadP1Pair(Arguments(response, 2));
    }

    internal static RazerHidRequest SetLedState(RazerHidDeviceDefinition device, byte storage, byte ledId, bool enabled) =>
        Create(device, RazerChromaWire.Lighting.Led("set-led-state"), LedStateSet,
            [storage, ledId, enabled ? (byte)1 : (byte)0]);

    internal static RazerHidRequest GetLedEffect(RazerHidDeviceDefinition device, byte storage, byte ledId) =>
        Create(device, RazerChromaWire.Lighting.Led("get-led-effect"), LedEffectGet, [storage, ledId]);

    internal static RazerHidRequest SetLedEffect(
        RazerHidDeviceDefinition device,
        byte storage,
        byte ledId,
        RazerHidClassicLedEffect effect)
    {
        if (!Enum.IsDefined(effect))
        {
            throw new ArgumentOutOfRangeException(nameof(effect));
        }
        return Create(device, RazerChromaWire.Lighting.Led("set-led-effect"), LedEffectSet,
            [storage, ledId, (byte)effect]);
    }

    internal static RazerHidRequest GetLedColor(RazerHidDeviceDefinition device, byte storage, byte ledId) =>
        Create(device, RazerChromaWire.Lighting.Led("get-led-color"), LedColorGet, [storage, ledId]);

    internal static RazerHidRequest SetLedColor(
        RazerHidDeviceDefinition device,
        byte storage,
        byte ledId,
        RazerHidColor color) =>
        Create(device, RazerChromaWire.Lighting.Led("set-led-color"), LedColorSet,
            [storage, ledId, color.Red, color.Green, color.Blue]);

    internal static RazerHidRequest SetLedBlinking(RazerHidDeviceDefinition device, byte storage, byte ledId) =>
        Create(device, RazerChromaWire.Lighting.Led("set-led-blinking"), LedBlinking,
            [storage, ledId, 0x05, 0x05]);

    internal static RazerHidRequest GetLedBrightness(RazerHidDeviceDefinition device, byte storage, byte ledId) =>
        Create(device, RazerChromaWire.Lighting.Led("get-led-brightness"), LedBrightnessGet, [storage, ledId]);

    internal static RazerHidRequest SetLedBrightness(
        RazerHidDeviceDefinition device,
        byte storage,
        byte ledId,
        byte brightness) =>
        Create(device, RazerChromaWire.Lighting.Led("set-led-brightness"), LedBrightnessSet,
            [storage, ledId, brightness]);

    internal static bool ParseLedState(ReadOnlySpan<byte> response, byte storage, byte ledId)
    {
        var arguments = LedArguments(response, 3, storage, ledId);
        return arguments[2] switch
        {
            0 => false,
            1 => true,
            _ => throw new InvalidDataException("RazerHid returned an invalid LED state."),
        };
    }

    internal static RazerHidClassicLedEffect ParseLedEffect(
        ReadOnlySpan<byte> response,
        byte storage,
        byte ledId)
    {
        var value = (RazerHidClassicLedEffect)LedArguments(response, 3, storage, ledId)[2];
        return Enum.IsDefined(value)
            ? value
            : throw new InvalidDataException("RazerHid returned an unknown classic LED effect.");
    }

    internal static RazerHidColor ParseLedColor(ReadOnlySpan<byte> response, byte storage, byte ledId)
    {
        var arguments = LedArguments(response, 5, storage, ledId);
        return new RazerHidColor(arguments[2], arguments[3], arguments[4]);
    }

    internal static string ParseSerial(ReadOnlySpan<byte> response)
    {
        var arguments = Arguments(response, 1);
        var terminator = arguments.IndexOf((byte)0);
        return Encoding.ASCII.GetString(terminator >= 0 ? arguments[..terminator] : arguments).Trim();
    }

    internal static Version ParseFirmware(ReadOnlySpan<byte> response, bool extended = false)
    {
        var arguments = Arguments(response, extended ? (byte)4 : (byte)2);
        return extended
            ? new Version(arguments[0], arguments[1], arguments[2], arguments[3])
            : new Version(arguments[0], arguments[1]);
    }

    internal static ReadOnlySpan<byte> Arguments(ReadOnlySpan<byte> response, byte minimumLength) =>
        RazerFeatureReport.ReadPayload(response, minimumLength);

    /// <summary>
    /// Validates a response and returns its whole argument area. RazerHid reads some
    /// responses at a fixed argument index without trusting the declared data_size, so a
    /// caller that follows upstream must not be limited to the declared length.
    /// </summary>
    internal static ReadOnlySpan<byte> RawArguments(ReadOnlySpan<byte> response) =>
        RazerFeatureReport.ReadPayload(response, 0, fullCapacity: true);

    private static ReadOnlySpan<byte> LedArguments(
        ReadOnlySpan<byte> response,
        byte minimumLength,
        byte storage,
        byte ledId)
    {
        var arguments = Arguments(response, minimumLength);
        if (arguments[0] != storage || arguments[1] != ledId)
        {
            throw new InvalidDataException("RazerHid LED response does not match the requested storage and zone.");
        }
        return arguments;
    }

    internal static HidFeatureCommand Command(string name) => Commands[name];

    private static RazerHidRequest Create(RazerHidDeviceDefinition device, string builderName,
        HidFeatureCommand command, ReadOnlySpan<byte> arguments) =>
        Create(device.GetRequiredTransaction(builderName), builderName, command, arguments);

    private static RazerHidRequest Create(byte transaction, string builderName, HidFeatureCommand command,
        ReadOnlySpan<byte> arguments) =>
        new(builderName, RazerFeatureReport.CreateRequest(transaction, command.Size, command.Class, command.Id, arguments));

    internal static RazerHidRequest Create(
        RazerHidDeviceDefinition device,
        string builderName,
        byte dataSize,
        byte commandClass,
        byte commandId,
        ReadOnlySpan<byte> arguments,
        bool allowArgumentsBeyondDeclaredSize = false)
    {
        var transactionId = device.GetRequiredTransaction(builderName);
        var report = allowArgumentsBeyondDeclaredSize
            ? RazerFeatureReport.CreateRequestWithDeclaredSize(
                transactionId, dataSize, commandClass, commandId, arguments)
            : RazerFeatureReport.CreateRequest(
                transactionId, dataSize, commandClass, commandId, arguments);
        return new RazerHidRequest(builderName, report);
    }
}

public readonly record struct RazerHidColor(byte Red, byte Green, byte Blue);

public enum RazerHidStorage : byte
{
    Temporary = 0x00,
    Persistent = 0x01,
}

public enum RazerHidLedZone : byte
{
    All = 0x00,
    ScrollWheel = 0x01,
    Battery = 0x03,
    Logo = 0x04,
    Backlight = 0x05,
    Macro = 0x07,
    Game = 0x08,
    ProfileRed = 0x0C,
    ProfileGreen = 0x0D,
    ProfileBlue = 0x0E,
    RightSide = 0x10,
    LeftSide = 0x11,
    Charging = 0x20,
    FastCharging = 0x21,
    FullyCharged = 0x22,
}

public enum RazerHidClassicLedEffect : byte
{
    Static = 0x00,
    Blinking = 0x01,
    Breathing = 0x02,
    Spectrum = 0x04,
}

public enum RazerHidLightingEffect
{
    Off,
    Static,
    Spectrum,
    Wave,
    Reactive,
    Blinking,
    BreathingRandom,
    BreathingSingle,
    BreathingDual,
    BreathingTriple,
    StarlightRandom,
    StarlightSingle,
    StarlightDual,
    Wheel,
    Custom,
    SoftwareSpectrum,
    SoftwareWave,
    SoftwareFire,
    SoftwareAudioMeter,
    SoftwareWheel,
    SoftwareGradient,
    SoftwareRipple,
    SoftwareTidal,
    SoftwareRadiate,
    Fire,
    AudioMeter,
    SoftwareChromaFile,
}

internal static class RazerHidLightingEffects
{
    internal static bool IsSoftware(RazerHidLightingEffect effect) => effect is
        RazerHidLightingEffect.SoftwareSpectrum or
        RazerHidLightingEffect.SoftwareWave or
        RazerHidLightingEffect.SoftwareFire or
        RazerHidLightingEffect.SoftwareAudioMeter or
        RazerHidLightingEffect.SoftwareWheel or
        RazerHidLightingEffect.SoftwareGradient or
        RazerHidLightingEffect.SoftwareRipple or
        RazerHidLightingEffect.SoftwareTidal or
        RazerHidLightingEffect.SoftwareRadiate or
        RazerHidLightingEffect.SoftwareChromaFile;
}

public sealed record RazerHidLightingSettings(
    RazerHidLightingEffect Effect,
    byte Speed = 2,
    byte Direction = 1,
    RazerHidColor Primary = default,
    RazerHidColor Secondary = default,
    RazerHidStorage? Storage = null,
    RazerHidLedZone? Zone = null,
    RazerHidColor Tertiary = default,
    byte Brightness = 255);
