#if DEBUG
using System.Text.Json.Nodes;
using OpenSynapse.App.Views;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Cap = OpenSynapse.Windows.Devices.RazerHidBackendCapability;

namespace OpenSynapse.App;

internal static partial class HidWireQa
{
    private static async Task VerifyReadProbeAdmissionAsync()
    {
        var catalog = RazerHidDeviceCatalog.BuiltIn;
        byte[] classes = [0, 3, 7, 13, 12, 21, 29];
        var index = 0;
        foreach (var request in RazerFeatureTransport.ReadScanRequests())
        {
            var cls = classes[index / 128];
            var id = 0x80 + index % 128;
            Check(request.SequenceEqual(GoldenFeature(0x1F, $"00{cls:X2}{id:X2}")), "read-only diagnostic command");
            index++;
        }
        Check(index == classes.Length * 128, "complete diagnostic read range");
        var transport = new DpiStagesQaTransport();
        var service = new RazerHidDeviceService(catalog, transport);
        foreach (var id in new ushort[] { 0x0016, 0x0116, 0x0119, 0x004D, 0x005F })
        {
            var definition = catalog.Find(0x1532, id)!;
            var extra = await service.ProbeMiddlewareCapabilitiesAsync(definition, "qa-only");
            var optional = await service.ProbeOptionalStateCapabilitiesAsync(definition, "qa-only");
            Check((id == 0x0016 ? extra.SetEquals([Cap.MappingRead, Cap.MappingWrite]) : extra.Count == 0) &&
                optional.Count == 0 && transport.Requests == 0 && RazerHidDeviceService.GetCapabilities(definition)
                    .All(c => c.ToString().EndsWith("Read", StringComparison.Ordinal)), "read probe vs separate legacy mapping");
        }
        var cobra = catalog.Find(0x1532, 0x00A2)!;
        var connection = new RazerHidDeviceConnection(cobra, null, "qa-only", RazerHidEndpointState.Resolved,
            new HashSet<Cap> { Cap.DpiStagesRead, Cap.SensorRotationRead, Cap.SensorRotationWrite, Cap.MappingWrite },
            RazerHidDeviceService.GetLightingZoneCapabilities(cobra), null);
        connection.ExcludeUnsupportedRead(Cap.SensorRotationRead);
        connection.ResetUnsupportedReads();
        Check(connection.Capabilities.SetEquals([Cap.DpiStagesRead, Cap.SensorRotationRead]) &&
            connection.EffectiveCapabilities.SetEquals(connection.Capabilities) &&
            connection.CapabilitySnapshot.Protocols.SetEquals(connection.Capabilities), "optional probes cannot bypass a read-only link");
    }

