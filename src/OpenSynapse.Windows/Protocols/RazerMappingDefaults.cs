using System.Text.Json;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

/// <summary>Native assignments for the current mapping layer, independent of user profiles.</summary>
public static class RazerMappingDefaults
{
    // Every admitted product records its own generic-table and override sources.
    // Null overrides/entries mean unresolved source data, never permission to fall back.
    private sealed record Product(string Family, string[] Sources, Dictionary<string, List<byte>?>? Overrides);
    private sealed record Catalog(Dictionary<string, List<byte>?> Mouse,
        Dictionary<string, List<byte>?> Keyboard, Dictionary<string, Product> Products);
    private static readonly Catalog Tables = Load();

    public static RazerHidButtonAssignment? Get(ushort productId, bool keyboard, byte buttonId, byte mode)
    {
        if (mode > 1 || buttonId == 0) return null;
        productId = RazerProductAliases.Canonical(productId);
        if (RazerLegacyMouseMappingCatalog.Find(productId) is not null)
        {
            var protocol = RazerLegacyMouseMappingProtocol.ForProduct(productId);
            if (mode != 0 || !protocol.ButtonIds.Contains(buttonId)) return null;
            var native = protocol.DefaultAssignment(buttonId);
            return protocol.IsSupportedAction(native.FunctionId, native.Data) ? native : null;
        }
        if (RazerKeypadInputCatalog.UsesHostMapping(productId))
            return RazerKeypadInputCatalog.GetButtonIds(productId).Contains(buttonId)
                ? RazerKeypadInputCatalog.GetDefaultAssignment(buttonId, mode, productId) : null;

        if (!Tables.Products.TryGetValue(productId.ToString("X4"), out var product) ||
            product.Sources.Length < 2 || product.Overrides is null) return null;
        keyboard |= productId == 0x02EB;
        if (product.Family != (keyboard ? "keyboard" : "mouse")) return null;
        var firmwareId = buttonId;
        // 02CF DEFAULTMAPPINGS maps ScrollUp/ScrollDown to volume; the UI uses virtual ids.
        if (RazerKeyboardExtraKeyCatalog.TryGetDialProtocolId(productId, buttonId, out var dial))
            return new(buttonId, mode, RazerHidMappingFunctions.MediaKeys, [0, dial == 9 ? (byte)233 : (byte)234]);
        if (keyboard && !RazerHuntsmanV3ProKeys.UsesFirmwareKeyIds(productId) && productId != 0x02EB)
        {
            if (RazerHuntsmanV3ProKeys.TryGetFirmwareKeyId(buttonId, out var mapped))
                firmwareId = mapped;
            else if (!RazerKeyboardExtraKeyCatalog.ExtraButtonIds(productId).Contains(buttonId))
                return null; // An unknown HID usage must not be reinterpreted as a firmware key id.
        }

        var key = $"{mode}:{firmwareId}";
        List<byte>? bytes;
        if (product.Overrides.TryGetValue(key, out bytes)) return Assignment(bytes);
        if ((keyboard ? Tables.Keyboard : Tables.Mouse).TryGetValue(key, out bytes))
            return Assignment(bytes);
        return null;

        RazerHidButtonAssignment? Assignment(List<byte>? value) => value is not { Count: > 0 }
            ? null
            : new(buttonId, mode, value[0],
                RazerHidMappingActions.NormalizeKeyData(value[0], value[1..], productId));
    }

    private static Catalog Load()
    {
        using var stream = typeof(RazerMappingDefaults).Assembly.GetManifestResourceStream(
            "OpenSynapse.Windows.Devices.RazerHid.mapping-defaults.json")
            ?? throw new InvalidOperationException("Missing native mapping defaults.");
        return JsonSerializer.Deserialize<Catalog>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException("Native mapping defaults are empty.");
    }
}
