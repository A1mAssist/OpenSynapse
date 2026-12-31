#if DEBUG
using System.Reflection;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App;

public partial class App
{
    private static async Task CheckProfileMappingSwitchQaAsync(bool applicationRule, bool unknownPreset = false)
    {
        var transport = new ProfileSwitchQaTransport();
        var service = new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn, transport);
        await using var main = new MainViewModel(
            DispatchProxy.Create<IDeviceDiscovery, ProfileSwitchQaNoIo>(),
            DispatchProxy.Create<IRazerDeviceTelemetryReader, ProfileSwitchQaNoIo>(),
            DispatchProxy.Create<IPerformanceMonitor, ProfileSwitchQaNoIo>(),
            razerHidDeviceService: service, liteMode: true);
        var document = ProfileDocument.CreateDefault();
        ProfileCatalog.Rename(document, document.ActiveProfileName, "A");
        ProfileCatalog.Create(document, "B");
        var connection = new RazerHidDeviceConnection(RazerHidDeviceCatalog.BuiltIn.Find(0x1532, 0x00C5)!,
            "qa-receiver", "qa-container#linked-00C5", RazerHidEndpointState.Resolved,
            new HashSet<RazerHidBackendCapability>
            { RazerHidBackendCapability.MappingRead, RazerHidBackendCapability.MappingWrite },
            new Dictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities>(), null);
        Set(main, "_profile", document);
        var connections = new List<RazerHidDeviceConnection> { connection };
        if (unknownPreset)
            connections.Add(new(RazerHidDeviceCatalog.BuiltIn.Find(0x1532, 0x02A7)!, "qa-preset", "qa-preset",
                RazerHidEndpointState.Resolved, new HashSet<RazerHidBackendCapability>
                {
                    RazerHidBackendCapability.MappingRead, RazerHidBackendCapability.MappingWrite,
                    RazerHidBackendCapability.OnboardProfileRead, RazerHidBackendCapability.OnboardProfileWrite,
                }, new Dictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities>(), null));
        Set(main.RazerHid, "_connectionSnapshot", connections.ToArray());
        var mouse = (RazerHidDeviceViewModel)typeof(RazerHidWorkspace)
            .GetMethod("CreateDeviceViewModel", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(main.RazerHid, [connection])!;
        Set(main.RazerHid, "_selectedDevice", mouse);
        main.Profiles.RefreshProfileState();
        var key = ProfileResolver.GetDeviceKey(connection.ToDescriptor());
        var apply = typeof(RefreshWorkspace).GetMethod("ApplyLoadedProfileAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var telemetry = new RazerDeviceTelemetry(null, null, null, null, null, null, null, null, null, null, [], DateTimeOffset.UtcNow);
        var game = Path.GetFullPath("C:/Games/mapping-qa.exe");
        main.Refresh.ConfigureDeviceApplicationSwitch(new DeviceApplicationSwitchCoordinator(),
            () => new DeviceApplicationRuleDocument(1, true,
                [new DeviceApplicationRule("qa-game", "B", game, true) { ApplyLighting = false }]), () => { });

        // Start with an unconfigured A and edit Turbo only in B through the real mapping saver.
        await main.Profiles.SelectProfileAsync("B");
        Require(main.Profiles.ActiveProfileName == "B", main.Profiles.ProfileStatusText);
        Require(document.Profiles["A"].Devices[key].Viper.ButtonMappings is { Count: 2 }, "A was not snapshotted before leaving it.");
        await mouse.LoadMappingAsync();
        var row = mouse.Mapping.Rows.Single();
        row.GroupIndex = (int)RazerHidMappingGroup.TurboButton;
        row.OptionIndex = RazerHidMappingActions.MouseButtonOptionIndex(2);
        row.TurboRate = 20;
        await mouse.ApplyMappingAsync();
        Require(!mouse.Mapping.HasError, mouse.Mapping.ErrorText);
        var clearBaseline = applicationRule;
        foreach (var target in new[] { "A", "B", "A" })
        {
            if (applicationRule && target == "B")
            {
                transport.FailMappingRead = true;
                await main.Refresh.SwitchDeviceProfilesAsync(game, CancellationToken.None);
                Require(transport.Mappings[0].Function == RazerHidMappingFunctions.ButtonCode &&
                    document.Profiles["A"].Devices[key].Viper.ButtonMappings is null,
                    "A failed snapshot changed the hardware or persisted a partial mapping.");
                transport.FailMappingRead = false;
                await main.Refresh.SwitchDeviceProfilesAsync(game, CancellationToken.None);
            }
            else if (applicationRule && document.ActiveProfileName == "A")
                await main.Refresh.SwitchDeviceProfilesAsync("C:/other.exe", CancellationToken.None);
            else
            {
                await main.Profiles.SelectProfileAsync(target);
                var result = await (Task<ProfileApplyResult?>)apply.Invoke(main.Refresh,
                    [telemetry, PowerSourceKind.Battery, CancellationToken.None, null])!;
                Require(result?.Succeeded == true, string.Join("; ", result?.Errors ?? []));
            }
            var expected = target == "B" ? RazerHidMappingGroup.TurboButton : RazerHidMappingGroup.MouseButton;
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (mouse.Mapping.Rows.Single().Group != expected && DateTime.UtcNow < deadline)
                await Task.Delay(20);
            Require(mouse.Mapping.Rows.Single().Group == expected, target + ": stale mapping editor");
            Require(transport.Mappings[0].Function == (target == "B"
                ? RazerHidMappingFunctions.TurboModeButton : RazerHidMappingFunctions.ButtonCode), target + ": wrong hardware mapping");
            if (clearBaseline && target == "A")
            {
                document.Profiles["A"].Devices[key].Viper.ButtonMappings = null;
                clearBaseline = false;
            }
        }
        var persisted = await new ProfileStore().LoadAsync();
        Require(persisted.Profiles["A"].Devices[key].Viper.ButtonMappings!.Single(mapping => mapping.Mode == 0).FunctionId ==
            RazerHidMappingFunctions.ButtonCode && persisted.Profiles["B"].Devices[key].Viper.ButtonMappings!.Single(mapping => mapping.Mode == 0).FunctionId ==
            RazerHidMappingFunctions.TurboModeButton, "Durable profile mappings were mixed.");
        if (unknownPreset)
        {
            var keyboardKey = ProfileResolver.GetDeviceKey(connections[1].ToDescriptor());
            Require(transport.PresetFallbacks > 0 && persisted.Profiles.Values.All(p => !p.Devices.ContainsKey(keyboardKey)),
                "An unknown working copy was saved as a keyboard preset.");
            document.Profiles["B"].Global.Keyboard.MappingOnboardProfileId = 2;
            await main.Profiles.SelectProfileAsync("B");
            Require(main.Profiles.ActiveProfileName == "A" && (await new ProfileStore().LoadAsync()).ActiveProfileName == "A" &&
                main.Profiles.ProfileStatusText.Contains(AppStrings.Text("ProfileSwitchKeyboardUnconfirmed")),
                "Unsafe keyboard profile switch: " + main.Profiles.ProfileStatusText);
        }

        static void Set(object target, string field, object value) =>
            target.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);
        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
#endif