    private static void VerifyFamilyContracts()
    {
        Check(RazerProductAliases.Canonical(0x0A75) == 0x0A74 && !RazerProductAliases.IsWirelessAlias(0x0A75) &&
            RazerProductAliases.Canonical(0x0A78) == 0x0A74 && RazerProductAliases.IsWirelessAlias(0x0A78),
            "alternate wired gamepad vs receiver");
        Check(RazerProductAliases.Canonical(0x02CA) == 0x02CC && RazerProductAliases.IsBleAlias(0x02CA) &&
            RazerProductAliases.IsWirelessAlias(0x02CA) && !RazerProductAliases.IsBleAlias(0x02C9) &&
            RazerProductAliases.Canonical(0x00E4) == 0x00E2 && !RazerProductAliases.IsBleAlias(0x00E4),
            "BLE keyboard route is not a generic wireless route");
        Check(RazerProductAliases.Canonical(0xFFFF) == 0xFFFF && !RazerProductAliases.IsWirelessAlias(0xFFFF),
            "unknown identity remains independent");
        var catalog = RazerHidDeviceCatalog.BuiltIn;
        RazerHidDeviceDefinition Product(ushort id) => catalog.Find(0x1532, id)!;
        Check(Product(0x00C1).HasReceiverIndicator && !Product(0x00C0).HasReceiverIndicator &&
            Product(0x00C1).DpiStep == 50 && Product(0x00DF).DpiStep == 1 && Product(0x00AB).DpiStep == 100 &&
            RazerDeviceTraits.UsesReplaceableBattery(0x00B4) && !RazerDeviceTraits.UsesReplaceableBattery(0x00B5),
            "model DPI steps vs physical battery and receiver indicators");
        Check(RazerMouseFeatureCatalog.SupportsThreeWayScroll(0x00E3) && RazerMouseFeatureCatalog.SupportsScrollLevels(0x00E8) &&
            RazerMouseFeatureCatalog.UsesProfiledScroll(0x00AB) && !RazerMouseFeatureCatalog.SupportsScrollLevels(0x00AB) &&
            RazerMouseFeatureCatalog.DeclaresNoScrollControls(0x00EA) && RazerMouseFeatureCatalog.HasSharedLighting(0x00EA) &&
            RazerMouseFeatureCatalog.SupportsSmartDimming(0x00EA) && RazerMouseFeatureCatalog.UsesLiveOnlySmartDimming(0x00EA),
            "receiver inherits only the declared scroll and dimming model");
        var soundbar = Product(0x054A);
        var mouse = Product(0x00B8);
        Check(soundbar.MatrixDimensions == new RazerHidMatrixDimensions(1, 14) && soundbar.DeviceWait.TotalMilliseconds == 5 &&
            soundbar.Transactions.Count == 12 && soundbar.Transactions.Values.All(t => t == 0) &&
            soundbar.BuilderArgumentPrefixes.Count == 7 && soundbar.HasSourceCapability("set_breath_dual_effect"),
            "Leviathan V2 X lighting catalog and transaction placeholders");
        Check(mouse.MaximumDpi == 30000 && mouse.DeviceWait.TotalMilliseconds == 60 && mouse.Transactions.Count == 13 &&
            mouse.Transactions.Values.All(t => t == 0x1F) && mouse.GetRequiredFixedArgument("razer_chroma_misc_set_dpi_stages", 0) == 1 &&
            Product(0x00DE).MaximumDpi == Product(0x00C0).MaximumDpi && Product(0x00DF).PollingRates.Max() == 1000 &&
            RazerHidDeviceCatalog.HasOnboardMapping(0x00AA) && RazerHidDeviceCatalog.HasOnboardMapping(0x00AB),
            "Viper profile, SE aliases and shared mapping hints");
        var cobra = Product(0x00A2);
        Check(RazerHidDeviceCatalog.IsMiddlewareMouseReadOnly(cobra.ProductId) && !RazerHidDeviceCatalog.IsMiddlewareMouseReadOnly(0x00A3) &&
            cobra.PollingRates.Count == 0 && cobra.Transactions.Keys.All(k => !k.Contains("_set_", StringComparison.Ordinal)) &&
            cobra.SourceCapabilities.All(k => !k.StartsWith("set_", StringComparison.Ordinal)), "Cobra does not inherit sibling writes");
        Check(!Product(0x00E0).SupportsIndependentDpi && Product(0x00E0).HasSourceCapability("set_battery_discharge_curve") &&
            Product(0x00E0).Transactions.ContainsKey("razer_chroma_misc_get_battery_discharge_curve") &&
            Product(0x00E2).HasSourceCapability("set_scroll_mode") && !Product(0x00EB).HasSourceCapability("set_scroll_mode") &&
            Product(0x00E2).MatrixDimensions is null && Product(0xB00B).HasSourceCapability("set_key_row") &&
            Product(0xB00A).MatrixDimensions == new RazerHidMatrixDimensions(1, 13), "middleware curve, wheel and lighting evidence");
        var registry = RazerDeviceRegistry.BuiltIn;
        foreach (var (name, allowed, required) in new[]
        {
            ("blade-710", 44, 32), ("blade-710-chroma", 44, 30), ("blade-671", 44, 8),
            ("blade-597", 24, 7), ("viper-184", 25, 19), ("razer-hid-standard", 0, 0),
        })
        {
            Check(RazerDeviceRegistry.Families[name].Count == allowed &&
                RazerDeviceRegistry.FamilyRequirements[name].Count == required, "family contract " + name);
        }
        Check(!RazerDeviceRegistry.FamilyContractContains("blade-597", CapabilityIds.CurrentFanRpmGet) &&
            !RazerDeviceRegistry.FamilyRequirements["blade-710-chroma"].Contains(CapabilityIds.StartupAnimationSet),
            "Blade 0233 tachometer and optional startup animation");
        var viper = registry.Find(0x1532, 0x00B8)!;
        using var stream = typeof(RazerDeviceRegistry).Assembly.GetManifestResourceStream(viper.SourceName)!;
        var manifest = JsonNode.Parse(stream)!;
        var capabilities = manifest["capabilities"]!.AsObject();
        capabilities.Remove(CapabilityIds.SurfaceLiftSet);
        Check(RazerDeviceRegistry.LoadJson([manifest.ToJsonString()]).Manifests.Count == 1, "optional lift command");
        var dpi = capabilities[CapabilityIds.CurrentDpiSet]!;
        foreach (var (field, value) in new[] { ("commandId", "85"), ("transactionId", "00"), ("arguments", "01") })
        {
            var original = dpi[field]!.GetValue<string>();
            dpi[field] = value;
            Reject();
            dpi[field] = original;
        }
        capabilities.Remove(CapabilityIds.CurrentDpiSet);
        Reject();

        void Reject()
        {
            try { RazerDeviceRegistry.LoadJson([manifest.ToJsonString()]); }
            catch (InvalidOperationException) { return; }
            throw new InvalidOperationException("Unexpected Viper manifest admission");
        }
    }
}
#endif
