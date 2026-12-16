using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;

namespace OpenSynapse.Windows.Devices;

public static class RazerDynamicKeystrokeProfile
{
    public const string SettingKey = "keyboard.dynamic-keystroke.02d1";
    public const string ValueKind = "dynamic-keystroke-v1";

    public static bool TryRead(
        DeviceProfileSettings? settings,
        ushort productId,
        out RazerDynamicKeystrokeConfiguration configuration,
        out string? error)
    {
        configuration = new RazerDynamicKeystrokeConfiguration
        {
            ProductId = productId,
            Enabled = false,
        };
        error = null;
        if (productId != RazerDynamicKeystrokeConfiguration.SupportedProductId)
        {
            return true;
        }
        if (settings?.Extras is null ||
            !settings.Extras.TryGetValue(SettingKey, out var stored) ||
            stored is null)
        {
            // Older profiles have no dynamic-keystroke entry. Treat that as an
            // intentional disabled state so switching away releases host output.
            return true;
        }
        if (!string.Equals(stored.Kind, ValueKind, StringComparison.OrdinalIgnoreCase))
        {
            error = $"Dynamic keystroke profile kind '{stored.Kind}' is not supported.";
            return false;
        }
        try
        {
            configuration = RazerDynamicKeystrokeConfiguration.Deserialize(
                stored.Value ?? string.Empty, productId);
            return true;
        }
        catch (Exception exception) when (
            exception is InvalidDataException or NotSupportedException)
        {
            error = exception.Message;
            return false;
        }
    }

    public static void Write(
        DeviceProfileSettings settings,
        RazerDynamicKeystrokeConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(configuration);
        var normalized = configuration.NormalizeAndValidate(
            RazerDynamicKeystrokeConfiguration.SupportedProductId);
        settings.Extras ??= new Dictionary<string, DeviceSettingValue>(
            StringComparer.OrdinalIgnoreCase);
        settings.Extras[SettingKey] = new DeviceSettingValue
        {
            Kind = ValueKind,
            Value = normalized.Serialize(),
        };
    }

    public static void Remove(DeviceProfileSettings settings) =>
        settings.Extras?.Remove(SettingKey);
}
