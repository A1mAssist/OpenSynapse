using System.Globalization;
using System.Text.Json;

namespace OpenSynapse.Windows.Lighting;

/// <summary>
/// Parses the ANSI/UTF-8 JSON delivered by IoTNative's SetNodeFFIEvent callback. The
/// outer callback keys (eventId/event/cmdType/data) and per-event payload keys are
/// present in IoTNative_v1.0.20.0.dll and the official 7254 IotMgr module.
/// </summary>
public static class RazerIotEventParser
{
    public static RazerIotNativeEvent Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new FormatException("IoT callback JSON was empty.");
        }

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("IoT callback JSON root was not an object.");
        }

        var eventName = GetString(root, "event");
        var eventKind = eventName switch
        {
            "MDNSEvent" => RazerIotNativeEventKind.Mdns,
            "NETEvent" => RazerIotNativeEventKind.Net,
            "BLEEvent" => RazerIotNativeEventKind.Ble,
            _ => RazerIotNativeEventKind.Unknown,
        };
        var commandType = GetInt(root, "cmdType");
        if (commandType == 1 && eventKind == RazerIotNativeEventKind.Unknown)
        {
            eventKind = RazerIotNativeEventKind.Esp32;
        }

        if (!TryGetProperty(root, "data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            return new RazerIotNativeEvent(eventKind, eventName, commandType, null, null, null, null,
                null, null, null, null, null, null);
        }

        var host = GetString(data, "Host") ?? GetString(data, "host");
        var hostName = GetString(data, "HostName");
        var mac = GetString(data, "Mac");
        var eid = GetString(data, "EID");
        var vendorId = GetString(data, "VID");
        var productId = GetString(data, "PID");
        var commandName = GetString(data, "CommandName");
        var statusName = GetString(data, "StatusEnum");
        var statusCode = GetInt(data, "Status");
        if (statusCode is null && !string.IsNullOrWhiteSpace(statusName))
        {
            statusCode = ParseStatusName(statusName);
        }

        var commandDataJson = ReadCommandData(data);

        if (commandType == 0 && eventKind == RazerIotNativeEventKind.Unknown)
        {
            eventKind = RazerIotNativeEventKind.Net;
        }
        else if (commandType == 2 && eventKind == RazerIotNativeEventKind.Unknown)
        {
            eventKind = RazerIotNativeEventKind.Net;
        }

        return new RazerIotNativeEvent(
            eventKind,
            eventName,
            commandType,
            host,
            hostName,
            mac,
            eid,
            vendorId,
            productId,
            commandName,
            statusCode,
            statusName,
            commandDataJson);
    }

    public static bool TryParseDiscoveredDevice(
        RazerIotNativeEvent callback,
        out RazerIotDevice device,
        out string? rejection)
    {
        device = null!;
        rejection = null;
        if (callback.EventKind != RazerIotNativeEventKind.Mdns ||
            callback.StatusCode != 12)
        {
            rejection = "Not an MDNS_SCAN_FOUND event.";
            return false;
        }

        var host = NormalizeHost(callback.Host);
        if (host is null)
        {
            rejection = "Discovery event had no valid host.";
            return false;
        }

        if (!TryParseHexOrNumber(callback.VendorId, out var vendorId) || vendorId != RazerIotCatalog.RazerVendorId)
        {
            rejection = "Discovery event did not identify Razer vendor 0x1532.";
            return false;
        }

        if (!TryParseHexOrNumber(callback.ProductId, out var rawProductId) ||
            rawProductId is < 0 or > ushort.MaxValue ||
            !RazerIotCatalog.TryGet((ushort)rawProductId, out var product))
        {
            rejection = $"Discovery event PID '{callback.ProductId}' is not an admitted IoT product.";
            return false;
        }

        var mac = NormalizeMac(callback.Mac);
        ulong? eid = null;
        if (!string.IsNullOrWhiteSpace(callback.Eid) &&
            ulong.TryParse(callback.Eid, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var parsedEid))
        {
            eid = parsedEid;
        }

        device = new RazerIotDevice(
            (ushort)vendorId,
            (ushort)rawProductId,
            host,
            string.IsNullOrWhiteSpace(callback.HostName) ? null : callback.HostName.Trim(),
            mac,
            eid,
            product);
        return true;
    }

    /// <summary>
    /// The official 52975.H_ helper decodes CommandData as a hexadecimal byte
    /// string (two characters per byte). Numeric JSON-array strings/arrays are
    /// also accepted because the NodeFFI test seam and some native serializers
    /// expose the byte list directly; no other encoding is guessed.
    /// </summary>
    public static byte[] ParseCommandData(string? commandDataJson)
    {
        if (string.IsNullOrWhiteSpace(commandDataJson))
        {
            return [];
        }

        using var document = JsonDocument.Parse(commandDataJson);
        var element = document.RootElement;
        if (element.ValueKind == JsonValueKind.String)
        {
            var text = element.GetString()?.Trim();
            if (string.IsNullOrEmpty(text))
            {
                return [];
            }

            if (text[0] is '[' or '{')
            {
                using var nestedDocument = JsonDocument.Parse(text);
                return ReadByteArray(nestedDocument.RootElement);
            }

            return ReadHexBytes(text);
        }

        return ReadByteArray(element);
    }

    public static string? NormalizeHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return null;
        }

        var trimmed = host.Trim().TrimEnd('.');
        if (trimmed.Length is 0 or > 253 ||
            trimmed.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)) ||
            trimmed.Contains('/') || trimmed.Contains('\\') || trimmed.Contains('@'))
        {
            return null;
        }

        return trimmed.ToLowerInvariant();
    }

    public static string? NormalizeMac(string? mac)
    {
        if (string.IsNullOrWhiteSpace(mac))
        {
            return null;
        }

        var hex = new string(mac.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        if (hex.Length != 12)
        {
            return null;
        }

        return string.Join(':', Enumerable.Range(0, 6).Select(index => hex.Substring(index * 2, 2)));
    }

    public static bool IsSuccessfulCommand(RazerIotNativeEvent callback) =>
        callback.StatusCode == 2 ||
        string.Equals(callback.StatusName, "NET_READ_COMPLETE", StringComparison.Ordinal) ||
        string.Equals(callback.StatusName, "CommandSuccessful", StringComparison.Ordinal);

    private static string ReadCommandData(JsonElement data)
    {
        if (!TryGetProperty(data, "CommandData", out var value))
        {
            return "[]";
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => JsonSerializer.Serialize(value.GetString() ?? "[]"),
            JsonValueKind.Array or JsonValueKind.Object => value.GetRawText(),
            JsonValueKind.Null or JsonValueKind.Undefined => "[]",
            _ => value.GetRawText(),
        };
    }

    private static byte[] ReadByteArray(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            throw new FormatException("IoT command data was not a byte array.");
        }

        var bytes = new List<byte>();
        foreach (var item in element.EnumerateArray())
        {
            int value;
            if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var number))
            {
                value = number;
            }
            else if (item.ValueKind == JsonValueKind.String &&
                     int.TryParse(item.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                value = parsed;
            }
            else
            {
                throw new FormatException("IoT command data contained a non-numeric byte.");
            }

            if (value is < 0 or > 255)
            {
                throw new FormatException($"IoT command data byte {value} is outside 0..255.");
            }

            bytes.Add((byte)value);
        }

        return bytes.ToArray();
    }

    private static byte[] ReadHexBytes(string text)
    {
        if (text.Length == 0 || text.Length % 2 != 0 ||
            text.Any(character => !Uri.IsHexDigit(character)))
        {
            throw new FormatException("IoT CommandData was not an even-length hexadecimal byte string.");
        }

        var bytes = new byte[text.Length / 2];
        for (var index = 0; index < bytes.Length; index++)
        {
            if (!byte.TryParse(
                    text.AsSpan(index * 2, 2),
                    NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture,
                    out bytes[index]))
            {
                throw new FormatException("IoT CommandData contained an invalid hexadecimal byte.");
            }
        }

        return bytes;
    }

    private static string? GetString(JsonElement element, string name) =>
        TryGetProperty(element, name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? GetInt(JsonElement element, string name)
    {
        if (!TryGetProperty(element, name, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
        {
            return number;
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString();
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
            {
                return number;
            }

            return ParseStatusName(text);
        }

        return null;
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.TryGetProperty(name, out value))
        {
            return true;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static int? ParseStatusName(string? statusName) => statusName switch
    {
        "NET_CONNECT" => 0,
        "NET_CONNECT_FAIL" => 1,
        "NET_READ_COMPLETE" => 2,
        "NET_READ_FAIL" => 3,
        "NET_SEND_COMPLETE" => 4,
        "NET_SEND_FAIL" => 5,
        "MDNS_SCAN_START_COMPLETE" => 8,
        "MDNS_SCAN_START_FAIL" => 9,
        "MDNS_SCAN_STOP_COMPLETE" => 10,
        "MDNS_SCAN_STOP_FAIL" => 11,
        "MDNS_SCAN_FOUND" => 12,
        "MDNS_SCAN_FOUND_TIMEOUT" => 13,
        "NET_DISCONNECT" => 14,
        "CommandSuccessful" => 2,
        "CommandParameterError" => 3,
        "CommandNoResponseTimeout" => 4,
        "CommandNotSupport" => 5,
        "ProfileNotSupport" => 6,
        "TargetIDNotSupport" => 7,
        "CommandGrabControl" => 8,
        "CommandNotSupportCurrentDeviceMode" => 9,
        _ => null,
    };

    private static bool TryParseHexOrNumber(string? text, out int value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return int.TryParse(trimmed[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        }

        return int.TryParse(trimmed, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }
}
