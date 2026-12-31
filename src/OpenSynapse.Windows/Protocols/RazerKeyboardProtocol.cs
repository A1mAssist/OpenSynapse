using System.Collections.ObjectModel;
using System.Text;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// Protocol 25 keyboard commands taken from the middleware bundles of the Huntsman V3 and
/// Pro Type families. Every request uses the shared 90-byte RazerHid envelope, so the
/// builders below only declare data size, class, command and arguments.
/// </summary>
public static class RazerKeyboardProtocol
{
    public const int ReportLength = RazerFeatureReport.Length;
    public const int ArgumentsOffset = RazerFeatureReport.ArgumentsOffset;

    internal static readonly PackJson Data = TrustedHidData.Load("razer-keyboard").Object(
        "products", "battery", "legacyChroma", "matrixChroma", "multiKeyTable", "oledFlashInterfaces",
        "dualLink", "polling", "profileRates", "commands", "layout", "gameLed", "keyswitch", "mute");
    internal static readonly IReadOnlyDictionary<ushort, string> Products = TrustedHidData.Products(Data["products"],
        row => row.Object("ids", "name")["name"].Text()).AsReadOnly();
    internal static readonly IReadOnlySet<ushort> BatteryProducts = ModelGroup("battery"),
        LegacyChromaProducts = ModelGroup("legacyChroma"), MatrixChromaProducts = ModelGroup("matrixChroma"),
        MultiKeyTableProducts = ModelGroup("multiKeyTable");
    // Physical links, not model aliases: wired and wireless have different flash interfaces.
    internal static readonly IReadOnlyDictionary<ushort, byte> OledFlashInterfaces = TrustedHidData.Products(
        Data["oledFlashInterfaces"], row => row.Object("ids", "mi")["mi"].Byte()).AsReadOnly();

    private static readonly HidCommandSet Commands = new(Data["commands"], RazerFeatureReport.Frame);
    private static readonly HashSet<ushort> DualLink = Data["dualLink"].Array(1, 256).Select(id => id.HexId()).ToHashSet();
    private static readonly PackJson Layout = Data["layout"].Object("state", "selection", "shortcut", "led", "power");
    private static readonly HidFieldLayout State = new(Layout["state"], 1, 1, 1), Selection = new(Layout["selection"], 1, 1, 1),
        Shortcut = new(Layout["shortcut"], 1, 1, 1), Led = new(Layout["led"], 1, 1, 1), Power = new(Layout["power"], 1, 1);
    private static readonly byte GameLed = Data["gameLed"].Byte();
    internal static readonly HidByteLookup ProfileRates = HidByteLookup.Parse(Data["profileRates"], 2, 1, 1000);
    private static HidByteLookup HighRates => RazerHidMouseProtocol.PollingData.High;
    public static readonly IReadOnlyList<(byte Code, int Hertz)> PollingRates = Array.AsReadOnly(HighRates.Entries);
    public static bool UsesDualLinkTransaction(ushort productId) => DualLink.Contains(productId);

    private static readonly PackJson Switch = Data["keyswitch"].Object("typing", "gaming", "compare", "profile");
    private static readonly byte[] Typing = Switch["typing"].Array(5, 5).Select(v => v.Byte()).ToArray();
    private static readonly byte[] Gaming = Switch["gaming"].Array(4, 4).Select(v => v.Byte()).ToArray();
    private static readonly int[] Compare = Switch["compare"].Array(2, 2).Select(v => v.Integer(0, Gaming.Length - 1)).ToArray();
    private static readonly PackJson Mute = Data["mute"].Object("products", "led", "rgb", "effect");
    private static readonly HashSet<ushort> MuteProducts = Mute["products"].Array(1, 32).Select(id => id.HexId()).ToHashSet();
    private static readonly byte MuteLed = Mute["led"].Byte(), MuteEffect = Mute["effect"].Byte();
    private static readonly byte[] MuteColor = Mute["rgb"].Array(3, 3).Select(value => value.Byte()).ToArray();

    static RazerKeyboardProtocol()
    {
        if (Products.Keys.Any(id => RazerProductAliases.Canonical(id) != id) || LegacyChromaProducts.Overlaps(MatrixChromaProducts))
            throw Data.Error("expected canonical keyboard models with distinct lighting groups");
        if (OledFlashInterfaces.Keys.Any(id => RazerProductAliases.IsBleAlias(id) || !Products.ContainsKey(RazerProductAliases.Canonical(id))))
            throw Data["oledFlashInterfaces"].Error("expected a supported USB keyboard link");
        if (Selection.Length != 3 || Selection[2] != 2 || Shortcut.Length != 3 || Led.Length != 3 || Power.Length != 2 ||
            Compare[0] == Compare[1] || Compare.All(i => Typing[i] == Gaming[i]))
            throw Data.Error("invalid keyboard layout");
    }

