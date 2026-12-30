using System.Collections.Frozen;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// Synapse 2 P1 devices use the same 91-byte command envelope with a raw
/// command id that is OR-ed with 0x80 for reads. The command ids come
/// from the P1 table in artifacts/synapse2-2.25.1028.6/aio/HANDOFF-MISSING-DEVICES.md.
/// This admission is read-only: every entry has a get_* builder only, so no
/// write path can be reached before the exact product id has on-device
/// evidence.
///
/// Mouse first-round order is Info firmware 00/87 (four bytes; 00/81 is the
/// two-byte fallback), serial 00/82, P1 DPI 04/81, polling 00/85 and standard LED
/// brightness 03/83; the three dockType-0 mice (0021/0031/0033) use 00/93 with
/// 00/91 fallback and 00/92 serial. Keyboards use the same Info pair, serial and
/// brightness. All frames use transaction 0xFF. The 12 mice carry the
/// byte DPI builder and P1 scaling; the 10 keyboards carry Info plus brightness.
/// Blade 0116/011D are admitted for firmware Info only; their serial comes from
/// the system and their keyboard/display paths are separate transports. Turret
/// 0206 and Serval 0900 stay out, as do the audio-only product ids, because no
/// 91-byte command table exists for them.
///
/// The remaining P1 reads are deliberately absent: 04/85 (DPI stages) has no
/// byte-exact builder (the existing 04/85 builder is the modern DPI read, and
/// GetDpiStages sends 04/86); 05/80/05/81 only exist in the fixed-0x1F OBM
/// service, whose 05/81 frame declares 0x50 bytes instead of P1's 11; 0E/84 and
/// 0F/84 either lose to the standard 03/83 builder or make lighting selection
/// ambiguous. Add them only with a byte-exact builder and a frame test.
/// </summary>
public sealed partial class RazerHidDeviceCatalog
{
    private static readonly PackJson LegacyProbes = TrustedHidData.Load("razer-legacy-probes").Object(
        "transaction", "waitMs", "dockZero", "mouseBrightness", "keyboardBrightness", "mice", "keyboards", "firmwareOnly");
    private static readonly FrozenSet<ushort> LegacyDockZero = LegacyProbes["dockZero"].Array(1, 64)
        .Select(id => id.HexId()).ToFrozenSet();

    internal static bool UsesLegacyDockTypeZero(ushort productId) => LegacyDockZero.Contains(productId);

    private static void AddLegacyReadProbes(IDictionary<ushort, RazerHidDeviceDefinition> devices)
    {
        var transaction = LegacyProbes["transaction"].Byte();
        var wait = TimeSpan.FromMilliseconds(LegacyProbes["waitMs"].Integer(1, 1000));
        var brightness = RazerChromaWire.Lighting.Led("get-led-brightness");
        AddGroup("mice", DeviceCategory.Mouse, "mouseBrightness");
        AddGroup("keyboards", DeviceCategory.Keyboard, "keyboardBrightness");
        // Blade serials come from SMBIOS; never inherit keyboard reads or writes for these interfaces.
        AddGroup("firmwareOnly", null, null);

        void AddGroup(string group, DeviceCategory? category, string? brightnessKey)
        {
            var mouse = category == DeviceCategory.Mouse;
            var capabilities = new List<string> { "get_firmware" };
            var builders = new List<string> { RazerHidStandardProtocol.FirmwareBuilder };
            var prefixes = new Dictionary<string, IReadOnlyList<ReadOnlyMemory<byte>>>(StringComparer.Ordinal);
            if (brightnessKey is not null)
            {
                capabilities.Add("get_brightness");
                builders.AddRange([RazerHidStandardProtocol.SerialBuilder, brightness]);
                var prefix = LegacyProbes[brightnessKey].Array(1, 2).Select(b => b.Byte()).ToArray();
                prefixes[brightness] = Array.AsReadOnly(new[] { new ReadOnlyMemory<byte>(prefix) });
            }
            if (mouse)
            {
                capabilities.AddRange(["get_dpi_xy_byte", "get_poll_rate"]);
                // 05/84 only resolves the profile for polling; do not publish profile control.
                builders.AddRange([RazerFeatureReport.Operations.GetScaledDpi.Name, RazerHidMouseProtocol.PollingData.Standard.Get.Name,
                    RazerFeatureReport.Operations.CatalogName("get_active_profile")]);
            }
            var reads = capabilities.ToFrozenSet(StringComparer.Ordinal);
            var transactions = builders.ToFrozenDictionary(name => name, _ => transaction, StringComparer.Ordinal);
            var arguments = prefixes.ToFrozenDictionary(StringComparer.Ordinal);
            foreach (var row in LegacyProbes[group].Array(1, 64))
            {
                if (category is null) row.Object("pid", "name", "category");
                else if (mouse) row.Object("pid", "name", "maxDpi");
                else row.Object("pid", "name");
                var product = row["pid"].HexId();
                if (devices.ContainsKey(product)) continue;
                var kind = category ?? ParseCategory(row["category"].Text());
                devices.Add(product, new RazerHidDeviceDefinition(product, row["name"].Text(), kind, reads,
                    row.Has("maxDpi") ? row["maxDpi"].Integer(1, ushort.MaxValue) : null,
                    Array.Empty<int>(), null, wait, transactions, arguments, RazerHidStorage.Persistent,
                    kind == DeviceCategory.Keyboard ? RazerHidLedZone.Backlight : RazerHidLedZone.All,
                    FrozenDictionary<string, IReadOnlyList<RazerHidCommandStep>>.Empty,
                    usesP1DpiScale: mouse, usesLegacyInfo: true));
            }
        }
    }
}