    private static IReadOnlySet<ushort> ModelGroup(string name)
    {
        var group = new HashSet<ushort>();
        foreach (var row in Data[name].Array(0, 256))
        {
            var id = row.HexId();
            if (!Products.ContainsKey(id) || !group.Add(id)) throw row.Error("unknown or duplicate keyboard model");
        }
        return new ReadOnlySet<ushort>(group);
    }

    internal static bool HasMuteOverlay(ushort productId) => MuteProducts.Contains(productId);

    internal static IEnumerable<RazerHidRequest> MuteOverlay(byte transaction, bool muted)
    {
        if (muted)
        {
            yield return new("keyboard_mute_led_rgb", RazerFeatureReport.CreateRequest(transaction,
                RazerHidStandardProtocol.Command("set-led-color"), [0, MuteLed, .. MuteColor]));
            yield return new("keyboard_mute_led_effect", RazerFeatureReport.CreateRequest(transaction,
                RazerHidStandardProtocol.Command("set-led-effect"), Led.Payload(0, MuteLed, MuteEffect)));
        }
        yield return new("keyboard_mute_led_state", RazerFeatureReport.CreateRequest(transaction,
            RazerHidStandardProtocol.Command("set-led-state"), Led.Payload(0, MuteLed, muted ? (byte)1 : (byte)0)));
    }

    internal static RazerHidRequest FnPrimary(RazerHidDeviceDefinition device, bool primary) =>
        Build(device, "fn_key_toggle", [0, primary ? (byte)1 : (byte)0]);

    internal static RazerHidRequest GetOptimization(RazerHidDeviceDefinition device) =>
        Build(device, "get_keyswitch_optimization", []);

    internal static RazerHidKeyswitchOptimization ReadOptimization(ReadOnlySpan<byte> response)
    {
        var data = RazerHidStandardProtocol.Arguments(response, (byte)Gaming.Length);
        var (a, b) = (Compare[0], Compare[1]);
        if (data[a] == Typing[a] && data[b] == Typing[b]) return RazerHidKeyswitchOptimization.Typing;
        if (data[a] == Gaming[a] && data[b] == Gaming[b]) return RazerHidKeyswitchOptimization.Gaming;
        throw new InvalidDataException("Device returned an unknown keyswitch optimization state.");
    }

    internal static (RazerHidRequest, RazerHidRequest) SetOptimization(RazerHidDeviceDefinition device,
        RazerHidKeyswitchOptimization optimization)
    {
        if (!Enum.IsDefined(optimization)) throw new ArgumentOutOfRangeException(nameof(optimization));
        // Typing carries one extra zero past each declared payload, as in the middleware.
        var typing = optimization == RazerHidKeyswitchOptimization.Typing;
        var payload = typing ? Typing : Gaming;
        return (Build(device, "set_keyswitch_optimization_command1", payload, typing),
            Build(device, "set_keyswitch_optimization_command2", [Switch["profile"].Byte(), .. payload], typing));
    }

    private static RazerHidRequest Build(RazerHidDeviceDefinition device, string name, ReadOnlySpan<byte> arguments,
        bool allowTrailingZero = false)
    {
        var command = Commands[name];
        return RazerHidStandardProtocol.Create(device, RazerFeatureReport.Operations.CatalogName(name), command.Size, command.Class,
            command.Id, arguments, allowTrailingZero);
    }

    public static byte[] GetExtendedFirmware(byte transactionId) =>
        RazerFeatureReport.CreateRequest(transactionId, RazerHidStandardProtocol.Command("firmware-extended"));

    public static byte[] GetStandardFirmware(byte transactionId) =>
        RazerFeatureReport.CreateRequest(transactionId, RazerHidStandardProtocol.Command("firmware"));

    public static byte[] GetSerialNumber(byte transactionId) =>
        RazerFeatureReport.CreateRequest(transactionId, RazerHidStandardProtocol.Command("serial"));

    // Pro Type family answers the serial on the class 1 command instead.
    public static byte[] GetSerialNumberAlt(byte transactionId) =>
        Commands.Request(transactionId, "serial-alt");

    public static byte[] GetGameModeState(byte transactionId) =>
        Commands.Request(transactionId, "get-game");

    // The middleware writes only the mode byte and leaves the rest of the four-byte
    // payload zero; the firmware derives the key cover and lifted fields itself.
    public static byte[] SetGameModeState(byte transactionId, byte gameMode) =>
        Commands.Request(transactionId, "set-game", State.Payload(gameMode));

    public static byte[] GetGameLedState(byte transactionId) =>
        RazerFeatureReport.CreateRequest(transactionId, RazerHidStandardProtocol.Command("get-led-state"), Led.Payload(0, GameLed));

    public static byte[] SetGameLedState(byte transactionId, bool enabled) =>
        RazerFeatureReport.CreateRequest(transactionId, RazerHidStandardProtocol.Command("set-led-state"),
            Led.Payload(0, GameLed, enabled ? (byte)1 : (byte)0));

    public readonly record struct GameModeSelection(byte ProfileId, byte Selection, byte Extension);

    public readonly record struct GameModeShortcut(byte KeyCount, byte Key1, byte Key2);

    public static byte[] GetGameModeSelection(byte transactionId, byte profileId) =>
        Commands.Request(transactionId, "get-selection", Selection.Payload(profileId));

    // The middleware omits the extension byte for ordinary gaming-mode toggles.
    public static byte[] SetGameModeSelection(
        byte transactionId, byte profileId, byte selection) =>
        Commands.Request(transactionId, "set-selection", Selection.Payload(profileId, selection).AsSpan(0, 2), 2);

    public static byte[] SetGameModeSelection(
        byte transactionId, byte profileId, byte selection, byte extension) =>
        Commands.Request(transactionId, "set-selection", Selection.Payload(profileId, selection, extension));

    // Custom combination keys are a separate 0xDD/0x5D protocol. The ordinary
    // Windows/Alt+Tab/Alt+F4 game-mode switches live in the selection byte above.
    public static byte[] GetGameModeShortcuts(byte transactionId, byte profileId) =>
        Commands.Request(transactionId, "get-shortcuts", [profileId]);

    public static byte[] SetGameModeShortcuts(
        byte transactionId,
        byte profileId,
        GameModeShortcut first,
        GameModeShortcut second,
        GameModeShortcut third)
    {
        RequireShortcut(first, nameof(first));
        RequireShortcut(second, nameof(second));
        RequireShortcut(third, nameof(third));
        var payload = new byte[1 + 3 * Shortcut.Length];
        payload[0] = profileId;
        var offset = 1;
        foreach (var key in new[] { first, second, third })
        {
            payload[offset + Shortcut[0]] = key.KeyCount;
            payload[offset + Shortcut[1]] = key.Key1;
            payload[offset + Shortcut[2]] = key.Key2;
            offset += Shortcut.Length;
        }
        return Commands.Request(transactionId, "set-shortcuts", payload);
    }

    public static byte[] GetActiveProfile(byte transactionId) =>
        RazerMouseExtrasWire.Profiles.Request(transactionId, "GetActiveProfileId");

    // The 8 kHz boards configure polling through the USB high-speed pair, and both
    // commands carry the profile id in the first byte. The wired 02B3 OLED board
    // instead uses the regular per-profile polling period below.
    public static byte[] GetPollingRate(byte transactionId) =>
        GetPollingRate(transactionId, profileId: 0);

    public static byte[] GetPollingRate(byte transactionId, byte profileId) =>
        RazerHidMouseProtocol.Misc.Request(transactionId, "get_polling_rate2", [profileId]);

    public static byte[] SetPollingRate(byte transactionId, byte code) =>
        SetPollingRate(transactionId, profileId: 0, code);

    public static byte[] SetPollingRate(byte transactionId, byte profileId, byte code) =>
        RazerHidMouseProtocol.Misc.Request(transactionId, "set_polling_rate2", [profileId, code]);

    public static byte[] GetProfilePollingRate(byte transactionId, byte profileId) =>
        Commands.Request(transactionId, "get-profile-rate", [profileId]);

    public static byte[] SetProfilePollingRate(byte transactionId, byte profileId, int hertz)
    {
        try { return Commands.Request(transactionId, "set-profile-rate", [profileId, ProfileRates.Encode(hertz)]); }
        catch (ArgumentOutOfRangeException) { throw new ArgumentOutOfRangeException(nameof(hertz), "Unsupported profile polling rate."); }
    }

    public static byte[] GetBatteryLevel(byte transactionId) =>
        RazerHidMouseProtocol.Misc.Request(transactionId, "get_battery_level");

    public static byte[] GetChargingStatus(byte transactionId) =>
        RazerHidMouseProtocol.Misc.Request(transactionId, "get_charging_status");

    public static Version ReadFirmware(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response);
        Require(data, 2);
        return new Version(data[0], data[1]);
    }

    public static string ReadSerialNumber(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response);
        Require(data, 1);
        var end = 0;
        while (end < data.Length && data[end] != 0 && data[end] is >= 0x20 and < 0x7F)
        {
            end++;
        }

        return Encoding.ASCII.GetString(data[..end]).Trim();
    }

    public static (byte GameMode, byte KeyCover, byte Lifted) ReadGameModeState(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response);
        Require(data, State.Length);
        return (data[State[0]], data[State[1]], data[State[2]]);
    }

    public static bool ReadGameLedState(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response);
        Require(data, Led.Length);
        return data[Led[2]] switch
        {
            0 => false,
            1 => true,
            _ => throw new InvalidDataException("Razer returned an invalid game LED state."),
        };
    }

    public static GameModeSelection ReadGameModeSelection(ReadOnlySpan<byte> response, byte profileId)
    {
        if (response.Length != RazerFeatureReport.Length || response[6] is < 2 or > 80)
            throw new InvalidDataException("Razer returned an invalid game-mode selection payload.");
        var data = Arguments(response);
        if (data[Selection[0]] != profileId)
            throw new InvalidDataException("Razer returned game-mode settings for another onboard profile.");
        return new(profileId, data[Selection[1]], response[6] >= Selection.Length ? data[Selection[2]] : (byte)0);
    }

    public static IReadOnlyList<GameModeShortcut> ReadGameModeShortcuts(
        ReadOnlySpan<byte> response, byte profileId)
    {
        if (response.Length != RazerFeatureReport.Length || response[6] < 1 + 3 * Shortcut.Length || response[6] > 80)
            throw new InvalidDataException("Razer returned an invalid custom game-mode payload.");
        var data = Arguments(response);
        if (data[0] != profileId)
            throw new InvalidDataException("Razer returned custom shortcuts for another onboard profile.");
        var shortcuts = new List<GameModeShortcut>();
        for (var index = 0; index < 3; index++)
        {
            var offset = 1 + index * Shortcut.Length;
            var shortcut = new GameModeShortcut(data[offset + Shortcut[0]], data[offset + Shortcut[1]], data[offset + Shortcut[2]]);
            if (shortcut.KeyCount > 2)
                throw new InvalidDataException("Razer returned an invalid custom shortcut key count.");
            shortcuts.Add(shortcut);
        }
        return shortcuts;
    }

    private static void RequireShortcut(GameModeShortcut shortcut, string parameterName)
    {
        if (shortcut.KeyCount > 2)
            throw new ArgumentOutOfRangeException(parameterName, "A game-mode shortcut has at most two keys.");
    }

    public static byte ReadActiveProfileId(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response);
        Require(data, 1);
        return data[0];
    }

    public static int? ReadPollingRate(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response);
        // The existing high-speed HID path accepts firmware that declares one data
        // byte while keeping the rate in argument 1, as the original driver does.
        RequirePollingPayload(response, 1);
        Require(data, 2);
        return HighRates.Read(data);
    }

    public static int? ReadProfilePollingRate(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response);
        RequirePollingPayload(response, 2);
        Require(data, 2);
        return ProfileRates.Read(data);
    }

    public static byte ReadBatteryPercent(ReadOnlySpan<byte> response)
    {
        var data = BatteryArguments(response);
        return (byte)(data[Power[1]] * 100 / 255);
    }

    public static bool ReadChargingStatus(ReadOnlySpan<byte> response)
    {
        var data = BatteryArguments(response);
        return data[Power[1]] != 0;
    }

    public static byte? PollingCode(int hertz)
    {
        foreach (var (code, value) in PollingRates)
        {
            if (value == hertz)
            {
                return code;
            }
        }

        return null;
    }

    private static ReadOnlySpan<byte> Arguments(ReadOnlySpan<byte> response)
    {
        if (response.Length != RazerFeatureReport.Length)
        {
            throw new InvalidDataException(
                $"Razer feature reports are {RazerFeatureReport.Length} bytes; got {response.Length}.");
        }

        return response[RazerFeatureReport.ArgumentsOffset..];
    }

    private static ReadOnlySpan<byte> BatteryArguments(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response);
        var declaredLength = response[6];
        if (declaredLength < Power.Length || declaredLength > 80)
        {
            throw new InvalidDataException(
                $"Razer battery response declares {declaredLength} data bytes; expected {Power.Length}..80.");
        }

        return data[..declaredLength];
    }

    private static void Require(ReadOnlySpan<byte> data, int length)
    {
        if (data.Length < length)
        {
            throw new InvalidDataException($"Razer response has {data.Length} data bytes; {length} required.");
        }
    }

    private static void RequirePollingPayload(ReadOnlySpan<byte> response, byte minimumLength)
    {
        if (response[6] < minimumLength)
            throw new InvalidDataException($"Razer polling response declares {response[6]} data bytes; {minimumLength} required.");
    }
}
